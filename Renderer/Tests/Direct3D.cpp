// Offscreen Direct3D 11 hardware test. Run from the repository root.
#include "Direct3D.hpp"
#include "Scenes.hpp"
#include <iostream>

static void require(bool condition, const char* message) {
    if (!condition) throw std::runtime_error(message);
}

int main(int argc, char** argv) try {
    using namespace milk;
    using namespace milk::d3d;
    check(CoInitializeEx(nullptr,COINIT_MULTITHREADED));
    Device d;
    d.create();
    std::wcout << d.adapter().Description << std::endl;
    GPU gpu(d);
    gpu.initialize();
    Engine engine(gpu);
    engine.initialize(123,32768);
    Textures assets;
    assets.add("Sources/MilkDropKit/Resources/Textures");
    auto load = [&](const fs::path& path, double blend) {
        auto prepared = std::make_unique<Compiled>(d.device.Get());
        prepared->shaders.directories = assets;
        bool ok = prepared->load(path,MD_D3D);
        if (!prepared->shaders.log.empty())
            std::cerr << path << " " << prepared->shaders.log << '\n';
        require(ok,"Could not compile MilkDrop shader");
        prepared->shaders.upload(d);
        return engine.show(std::move(prepared),blend);
    };
    float audio[2048]{};
    int frame = 0;
    ImagePtr surface;
    auto draw = [&](int width,int height) {
        if (!surface || surface->width != width || surface->height != height) {
            surface = std::make_shared<Image>();
            surface->create(d,width,height,false,nullptr,1,DXGI_FORMAT_B8G8R8A8_UNORM);
        }
        gpu.output(surface->draw.Get(), (frame/8)%2 != 0);
        for (int i = 0; i < 2048; ++i) audio[i] = .42f * std::sin(i * .05f + frame * .6f + (i % 2));
        require(engine.render(audio,width,height,48000,++frame / 60.),"Render failed");
        check(d.device->GetDeviceRemovedReason());
    };
    require(load("Renderer/Tests/Corners.milk",0) == 1,"Missing reference preset");
    for (auto [w,h] : std::array<Dimensions,7>{{{426,240}, {1366,768}, {360,360}, {240,626}, {870,366}, {3440,1440}, {715,461}}}) {
        draw(w,h);
        ComPtr<ID3D11Resource> target;
        surface->draw->GetResource(&target);
        ComPtr<ID3D11Texture2D> staging;
        D3D11_TEXTURE2D_DESC desc{};
        desc.Width=w; desc.Height=h;
        desc.ArraySize = desc.MipLevels = desc.SampleDesc.Count = 1;
        desc.Format=DXGI_FORMAT_B8G8R8A8_UNORM;
        desc.Usage=D3D11_USAGE_STAGING;
        desc.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
        check(d.device->CreateTexture2D(&desc,nullptr,&staging));
        d.context->CopyResource(staging.Get(),target.Get());
        D3D11_MAPPED_SUBRESOURCE mapped{};
        check(d.context->Map(staging.Get(),0,D3D11_MAP_READ,0,&mapped));
        for (int x : {2, w-3}) for (int y : {2, h-3}) {
            auto* c = static_cast<uint8_t*>(mapped.pData) + y*mapped.RowPitch + 4*x;
            require((x < w/2 ? c[2] < 8 : c[2] > 247) && (y < h/2 ? c[1] < 8 : c[1] > 247) &&
                    std::abs(int(c[0])-127) < 3, "Missing or misoriented corner after resizing");
        }
        d.context->Unmap(staging.Get(),0);
    }
    std::cout << "All four corners correct after 7 aspect/size changes" << std::endl;
    surface = std::make_shared<Image>();
    surface->create(d,tests::W,tests::H,false,nullptr,1,DXGI_FORMAT_B8G8R8A8_UNORM);
    tests::scenes(engine,frame,load,[&](bool limit) { gpu.output(surface->draw.Get(),limit); },[&] {
        ComPtr<ID3D11Resource> target;
        surface->draw->GetResource(&target);
        ComPtr<ID3D11Texture2D> staging;
        D3D11_TEXTURE2D_DESC desc{};
        desc.Width=tests::W; desc.Height=tests::H;
        desc.ArraySize = desc.MipLevels = desc.SampleDesc.Count = 1;
        desc.Format=DXGI_FORMAT_B8G8R8A8_UNORM;
        desc.Usage=D3D11_USAGE_STAGING;
        desc.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
        check(d.device->CreateTexture2D(&desc,nullptr,&staging));
        d.context->CopyResource(staging.Get(),target.Get());
        D3D11_MAPPED_SUBRESOURCE mapped{};
        check(d.context->Map(staging.Get(),0,D3D11_MAP_READ,0,&mapped));
        tests::Frame data(tests::W*tests::H*4);
        for (int y=0;y<tests::H;y++) {
            auto* p = static_cast<uint8_t*>(mapped.pData) + y*mapped.RowPitch;
            auto* row = data.data()+y*tests::W*4;
            std::memcpy(row,p,tests::W*4);
            for (int x=0;x<tests::W;x++) std::swap(row[4*x],row[4*x+2]);
        }
        d.context->Unmap(staging.Get(),0);
        return data;
    });
    std::vector<fs::path> paths;
    for (auto& f : fs::directory_iterator("Sources/MilkDropKit/Resources/Presets"))
        if (f.path().extension() == ".milk") paths.push_back(f.path());
    std::sort(paths.begin(), paths.end());
    int total = 0, failed = 0;
    for (const auto& file : paths) {
        if (argc > 1 && total >= std::atoi(argv[1])) break;
        try {
            require(load(file, total % 10 == 0 ? .1 : 0) == 1, "Shader fallback");
            draw(320, 180);
            if (total % 10 == 0) draw(320, 180);
        } catch (const std::exception& e) {
            std::cerr << file << " " << e.what() << '\n';
            ++failed;
        }
        ++total;
    }
    std::cout << total << " presets, " << failed << " failed, " << frame << " frames" << std::endl;
    return total && !failed ? 0 : 1;
} catch (const std::exception& e) {
    std::cerr << e.what() << "\n";
    return 2;
}
