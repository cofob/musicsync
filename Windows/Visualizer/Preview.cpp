// Isolated device and immediate context for the preset browser and
// measurements. The player never waits for a preview draw or readback.
#include "Direct3D.hpp"
#include <mutex>

namespace {
using namespace milk;
using namespace milk::d3d;

struct Preview {
    Device device;
    std::unique_ptr<GPU> gpu;
    std::unique_ptr<Engine> validator;
    Textures assets;
    explicit Preview(const wchar_t* textures) {
        device.create();
        assets.add(textures);
        gpu = std::make_unique<GPU>(device);
        gpu->initialize();
    }

    int render(const fs::path& file, uint8_t* thumbnail, double* measurements) {
        const int w = measurements ? 320 : 960, h = measurements ? 180 : 540;
        const int frames = measurements ? 240 : 120;
        auto preset = std::make_unique<Compiled>(device.device.Get());
        preset->shaders.directories = assets;
        preset->shaders.directories.add(file.parent_path());
        preset->shaders.directories.add(file.parent_path()/L"Textures");
        if (!preset->load(file,MD_D3D)) return 0;
        if (!thumbnail && !measurements) {
            // Validate both shader passes and the equation programs. The
            // immutable noise and mesh buffers can serve the entire batch.
            if (!validator) {
                validator = std::make_unique<Engine>(*gpu);
                validator->initialize(123,32768);
            }
            return validator->show(std::move(preset),0);
        }
        preset->shaders.upload(device);
        Engine scene(*gpu);
        scene.initialize(123,32768);
        if (scene.show(std::move(preset),0) != 1) return false;
        Image screen;
        screen.create(device,w,h,false,nullptr,1,DXGI_FORMAT_B8G8R8A8_UNORM);
        gpu->resetFeedback();
        gpu->output(screen.draw.Get(),false);
        ComPtr<ID3D11Resource> target;
        screen.draw->GetResource(&target);
        D3D11_TEXTURE2D_DESC desc{};
        desc.Width=w; desc.Height=h;
        desc.ArraySize = desc.MipLevels = desc.SampleDesc.Count = 1;
        desc.Format=DXGI_FORMAT_B8G8R8A8_UNORM;
        desc.Usage=D3D11_USAGE_STAGING;
        desc.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
        // Triple buffer the smaller measurement images to overlap readback
        // with GPU work. A thumbnail only needs the last frame.
        auto discard = [](void* clip) { md_measure_end(clip,nullptr); };
        std::unique_ptr<void,decltype(discard)> clip(measurements ? md_measure_begin() : nullptr,discard);
        const int count = measurements ? 3 : 1;
        ComPtr<ID3D11Texture2D> staging[3];
        for (int i=0; i<count; i++)
            check(device.device->CreateTexture2D(&desc,nullptr,&staging[i]));
        auto read = [&](int i) {
            D3D11_MAPPED_SUBRESOURCE mapped{};
            auto* stage = staging[i%count].Get();
            check(device.context->Map(stage,0,D3D11_MAP_READ,0,&mapped));
            if (measurements) md_measure_add(clip.get(), static_cast<uint8_t*>(mapped.pData), mapped.RowPitch);
            else for (int y=0;y<h;y++)
                std::memcpy(thumbnail+w*4*y,static_cast<uint8_t*>(mapped.pData)+mapped.RowPitch*y,w*4);
            device.context->Unmap(stage,0);
        };
        float pcm[2048];
        for (int i=0;i<frames;i++) {
            md_demo_audio(i,pcm);
            if (!scene.render(pcm,w,h,44100,i/60.)) return false;
            if (measurements || i+1 == frames) {
                if (measurements && i >= count) read(i-count);
                device.context->CopyResource(staging[i%count].Get(),target.Get());
            }
        }
        for (int i=frames-count;i<frames;i++) read(i);
        return !measurements || md_measure_end(clip.release(),measurements) == 1;
    }
};
}

extern "C" __declspec(dllexport) void ms_shader_cache(const wchar_t* folder, const wchar_t* installed) noexcept {
    if (!folder) return;
    try { milk::d3d::cache::configure(folder,installed); } catch (...) {}
}

extern "C" __declspec(dllexport) uint64_t ms_shader_hits() noexcept {
    return milk::d3d::cache::hits.load(std::memory_order_relaxed);
}

// Passing neither output requests compilation and validation only.
extern "C" __declspec(dllexport) int ms_preview(const wchar_t* textures,const wchar_t* file,
                                               uint8_t* thumbnail,double* measurements) noexcept {
    if (!textures || !file || (thumbnail && measurements)) return -1;
    try {
        static std::mutex lock;
        static std::unique_ptr<Preview> provider;
        std::lock_guard guard(lock);
        if (!provider) provider = std::make_unique<Preview>(textures);
        try {
            return provider->render(file,thumbnail,measurements);
        } catch (...) {
            provider.reset();
            throw;
        }
    } catch (...) { return -1; }
}
