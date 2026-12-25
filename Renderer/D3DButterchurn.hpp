#pragma once
#include "Butterchurn.hpp"
#include "D3DLayers.hpp"

/// The passes of butterchurn on Direct3D 11, in the order of GLESButterchurn.hpp. They follow what Chrome makes of its OpenGL calls on Windows.
namespace milk::d3d::butterchurn {
using namespace milk::butterchurn;

inline constexpr char passes[] = R"(
struct Warped { float2 uv : TEXCOORD0; float2 origin : TEXCOORD1; float4 tint : COLOR; float4 p : SV_Position; };
Warped warpVS(float2 place : TEXCOORD0, float3 at : TEXCOORD1) {
    Warped o = {at.xy, place * 0.5 + 0.5, float4(1, 1, 1, at.z), float4(place.x, -place.y, 0, 1)};
    return o;
}
Tinted compositeVS(float2 place : TEXCOORD0, float4 tint : TEXCOORD1) {
    Tinted o = {tint, place * 0.5 + 0.5, float4(place.x, -place.y, 0, 1)};
    return o;
}
float4 flatPS(Tinted v) : SV_Target { return n[1]; }

// n[1]: the size of the source and its inverse, then weights, distances, scale and bias.
float4 acrossPS(Flat v) : SV_Target {
    float4 texel = n[1], ws = n[2], ds = n[3];
    float3 blur =
        (tap(v.uv + float2(ds.x * texel.z, 0.0)) + tap(v.uv + float2(-ds.x * texel.z, 0.0))) * ws.x +
        (tap(v.uv + float2(ds.y * texel.z, 0.0)) + tap(v.uv + float2(-ds.y * texel.z, 0.0))) * ws.y +
        (tap(v.uv + float2(ds.z * texel.z, 0.0)) + tap(v.uv + float2(-ds.z * texel.z, 0.0))) * ws.z +
        (tap(v.uv + float2(ds.w * texel.z, 0.0)) + tap(v.uv + float2(-ds.w * texel.z, 0.0))) * ws.w;
    blur *= n[4].z;
    return float4(blur * n[4].x + n[4].y, 1);
}
float4 downPS(Flat v) : SV_Target {
    float4 texel = n[1], ws = n[2], ds = n[3], edge = n[4];
    float3 blur =
        (tap(v.uv + float2(0.0, ds.x * texel.w)) + tap(v.uv + float2(0.0, -ds.x * texel.w))) * ws.x +
        (tap(v.uv + float2(0.0, ds.y * texel.w)) + tap(v.uv + float2(0.0, -ds.y * texel.w))) * ws.y;
    blur *= edge.w;
    float t = min(min(v.uv.x, v.uv.y), 1.0 - max(v.uv.x, v.uv.y));
    t = sqrt(t);
    return float4(blur * (edge.x + edge.y * clamp(t * edge.z, 0.0, 1.0)), 1);
}
)";

/// How the shaders read textures. The second way is for those that read them in loops, where Direct3D needs a level.
inline constexpr char functions[] = R"(
float4 md_texture(sampler2D s, float2 at) { return tex2D(s, at); }
float4 md_texture(sampler3D s, float3 at) { return tex3D(s, at); }
float4 md_texture(sampler2D s, float2 at, float bias) { return tex2Dbias(s, float4(at, 0, bias)); }
float4 md_texture(sampler3D s, float3 at, float bias) { return tex3Dbias(s, float4(at, bias)); }
)";
inline constexpr char functionsForLoops[] = R"(
float4 md_texture(sampler2D s, float2 at) { return tex2Dlod(s, float4(at, 0, 0)); }
float4 md_texture(sampler3D s, float3 at) { return tex3Dlod(s, float4(at, 0)); }
float4 md_texture(sampler2D s, float2 at, float bias) { return tex2Dlod(s, float4(at, 0, 0)); }
float4 md_texture(sampler3D s, float3 at, float bias) { return tex3Dlod(s, float4(at, 0)); }
)";
inline constexpr char otherFunctions[] = R"(
float4 md_textureLod(sampler2D s, float2 at, float level) { return tex2Dlod(s, float4(at, 0, level)); }
float4 md_textureLod(sampler3D s, float3 at, float level) { return tex3Dlod(s, float4(at, level)); }
float4 md_textureGrad(sampler2D s, float2 at, float2 dx, float2 dy) { return tex2Dgrad(s, at, dx, dy); }
float4 md_textureGrad(sampler3D s, float3 at, float3 dx, float3 dy) { return tex3Dgrad(s, at, dx, dy); }
#define md_mix lerp
// The order of the additions follows from these.
#define md_mulVM(a, b) mul(a, transpose(b))
#define md_mulMV(a, b) mul(transpose(a), b)
#define md_mulMM(a, b) transpose(mul(transpose(a), transpose(b)))
)";
inline constexpr char warpEnd[] = R"(
void md_PS(float2 at : TEXCOORD0, float2 origin : TEXCOORD1, float4 c : COLOR, out float4 color : SV_Target0) {
    uv = at;
    uv_orig = origin;
    vColor = c;
    md_main();
    color = fragColor;
}
)";
inline constexpr char compositeEnd[] = R"(
void md_PS(float4 c : COLOR, float2 at : TEXCOORD0, out float4 color : SV_Target0) {
    vUv = at;
    vColor = c;
    md_main();
    color = fragColor;
}
)";
inline Code compile(ID3D11Device* device, const std::string& glsl, int stage) {
    const char* end = stage == MD_WARP ? warpEnd : compositeEnd;
    // The level that Chrome uses. Others give another last bit.
    constexpr UINT flags = D3DCOMPILE_OPTIMIZATION_LEVEL2;
    try { return Code(device, glsl, (std::string(functions) + otherFunctions).c_str(), end, flags); }
    catch (const std::exception&) { return Code(device, glsl, (std::string(functionsForLoops) + otherFunctions).c_str(), end, flags); }
}

struct Shader : Source { Code code; };

/// Both shaders of a preset and its images. An image that the preset names but nobody has is not in the list.
struct Shaders {
    Shader stages[2];
    std::map<std::string, std::shared_ptr<Asset>> sources;
    std::map<std::string, std::unique_ptr<Image>> images;
    int blurs() const { return std::max(stages[0].blurs, stages[1].blurs); }
};

/// The pictures, with smaller levels. They stay when the preset changes.
struct Canvas {
    Image pictures[2], blurs[6], screen;
    std::array<BlurPass, 6> passes;
    /// The picture of the last frame.
    int last = 0;
    void resize(Device& d, int w, int h) {
        if (screen.width == w && screen.height == h) return;
        const auto make = [&](Image& image, int w, int h, bool mips = true) {
            image = {};
            image.create(d, w, h, mips);
            static constexpr float clear[4]{};
            d.context->ClearRenderTargetView(image.draw.Get(), clear);
            if (mips) d.context->GenerateMips(image.read.Get());
        };
        for (auto& picture : pictures) make(picture, w, h);
        make(screen, w, h, false);
        const BlurPass* pass = (passes = blurPasses(w, h)).data();
        for (auto& blur : blurs) {
            make(blur, pass->size.w, pass->size.h);
            ++pass;
        }
        last = 0;
    }
};

class Painter : public LayerPainter {
    Image pictures[milk::butterchurn::images];
    bool reference;
    VertexShader warpVertex, compositeVertex;
    PixelShader flatPixel, acrossPixel, downPixel;
    ComPtr<ID3D11InputLayout> warpLayout, compositeLayout;
    /// Clamping or repeating: between the levels, exact, and for slanted surfaces.
    ComPtr<ID3D11SamplerState> smooth[2], sharp[2], slanted[2];
    Buffer own;
    /// The corners of the warp and of the composite, and their triangles.
    struct Mesh {
        int columns = 0, rows = 0;
        std::vector<float> places, stream;
        Buffer order;
    } meshes[2];

    static ComPtr<ID3D11Resource> resource(const Image& image) {
        ComPtr<ID3D11Resource> result;
        image.read->GetResource(&result);
        return result;
    }
    void makeLevels(const Image& image) {
        ctx->OMSetRenderTargets(0, nullptr, nullptr);
        ctx->GenerateMips(image.read.Get());
    }
    const Image& picture(int index) {
        auto& image = pictures[index];
        if (image.read) return image;
        const int size = side(index), depth = index == 4 || index == 5 ? size : 1;
        std::vector<uint32_t> pixels(size_t(size) * size * depth);
        md_layer_noise(MD_LAYER_NOISES + index, reference, pixels.data());
        // The card makes the smaller levels, as in the browser.
        image.create(d, size, size, true, nullptr, depth);
        ctx->UpdateSubresource(resource(image).Get(), 0, nullptr, pixels.data(), size * 4, size * size * 4);
        makeLevels(image);
        return image;
    }
    /// Makes the textures that the shaders need, before a pass has its own state.
    void prepare(Shaders& own) {
        for (const auto& shader : own.stages) for (const auto& t : textures)
            if ((t.kind == Texture::noise || t.kind == Texture::volume) && shader.code.textures.count(std::string("sampler_") + t.name)) picture(t.index);
        for (const auto& shader : own.stages) for (const auto& name : shader.images) {
            const auto source = own.sources.find(name);
            if (source == own.sources.end()) {
                picture(missing);
                continue;
            }
            auto& result = own.images[name];
            if (result) continue;
            const auto& from = source->second->image;
            result = std::make_unique<Image>();
            result->create(d, from.width, from.height, true);
            ctx->CopySubresourceRegion(resource(*result).Get(), 0, 0, 0, 0, resource(from).Get(), 0, nullptr);
            makeLevels(*result);
        }
    }
    /// Gives a shader its numbers and its textures. `main`: the picture that it reads.
    void use(Shaders& shaders, int stage, const float* values, bool wraps, const Canvas& canvas, const Image& main) {
        const auto& shader = shaders.stages[stage];
        const auto& code = shader.code;
        ctx->PSSetShader(code.shader.Get(), nullptr, 0);
        std::vector<uint8_t> bytes(code.size);
        const auto number = [&](const std::string& name, const void* from, size_t size) {
            if (const auto at = code.numbers.find(name); at != code.numbers.end()) std::memcpy(bytes.data() + at->second.first, from, std::min<size_t>(at->second.second, size));
        };
        for (int i = 0; i < MD_CHURN_VECTORS; ++i) number(vectorNames[i], values + 4 * i, 16);
        for (int i = 0; i < milk::butterchurn::numbers; ++i) {
            const float value = values[4 * MD_CHURN_VECTORS + i];
            const int32_t whole = int32_t(value);
            number(numberNames[i], i < milk::butterchurn::numbers - wholeNumbers ? static_cast<const void*>(&value) : &whole, 4);
        }
        const auto give = [&](const std::string& name, const auto& image, const ComPtr<ID3D11SamplerState>& sampler) {
            const auto texture = code.textures.find(name), how = code.samplers.find(name);
            if (texture != code.textures.end()) ctx->PSSetShaderResources(texture->second, 1, image().read.GetAddressOf());
            if (how != code.samplers.end()) ctx->PSSetSamplers(how->second, 1, sampler.GetAddressOf());
        };
        for (const auto& t : textures) {
            if (t.hasSize()) {
                const float size = float(side(t.index)), all[]{size, size, 1 / size, 1 / size};
                number(std::string("texsize_") + t.name, all, 16);
            }
            const bool repeats = &t == textures ? wraps : t.repeats;
            give(std::string("sampler_") + t.name, [&]() -> const Image& {
                return t.kind == Texture::picture ? main : t.kind == Texture::blur ? canvas.blurs[2 * t.index + 1] : picture(t.index);
            }, (t.kind == Texture::picture ? t.smooth ? smooth : sharp : t.smooth ? slanted : sharp)[t.kind == Texture::blur ? 0 : repeats]);
        }
        for (const auto& name : shader.images) {
            const auto known = shaders.images.find(name);
            give("sampler_" + name, [&]() -> const Image& { return known == shaders.images.end() ? picture(missing) : *known->second; }, slanted[1]);
        }
        if (bytes.empty()) return;
        own.write(d, bytes.data(), UINT(bytes.size()), D3D11_BIND_CONSTANT_BUFFER);
        ctx->PSSetConstantBuffers(0, 1, own.data.GetAddressOf());
    }
    /// `parts`: the numbers of a corner in `data`. `over`: the picture stays below it.
    void drawMesh(Mesh& mesh, const float* data, int parts, int columns, int rows, const VertexShader& shader, const ComPtr<ID3D11InputLayout>& layout, bool over) {
        if (mesh.columns != columns || mesh.rows != rows) {
            mesh.columns = columns;
            mesh.rows = rows;
            mesh.places = meshPlaces(columns, rows);
            const auto order = meshOrder(columns, rows);
            mesh.order.write(d, order.data(), UINT(order.size() * 2), D3D11_BIND_INDEX_BUFFER);
        }
        const size_t count = mesh.places.size() / 2;
        mesh.stream.resize(count * (2 + parts));
        for (size_t i = 0; i < count; ++i) {
            float* to = mesh.stream.data() + i * (2 + parts);
            std::copy_n(mesh.places.data() + 2 * i, 2, to);
            std::copy_n(data + i * parts, parts, to + 2);
        }
        blending(over ? MD_LAYER_MIX : -1);
        corners(mesh.stream.data(), count, UINT(2 + parts) * 4, layout, D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->IASetIndexBuffer(mesh.order.data.Get(), DXGI_FORMAT_R16_UINT, 0);
        ctx->VSSetShader(shader.Get(), nullptr, 0);
        ctx->DrawIndexed(UINT(columns * rows * 6), 0, 0);
    }
    void drawBlurs(const Canvas& canvas, const MDLayers& frame, const Image& picture, int blurs) {
        blending(-1);
        for (int pass = 0; pass < blurs * 2; ++pass) {
            const bool down = pass % 2;
            const auto& from = canvas.passes[pass].from;
            const auto& [w, p, scale] = blurNumbers()[down];
            drawTo(canvas.blurs[pass]);
            if (down)
                set({0, 0, 0, 0, float(from.w), float(from.h), float(1. / from.w), float(1. / from.h), w[0], w[1], w[2], w[3], p[0], p[1], p[2], p[3],
                     pass == 1 ? frame.blurRest : 1, pass == 1 ? frame.blurEdge : 0, 5, scale});
            else
                set({0, 0, 0, 0, float(from.w), float(from.h), float(1. / from.w), float(1. / from.h), w[0], w[1], w[2], w[3], p[0], p[1], p[2], p[3],
                     frame.blurScale[pass / 2], frame.blurBias[pass / 2], scale});
            bind(pass ? canvas.blurs[pass - 1] : picture, smooth[frame.wrap != 0]);
            quad(down ? downPixel : acrossPixel);
            makeLevels(canvas.blurs[pass]);
        }
    }
    void drawLayers(const MDLayers& frame, const Image& last) {
        setLayers(frame);
        startLayers();
        for (int i = 0; i < frame.drawCount; ++i) {
            const auto& draw = frame.draws[i];
            if (draw.texture > 0) bind(last, smooth[(draw.texture > 1 ? frame.oldWrap : frame.ownWrap) != 0]);
            // Browsers on Direct3D do not draw points without a size.
            if (draw.primitive == MD_POINT && !draw.pointSize) continue;
            ctx->PSSetShader((draw.texture < 0 ? flatPixel : draw.texture ? picturePixel : plainPixel).Get(), nullptr, 0);
            drawLayer(frame, i, last, frame.vertices + 8 * draw.first + 4);
        }
    }

public:
    /// `same`: the noise is that of a comparison with butterchurn.
    Painter(Device& device, bool same) : LayerPainter(device, passes), reference(same) {
        vertex("warpVS", warpVertex, {{2, 0}, {3, 8}}, &warpLayout);
        vertex("compositeVS", compositeVertex, {{2, 0}, {4, 8}}, &compositeLayout);
        fragment("flatPS", flatPixel);
        fragment("acrossPS", acrossPixel);
        fragment("downPS", downPixel);
        for (int i = 0; i < 6; ++i) {
            D3D11_SAMPLER_DESC desc{};
            desc.AddressU = desc.AddressV = desc.AddressW = i & 1 ? D3D11_TEXTURE_ADDRESS_WRAP : D3D11_TEXTURE_ADDRESS_CLAMP;
            desc.Filter = i < 2 ? D3D11_FILTER_MIN_MAG_MIP_LINEAR : i < 4 ? D3D11_FILTER_MIN_MAG_MIP_POINT : D3D11_FILTER_ANISOTROPIC;
            desc.MaxLOD = D3D11_FLOAT32_MAX;
            desc.MaxAnisotropy = i < 4 ? 1 : D3D11_MAX_MAXANISOTROPY;
            desc.ComparisonFunc = D3D11_COMPARISON_NEVER;
            check(d.device->CreateSamplerState(&desc, &(i < 2 ? smooth : i < 4 ? sharp : slanted)[i & 1]));
        }
    }

    /// Draws a frame and returns its picture, whose first row is the bottom one. `old`: the shaders of the preset that fades out, or NULL.
    const Image& draw(Canvas& canvas, Shaders& shaders, Shaders* old, const MDLayers& frame, int w, int h) {
        ctx->RSSetState(raster.Get());
        canvas.resize(d, w, h);
        unbind();
        prepare(shaders);
        if (!frame.oldGrid) old = nullptr;
        if (old) prepare(*old);
        const auto &last = canvas.pictures[canvas.last], &next = canvas.pictures[1 - canvas.last];
        makeLevels(last);
        drawTo(next);
        const auto warp = [&](Shaders& shaders, const float* values, bool wraps, bool over) {
            if (!shaders.stages[MD_WARP].code.shader) return;
            use(shaders, MD_WARP, values, wraps, canvas, last);
            drawMesh(meshes[MD_WARP], frame.mesh, 3, frame.columns, frame.rows, warpVertex, warpLayout, over);
        };
        if (old) warp(*old, frame.oldWarpValues, frame.oldWrap != 0, false);
        warp(shaders, frame.warpValues, frame.wrap != 0, old);
        drawBlurs(canvas, frame, next, shaders.blurs());
        drawTo(next);
        drawLayers(frame, last);
        drawTo(canvas.screen);
        const auto composite = [&](Shaders& shaders, const float* values, const float* grid, bool wraps, bool over) {
            if (!shaders.stages[MD_COMP].code.shader) return;
            use(shaders, MD_COMP, values, wraps, canvas, next);
            drawMesh(meshes[MD_COMP], grid, 4, 32, 24, compositeVertex, compositeLayout, over);
        };
        if (old) composite(*old, frame.oldCompValues, frame.oldGrid, frame.oldWrap != 0, false);
        composite(shaders, frame.compValues, frame.grid, frame.wrap != 0, old);
        canvas.last = 1 - canvas.last;
        return canvas.screen;
    }
};
}
