#pragma once
#include "D3DCache.hpp"
#include "D3DDevice.hpp"
#include "ProjectM.hpp"
#include <d3d11shader.h>

/// The passes of projectM on Direct3D 11, in the order of GLESProjectM.hpp. The first row of each picture is the bottom one, as in OpenGL,
/// so the vertex shaders turn y and all texture coordinates stay the same.
namespace milk::d3d::projectm {
using namespace milk::projectm;

inline constexpr char passes[] = R"(
cbuffer Numbers : register(b0) { float4 n[5]; };
Texture2D image : register(t0);
SamplerState how : register(s0);
struct Flat { float2 uv : TEXCOORD0; float4 p : SV_Position; };
struct Tinted { float4 c : COLOR; float2 uv : TEXCOORD0; float4 p : SV_Position; };
struct Warped { float4 c : COLOR; float4 uv : TEXCOORD0; float2 polar : TEXCOORD1; float4 p : SV_Position; };
struct Grid { float4 c : COLOR; float2 uv : TEXCOORD0; float2 polar : TEXCOORD1; float4 p : SV_Position; };

Flat quadVS(uint i : SV_VertexID) {
    float2 at = float2(i & 1, i >> 1);
    Flat o = {at, float4(at.x * 2 - 1, 1 - at.y * 2, 0, 1)};
    // Turns the picture.
    if (n[0].x > 0) o.uv.y = 1.0 - o.uv.y;
    return o;
}
float4 copyPS(Flat v) : SV_Target { return image.Sample(how, v.uv); }

// n: aspect, warp factors, then time, scale and decay.
Warped warpVS(float2 place : TEXCOORD0, float2 polar : TEXCOORD1, float4 motion : TEXCOORD2, float2 center : TEXCOORD3, float2 shift : TEXCOORD4,
              float2 stretch : TEXCOORD5) {
    float4 aspect = n[0], factors = n[1];
    float time = n[2].x, scale = n[2].y;
    float zoom = pow(motion.x, pow(motion.y, polar.x * 2.0 - 1.0));
    float nearer = 1.0 / zoom;
    float u = place.x * aspect.x * 0.5 * nearer + 0.5;
    float v = place.y * aspect.y * 0.5 * nearer + 0.5;
    float2 original = float2(place.x * 0.5 + 0.5, place.y * 0.5 + 0.5);
    u = (u - center.x) / stretch.x + center.x;
    v = (v - center.y) / stretch.y + center.y;
    u += motion.w * 0.0035 * sin(time * 0.333 + scale * (place.x * factors.x - place.y * factors.w));
    v += motion.w * 0.0035 * cos(time * 0.375 - scale * (place.x * factors.z + place.y * factors.y));
    u += motion.w * 0.0035 * cos(time * 0.753 - scale * (place.x * factors.y - place.y * factors.z));
    v += motion.w * 0.0035 * sin(time * 0.825 + scale * (place.x * factors.x + place.y * factors.w));
    float du = u - center.x, dv = v - center.y;
    float c = cos(motion.z), s = sin(motion.z);
    u = du * c - dv * s + center.x;
    v = du * s + dv * c + center.y;
    u -= shift.x;
    v -= shift.y;
    u = (u - 0.5) * aspect.z + 0.5;
    v = (v - 0.5) * aspect.w + 0.5;
    Warped o = {float4(n[2].zzz, 1), float4(u, v, original), polar, float4(place, 0, 1)};
    return o;
}
void warpPS(Warped v, out float4 color : SV_Target0, out float2 origin : SV_Target1) {
    color = v.c * image.Sample(how, v.uv.xy);
    origin = v.uv.xy;
}

// Every second vertex moves to where its pixel came from in the last frame. n: color, then length and least length.
Tinted vectorVS(float2 at : TEXCOORD0, uint i : SV_VertexID) {
    if (i & 1) {
        float2 way = image.SampleLevel(how, float2(at.x, 1.0 - at.y), 0).xy - at;
        way *= n[1].x;
        float size = length(way);
        if (size <= n[1].y) way = size > 0.00000001 ? way * (n[1].y / size) : n[1].yy;
        at += way;
    }
    at = at * 2.0 - 1.0;
    Tinted o = {n[0], at, float4(at.x, -at.y, 0, 1)};
    return o;
}

// n: half the size of a point.
Tinted layerVS(float2 place : TEXCOORD0, float4 tint : TEXCOORD1, float2 at : TEXCOORD2, uint i : SV_VertexID) {
    float2 corner = float2(i & 1, (i >> 1) & 1) * 2 - 1;
    Tinted o = {tint, at, float4(place.x + corner.x * n[0].x, corner.y * n[0].y - place.y, 0, 1)};
    return o;
}
float4 plainPS(Tinted v) : SV_Target { return v.c; }
float4 picturePS(Tinted v) : SV_Target { return v.c * image.Sample(how, v.uv); }

Grid gridVS(float2 place : TEXCOORD0, float4 tint : TEXCOORD1, float2 at : TEXCOORD2, float2 polar : TEXCOORD3) {
    Grid o = {tint, at, polar, float4(place.x, -place.y, 0, 1)};
    return o;
}

// n: turn, size of the source and its inverse, weights, distances, scale and bias.
float3 tap(float2 at) { return image.Sample(how, at).xyz; }
float4 acrossPS(Flat v) : SV_Target {
    float4 texel = n[1], weights = n[2], taps = n[3], range = n[4];
    float2 at = v.uv + texel.zw;
    float3 sum =
        (tap(at + float2(taps.x * texel.z, 0)) + tap(at + float2(-taps.x * texel.z, 0))) * weights.x +
        (tap(at + float2(taps.y * texel.z, 0)) + tap(at + float2(-taps.y * texel.z, 0))) * weights.y +
        (tap(at + float2(taps.z * texel.z, 0)) + tap(at + float2(-taps.z * texel.z, 0))) * weights.z +
        (tap(at + float2(taps.w * texel.z, 0)) + tap(at + float2(-taps.w * texel.z, 0))) * weights.w;
    sum *= range.z;
    return float4(sum * range.x + range.y, 1);
}
float4 downPS(Flat v) : SV_Target {
    float4 texel = n[1], weights = n[2], edge = n[3];
    float2 at = v.uv;
    float3 sum =
        (tap(at + float2(0, weights.z * texel.w)) + tap(at + float2(0, -weights.z * texel.w))) * weights.x +
        (tap(at + float2(0, weights.w * texel.w)) + tap(at + float2(0, -weights.w * texel.w))) * weights.y;
    sum *= edge.x;
    float t = sqrt(min(min(at.x, at.y), 1.0 - max(at.x, at.y)));
    return float4(sum * (edge.y + edge.z * saturate(t * edge.w)), 1);
}

// projectM multiplies images by their alpha, with a formula that also makes the bright colors of opaque ones one step darker.
float4 multiplyPS(Flat v) : SV_Target {
    int4 c = int4(image.Load(int3(v.p.xy, 0)) * 255.0 + .5);
    return float4((c.rgb * c.a + 128) >> 8, c.a) / 255.0;
}
// The finished picture for a target whose first row is the top one.
float4 showPS(Flat v) : SV_Target {
    int width, height;
    image.GetDimensions(width, height);
    return float4(image.Load(int3(v.p.x, height - 1 - int(v.p.y), 0)).rgb, n[0].y);
}
)";

/// Turns the GLSL that projectM's translator makes into HLSL, so a shader calculates the same as in OpenGL: the translator changes some
/// functions, conversions and products. A matrix keeps its order in memory, so the columns of GLSL are rows here and products change sides.
class Adapter {
    std::string text;
    struct Word { size_t at, size; };
    std::vector<Word> list;
    /// For each opening bracket its closing one, and the reverse.
    std::vector<size_t> pairs;
    /// Text to put before the word with this number, and new words.
    std::map<size_t, std::string> before, words;
    static bool isName(char c) { return std::isalnum((unsigned char)c) || c == '_'; }
    /// Names, and other signs one by one, without comments.
    void read() {
        std::vector<size_t> open;
        for (size_t i = 0; i < text.size();) {
            if (std::isspace((unsigned char)text[i])) { ++i; continue; }
            if (text[i] == '#' || !text.compare(i, 2, "//")) { i = std::min(text.find('\n', i), text.size()); continue; }
            const size_t start = i++;
            if (isName(text[start])) while (i < text.size() && isName(text[i])) ++i;
            list.push_back({start, i - start});
            pairs.push_back(0);
            const char c = text[start];
            if (c == '(' || c == '[' || c == '{') open.push_back(list.size() - 1);
            else if ((c == ')' || c == ']' || c == '}') && !open.empty()) {
                pairs[open.back()] = list.size() - 1;
                pairs.back() = open.back();
                open.pop_back();
            }
        }
    }
    bool is(size_t i, const char* name) const { return i < list.size() && !text.compare(list[i].at, list[i].size, name); }
    std::string word(size_t i) const { return i < list.size() ? text.substr(list[i].at, list[i].size) : std::string(); }
    static std::string type(const std::string& name) {
        static const std::map<std::string, std::string> types = [] {
            std::map<std::string, std::string> all{{"float", "float"}, {"int", "int"}, {"uint", "uint"}, {"bool", "bool"}};
            for (const char size : {'2', '3', '4'}) {
                for (const auto& [from, to] : {std::pair{"vec", "float"}, {"ivec", "int"}, {"uvec", "uint"}, {"bvec", "bool"}}) all[from + std::string(1, size)] = to + std::string(1, size);
                all[std::string("mat") + size] = std::string("float") + size + 'x' + size;
                for (const char rows : {'2', '3', '4'}) all[std::string("mat") + size + 'x' + rows] = std::string("float") + size + 'x' + rows;
            }
            return all;
        }();
        const auto found = types.find(name);
        return found == types.end() ? std::string() : found->second;
    }
    /// The number of values between a bracket and its end.
    int count(size_t open) const {
        int result = open + 1 < pairs[open] ? 1 : 0;
        for (size_t i = open + 1; i < pairs[open]; ++i) {
            if (is(i, "(") || is(i, "[") || is(i, "{")) i = pairs[i];
            else if (is(i, ",")) ++result;
        }
        return result;
    }
    void change(size_t i, const std::string& to) { words[i] = to; }
    /// `vec3(x)` with one value is a conversion.
    void construct(size_t i, const std::string& to) {
        if (is(i + 1, "[")) {
            const size_t open = pairs[i + 1] + 1;
            for (size_t k = i; k < open; ++k) change(k, "");
            change(open, "{");
            change(pairs[open], "}");
        } else if (count(i + 1) != 1) change(i, to);
        else if (to.find('x') != std::string::npos) change(i, "md_" + to);
        else {
            change(i, "((" + to + ")");
            before[pairs[i + 1] + 1] += ")";
        }
    }
    void call(size_t i) {
        static const std::map<std::string, std::string> names{{"fract", "frac"}, {"mix", "md_mix"}, {"mod", "md_mod"}, {"inversesqrt", "rsqrt"}, {"dFdx", "ddx"},
            {"dFdy", "ddy"}, {"texture", "md_texture"}, {"textureLod", "md_texture"}, {"textureGrad", "md_texture"}, {"not", "!"}, {"sign", "md_sign"}, {"main", "md_main"}};
        const auto name = word(i);
        if (name == "atan" && count(i + 1) == 2) return change(i, "atan2");
        const auto found = names.find(name);
        if (found != names.end()) change(i, found->second);
    }
    /// The variables of a declaration. In `float x = f(x);` the second name is the older one, and a variable without a value is zero.
    void declare(size_t i, const std::string& type, bool local) {
        for (size_t k = i + 1; k + 1 < list.size() && isName(text[list[k].at]);) {
            const size_t start = k;
            const auto name = word(k);
            bool own = false;
            const bool given = is(++k, "=");
            const bool plain = is(k, ",") || is(k, ";");
            for (; k < list.size() && !is(k, ",") && !is(k, ";"); ++k) {
                if (is(k, "(") || is(k, "[") || is(k, "{")) {
                    for (size_t n = k; n < pairs[k]; ++n) own = own || (given && is(n, name.c_str()) && !is(n - 1, "."));
                    k = pairs[k];
                } else own = own || (given && is(k, name.c_str()));
            }
            if (own) {
                change(start, "md_" + name);
                before[k] += ", " + name + " = md_" + name;
            } else if (local && plain) before[k] += " = (" + type + ")0";
            if (!is(k, ",")) break;
            ++k;
        }
    }
    void convert() {
        std::set<std::string> own;
        for (size_t i = 0; i + 2 < list.size(); ++i)
            if ((!type(word(i)).empty() || is(i, "void")) && is(i + 2, "(") && !is(i + 1, "main")) own.insert(word(i + 1));
        size_t end = 0;
        bool start = true;
        for (size_t i = 0; i < list.size(); ++i) {
            const auto name = word(i);
            const auto to = type(name);
            const bool global = i >= end;
            if (global && start) {
                if (name == "precision") {
                    while (!is(i, ";")) change(i++, "");
                    change(i, "");
                    continue;
                }
                if (name == "in" || name == "out") change(i, "static");
                else if ((!to.empty() && !is(i + 2, "(")) || name == "const") before[i] += "static ";
            }
            if (global && name == "{") end = pairs[i];
            start = name == ";" || name == "}";
            if (!to.empty()) {
                if (is(i + 1, "(") || is(i + 1, "[")) construct(i, to);
                else {
                    change(i, to);
                    if (!global || !is(i + 2, "(")) declare(i, to, !global);
                }
            } else if (is(i + 1, "(") && isName(name[0]) && !own.count(name)) call(i);
            // Only the products of matrices are `((a)*(b))`.
            if (name == ")" && is(i + 1, "*") && is(i + 2, "(") && list[i + 1].at == list[i].at + 1 && list[i + 2].at == list[i].at + 2) {
                before[pairs[i] - 1] += "md_mul";
                change(i + 1, ",");
            }
        }
    }
public:
    static constexpr char start[] = R"(
#pragma pack_matrix(row_major)
#define md_mul(a, b) mul(b, a)
#define greaterThan(a, b) ((a) > (b))
#define greaterThanEqual(a, b) ((a) >= (b))
#define lessThan(a, b) ((a) < (b))
#define lessThanEqual(a, b) ((a) <= (b))
#define equal(a, b) ((a) == (b))
#define notEqual(a, b) ((a) != (b))
// The pictures have one level. Without derivatives a shader can also read them in loops.
float4 md_texture(sampler2D s, float2 at) { return tex2Dlod(s, float4(at, 0, 0)); }
float4 md_texture(sampler3D s, float3 at) { return tex3Dlod(s, float4(at, 0)); }
float4 md_texture(sampler2D s, float2 at, float level) { return tex2Dlod(s, float4(at, 0, 0)); }
float4 md_texture(sampler3D s, float3 at, float level) { return tex3Dlod(s, float4(at, 0)); }
float4 md_texture(sampler2D s, float2 at, float2 dx, float2 dy) { return tex2Dlod(s, float4(at, 0, 0)); }
#define EACH(T) \
    T md_mod(T x, T y) { return x - y * floor(x / y); } \
    T md_mix(T x, T y, T a) { return x * (1 - a) + y * a; } \
    T md_sign(T x) { return (T)sign(x); }
EACH(float) EACH(float2) EACH(float3) EACH(float4)
#undef EACH
#define EACH(T) \
    T md_mod(T x, float y) { return x - y * floor(x / y); } \
    T md_mix(T x, T y, float a) { return x * (1 - a) + y * a; }
EACH(float2) EACH(float3) EACH(float4)
#undef EACH
#define EACH(T, N) \
    T md_##T(float x) { T m = (T)0; [unroll] for (int i = 0; i < N; ++i) m[i][i] = x; return m; } \
    T md_##T(int x) { return md_##T((float)x); } \
    T md_##T(T x) { return x; }
EACH(float2x2, 2) EACH(float3x3, 3) EACH(float4x4, 4)
#undef EACH
float3x3 md_float3x3(float4x4 x) { return (float3x3)x; }
float2x2 md_float2x2(float3x3 x) { return (float2x2)x; }
)";
    std::string result;
    Adapter(std::string glsl, bool warp) : text(std::move(glsl)) {
        // The products of two matrices in the functions that the translator adds.
        for (size_t at = 0; (at = text.find("{ return x * y; }", at)) != std::string::npos; ++at) text.replace(at, 17, "{ return mul(y, x); }");
        read();
        convert();
        result = start;
        size_t last = 0;
        for (size_t i = 0; i < list.size(); ++i) {
            result += text.substr(last, list[i].at - last);
            if (const auto found = before.find(i); found != before.end()) result += found->second;
            const auto found = words.find(i);
            result += found == words.end() ? word(i) : found->second;
            last = list[i].at + list[i].size;
        }
        if (const auto line = result.find("#version"); line != std::string::npos) result.erase(line, result.find('\n', line) - line);
        const std::string second = warp ? ", out float2 origin : SV_Target1" : "";
        result += "\nvoid PS(float4 c : COLOR, " + std::string(warp ? "float4" : "float2") + " uv : TEXCOORD0, float2 polar : TEXCOORD1, out float4 color : SV_Target0" + second +
            ") {\n    frag_COLOR = c;\n    frag_TEXCOORD0 = uv;\n    frag_TEXCOORD1 = polar;\n    md_main();\n    color = rast_FragData[0];\n" +
            (warp ? "    origin = rast_FragData[1].xy;\n" : "") + "}\n";
    }
};

/// The code of a preset's shader and the places of its names.
struct Code {
    PixelShader shader;
    std::map<std::string, std::pair<UINT, UINT>> numbers;
    std::map<std::string, UINT> textures, samplers;
    UINT size = 0;
    Code() = default;
    Code(ID3D11Device* device, const std::string& glsl, bool warp) {
        const auto source = Adapter(glsl, warp).result;
        const cache::Entry entry(("// PS\n" + source).c_str());
        ComPtr<ID3DBlob> code;
        if (!entry.read(device, shader.ReleaseAndGetAddressOf(), code.ReleaseAndGetAddressOf())) {
            // Without the strict rules x / x becomes 1 also for zero.
            code = compileShader(source.c_str(), "PS", "ps_5_0", D3DCOMPILE_ENABLE_BACKWARDS_COMPATIBILITY | D3DCOMPILE_IEEE_STRICTNESS);
            check(device->CreatePixelShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &shader));
            entry.store(code.Get());
        }
        reflect(code.Get());
    }
private:
    void reflect(ID3DBlob* code) {
        ComPtr<ID3D11ShaderReflection> all;
        check(D3DReflect(code->GetBufferPointer(), code->GetBufferSize(), IID_PPV_ARGS(&all)));
        D3D11_SHADER_DESC shape;
        check(all->GetDesc(&shape));
        for (UINT i = 0; i < shape.BoundResources; ++i) {
            D3D11_SHADER_INPUT_BIND_DESC bound;
            check(all->GetResourceBindingDesc(i, &bound));
            if (bound.Type == D3D_SIT_TEXTURE) textures[bound.Name] = bound.BindPoint;
            if (bound.Type == D3D_SIT_SAMPLER) samplers[bound.Name] = bound.BindPoint;
        }
        if (!shape.ConstantBuffers) return;
        auto* buffer = all->GetConstantBufferByIndex(0);
        D3D11_SHADER_BUFFER_DESC desc;
        check(buffer->GetDesc(&desc));
        size = (desc.Size + 15) / 16 * 16;
        for (UINT i = 0; i < desc.Variables; ++i) {
            D3D11_SHADER_VARIABLE_DESC variable;
            check(buffer->GetVariableByIndex(i)->GetDesc(&variable));
            if (variable.uFlags & D3D_SVF_USED) numbers[variable.Name] = {variable.StartOffset, variable.Size};
        }
    }
};

struct Shader : Source { Code code; };

/// Both shaders of a preset.
struct Shaders {
    Shader stages[2];
    Randoms randoms;
    /// The images of the preset as projectM gives them to its shaders, by those of the loader.
    std::map<uintptr_t, std::unique_ptr<Image>> images;
};

/// The pictures of one preset.
struct Canvas {
    Image pictures[2], turned, motion, blurs[6];
    /// The picture of the last frame before its composite.
    int last = 0;
    bool started = false;
    void resize(Device& d, int w, int h) {
        if (turned.width == w && turned.height == h) return;
        const auto make = [&](Image& image, int w, int h, DXGI_FORMAT format = DXGI_FORMAT_R8G8B8A8_UNORM) {
            image = {};
            image.create(d, w, h, false, nullptr, 1, format);
            static constexpr float clear[4]{};
            d.context->ClearRenderTargetView(image.draw.Get(), clear);
        };
        for (auto& picture : pictures) make(picture, w, h);
        make(turned, w, h);
        make(motion, w, h, DXGI_FORMAT_R16G16_FLOAT);
        const auto sizes = blurSizes(w, h);
        for (int i = 0; i < 6; ++i) make(blurs[i], sizes[i].w, sizes[i].h);
        started = false;
    }
};

class Painter {
    Device& d;
    ID3D11DeviceContext* ctx;
    bool reference;
    Image noises[MD_LAYER_NOISES], blank;
    VertexShader quadVertex, warpVertex, vectorVertex, layerVertex, gridVertex;
    PixelShader copyPixel, warpPixel, plainPixel, picturePixel, acrossPixel, downPixel, multiplyPixel, showPixel;
    ComPtr<ID3D11InputLayout> warpLayout, vectorLayout, layerLayout, pointLayout, gridLayout;
    ComPtr<ID3D11RasterizerState> raster;
    ComPtr<ID3D11BlendState> blends[8];
    /// Smooth and repeating or not, and exact.
    ComPtr<ID3D11SamplerState> smooth[2], sharp[2];
    Buffer numbers, own, vertices, order, fans;
    ComPtr<ID3D11Buffer> gridOrder;
    int columns = 0, rows = 0;
    static constexpr UINT most = D3D11_COMMONSHADER_INPUT_RESOURCE_SLOT_COUNT, samplerCount = D3D11_COMMONSHADER_SAMPLER_SLOT_COUNT;

    struct Attribute { int count, offset; };
    void vertex(const char* entry, VertexShader& shader, std::initializer_list<Attribute> attributes = {}, ComPtr<ID3D11InputLayout>* layout = nullptr,
                ComPtr<ID3D11InputLayout>* instanced = nullptr) {
        const auto code = compileShader(passes, entry, "vs_5_0");
        check(d.device->CreateVertexShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &shader));
        for (auto* made : {layout, instanced}) {
            if (!made) continue;
            std::vector<D3D11_INPUT_ELEMENT_DESC> list;
            for (const auto& a : attributes)
                list.push_back({"TEXCOORD", UINT(list.size()), a.count == 4 ? DXGI_FORMAT_R32G32B32A32_FLOAT : DXGI_FORMAT_R32G32_FLOAT, 0, UINT(a.offset),
                                made == instanced ? D3D11_INPUT_PER_INSTANCE_DATA : D3D11_INPUT_PER_VERTEX_DATA, made == instanced ? 1u : 0u});
            check(d.device->CreateInputLayout(list.data(), UINT(list.size()), code->GetBufferPointer(), code->GetBufferSize(), made->GetAddressOf()));
        }
    }
    void unbind() {
        static constexpr View none[most]{};
        ctx->PSSetShaderResources(0, most, none);
        ctx->VSSetShaderResources(0, 1, none);
    }
    void drawTo(const Image& image, const Image* second = nullptr) {
        unbind();
        ID3D11RenderTargetView* views[]{image.draw.Get(), second ? second->draw.Get() : nullptr};
        ctx->OMSetRenderTargets(second ? 2 : 1, views, nullptr);
        const D3D11_VIEWPORT viewport{0, 0, float(image.width), float(image.height), 0, 1};
        ctx->RSSetViewports(1, &viewport);
    }
    void set(std::initializer_list<float> values) {
        float all[20]{};
        std::copy(values.begin(), values.end(), all);
        numbers.write(d, all, sizeof(all), D3D11_BIND_CONSTANT_BUFFER);
        ctx->VSSetConstantBuffers(0, 1, numbers.data.GetAddressOf());
        ctx->PSSetConstantBuffers(0, 1, numbers.data.GetAddressOf());
    }
    /// -1: no blending.
    void blending(int kind) { ctx->OMSetBlendState(kind < 0 ? nullptr : blends[kind].Get(), nullptr, UINT_MAX); }
    void bind(const Image& image, const ComPtr<ID3D11SamplerState>& sampler, UINT place = 0) {
        ctx->PSSetShaderResources(place, 1, image.read.GetAddressOf());
        ctx->PSSetSamplers(place, 1, sampler.GetAddressOf());
    }
    void quad(const PixelShader& pixels) {
        ctx->IASetInputLayout(nullptr);
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP);
        ctx->VSSetShader(quadVertex.Get(), nullptr, 0);
        ctx->PSSetShader(pixels.Get(), nullptr, 0);
        ctx->Draw(4, 0);
    }
    void corners(const void* data, size_t count, UINT stride, const ComPtr<ID3D11InputLayout>& layout, D3D11_PRIMITIVE_TOPOLOGY topology) {
        vertices.write(d, data, UINT(count) * stride, D3D11_BIND_VERTEX_BUFFER);
        const UINT offset = 0;
        ctx->IASetVertexBuffers(0, 1, vertices.data.GetAddressOf(), &stride, &offset);
        ctx->IASetInputLayout(layout.Get());
        ctx->IASetPrimitiveTopology(topology);
    }
    const Image& noise(int index) {
        auto& image = noises[index];
        if (image.read) return image;
        const int side = index == 0 || index >= 4 ? 32 : 256, depth = index >= 4 ? side : 1;
        std::vector<uint32_t> pixels(size_t(side) * side * depth);
        md_layer_noise(index, reference, pixels.data());
        image.create(d, side, side, false, reinterpret_cast<const uint8_t*>(pixels.data()), depth);
        return image;
    }
    /// Makes the images that the shaders need, before a pass has its own state.
    void prepare(Shaders& own) {
        for (const auto& shader : own.stages) for (const auto& unit : shader.units) {
            const auto& texture = unit.texture;
            if (texture.kind != Texture::image) continue;
            auto& result = own.images[texture.id];
            if (result) continue;
            result = std::make_unique<Image>();
            result->create(d, texture.width, texture.height, false);
            drawTo(*result);
            blending(-1);
            set({});
            bind(reinterpret_cast<const Asset*>(texture.id)->image, sharp[0]);
            quad(multiplyPixel);
        }
    }
    /// Gives the shader of a preset its numbers and its textures.
    void use(Shaders& shaders, int stage, const float* values, const Canvas& canvas, const MDLayers& frame, int blurs) {
        const auto& shader = shaders.stages[stage];
        const auto& code = shader.code;
        ctx->PSSetShader(code.shader.Get(), nullptr, 0);
        std::vector<uint8_t> bytes(code.size);
        const auto number = [&](const std::string& name, const float* from, size_t count) {
            const auto at = code.numbers.find(name);
            if (at != code.numbers.end()) std::memcpy(bytes.data() + at->second.first, from, std::min<size_t>(at->second.second, count * 4));
        };
        number("rand_frame", values, 4);
        number("rand_preset", values + 4, 4);
        for (int i = 0; i < 14; ++i) number("_c" + std::to_string(i), values + 8 + 4 * i, 4);
        for (int i = 0; i < 8; ++i) number(std::string("_q") + char('a' + i), values + 64 + 4 * i, 4);
        static constexpr const char* kinds[]{"s", "d", "f", "vf", "uf", "rand"};
        for (int i = 0; i < 24; ++i) number(std::string("rot_") + kinds[i / 4] + char('1' + i % 4), values + 4 * MD_LAYER_VECTORS + 12 * i, 12);
        if (stage == MD_WARP) {
            // In OpenGL a name of the vertex shader has one value for both.
            number("decay", &frame.decay, 1);
            number("warpTime", &frame.warpTime, 1);
            number("warpScaleInverse", &frame.warpScale, 1);
            number("warpFactors", frame.warpFactors, 4);
        }
        // OpenGL reads the first unit where nothing else is set.
        const auto& first = smooth[stage == MD_WARP ? frame.wrap != 0 : shader.units[0].repeats];
        for (const auto& [name, slot] : code.textures) ctx->PSSetShaderResources(slot, 1, canvas.turned.read.GetAddressOf());
        for (const auto& [name, slot] : code.samplers) ctx->PSSetSamplers(slot, 1, first.GetAddressOf());
        const auto give = [&](const std::string& name, const Image& image, const ComPtr<ID3D11SamplerState>& sampler) {
            if (const auto at = code.textures.find(name); at != code.textures.end()) ctx->PSSetShaderResources(at->second, 1, image.read.GetAddressOf());
            if (const auto at = code.samplers.find(name); at != code.samplers.end()) ctx->PSSetSamplers(at->second, 1, sampler.GetAddressOf());
        };
        shader.eachUnit(blurs, [&](int place, const Unit* unit, int blur) {
            if (!unit) return give("sampler_blur" + std::to_string(blur + 1), canvas.blurs[2 * blur + 1], smooth[0]);
            const auto& texture = unit->texture;
            if (texture.kind == Texture::none) return;
            const Image& image = texture.kind == Texture::main ? canvas.turned : texture.kind == Texture::noise ? noise(texture.index)
                : texture.kind == Texture::blank ? blank : *shaders.images.at(texture.id);
            // The warp replaces the way of the first one.
            give("sampler_" + unit->sampler, image, stage == MD_WARP && place == 0 ? first : (unit->smooth ? smooth : sharp)[unit->repeats]);
            const float w = float(image.width), h = float(image.height), size[]{w, h, 1.f / w, 1.f / h};
            number("texsize_" + unit->size, size, 4);
            if (const auto brief = Unit::brief(unit->size); !brief.empty()) number("texsize_" + brief, size, 4);
        });
        if (bytes.empty()) return;
        own.write(d, bytes.data(), UINT(bytes.size()), D3D11_BIND_CONSTANT_BUFFER);
        ctx->PSSetConstantBuffers(0, 1, own.data.GetAddressOf());
    }
    void turn(const Image& from, const Image& into) {
        drawTo(into);
        blending(-1);
        set({1});
        bind(from, sharp[1]);
        quad(copyPixel);
    }
    void drawVectors(const Canvas& canvas, const MDLayers& frame) {
        drawTo(canvas.pictures[canvas.last]);
        blending(MD_LAYER_MIX);
        const auto& c = frame.vectorColor;
        set({c[0], c[1], c[2], c[3], frame.vectorLength, frame.vectorMinimum});
        corners(frame.vectors, frame.vectorCount, 8, vectorLayout, D3D11_PRIMITIVE_TOPOLOGY_LINELIST);
        ctx->VSSetShader(vectorVertex.Get(), nullptr, 0);
        ctx->VSSetShaderResources(0, 1, canvas.motion.read.GetAddressOf());
        ctx->VSSetSamplers(0, 1, smooth[0].GetAddressOf());
        ctx->PSSetShader(plainPixel.Get(), nullptr, 0);
        ctx->Draw(frame.vectorCount, 0);
    }
    void drawWarp(const Canvas& canvas, Shaders& shaders, const MDLayers& frame, int blurs) {
        drawTo(canvas.pictures[1 - canvas.last], &canvas.motion);
        blending(-1);
        if (columns != frame.columns || rows != frame.rows) {
            columns = frame.columns;
            rows = frame.rows;
            const auto list = meshOrder(columns, rows);
            order.write(d, list.data(), UINT(list.size() * 4), D3D11_BIND_INDEX_BUFFER);
        }
        const auto &a = frame.aspect, &f = frame.warpFactors;
        set({a[0], a[1], a[2], a[3], f[0], f[1], f[2], f[3], frame.warpTime, frame.warpScale, frame.decay});
        if (frame.warpValues) use(shaders, MD_WARP, frame.warpValues, canvas, frame, blurs);
        else {
            ctx->PSSetShader(warpPixel.Get(), nullptr, 0);
            bind(canvas.turned, smooth[frame.wrap ? 1 : 0]);
        }
        corners(frame.mesh, size_t(columns + 1) * (rows + 1), MD_WARP_STRIDE, warpLayout, D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->IASetIndexBuffer(order.data.Get(), DXGI_FORMAT_R32_UINT, 0);
        ctx->VSSetShader(warpVertex.Get(), nullptr, 0);
        ctx->DrawIndexed(columns * rows * 6, 0, 0);
    }
    void drawGrid(const Canvas& canvas, Shaders& shaders, const MDLayers& frame, int blurs) {
        blending(-1);
        use(shaders, MD_COMP, frame.compValues, canvas, frame, blurs);
        corners(frame.grid, frame.gridCount, MD_GRID_STRIDE, gridLayout, D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        if (!gridOrder) {
            const D3D11_BUFFER_DESC desc{UINT(frame.gridOrderCount) * 4, D3D11_USAGE_IMMUTABLE, D3D11_BIND_INDEX_BUFFER};
            const D3D11_SUBRESOURCE_DATA data{frame.gridOrder};
            check(d.device->CreateBuffer(&desc, &data, &gridOrder));
        }
        ctx->IASetIndexBuffer(gridOrder.Get(), DXGI_FORMAT_R32_UINT, 0);
        ctx->VSSetShader(gridVertex.Get(), nullptr, 0);
        ctx->DrawIndexed(frame.gridOrderCount, 0, 0);
    }
    void drawBlurs(const Canvas& canvas, const MDLayers& frame, int blurs) {
        blending(-1);
        const auto& [h, v] = blurWeights;
        for (int pass = 0; pass < blurs * 2; ++pass) {
            const auto& from = pass ? canvas.blurs[pass - 1] : canvas.pictures[canvas.last];
            drawTo(canvas.blurs[pass]);
            const float turned = pass == 0, w = float(from.width), height = float(from.height);
            if (pass % 2 == 0)
                set({turned, 0, 0, 0, w, height, 1.f / w, 1.f / height, h.weights[0], h.weights[1], h.weights[2], h.weights[3],
                     h.weights[4], h.weights[5], h.weights[6], h.weights[7], frame.blurScale[pass / 2], frame.blurBias[pass / 2], h.scale});
            else
                set({turned, 0, 0, 0, w, height, 1.f / w, 1.f / height, v.weights[0], v.weights[1], v.weights[6], v.weights[7],
                     v.scale, pass == 1 ? 1 - frame.blurEdge : 1, pass == 1 ? frame.blurEdge : 0, 5});
            bind(from, smooth[0]);
            quad(pass % 2 ? downPixel : acrossPixel);
        }
    }
    /// Direct3D 11 has no fans and no loops, so they get indices.
    std::vector<std::pair<int, int>> runs;
    void setLayers(const MDLayers& frame) {
        std::vector<uint32_t> list;
        runs.clear();
        for (int i = 0; i < frame.drawCount + frame.compositeCount; ++i) {
            const auto& draw = frame.draws[i];
            const int start = int(list.size());
            if (draw.primitive == MD_TRIANGLES_FAN)
                for (uint32_t k = 1; k + 1 < uint32_t(draw.count); ++k) list.insert(list.end(), {uint32_t(draw.first), draw.first + k, draw.first + k + 1});
            if (draw.primitive == MD_LINE_LOOP && draw.count > 1)
                for (int k = 0; k <= draw.count; ++k) list.push_back(uint32_t(draw.first + k % draw.count));
            runs.emplace_back(start, int(list.size()) - start);
        }
        if (!list.empty()) fans.write(d, list.data(), UINT(list.size() * 4), D3D11_BIND_INDEX_BUFFER);
        corners(frame.vertices, std::max(1, frame.vertexCount), 32, layerLayout, D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    }
    /// `sampler`: for the first draw with the picture. The others get `then`.
    void drawLayers(const MDLayers& frame, int first, int count, const Image& main, ComPtr<ID3D11SamplerState> sampler,
                    const ComPtr<ID3D11SamplerState>& then) {
        static constexpr D3D11_PRIMITIVE_TOPOLOGY topologies[]{D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP, D3D11_PRIMITIVE_TOPOLOGY_LINELIST,
            D3D11_PRIMITIVE_TOPOLOGY_LINESTRIP, D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST, D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST,
            D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST, D3D11_PRIMITIVE_TOPOLOGY_LINESTRIP, D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP};
        const UINT stride = 32, offset = 0;
        ctx->IASetVertexBuffers(0, 1, vertices.data.GetAddressOf(), &stride, &offset);
        ctx->VSSetShader(layerVertex.Get(), nullptr, 0);
        for (int i = first; i < first + count; ++i) {
            const auto& draw = frame.draws[i];
            const bool points = draw.primitive == MD_POINT;
            if (draw.texture) bind(main, std::exchange(sampler, then));
            ctx->PSSetShader((draw.texture ? picturePixel : plainPixel).Get(), nullptr, 0);
            set({points ? draw.pointSize / main.width : 0, points ? draw.pointSize / main.height : 0});
            blending(draw.blend);
            ctx->IASetInputLayout((points ? pointLayout : layerLayout).Get());
            ctx->IASetPrimitiveTopology(topologies[draw.primitive]);
            if (points) ctx->DrawInstanced(4, draw.count, 0, draw.first);
            else if (draw.primitive == MD_TRIANGLES_FAN || draw.primitive == MD_LINE_LOOP) {
                ctx->IASetIndexBuffer(fans.data.Get(), DXGI_FORMAT_R32_UINT, 0);
                ctx->DrawIndexed(runs[i].second, runs[i].first, 0);
            } else ctx->Draw(draw.count, draw.first);
        }
    }
public:
    /// `same`: the noise is that of a comparison with projectM.
    Painter(Device& device, bool same) : d(device), ctx(device.context.Get()), reference(same) {
        vertex("quadVS", quadVertex);
        vertex("warpVS", warpVertex, {{2, 0}, {2, 8}, {4, 16}, {2, 32}, {2, 40}, {2, 48}}, &warpLayout);
        vertex("vectorVS", vectorVertex, {{2, 0}}, &vectorLayout);
        vertex("layerVS", layerVertex, {{2, 0}, {4, 16}, {2, 8}}, &layerLayout, &pointLayout);
        vertex("gridVS", gridVertex, {{2, 0}, {4, 8}, {2, 24}, {2, 32}}, &gridLayout);
        const std::pair<PixelShader*, const char*> pixels[]{{&copyPixel, "copyPS"}, {&warpPixel, "warpPS"}, {&plainPixel, "plainPS"}, {&picturePixel, "picturePS"},
            {&acrossPixel, "acrossPS"}, {&downPixel, "downPS"}, {&multiplyPixel, "multiplyPS"}, {&showPixel, "showPS"}};
        for (const auto& [shader, name] : pixels) *shader = pixel(d.device.Get(), passes, name);
        D3D11_RASTERIZER_DESC lines{};
        lines.FillMode = D3D11_FILL_SOLID;
        lines.CullMode = D3D11_CULL_NONE;
        lines.DepthClipEnable = TRUE;
        check(d.device->CreateRasterizerState(&lines, &raster));
        static constexpr D3D11_BLEND factors[][2]{{D3D11_BLEND_SRC_ALPHA, D3D11_BLEND_INV_SRC_ALPHA}, {D3D11_BLEND_SRC_ALPHA, D3D11_BLEND_ONE},
            {D3D11_BLEND_ONE, D3D11_BLEND_ZERO}, {D3D11_BLEND_ONE, D3D11_BLEND_ONE}, {D3D11_BLEND_INV_DEST_COLOR, D3D11_BLEND_ZERO},
            {D3D11_BLEND_ZERO, D3D11_BLEND_DEST_COLOR}, {D3D11_BLEND_ZERO, D3D11_BLEND_INV_DEST_COLOR}, {D3D11_BLEND_DEST_COLOR, D3D11_BLEND_ONE}};
        const auto ofAlpha = [](D3D11_BLEND b) { return b == D3D11_BLEND_DEST_COLOR ? D3D11_BLEND_DEST_ALPHA : b == D3D11_BLEND_INV_DEST_COLOR ? D3D11_BLEND_INV_DEST_ALPHA : b; };
        for (int i = 0; i < 8; ++i) {
            D3D11_BLEND_DESC desc{};
            desc.RenderTarget[0] = {TRUE, factors[i][0], factors[i][1], D3D11_BLEND_OP_ADD, ofAlpha(factors[i][0]), ofAlpha(factors[i][1]), D3D11_BLEND_OP_ADD,
                                    D3D11_COLOR_WRITE_ENABLE_ALL};
            check(d.device->CreateBlendState(&desc, &blends[i]));
        }
        for (int i = 0; i < 4; ++i) {
            D3D11_SAMPLER_DESC desc{};
            desc.AddressU = desc.AddressV = desc.AddressW = i & 1 ? D3D11_TEXTURE_ADDRESS_WRAP : D3D11_TEXTURE_ADDRESS_CLAMP;
            desc.Filter = i < 2 ? D3D11_FILTER_MIN_MAG_MIP_LINEAR : D3D11_FILTER_MIN_MAG_MIP_POINT;
            desc.MaxLOD = D3D11_FLOAT32_MAX;
            desc.MaxAnisotropy = 1;
            desc.ComparisonFunc = D3D11_COMPARISON_NEVER;
            check(d.device->CreateSamplerState(&desc, &(i < 2 ? smooth : sharp)[i & 1]));
        }
        static constexpr uint8_t black[]{0, 0, 0, 255};
        blank.create(d, 1, 1, false, black);
    }
    Painter(const Painter&) = delete;
    Painter& operator=(const Painter&) = delete;

    /// Draws a frame and returns its picture, whose first row is the bottom one.
    const Image& draw(Canvas& canvas, Shaders& shaders, const MDLayers& frame, int w, int h) {
        const int count = blurs(shaders.stages, frame);
        ctx->RSSetState(raster.Get());
        canvas.resize(d, w, h);
        prepare(shaders);
        const auto& next = canvas.pictures[1 - canvas.last];
        if (canvas.started && frame.vectorCount) drawVectors(canvas, frame);
        turn(canvas.pictures[canvas.last], canvas.turned);
        drawWarp(canvas, shaders, frame, count);
        drawBlurs(canvas, frame, count);
        // See GLESProjectM.hpp about the first frame and the first sampler.
        setLayers(frame);
        if (canvas.started || !count) {
            drawTo(next);
            drawLayers(frame, 0, frame.drawCount, canvas.turned, count ? smooth[0] : sharp[1], sharp[1]);
        }
        turn(next, canvas.turned);
        auto& result = canvas.pictures[canvas.last];
        drawTo(result);
        if (frame.compValues) drawGrid(canvas, shaders, frame, count);
        else {
            drawLayers(frame, frame.drawCount, frame.compositeCount, canvas.turned, smooth[0], smooth[0]);
            // This composite is upside down.
            turn(result, canvas.turned);
            std::swap(result, canvas.turned);
        }
        canvas.last = 1 - canvas.last;
        canvas.started = true;
        return canvas.pictures[1 - canvas.last];
    }
    /// Puts a picture into the target that is set, whose first row is the top one.
    void present(const Image& result, float share) {
        set({0, share});
        bind(result, sharp[1]);
        blending(share < 1 ? int(MD_LAYER_MIX) : -1);
        quad(showPixel);
        unbind();
    }
};
}
