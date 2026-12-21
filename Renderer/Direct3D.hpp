#pragma once
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include "Scene.hpp"
#include "D3DShaders.hpp"
#include "D3DCache.hpp"
#include <d3d11.h>
#include <d3dcompiler.h>
#include <dxgi1_3.h>
#include <wincodec.h>
#include <wrl/client.h>
#include <cmath>
#include <cstdio>
#include <cstring>

namespace milk::d3d {
using Microsoft::WRL::ComPtr;
using PixelShader = ComPtr<ID3D11PixelShader>;
using VertexShader = ComPtr<ID3D11VertexShader>;
using View = ID3D11ShaderResourceView*;
inline void check(HRESULT code) {
    if (FAILED(code)) {
        char message[64];
        std::snprintf(message, sizeof(message), "Direct3D error 0x%08lX", static_cast<unsigned long>(code));
        throw std::runtime_error(message);
    }
}

struct Device {
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    bool software = false;
    void create() {
        auto make = [&](D3D_DRIVER_TYPE type) {
            D3D_FEATURE_LEVEL feature = D3D_FEATURE_LEVEL_11_0;
            return D3D11CreateDevice(nullptr, type, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT, &feature, 1,
                                     D3D11_SDK_VERSION, &device, nullptr, &context);
        };
        if (FAILED(make(D3D_DRIVER_TYPE_HARDWARE))) {
            software = true;
            check(make(D3D_DRIVER_TYPE_WARP));
        }
    }
    DXGI_ADAPTER_DESC adapter() const {
        ComPtr<IDXGIDevice> dxgi;
        ComPtr<IDXGIAdapter> gpu;
        DXGI_ADAPTER_DESC desc{};
        check(device.As(&dxgi));
        check(dxgi->GetAdapter(&gpu));
        check(gpu->GetDesc(&desc));
        return desc;
    }
};

inline ComPtr<ID3DBlob> compileShader(const char* source, const char* entry, const char* profile) {
    ComPtr<ID3DBlob> binary, messages;
    auto status = D3DCompile(source, std::strlen(source), nullptr, nullptr, nullptr, entry, profile,
                             D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &binary, &messages);
    if (FAILED(status) && messages)
        throw std::runtime_error(static_cast<const char*>(messages->GetBufferPointer()));
    check(status);
    return binary;
}

inline PixelShader pixel(ID3D11Device* device, const char* source, const char* entry) {
    PixelShader shader;
    auto code = compileShader(source, entry, "ps_5_0");
    check(device->CreatePixelShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &shader));
    return shader;
}

struct Image {
    ComPtr<ID3D11ShaderResourceView> read;
    ComPtr<ID3D11RenderTargetView> draw;
    int width = 0, height = 0;
    void create(Device& d, int w, int h, bool mips, const uint8_t* bytes = nullptr, int depth = 1,
                DXGI_FORMAT format = DXGI_FORMAT_R8G8B8A8_UNORM) {
        width = w;
        height = h;
        const UINT flags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
        const UINT misc = mips ? D3D11_RESOURCE_MISC_GENERATE_MIPS : 0;
        ComPtr<ID3D11Resource> resource;
        if (depth > 1) {
            D3D11_TEXTURE3D_DESC desc{};
            desc.Width = w; desc.Height = h; desc.Depth = depth;
            desc.Format = format;
            desc.BindFlags = flags;
            desc.MiscFlags = misc;
            ComPtr<ID3D11Texture3D> texture;
            check(d.device->CreateTexture3D(&desc, nullptr, &texture));
            resource = texture;
        } else {
            D3D11_TEXTURE2D_DESC desc{};
            desc.Width = w; desc.Height = h;
            desc.Format = format;
            desc.MipLevels = mips ? 0 : 1;
            desc.ArraySize = 1;
            desc.SampleDesc.Count = 1;
            desc.BindFlags = flags;
            desc.MiscFlags = misc;
            ComPtr<ID3D11Texture2D> texture;
            check(d.device->CreateTexture2D(&desc, nullptr, &texture));
            resource = texture;
        }
        check(d.device->CreateShaderResourceView(resource.Get(), nullptr, &read));
        if (bytes) {
            d.context->UpdateSubresource(resource.Get(), 0, nullptr, bytes, w * 4, w * h * 4);
        } else {
            check(d.device->CreateRenderTargetView(resource.Get(), nullptr, &draw));
            static constexpr float clear[4]{};
            d.context->ClearRenderTargetView(draw.Get(), clear);
        }
        if (mips) d.context->GenerateMips(read.Get());
    }
};
using ImagePtr = std::shared_ptr<Image>;

// Decoding runs with HLSL compilation on the loading thread. Only the
// render thread ever submits commands through the immediate context.
struct Asset {
    UINT w = 0, h = 0;
    std::vector<uint8_t> bytes;
    Image image;
    bool decode(const fs::path& path) {
        if (fs::file_size(path) > 32*1024*1024) return false;
        ComPtr<IWICImagingFactory> factory;
        ComPtr<IWICBitmapDecoder> decoder;
        ComPtr<IWICBitmapFrameDecode> frame;
        if (FAILED(CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&factory))) ||
            FAILED(factory->CreateDecoderFromFilename(path.c_str(), nullptr, GENERIC_READ, WICDecodeMetadataCacheOnDemand, &decoder)) ||
            FAILED(decoder->GetFrame(0, &frame)) || FAILED(frame->GetSize(&w, &h)) ||
            !w || !h || w > 16384 || h > 16384) return false;
        ComPtr<IWICBitmapSource> source = frame;
        if (std::max(w,h) > 2048) {
            ComPtr<IWICBitmapScaler> scaler;
            double scale = 2048. / std::max(w,h);
            w = std::max(1u, UINT(w*scale)); h = std::max(1u, UINT(h*scale));
            if (FAILED(factory->CreateBitmapScaler(&scaler)) ||
                FAILED(scaler->Initialize(source.Get(), w, h, WICBitmapInterpolationModeFant))) return false;
            source = scaler;
        }
        ComPtr<IWICBitmapSource> rgba;
        if (FAILED(WICConvertBitmapSource(GUID_WICPixelFormat32bppRGBA, source.Get(), &rgba))) return false;
        bytes.resize(w*h*4);
        return SUCCEEDED(rgba->CopyPixels(nullptr, w*4, w*h*4, bytes.data()));
    }
    void upload(Device& d) {
        image.create(d, int(w), int(h), true, bytes.data());
        std::vector<uint8_t>().swap(bytes);
    }
};
struct Programs {
    ComPtr<ID3D11Device> device;
    Textures directories;
    struct Pass {
        PixelShader shader;
        std::array<std::shared_ptr<Asset>, textureCount> assets{};
    } passes[2];
    std::map<fs::path, std::shared_ptr<Asset>> cache;
    std::string log;
    explicit Programs(ID3D11Device* d) : device(d) {}
    bool compile(int stage, const char* source) {
        try {
            auto& shader = passes[stage].shader;
            milk::d3d::cache::Entry entry(source);
            if (entry.read(device.Get(),shader.ReleaseAndGetAddressOf())) return true;
            auto code = compileShader(source,"main","ps_5_0");
            check(device->CreatePixelShader(code->GetBufferPointer(),code->GetBufferSize(),nullptr,&shader));
            entry.store(code.Get());
            return true;
        } catch (const std::exception& e) { log = e.what(); return false; }
    }
    uint64_t texture(int stage, int slot, const char* name) {
        auto path = directories.resolve(name);
        if (path.empty()) return 0;
        auto& asset = cache[path];
        if (!asset) {
            auto next = std::make_shared<Asset>();
            if (!next->decode(path)) return 0;
            asset = std::move(next);
        }
        passes[stage].assets[slot] = asset;
        return (uint64_t(asset->w) << 32) | asset->h;
    }
    void upload(Device& d) {
        for (auto& [file, asset] : cache) if (asset) asset->upload(d);
    }
};

struct Buffer {
    ComPtr<ID3D11Buffer> data;
    UINT capacity = 0;
    void write(Device& d, const void* src, UINT bytes, UINT flags) {
        if (bytes > capacity) {
            D3D11_BUFFER_DESC desc{};
            desc.ByteWidth = bytes;
            desc.BindFlags = flags;
            desc.Usage = D3D11_USAGE_DYNAMIC;
            desc.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
            check(d.device->CreateBuffer(&desc, nullptr, data.ReleaseAndGetAddressOf()));
            capacity = bytes;
        }
        D3D11_MAPPED_SUBRESOURCE mapped;
        check(d.context->Map(data.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &mapped));
        std::memcpy(mapped.pData, src, bytes);
        d.context->Unmap(data.Get(), 0);
    }
};

class GPU {
    Device& d;
    ID3D11DeviceContext* ctx;
    VertexShader meshVertex, shapeVertex, quadVertex;
    PixelShader shapePixel, blurPixel, backdropPixel, copyPixel, limitPixel, levelPixel;
    ComPtr<ID3D11InputLayout> meshLayout, shapeLayout, pointLayout;
    ComPtr<ID3D11RasterizerState> raster;
    ComPtr<ID3D11BlendState> blend[2];
    ComPtr<ID3D11SamplerState> sampler[4];
    ComPtr<ID3D11Buffer> index[2];
    UINT indexCount[2]{};
    Buffer meshBuffer, geometryBuffer, frameBuffer, params;
    std::array<ImagePtr, 9> images{};
    std::array<ImagePtr, 3> temp{};
    ImagePtr target, title;
    int width = 0, height = 0;
    ID3D11RenderTargetView* screen = nullptr;
    ImagePtr frame, history[2], level[2];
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
    void drawTo(const ImagePtr& image) { drawTo(image->draw.Get(), image->width, image->height); }
    ImagePtr surface(int w, int h, bool mips = false, DXGI_FORMAT format = DXGI_FORMAT_R8G8B8A8_UNORM) {
        auto image = std::make_shared<Image>();
        image->create(d, w, h, mips, nullptr, 1, format);
        return image;
    }
    void setParams(float x, float y, float z = 0, float w = 0, float e = 0) {
        float values[8]{x,y,z,w,e};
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
    void resetLimit() {
        frame.reset();
        for (auto& i : history) i.reset();
        for (auto& i : level) i.reset();
    }
    void resize(int w, int h) {
        auto prev = surface(w,h,true);
        if (target) {
            // Preserve the last feedback frame across DPI, orientation and
            // live size changes. The new surface has its own viewport.
            drawTo(prev);
            quad(copyPixel,{target->read.Get()});
            detach();
            ctx->GenerateMips(prev->read.Get());
        }
        images[0] = std::move(prev);
        target = surface(w,h,true);
        for (int i = 0; i < 3; ++i) {
            auto a = blurSize(w,h,i,true), b = blurSize(w,h,i,false);
            temp[i] = surface(a.w,a.h);
            images[i+1] = surface(b.w,b.h);
        }
        resetLimit();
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
        auto shapeCode = vertex(fixedPasses,"geometry",shapeVertex);
        vertex(fixedPasses,"quad",quadVertex);
        shapePixel = pixel(d.device.Get(),fixedPasses,"shape");
        blurPixel = pixel(d.device.Get(),fixedPasses,"blur");
        copyPixel = pixel(d.device.Get(),fixedPasses,"copyPixel");
        limitPixel = pixel(d.device.Get(),fixedPasses,"limitImage");
        levelPixel = pixel(d.device.Get(),fixedPasses,"limitLevel");
        D3D11_INPUT_ELEMENT_DESC attributes[] = {
            {"POSITION",0,DXGI_FORMAT_R32G32_FLOAT,0,0,D3D11_INPUT_PER_VERTEX_DATA,0},
            {"TEXCOORD",0,DXGI_FORMAT_R32G32_FLOAT,0,8,D3D11_INPUT_PER_VERTEX_DATA,0},
            {"TEXCOORD",1,DXGI_FORMAT_R32G32_FLOAT,0,16,D3D11_INPUT_PER_VERTEX_DATA,0},
            {"COLOR",0,DXGI_FORMAT_R32G32B32A32_FLOAT,0,32,D3D11_INPUT_PER_VERTEX_DATA,0}
        };
        check(d.device->CreateInputLayout(attributes,4,meshCode->GetBufferPointer(),meshCode->GetBufferSize(),&meshLayout));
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
        for (int i=0; i<2; ++i) {
            D3D11_BLEND_DESC bs{};
            auto& b = bs.RenderTarget[0];
            b.BlendEnable = TRUE;
            b.SrcBlend = D3D11_BLEND_SRC_ALPHA;
            // Keep feedback alpha consistent with the Metal and OpenGL ES passes.
            b.SrcBlendAlpha = D3D11_BLEND_SRC_ALPHA;
            b.DestBlend = b.DestBlendAlpha = i ? D3D11_BLEND_ONE : D3D11_BLEND_INV_SRC_ALPHA;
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
        images[slot]->create(d,size,size,true,pixels,depth);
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
        static constexpr float clear[4]{};
        ctx->ClearRenderTargetView(target->draw.Get(),clear);
    }
    void mesh(const Programs& shaders, int stage, bool wrap, const float* vertices, int count, const void* uniforms) {
        const auto& pass = shaders.passes[stage];
        meshBuffer.write(d,vertices,count * MD_MESH_STRIDE,D3D11_BIND_VERTEX_BUFFER);
        frameBuffer.write(d,uniforms,MD_UNIFORM_BYTES,D3D11_BIND_CONSTANT_BUFFER);
        ctx->IASetInputLayout(meshLayout.Get());
        UINT stride = MD_MESH_STRIDE, offset = 0;
        ctx->IASetVertexBuffers(0,1,meshBuffer.data.GetAddressOf(),&stride,&offset);
        ctx->IASetIndexBuffer(index[stage].Get(),DXGI_FORMAT_R32_UINT,0);
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->VSSetShader(meshVertex.Get(),nullptr,0);
        ctx->PSSetShader(pass.shader.Get(),nullptr,0);
        ctx->PSSetConstantBuffers(0,1,frameBuffer.data.GetAddressOf());
        ID3D11SamplerState* samplers[]{sampler[wrap ? 0 : 1].Get(),sampler[0].Get(),sampler[1].Get(),sampler[2].Get(),sampler[3].Get()};
        ctx->PSSetSamplers(0,5,samplers);
        View views[textureCount]{};
        for (int i=0; i<9; ++i) views[i] = (stage == MD_COMP && i == 0 ? target : images[i])->read.Get();
        for (int i=9; i<textureCount; ++i)
            views[i] = pass.assets[i] ? pass.assets[i]->image.read.Get() : images[4]->read.Get();
        ctx->PSSetShaderResources(0,textureCount,views);
        ctx->OMSetBlendState(blend[0].Get(),nullptr,UINT_MAX);
        ctx->DrawIndexed(indexCount[stage],0,0);
    }
    void blur(int i,float scale,float bias,float edge) {
        auto& src = i == 0 ? target : images[i];
        drawTo(temp[i]);
        setParams(1.f/src->width,0,scale,bias);
        quad(blurPixel,{src->read.Get()});
        drawTo(images[i+1]);
        setParams(0,1.f/temp[i]->height,0,0,edge);
        quad(blurPixel,{temp[i]->read.Get()});
    }
    void geometry(const void* vertices,int count,const MDDraw* draws,int n,bool classic = false,bool text = false) {
        if (!count || !n) return;
        if (!classic) drawTo(target);
        geometryBuffer.write(d,vertices,count * MD_GEOMETRY_STRIDE,D3D11_BIND_VERTEX_BUFFER);
        UINT stride = MD_GEOMETRY_STRIDE, offset = 0;
        ctx->IASetVertexBuffers(0,1,geometryBuffer.data.GetAddressOf(),&stride,&offset);
        ctx->VSSetShader(shapeVertex.Get(),nullptr,0);
        ctx->PSSetShader(shapePixel.Get(),nullptr,0);
        if (!classic || text) ctx->PSSetShaderResources(0,1,(text ? title : images[0])->read.GetAddressOf());
        static constexpr D3D11_PRIMITIVE_TOPOLOGY topology[] = {
            D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP, D3D11_PRIMITIVE_TOPOLOGY_LINELIST,
            D3D11_PRIMITIVE_TOPOLOGY_LINESTRIP, D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST
        };
        for (int i=0; i<n; ++i) {
            auto& item = draws[i];
            bool points = item.primitive == MD_POINT;
            float size = points ? std::max(1.f,item.pointSize) : 0;
            setParams(item.offsetX,item.offsetY,points ? size/width : 0,points ? size/height : 0,item.sampling == MD_PLAIN ? 0.f : 1.f);
            ctx->IASetInputLayout(points ? pointLayout.Get() : shapeLayout.Get());
            ctx->IASetPrimitiveTopology(topology[item.primitive]);
            ctx->OMSetBlendState(blend[item.additive ? 1 : 0].Get(),nullptr,UINT_MAX);
            ctx->PSSetSamplers(0,1,sampler[item.sampling == MD_CLAMP ? 1 : 0].GetAddressOf());
            if (points) ctx->DrawInstanced(4,item.count,0,item.first);
            else ctx->Draw(item.count,item.first);
        }
    }
    void compose() {
        detach();
        ctx->GenerateMips(target->read.Get());
        if (limit && !frame) {
            frame = surface(width,height,true);
            for (auto& i : history) i = surface(width,height);
            for (auto& i : level) i = surface(1,1,false,DXGI_FORMAT_R32G32B32A32_FLOAT);
        }
        auto view = limit ? frame->draw.Get() : screen;
        drawTo(view,width,height);
        static constexpr float clear[4]{0,0,0,1};
        ctx->ClearRenderTargetView(view,clear);
    }
    void finish(double now) {
        if (limit) applyLimit(now);
        detach();
    }
};
using Engine = Scene<GPU,Programs>;
using Compiled = Preset<Programs>;
}
