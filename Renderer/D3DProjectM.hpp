#pragma once
#include "D3DLayers.hpp"
#include "ProjectM.hpp"
#include <future>

/// The passes of projectM on Direct3D 11, in the order of GLESProjectM.hpp. The first row of each picture is the bottom one, as in OpenGL,
/// so the vertex shaders turn y and all texture coordinates stay the same.
namespace milk::d3d::projectm {
using namespace milk::projectm;

/// `effectSource` goes where `@effects` is.
inline constexpr std::string_view passes = R"(
struct Warped { float4 c : COLOR; float4 uv : TEXCOORD0; float2 polar : TEXCOORD1; float4 p : SV_Position; };
struct Grid { float4 c : COLOR; float2 uv : TEXCOORD0; float2 polar : TEXCOORD1; float4 p : SV_Position; };

float4 copyPS(Flat v) : SV_Target { return image.Sample(how, v.uv); }

// Two pictures for a target whose first row is the top one.
Texture2D second : register(t1);
#define vec2 float2
#define vec3 float3
#define mix lerp
#define fract frac
float3 older(float2 at) { return image.SampleLevel(how, at, 0).rgb; }
float3 newer(float2 at) { return second.SampleLevel(how, at, 0).rgb; }
@effects
// n: the progress, the numbers of the effect and which one it is. n[0].x turns the picture.
float4 changePS(Flat v) : SV_Target {
    float width, height;
    image.GetDimensions(width, height);
    return float4(change(float2(v.p.x, height - v.p.y), float2(width, height), int(n[1].w), n[0].y, n[1].xyz), 1);
}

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

Grid gridVS(float2 place : TEXCOORD0, float4 tint : TEXCOORD1, float2 at : TEXCOORD2, float2 polar : TEXCOORD3) {
    Grid o = {tint, at, polar, float4(place.x, -place.y, 0, 1)};
    return o;
}

// n: turn, size of the source and its inverse, weights, distances, scale and bias.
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
)";

/// How its shaders read textures.
inline constexpr char functions[] = R"(
// The pictures have one level. Without derivatives a shader can also read them in loops.
float4 md_texture(sampler2D s, float2 at) { return tex2Dlod(s, float4(at, 0, 0)); }
float4 md_texture(sampler3D s, float3 at) { return tex3Dlod(s, float4(at, 0)); }
float4 md_textureLod(sampler2D s, float2 at, float level) { return tex2Dlod(s, float4(at, 0, 0)); }
float4 md_textureLod(sampler3D s, float3 at, float level) { return tex3Dlod(s, float4(at, 0)); }
float4 md_textureGrad(sampler2D s, float2 at, float2 dx, float2 dy) { return tex2Dlod(s, float4(at, 0, 0)); }
float4 md_texture(sampler2D s, float2 at, float bias) { return tex2Dlod(s, float4(at, 0, 0)); }
float4 md_texture(sampler3D s, float3 at, float bias) { return tex3Dlod(s, float4(at, 0)); }
#define EACH(T) \
    T md_mix(T x, T y, T a) { return x * (1 - a) + y * a; }
EACH(float) EACH(float2) EACH(float3) EACH(float4)
#undef EACH
#define EACH(T) \
    T md_mix(T x, T y, float a) { return x * (1 - a) + y * a; }
EACH(float2) EACH(float3) EACH(float4)
#undef EACH
#define md_mulVM md_mul
#define md_mulMV md_mul
#define md_mulMM md_mul
)";
inline constexpr char warpEnd[] = R"(
void md_PS(float4 c : COLOR, float4 uv : TEXCOORD0, float2 polar : TEXCOORD1, out float4 color : SV_Target0, out float2 origin : SV_Target1) {
    frag_COLOR = c;
    frag_TEXCOORD0 = uv;
    frag_TEXCOORD1 = polar;
    md_main();
    color = rast_FragData[0];
    origin = rast_FragData[1].xy;
}
)";
inline constexpr char compositeEnd[] = R"(
void md_PS(float4 c : COLOR, float2 uv : TEXCOORD0, float2 polar : TEXCOORD1, out float4 color : SV_Target0) {
    frag_COLOR = c;
    frag_TEXCOORD0 = uv;
    frag_TEXCOORD1 = polar;
    md_main();
    color = rast_FragData[0];
}
)";
/// Without the strict rules x / x becomes 1 also for zero.
inline Code compile(ID3D11Device* device, const std::string& glsl, int stage) {
    return Code(device, glsl, functions, stage == MD_WARP ? warpEnd : compositeEnd, D3DCOMPILE_IEEE_STRICTNESS);
}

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
    /// The picture of the last frame.
    const Image& shown() const { return pictures[1 - last]; }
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

class Painter : public LayerPainter {
    bool reference;
    Image noises[MD_LAYER_NOISES], blank;
    VertexShader warpVertex, vectorVertex, gridVertex;
    PixelShader copyPixel, warpPixel, acrossPixel, downPixel, multiplyPixel, changePixel;
    /// `changePixel`, until a change of presets needs it. Its compiler takes 20 ms.
    std::future<PixelShader> changes;
    ComPtr<ID3D11InputLayout> warpLayout, vectorLayout, gridLayout;
    /// Smooth and repeating or not, and exact.
    ComPtr<ID3D11SamplerState> smooth[2], sharp[2];
    Buffer own, order;
    ComPtr<ID3D11Buffer> gridOrder;
    int columns = 0, rows = 0;

    static std::string withEffects() {
        constexpr std::string_view mark = "@effects";
        const auto at = passes.find(mark);
        return std::string(passes.substr(0, at)) + effectSource + std::string(passes.substr(at + mark.size()));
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
    /// `sampler`: for the first draw with the picture. The others get `then`.
    void drawLayers(const MDLayers& frame, int first, int count, const Image& main, ComPtr<ID3D11SamplerState> sampler,
                    const ComPtr<ID3D11SamplerState>& then) {
        startLayers();
        for (int i = first; i < first + count; ++i) {
            const auto& draw = frame.draws[i];
            if (draw.texture) bind(main, std::exchange(sampler, then));
            ctx->PSSetShader((draw.texture ? picturePixel : plainPixel).Get(), nullptr, 0);
            drawLayer(frame, i, main);
        }
    }
public:
    /// `same`: the noise is that of a comparison with projectM.
    Painter(Device& device, bool same) : LayerPainter(device, withEffects()), reference(same) {
        vertex("warpVS", warpVertex, {{2, 0}, {2, 8}, {4, 16}, {2, 32}, {2, 40}, {2, 48}}, &warpLayout);
        vertex("vectorVS", vectorVertex, {{2, 0}}, &vectorLayout);
        vertex("gridVS", gridVertex, {{2, 0}, {4, 8}, {2, 24}, {2, 32}}, &gridLayout);
        const std::pair<PixelShader*, const char*> pixels[]{{&copyPixel, "copyPS"}, {&warpPixel, "warpPS"}, {&acrossPixel, "acrossPS"}, {&downPixel, "downPS"},
            {&multiplyPixel, "multiplyPS"}};
        for (const auto& [shader, name] : pixels) fragment(name, *shader);
        changes = std::async(std::launch::async, [device = d.device, text = source] { return pixel(device.Get(), text.c_str(), "changePS"); });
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

    /// Puts both pictures into the target that is set while one preset changes to another.
    void present(const Image& older, const Image& newer, const MDLayers& frame) {
        const auto& numbers = frame.effectNumbers;
        if (changes.valid()) changePixel = changes.get();
        set({0, frame.progress, 0, 0, numbers[0], numbers[1], numbers[2], float(frame.effect)});
        bind(older, smooth[0]);
        bind(newer, smooth[0], 1);
        blending(-1);
        quad(changePixel);
        unbind();
    }
    using LayerPainter::present;

    /// Draws a frame and returns its picture, whose first row is the bottom one. `before`: of the preset on screen, whose last picture
    /// this one continues.
    const Image& draw(Canvas& canvas, Shaders& shaders, const MDLayers& frame, int w, int h, const Canvas* before) {
        const int count = blurs(shaders.stages, frame);
        ctx->RSSetState(raster.Get());
        canvas.resize(d, w, h);
        prepare(shaders);
        if (before && before->turned.width == w && before->turned.height == h) {
            turn(before->shown(), canvas.turned);
            turn(canvas.turned, canvas.pictures[canvas.last]);
        }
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
        return canvas.shown();
    }
};
}
