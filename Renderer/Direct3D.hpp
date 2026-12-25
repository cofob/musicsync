#pragma once
#include "D3DDevice.hpp"
#include "DXBC.hpp"
#include "D3DShaders.hpp"
#include "D3DCache.hpp"
#include "D3DButterchurn.hpp"
#include "D3DProjectM.hpp"
#include <cmath>
#include <future>

namespace milk::d3d {
struct Programs {
    static constexpr bool hasLayers = true;
    ComPtr<ID3D11Device> device;
    Textures directories;
    struct Pass {
        PixelShader shader;
        std::array<std::shared_ptr<Asset>, textureCount> assets{};
        bool hue = false;  // the default composite, which needs `hueVS`
        std::string library;  // the file of its shader in `cache::folder`; empty without a folder
        // The text of the variant for a mesh with corners that have no place, and the shader once a frame needed it.
        mutable std::string missingSource;
        mutable PixelShader missing;
        mutable std::future<PixelShader> made;  // `missing`, until its compiler has an answer
    } passes[2];
    std::map<fs::path, std::shared_ptr<Asset>> cache;
    std::string log;
    /// See `Preset::load`.
    bool later = false;
    std::future<PixelShader> waiting[2];
    /// The shaders and the pictures of a preset in projectM's mode, and the pictures of the preset before it until its first frame.
    projectm::Shaders layers;
    std::shared_ptr<projectm::Canvas> canvas, before;
    /// The same in butterchurn's mode.
    butterchurn::Shaders churn;
    std::future<Code> layered[2], churned[2];
    explicit Programs(ID3D11Device* d) : device(d) {}
    void follow(const Programs& last) { before = last.canvas ? last.canvas : last.before; }
    static Dimensions size(const Asset& asset) { return {asset.image.width, asset.image.height}; }
    /// Waits for the shaders. false: one of them does not compile.
    bool finish() {
        bool good = true;
        for (int stage = 0; stage < 2; ++stage) {
            if (!waiting[stage].valid()) continue;
            try { passes[stage].shader = waiting[stage].get(); }
            catch (const std::exception& e) { log = e.what(); good = false; }
        }
        for (int stage = 0; stage < 2; ++stage) {
            try {
                if (layered[stage].valid()) layers.stages[stage].code = layered[stage].get();
                if (churned[stage].valid()) churn.stages[stage].code = churned[stage].get();
            } catch (const std::exception& e) { log = e.what(); good = false; }
        }
        return good;
    }
    bool layer(int stage, const MDLayerShader& source) {
        try {
            if (source.mode == MD_MODE_BUTTERCHURN) return churnLayer(stage,source.text);
            auto& shader = layers.stages[stage];
            const bool known = shader.describe(source,[this](const std::string& name,bool any) {
                milk::projectm::Texture result;
                const auto asset = find(any ? directories.pick(name) : directories.find(name));
                if (asset) result = {result.image,0,reinterpret_cast<uintptr_t>(asset.get()),int(asset->w),int(asset->h)};
                return result;
            },layers.randoms,log);
            if (!known) return false;
            layered[stage] = {};
            if (later) layered[stage] = std::async(std::launch::async,[this,stage,text=shader.glsl] { return projectm::compile(device.Get(),text,stage); });
            else shader.code = projectm::compile(device.Get(),shader.glsl,stage);
            return true;
        } catch (const std::exception& e) { log = e.what(); return false; }
    }
    bool churnLayer(int stage, const char* text) {
        auto& shader = churn.stages[stage];
        if (!shader.describe(stage,text,log)) return false;
        for (const auto& name : shader.images) {
            const auto path = directories.exact(name);
            if (auto asset = find(path)) churn.sources[name] = std::move(asset);
        }
        churned[stage] = {};
        if (later) churned[stage] = std::async(std::launch::async,[this,stage,glsl=shader.glsl] { return butterchurn::compile(device.Get(),glsl,stage); });
        else shader.code = butterchurn::compile(device.Get(),shader.glsl,stage);
        return true;
    }
    bool compile(int stage, const char* source) {
        try {
            auto& pass = passes[stage];
            pass.hue = std::strstr(source,"float3 hue_a : TEXCOORD3");
            pass.assets = {};
            pass.made = {};
            pass.missing.Reset();
            pass.missingSource = stage == MD_WARP && std::strstr(source,"#ifdef MD_MISSING") ? std::string("#define MD_MISSING 1\n") + source : "";
            waiting[stage] = {};
            const milk::d3d::cache::Entry entry(source);
            pass.library = entry.file.filename().string();
            if (later) waiting[stage] = std::async(std::launch::async,[this,entry,text=std::string(source)] { return make(text.c_str(),entry); });
            else pass.shader = make(source,entry);
            return true;
        } catch (const std::exception& e) { log = e.what(); return false; }
    }
    PixelShader make(const char* source) const { return make(source,milk::d3d::cache::Entry(source)); }
    PixelShader make(const char* source, const milk::d3d::cache::Entry& entry) const {
        PixelShader shader;
        if (entry.read(device.Get(),shader.ReleaseAndGetAddressOf())) return shader;
        auto code = compileShader(source,"main","ps_5_0");
        if (std::strstr(source,"// original code")) dxbc::loosen(static_cast<uint8_t*>(code->GetBufferPointer()),code->GetBufferSize());
        check(device->CreatePixelShader(code->GetBufferPointer(),code->GetBufferSize(),nullptr,&shader));
        entry.store(code.Get());
        return shader;
    }
    /// The shader of a pass for this mesh. Few presets ever have corners without a place (NaN), so their variant waits for them. Its compiler
    /// needs 0.3 s, and the frames until then have the usual shader. Captures for a comparison wait.
    const PixelShader& shader(int stage, const float* vertices, int count) const {
        const auto& pass = passes[stage];
        if (stage != MD_WARP || (pass.missingSource.empty() && !pass.made.valid() && !pass.missing)) return pass.shader;
        constexpr int stride = MD_MESH_STRIDE / sizeof(float), place = 2;
        bool missing = false;
        for (int i = 0; i < count && !missing; ++i) {
            const float* at = vertices + i * stride + place;
            missing = std::isnan(at[0]) || std::isnan(at[1]);
        }
        if (!missing) return pass.shader;
        if (!pass.missing) {
            if (!pass.made.valid()) pass.made = std::async(std::launch::async,[this,text=std::exchange(pass.missingSource,{})] { return make(text.c_str()); });
            if (!directories.referenceMode && pass.made.wait_for(std::chrono::seconds(0)) != std::future_status::ready) return pass.shader;
            try { pass.missing = pass.made.get(); } catch (const std::exception&) { pass.missing = pass.shader; }
        }
        return pass.missing;
    }
    std::shared_ptr<Asset> find(const fs::path& path) {
        if (path.empty()) return nullptr;
        auto& asset = cache[path];
        if (!asset) {
            auto next = std::make_shared<Asset>();
            if (next->decode(path)) asset = std::move(next);
        }
        return asset;
    }
    uint64_t texture(int stage, int slot, const char* name) {
        const auto asset = find(directories.resolve(name));
        if (!asset) return 0;
        passes[stage].assets[slot] = asset;
        return (uint64_t(asset->w) << 32) | asset->h;
    }
    void upload(Device& d) {
        for (auto& [file, asset] : cache) if (asset) asset->upload(d);
    }
};

class GPU {
    Device& d;
    ID3D11DeviceContext* ctx;
    VertexShader meshVertex, hueVertex, shapeVertex, quadVertex, blurVertex;
    PixelShader shapePixel, blurPixel, backdropPixel, copyPixel, mixPixel, limitPixel, levelPixel;
    ComPtr<ID3D11InputLayout> meshLayout, shapeLayout, pointLayout;
    ComPtr<ID3D11RasterizerState> raster;
    ComPtr<ID3D11BlendState> blend[3];
    ComPtr<ID3D11SamplerState> sampler[4];
    ComPtr<ID3D11Buffer> index[2];
    UINT indexCount[2]{};
    Buffer meshBuffer, geometryBuffer, fanBuffer, frameBuffer, params;
    std::array<ImagePtr, 9> images{};
    std::array<ImagePtr, 3> temp{};
    ImagePtr target, title;
    int width = 0, height = 0;
    ID3D11RenderTargetView* screen = nullptr;
    ImagePtr frame, history[2], level[2];
    // The newest picture and the one before it, for a display faster than the effect.
    ImagePtr steps[2];
    void makeFrame() {
        if (!limit || frame) return;
        frame = surface(width,height,true);
        for (auto& i : history) i = surface(width,height);
        for (auto& i : level) i = surface(1,1,false,DXGI_FORMAT_R32G32B32A32_FLOAT);
    }
    double last = 0;
    bool limit = false;

    ComPtr<ID3DBlob> vertex(const char* source, const char* entry, VertexShader& shader) {
        auto code = compileShader(source, entry, "vs_5_0");
        check(d.device->CreateVertexShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &shader));
        return code;
    }
    void unbind() {
        static constexpr View empty[textureCount]{};
        ctx->PSSetShaderResources(0, textureCount, empty);
    }
    void drawTo(ID3D11RenderTargetView* view, int w, int h, ID3D11RenderTargetView* second = nullptr) {
        unbind();
        ID3D11RenderTargetView* views[] = {view,second};
        ctx->OMSetRenderTargets(second ? 2 : 1, views, nullptr);
        D3D11_VIEWPORT viewport{0,0,float(w),float(h),0,1};
        ctx->RSSetViewports(1, &viewport);
    }
    // Half a pixel to the right and down, as Direct3D 9 has it. The viewport does it after the last rounding: added to the
    // vertices it moves some of them by one step of the rasterizer, and gives other pixels and other interpolated values.
    // `scale`: for vertices with coordinates divided by it.
    void half() {
        D3D11_VIEWPORT viewport{.5f,.5f,float(width),float(height),0,1};
        ctx->RSSetViewports(1,&viewport);
    }
    void whole() {
        D3D11_VIEWPORT viewport{0,0,float(width),float(height),0,1};
        ctx->RSSetViewports(1,&viewport);
    }
    // For the far ends of lines: every 32-bit number is a place of this viewport. Returns half its size.
    float centered() {
        float half = 2048;
        while (half < std::max(width,height)) half *= 2;
        D3D11_VIEWPORT viewport{-half,-half,2 * half,2 * half,0,1};
        ctx->RSSetViewports(1,&viewport);
        return half;
    }
    // Whether `whole` can give another place than the vertex shader wants for the end of a line. With half a size like 960, the
    // products leave some numbers out, and the GPU divides with an error in the last bit. Near the picture that is less than 1/256 pixel.
    static bool isFar(float place, float half) {
        const float pixels = std::abs(place * half);
        return pixels > 4096 && !std::isinf(pixels);
    }
    void drawTo(const ImagePtr& image) { drawTo(image->draw.Get(), image->width, image->height); }
    ImagePtr surface(int w, int h, bool mips = false, DXGI_FORMAT format = DXGI_FORMAT_R8G8B8A8_UNORM) {
        auto image = std::make_shared<Image>();
        image->create(d, w, h, mips, nullptr, 1, format);
        return image;
    }
    void setParams(float x, float y, float z = 0, float w = 0, float e = 0, BlurShift shift = {}) {
        const BlurWeights& b = blurWeights[x > 0 ? 0 : 1];
        float values[20]{x,y,z,w,e,shift.x,shift.y,0,shift.edgeX,shift.edgeY,b.scale,0};
        std::copy(b.weights,b.weights + 8,values + 12);
        params.write(d, values, sizeof(values), D3D11_BIND_CONSTANT_BUFFER);
        ctx->VSSetConstantBuffers(0,1,params.data.GetAddressOf());
        ctx->PSSetConstantBuffers(0,1,params.data.GetAddressOf());
    }
    void quad(const PixelShader& shader, std::initializer_list<View> views) {
        ctx->IASetInputLayout(nullptr);
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->OMSetBlendState(nullptr, nullptr, UINT_MAX);
        ctx->VSSetShader(quadVertex.Get(), nullptr, 0);
        ctx->PSSetShader(shader.Get(), nullptr, 0);
        ctx->PSSetSamplers(0,1,sampler[1].GetAddressOf());
        ctx->PSSetShaderResources(0,UINT(views.size()),views.begin());
        ctx->Draw(3,0);
    }
    void blurQuad(const ImagePtr& source) {
        ctx->IASetInputLayout(nullptr);
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP);
        ctx->OMSetBlendState(nullptr, nullptr, UINT_MAX);
        ctx->VSSetShader(blurVertex.Get(), nullptr, 0);
        ctx->PSSetShader(blurPixel.Get(), nullptr, 0);
        ctx->PSSetSamplers(0,1,sampler[1].GetAddressOf());
        ctx->PSSetShaderResources(0,1,source->read.GetAddressOf());
        ctx->Draw(4,0);
    }
    void resetLimit() {
        frame.reset();
        for (auto& i : history) i.reset();
        for (auto& i : level) i.reset();
    }
    void resize(int w, int h) {
        // MilkDrop's frames have one level. Minified reads take single texels.
        auto prev = surface(w,h);
        if (target) {
            // Preserve the last feedback frame across DPI, orientation and
            // live size changes. The new surface has its own viewport.
            drawTo(prev);
            quad(copyPixel,{target->read.Get()});
            detach();
        }
        images[0] = std::move(prev);
        target = surface(w,h);
        for (int i = 0; i < 3; ++i) {
            auto a = blurSize(w,h,i,true), b = blurSize(w,h,i,false);
            temp[i] = surface(a.w,a.h);
            images[i+1] = surface(b.w,b.h);
        }
        resetLimit();
        for (auto& i : steps) i.reset();
        width = w;
        height = h;
    }
    void applyLimit(double now) {
        drawTo(level[1]);
        ctx->GenerateMips(frame->read.Get());
        setParams(std::floor(std::log2(float(std::max(width,height)))), .8f * float(std::clamp(now-last,0.,.1)));
        quad(levelPixel,{frame->read.Get(), level[0]->read.Get()});
        drawTo(screen,width,height,history[1]->draw.Get());
        quad(limitPixel,{frame->read.Get(), history[0]->read.Get(), level[1]->read.Get()});
        std::swap(level[0],level[1]);
        std::swap(history[0],history[1]);
        last = now;
    }
public:
    explicit GPU(Device& device) : d(device), ctx(device.context.Get()) {}
    void initialize() {
        auto meshCode = vertex(meshVS,"main",meshVertex);
        vertex(hueVS,"main",hueVertex);
        auto shapeCode = vertex(fixedPasses,"geometry",shapeVertex);
        vertex(fixedPasses,"quad",quadVertex);
        vertex(fixedPasses,"blurQuad",blurVertex);
        shapePixel = pixel(d.device.Get(),fixedPasses,"shape");
        blurPixel = pixel(d.device.Get(),fixedPasses,"blur");
        copyPixel = pixel(d.device.Get(),fixedPasses,"copyPixel");
        mixPixel = pixel(d.device.Get(),fixedPasses,"mixPixel");
        limitPixel = pixel(d.device.Get(),fixedPasses,"limitImage");
        levelPixel = pixel(d.device.Get(),fixedPasses,"limitLevel");
        D3D11_INPUT_ELEMENT_DESC attributes[] = {
            {"POSITION",0,DXGI_FORMAT_R32G32_FLOAT,0,0,D3D11_INPUT_PER_VERTEX_DATA,0},
            {"TEXCOORD",0,DXGI_FORMAT_R32G32_FLOAT,0,8,D3D11_INPUT_PER_VERTEX_DATA,0},
            {"TEXCOORD",1,DXGI_FORMAT_R32G32_FLOAT,0,16,D3D11_INPUT_PER_VERTEX_DATA,0},
            {"COLOR",0,DXGI_FORMAT_R32G32B32A32_FLOAT,0,32,D3D11_INPUT_PER_VERTEX_DATA,0}
        };
        D3D11_INPUT_ELEMENT_DESC mesh[5]{};
        std::copy(attributes,attributes + 4,mesh);
        mesh[4] = {"TEXCOORD",2,DXGI_FORMAT_R32G32_FLOAT,0,24,D3D11_INPUT_PER_VERTEX_DATA,0};
        check(d.device->CreateInputLayout(mesh,5,meshCode->GetBufferPointer(),meshCode->GetBufferSize(),&meshLayout));
        attributes[2] = attributes[3];
        attributes[2].AlignedByteOffset = 16;
        check(d.device->CreateInputLayout(attributes,3,shapeCode->GetBufferPointer(),shapeCode->GetBufferSize(),&shapeLayout));
        for (auto& attr : attributes) {
            attr.InputSlotClass = D3D11_INPUT_PER_INSTANCE_DATA;
            attr.InstanceDataStepRate = 1;
        }
        check(d.device->CreateInputLayout(attributes,3,shapeCode->GetBufferPointer(),shapeCode->GetBufferSize(),&pointLayout));
        D3D11_RASTERIZER_DESC desc{};
        desc.FillMode = D3D11_FILL_SOLID;
        desc.CullMode = D3D11_CULL_NONE;
        desc.DepthClipEnable = TRUE;
        check(d.device->CreateRasterizerState(&desc,&raster));
        for (int i=0; i<3; ++i) {
            D3D11_BLEND_DESC bs{};
            auto& b = bs.RenderTarget[0];
            b.BlendEnable = TRUE;
            b.SrcBlend = i == 2 ? D3D11_BLEND_INV_SRC_ALPHA : D3D11_BLEND_SRC_ALPHA;
            // The alpha of a frame stays 1, as in the original's X8R8G8B8 textures.
            b.SrcBlendAlpha = D3D11_BLEND_ZERO;
            b.DestBlendAlpha = D3D11_BLEND_ONE;
            b.DestBlend = i == 2 ? D3D11_BLEND_SRC_ALPHA : i ? D3D11_BLEND_ONE : D3D11_BLEND_INV_SRC_ALPHA;
            b.BlendOp = b.BlendOpAlpha = D3D11_BLEND_OP_ADD;
            b.RenderTargetWriteMask = D3D11_COLOR_WRITE_ENABLE_ALL;
            check(d.device->CreateBlendState(&bs,&blend[i]));
        }
        for (int i=0; i<4; ++i) {
            D3D11_SAMPLER_DESC s{};
            s.AddressU = s.AddressV = s.AddressW = i&1 ? D3D11_TEXTURE_ADDRESS_CLAMP : D3D11_TEXTURE_ADDRESS_WRAP;
            s.Filter = i<2 ? D3D11_FILTER_MIN_MAG_MIP_LINEAR : D3D11_FILTER_MIN_MAG_MIP_POINT;
            s.MaxLOD = D3D11_FLOAT32_MAX;
            s.MaxAnisotropy = 1;
            s.ComparisonFunc = D3D11_COMPARISON_NEVER;
            check(d.device->CreateSamplerState(&s,&sampler[i]));
        }
    }
    void setTitle(const uint8_t* bytes,int w,int h) {
        title.reset();
        if (bytes) {
            title = std::make_shared<Image>();
            title->create(d,w,h,false,bytes);
        }
    }
    void noise(int slot, const uint8_t* pixels, int size, int depth) {
        images[slot] = std::make_shared<Image>();
        images[slot]->create(d,size,size,depth == 1,pixels,depth,DXGI_FORMAT_R8G8B8A8_UNORM,true);
    }
    void indices(int stage, const uint32_t* indices, int count) {
        D3D11_BUFFER_DESC desc{};
        desc.BindFlags = D3D11_BIND_INDEX_BUFFER;
        desc.ByteWidth = count * sizeof(uint32_t);
        desc.Usage = D3D11_USAGE_IMMUTABLE;
        D3D11_SUBRESOURCE_DATA data{indices};
        check(d.device->CreateBuffer(&desc,&data,&index[stage]));
        indexCount[stage] = count;
    }
    void output(ID3D11RenderTargetView* view, bool reduceFlashing) {
        screen = view;
        limit = reduceFlashing;
        if (!limit && frame) resetLimit();
    }
    void backdrop(const ImagePtr& source,ID3D11RenderTargetView* destination) {
        if (!backdropPixel) backdropPixel = pixel(d.device.Get(),fixedPasses,"backdrop");
        drawTo(destination,source->width,source->height);
        ctx->GenerateMips(source->read.Get());
        float spread = std::max(3.f, .027f * std::min(source->width,source->height));
        setParams(spread/source->width,spread/source->height,std::log2(spread));
        quad(backdropPixel,{source->read.Get()});
    }
    void detach() {
        unbind();
        ctx->OMSetRenderTargets(0,nullptr,nullptr);
    }
    void resetFeedback() {
        detach();
        target.reset();
        for (auto& i : steps) i.reset();
        width = height = 0;
    }
    void beginClassic(int w,int h) {
        ctx->RSSetState(raster.Get());
        drawTo(screen,w,h);
        static constexpr float clear[4]{0,0,0,1};
        ctx->ClearRenderTargetView(screen,clear);
        limit = false;
    }
    void begin(int w, int h) {
        ctx->RSSetState(raster.Get());
        if (w != width || h != height) resize(w,h);
        else std::swap(target, images[0]);
        drawTo(target);
        static constexpr float clear[4]{0,0,0,1};
        ctx->ClearRenderTargetView(target->draw.Get(),clear);
    }
    /// `rest`: alpha is the share of the picture that stays.
    void mesh(const Programs& shaders, int stage, bool rest, bool wrap, bool last, const float* vertices, int count, const void* uniforms) {
        const auto& pass = shaders.passes[stage];
        meshBuffer.write(d,vertices,count * MD_MESH_STRIDE,D3D11_BIND_VERTEX_BUFFER);
        frameBuffer.write(d,uniforms,MD_UNIFORM_BYTES,D3D11_BIND_CONSTANT_BUFFER);
        ctx->IASetInputLayout(meshLayout.Get());
        UINT stride = MD_MESH_STRIDE, offset = 0;
        ctx->IASetVertexBuffers(0,1,meshBuffer.data.GetAddressOf(),&stride,&offset);
        ctx->IASetIndexBuffer(index[stage].Get(),DXGI_FORMAT_R32_UINT,0);
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->VSSetShader((pass.hue ? hueVertex : meshVertex).Get(),nullptr,0);
        if (pass.hue) ctx->VSSetConstantBuffers(0,1,frameBuffer.data.GetAddressOf());
        ctx->PSSetShader(shaders.shader(stage,vertices,count).Get(),nullptr,0);
        ctx->PSSetConstantBuffers(0,1,frameBuffer.data.GetAddressOf());
        ID3D11SamplerState* samplers[]{sampler[wrap ? 0 : 1].Get(),sampler[0].Get(),sampler[1].Get(),sampler[2].Get(),sampler[3].Get()};
        ctx->PSSetSamplers(0,5,samplers);
        View views[textureCount]{};
        for (int i=0; i<9; ++i) views[i] = (stage == MD_COMP && i == 0 && !last ? target : images[i])->read.Get();
        for (int i=9; i<textureCount; ++i)
            views[i] = pass.assets[i] ? pass.assets[i]->image.read.Get() : images[4]->read.Get();
        ctx->PSSetShaderResources(0,textureCount,views);
        ctx->OMSetBlendState(blend[rest ? 2 : 0].Get(),nullptr,UINT_MAX);
        half();
        ctx->DrawIndexed(indexCount[stage],0,0);
        whole();
    }
    void blur(int i,float scale,float bias,float edge) {
        // MilkDrop blurs the last frame, not the one the warp just drew.
        auto& src = images[i];
        drawTo(temp[i]);
        setParams(1.f/src->width,0,scale,bias,0,blurShift(src->width,src->height,temp[i]->width,temp[i]->height,true));
        blurQuad(src);
        drawTo(images[i+1]);
        setParams(0,1.f/temp[i]->height,0,0,edge,blurShift(temp[i]->width,temp[i]->height,images[i+1]->width,images[i+1]->height,false));
        blurQuad(temp[i]);
    }
    void vectors(const Corners& corners,const MDDraw* draws,int n) {
        std::swap(images[0],target);
        geometry(corners,draws,n);
        std::swap(images[0],target);
        drawTo(target);
    }
    void geometry(const Corners& corners,const MDDraw* draws,int n,bool classic = false,bool text = false) {
        const auto [vertices, count, indices, indexCount] = corners;
        if (!count || !n) return;
        if (!classic) drawTo(target);
        geometryBuffer.write(d,vertices,count * MD_GEOMETRY_STRIDE,D3D11_BIND_VERTEX_BUFFER);
        UINT stride = MD_GEOMETRY_STRIDE, offset = 0;
        ctx->IASetVertexBuffers(0,1,geometryBuffer.data.GetAddressOf(),&stride,&offset);
        if (indexCount) {
            fanBuffer.write(d,indices,indexCount * sizeof(uint32_t),D3D11_BIND_INDEX_BUFFER);
            ctx->IASetIndexBuffer(fanBuffer.data.Get(),DXGI_FORMAT_R32_UINT,0);
        }
        ctx->VSSetShader(shapeVertex.Get(),nullptr,0);
        ctx->PSSetShader(shapePixel.Get(),nullptr,0);
        if (!classic || text) ctx->PSSetShaderResources(0,1,(text ? title : images[0])->read.GetAddressOf());
        static constexpr D3D11_PRIMITIVE_TOPOLOGY topology[] = {
            D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP, D3D11_PRIMITIVE_TOPOLOGY_LINELIST,
            D3D11_PRIMITIVE_TOPOLOGY_LINESTRIP, D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST, D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST
        };
        // The offsets contain the half pixel that the viewport adds here.
        bool shifted = !classic && !text;
        auto step = [&](float offset, int pixels) { return shifted ? std::round((offset * pixels - 1) / 2) * (2.f / pixels) : offset; };
        for (int i=0; i<n; ++i) {
            auto& item = draws[i];
            bool points = item.primitive == MD_POINT;
            float size = points ? std::max(1.f,item.pointSize) : 0, x = step(item.offsetX,width), y = step(item.offsetY,height);
            // The original moves the vertices of a thick line to the right, down and back to the left.
            float back = shifted && !x && y ? 2.f / width : 0;
            // The GPU cuts lines at the edge of the viewport. For the original that is the edge of the picture.
            bool line = item.primitive == MD_LINE || item.primitive == MD_STRIP;
            if (shifted) line ? whole() : half();
            auto params = [&](float half) {
                setParams(x + back,y,points ? size/width : 0,points ? size/height : half,item.sampling == MD_PLAIN ? 0.f : 1.f,
                    shifted ? BlurShift{back,line ? 0.f : 1.f,.5f * width,.5f * height} : BlurShift{0,1});
            };
            params(0);
            ctx->IASetInputLayout(points ? pointLayout.Get() : shapeLayout.Get());
            ctx->IASetPrimitiveTopology(topology[item.primitive]);
            ctx->OMSetBlendState(blend[item.additive ? 1 : 0].Get(),nullptr,UINT_MAX);
            ctx->PSSetSamplers(0,1,sampler[item.sampling == MD_CLAMP ? 1 : 0].GetAddressOf());
            if (points) ctx->DrawInstanced(4,item.count,0,item.first);
            else if (item.primitive == MD_FAN) ctx->DrawIndexed(item.count,item.first,0);
            else if (!line || !shifted) ctx->Draw(item.count,item.first);
            else {
                // Runs of lines with the same viewport, in their order.
                const int each = item.primitive == MD_LINE ? 2 : 1, lines = each == 2 ? item.count / 2 : item.count - 1;
                auto leaves = [&](int n) {
                    for (int end=0; end<2; ++end) {
                        float p[2];
                        std::memcpy(p,static_cast<const char*>(vertices) + size_t(item.first + n * each + end) * MD_GEOMETRY_STRIDE,sizeof(p));
                        if (isFar(p[0],.5f * width) || isFar(p[1],.5f * height)) return true;
                    }
                    return false;
                };
                for (int from=0, to; from<lines; from=to) {
                    const bool distant = leaves(from);
                    for (to=from+1; to<lines && leaves(to)==distant;) ++to;
                    if (distant) params(centered());
                    ctx->Draw((to - from) * each + 2 - each,item.first + from * each);
                    if (distant) { whole(); params(0); }
                }
            }
        }
        if (shifted) whole();
    }
    std::unique_ptr<projectm::Painter> painter;
    std::unique_ptr<butterchurn::Painter> churnPainter;
    std::unique_ptr<butterchurn::Canvas> churnCanvas;
    const Image* newer = nullptr;  // the picture of the new preset, until the old one's comes
    /// A frame in projectM's mode (D3DProjectM.hpp) or in butterchurn's (D3DButterchurn.hpp).
    void layers(Programs& shaders, Programs* old, const MDLayers& picture, int w, int h, bool mixed) {
        const Image* result = nullptr;
        LayerPainter* used = nullptr;
        if (picture.mode == MD_MODE_BUTTERCHURN) {
            if (!churnPainter) churnPainter = std::make_unique<butterchurn::Painter>(d,shaders.directories.referenceMode);
            if (!churnCanvas) churnCanvas = std::make_unique<butterchurn::Canvas>();
            result = &churnPainter->draw(*churnCanvas,shaders.churn,old ? &old->churn : nullptr,picture,w,h);
            used = churnPainter.get();
        } else {
            if (!painter) painter = std::make_unique<projectm::Painter>(d,shaders.directories.referenceMode);
            if (!shaders.canvas) shaders.canvas = std::make_shared<projectm::Canvas>();
            result = &painter->draw(*shaders.canvas,shaders.layers,picture,w,h,shaders.before.get());
            shaders.before.reset();
            used = painter.get();
        }
        if (picture.effect && !picture.old) {
            newer = result;
            return;
        }
        if (w != width || h != height) resize(w,h);
        compose(mixed);
        if (picture.effect) painter->present(*result,*newer,picture);
        else used->present(*result);
    }
    static constexpr bool mixes = true;
    static constexpr bool coarse() { return false; }  // see MDResources
    ID3D11RenderTargetView* composed(bool mixed) const { return mixed ? steps[0]->draw.Get() : limit ? frame->draw.Get() : screen; }
    // mixed: finish() shows this picture together with the last one.
    void compose(bool mixed) {
        detach();
        makeFrame();
        if (mixed) {
            std::swap(steps[0],steps[1]);
            if (!steps[0]) steps[0] = surface(width,height);
        } else for (auto& i : steps) i.reset();
        auto view = composed(mixed);
        drawTo(view,width,height);
        static constexpr float clear[4]{0,0,0,1};
        ctx->ClearRenderTargetView(view,clear);
    }
    void finish(double now, double phase = 1) {
        if (steps[0]) {
            makeFrame();
            drawTo(limit ? frame->draw.Get() : screen,width,height);
            setParams(0,float(phase));
            quad(mixPixel,{steps[0]->read.Get(),(steps[1] ? steps[1] : steps[0])->read.Get()});
        }
        if (limit) applyLimit(now);
        detach();
    }
};
using Engine = Scene<GPU,Programs>;
using Compiled = Preset<Programs>;
}
