#pragma once
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include "Scene.hpp"
#include <d3d11.h>
#include <d3dcompiler.h>
#include <dxgi1_3.h>
#include <wincodec.h>
#include <wrl/client.h>
#include <cstdio>
#include <cstring>

/// The device, pictures and shaders of Direct3D 11.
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

inline ComPtr<ID3DBlob> compileShader(const char* source, const char* entry, const char* profile, UINT flags = 0) {
    ComPtr<ID3DBlob> binary, messages;
    auto status = D3DCompile(source, std::strlen(source), nullptr, nullptr, nullptr, entry, profile,
                             D3DCOMPILE_OPTIMIZATION_LEVEL3 | flags, 0, &binary, &messages);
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
                DXGI_FORMAT format = DXGI_FORMAT_R8G8B8A8_UNORM, bool noise = false) {
        width = w;
        height = h;
        const UINT flags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
        const UINT misc = mips ? D3D11_RESOURCE_MISC_GENERATE_MIPS : 0;
        ComPtr<ID3D11Resource> resource;
        if (depth > 1) {
            D3D11_TEXTURE3D_DESC desc{};
            desc.Width = w; desc.Height = h; desc.Depth = depth;
            desc.Format = format;
            desc.MipLevels = mips ? 0 : 1;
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
            static constexpr float clear[4]{0,0,0,1};
            d.context->ClearRenderTargetView(draw.Get(), clear);
        }
        if (mips && bytes && depth == 1) {
            eachMipLevel(bytes, w, h, noise, [&](int level, int lw, int lh, const uint8_t* data) {
                d.context->UpdateSubresource(resource.Get(), level, nullptr, data, lw * 4, lw * lh * 4);
            });
        } else if (mips) {
            d.context->GenerateMips(read.Get());
        }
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
        ComPtr<IWICBitmapSource> rgba;
        if (FAILED(WICConvertBitmapSource(GUID_WICPixelFormat32bppRGBA, frame.Get(), &rgba))) return false;
        bytes.resize(w*h*4);
        return SUCCEEDED(rgba->CopyPixels(nullptr, w*4, w*h*4, bytes.data()));
    }
    void upload(Device& d) {
        image.create(d, int(w), int(h), true, bytes.data());
        std::vector<uint8_t>().swap(bytes);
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
}
