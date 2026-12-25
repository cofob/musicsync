// WinUI attaches the swap chain on its UI thread. The rendering thread
// owns the immediate context, including all resizes and GPU submissions.
#include "Direct3D.hpp"
#include <future>
#include <optional>

using namespace milk;
using namespace milk::d3d;
namespace {
struct __declspec(uuid("63aad0b8-7c24-40ff-85a8-640d944cc325")) PanelNative : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE SetSwapChain(IDXGISwapChain* chain) = 0;
};

void attach(IUnknown* panel, IDXGISwapChain* chain) {
    ComPtr<PanelNative> native;
    check(panel->QueryInterface(IID_PPV_ARGS(&native)));
    check(native->SetSwapChain(chain));
}

struct Apartment {
    HRESULT hr = CoInitializeEx(nullptr,COINIT_MULTITHREADED);
    ~Apartment() { if (SUCCEEDED(hr)) CoUninitialize(); }
};

struct Visualizer {
    Device d;
    ComPtr<IDXGISwapChain2> chain;
    ComPtr<ID3D11Texture2D> buffer, staging;
    ComPtr<ID3D11RenderTargetView> view;
    HANDLE ready = nullptr;
    Textures assets;
    std::unique_ptr<GPU> gpu;
    ImagePtr background;
    std::unique_ptr<Engine> scene;
    std::future<std::unique_ptr<Compiled>> loading;
    fs::path requested, compiling;
    double blend = 0;
    bool overBudget = false;
    int width = 0, height = 0, activation = 0;
    float scaleX = 0, scaleY = 0;
    std::string message;
    ~Visualizer() { if (ready) CloseHandle(ready); }

    void create(IUnknown* panel) {
        d.create();
        ComPtr<IDXGIDevice> dxgi;
        ComPtr<IDXGIAdapter> adapter;
        ComPtr<IDXGIFactory2> factory;
        check(d.device.As(&dxgi));
        check(dxgi->GetAdapter(&adapter));
        check(adapter->GetParent(IID_PPV_ARGS(&factory)));
        DXGI_SWAP_CHAIN_DESC1 descriptor{};
        descriptor.Width = descriptor.Height = 2;
        descriptor.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        descriptor.SampleDesc.Count = 1;
        descriptor.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
        descriptor.BufferCount = 3;
        descriptor.SwapEffect = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL;
        descriptor.AlphaMode = DXGI_ALPHA_MODE_IGNORE;
        descriptor.Scaling = DXGI_SCALING_STRETCH;
        descriptor.Flags = DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT;
        ComPtr<IDXGISwapChain1> surface;
        check(factory->CreateSwapChainForComposition(d.device.Get(), &descriptor, nullptr, &surface));
        check(surface.As(&chain));
        check(chain->SetMaximumFrameLatency(1));
        ready = chain->GetFrameLatencyWaitableObject();
        attach(panel,chain.Get());
    }
    void initialize(const wchar_t* textures) {
        assets.add(textures);
        gpu = std::make_unique<GPU>(d);
        gpu->initialize();
        scene = std::make_unique<Engine>(*gpu);
        scene->initialize(0,32768);
    }
    void resize(int w,int h,float sx,float sy) {
        if (w != width || h != height) {
            gpu->detach();
            gpu->output(nullptr,false);
            background.reset();
            view.Reset();
            buffer.Reset();
            staging.Reset();
            if (chain) {
                check(chain->ResizeBuffers(0,w,h,DXGI_FORMAT_UNKNOWN,DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT));
                check(chain->GetBuffer(0,IID_PPV_ARGS(&buffer)));
            } else {
                D3D11_TEXTURE2D_DESC desc{};
                desc.Width = w; desc.Height = h;
                desc.MipLevels = desc.ArraySize = desc.SampleDesc.Count = 1;
                desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
                desc.BindFlags = D3D11_BIND_RENDER_TARGET;
                check(d.device->CreateTexture2D(&desc,nullptr,&buffer));
            }
            check(d.device->CreateRenderTargetView(buffer.Get(),nullptr,&view));
            width = w;
            height = h;
        }
        // The panel is measured in XAML units. The back buffer is in
        // physical pixels at the chosen render scale, including monitor DPI.
        if (chain && (sx != scaleX || sy != scaleY)) {
            DXGI_MATRIX_3X2_F transform{1/sx,0,0,1/sy,0,0};
            check(chain->SetMatrixTransform(&transform));
            scaleX = sx;
            scaleY = sy;
        }
    }

    int prepare() {
        int result = 0;
        if (loading.valid() && loading.wait_for(std::chrono::milliseconds(0)) == std::future_status::ready) {
            std::unique_ptr<Compiled> preset;
            try { preset = loading.get(); }
            catch (const std::exception&) { /* A newer request supersedes a failed compile. */ }
            if (requested.empty()) {
                if (!preset) { message = "Could not read or compile the selected preset."; return -2; }
                preset->shaders.upload(d);
                result = scene->show(std::move(preset),overBudget ? 0 : blend);
                if (!result) { message = "Invalid preset equations."; return -2; }
                overBudget = false;
            }
        }
        if (!loading.valid() && !requested.empty()) {
            compiling = std::exchange(requested, {});
            loading = std::async(std::launch::async,[device=d.device,path=compiling,textures=assets]() mutable {
                Apartment apartment;
                auto preset = std::make_unique<Compiled>(device.Get());
                textures.add(path.parent_path());
                textures.add(path.parent_path()/L"Textures");
                preset->shaders.directories = std::move(textures);
                if (!preset->load(path,MD_D3D)) preset.reset();
                return preset;
            });
        }
        return result;
    }

    // Reuse the readback surface for offscreen video and test captures.
    void capture(uint8_t* pixels) {
        D3D11_TEXTURE2D_DESC desc{};
        buffer->GetDesc(&desc);
        desc.BindFlags = desc.MiscFlags = 0;
        desc.Usage = D3D11_USAGE_STAGING;
        desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        if (!staging) check(d.device->CreateTexture2D(&desc,nullptr,&staging));
        d.context->CopyResource(staging.Get(),buffer.Get());
        D3D11_MAPPED_SUBRESOURCE mapped{};
        check(d.context->Map(staging.Get(),0,D3D11_MAP_READ,0,&mapped));
        for (int i=0; i<height; ++i)
            std::memcpy(pixels + i*width*4,static_cast<uint8_t*>(mapped.pData) + i*mapped.RowPitch,width*4);
        d.context->Unmap(staging.Get(),0);
    }
};
}

#define EXPORT extern "C" __declspec(dllexport)
EXPORT Visualizer* ms_offscreen() noexcept {
    try {
        auto visualizer = std::make_unique<Visualizer>();
        visualizer->d.create();
        return visualizer.release();
    } catch (...) { return nullptr; }
}
EXPORT Visualizer* ms_open(IUnknown* panel) noexcept {
    try {
        auto visualizer = std::make_unique<Visualizer>();
        visualizer->create(panel);
        return visualizer.release();
    } catch (...) { return nullptr; }
}
EXPORT void ms_detach(IUnknown* panel) noexcept {
    try { attach(panel,nullptr); } catch (...) {}
}
EXPORT void ms_close(Visualizer* instance) noexcept { delete instance; }
EXPORT const char* ms_error(Visualizer* instance) noexcept { return instance->message.c_str(); }
EXPORT int ms_init(Visualizer* v, const wchar_t* textures, wchar_t* device, int capacity) noexcept {
    try {
        v->initialize(textures);
        wcsncpy_s(device,capacity,v->d.adapter().Description,_TRUNCATE);
        return 1;
    } catch (const std::exception& e) { v->message = e.what(); return 0; }
}
EXPORT int ms_title(Visualizer* v, const uint8_t* rgba, int w, int h, double seconds) noexcept {
    try {
        v->scene->title(rgba,w,h,seconds);
        return 1;
    } catch (const std::exception& e) { v->message = e.what(); return 0; }
}
EXPORT int ms_render(Visualizer* v,int w,int h,float sx,float sy,const float* stereo,
                     const wchar_t* preset,double blend,const MDClassic* config,uint8_t* capture,int backdrop,double effect,double now) noexcept {
    try {
        // Report a newly activated preset only after its first successful
        // presentation. An occluded window can time out between those steps.
        if (preset) { v->requested = preset; v->blend = blend; v->activation = 0; }
        int updated = v->prepare();
        if (updated < 0) return updated;
        if (updated > 0) v->activation = updated;
        if (config->mode == 2 && (!v->scene->active() || v->overBudget)) return 0;
        if (v->ready && WaitForSingleObject(v->ready,100) == WAIT_TIMEOUT) {
            check(v->d.device->GetDeviceRemovedReason());
            return 0;
        }
        v->resize(w,h,sx,sy);
        if (backdrop && !v->background) {
            v->background = std::make_shared<Image>();
            v->background->create(v->d,w,h,true);
        }
        v->gpu->output(backdrop ? v->background->draw.Get() : v->view.Get(),config->mode == 2 && config->limit != 0);
        // A picture that is shown later has its own time. A window draws for the present, after its wait above.
        if (now <= 0) now = seconds();
        bool drawn = config->mode == 2 ? v->scene->render(stereo,w,h,44100,now,Pace{effect})
                                       : v->scene->classic(stereo,w,h,44100,now,*config);
        if (!drawn) {
            v->overBudget = true;
            v->activation = 0;
            v->message = "Preset exceeded the rendering budget.";
            return -2;
        }
        if (backdrop) v->gpu->backdrop(v->background,v->view.Get());
        if (capture) v->capture(capture);
        if (v->chain) check(v->chain->Present(1,0));
        return 1 + std::exchange(v->activation,0);
    } catch (const std::exception& e) { v->message = e.what(); return -1; }
}
