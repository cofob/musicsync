// Offscreen Direct3D 11 hardware test. Run from the repository root.
#define MILKDROP_CAPTURE_TELEMETRY
#include "Direct3D.hpp"
#include "Scenes.hpp"
#include "CorpusCapture.hpp"
#include <iostream>

static void require(bool condition, const char* message) {
    if (!condition) throw std::runtime_error(message);
}

static int captureCorpus(int argc, wchar_t** argv) {
    using namespace milk;
    using namespace milk::d3d;
    corpus::Input input(argc,argv);
    const corpus::Bench size;
    Device d;
    d.create();
    std::wcout << d.adapter().Description << std::endl;
    GPU gpu(d);
    gpu.initialize();
    Engine engine(gpu);
    engine.initialize(input.seed,32768);
    engine.referenceSetup(size.width,size.height,60);
    std::ofstream telemetry(input.out / "telemetry.tsv");
    corpus::telemetryHeader(telemetry);
    if (!size) engine.captureUniforms = &telemetry;
    auto show = [&](const fs::path& preset,double blend) {
        auto prepared = std::make_unique<Compiled>(d.device.Get());
        for (auto& dir : input.textures) prepared->shaders.directories.add(dir);
        prepared->shaders.directories.referenceMode = true;
        prepared->shaders.directories.referenceSeed = input.seed;
        require(prepared->load(preset,MD_D3D),"Cannot compile preset");
        if (!prepared->shaders.log.empty()) std::cerr << prepared->shaders.log << '\n';
        prepared->shaders.upload(d);
        int status = engine.show(std::move(prepared),blend);
        require(status == 1 || (status == 2 && corpus::allowsFallback()),"Shader fallback or preset failed");
    };
    Image surface;
    surface.create(d,size.width,size.height,false,nullptr,1,DXGI_FORMAT_B8G8R8A8_UNORM);
    if (size) {
        ComPtr<ID3D11Query> done;
        const D3D11_QUERY_DESC event{D3D11_QUERY_EVENT,0};
        check(d.device->CreateQuery(&event,&done));
        corpus::bench(input,size,[&]{ show(input.preset,0); },[&](const float* pcm,double now) {
            gpu.output(surface.draw.Get(),false);
            require(engine.render(pcm,size.width,size.height,44100,now),"Render failed");
        },[&]{
            d.context->End(done.Get());
            d.context->Flush();
            while (d.context->GetData(done.Get(),nullptr,0,0) == S_FALSE) {}
        });
        return 0;
    }
    show(input.previous.empty() ? input.preset : input.previous,0);
    ComPtr<ID3D11Resource> target;
    surface.draw->GetResource(&target);
    ComPtr<ID3D11Texture2D> staging;
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width=size.width; desc.Height=size.height; desc.ArraySize=desc.MipLevels=1;
    desc.Format=DXGI_FORMAT_B8G8R8A8_UNORM;
    desc.Usage=D3D11_USAGE_STAGING; desc.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
    desc.SampleDesc.Count=1;
    check(d.device->CreateTexture2D(&desc,nullptr,&staging));
    corpus::Pixels pixels(size.width*size.height*4);
    int frame = 0;
    corpus::capture(input,[&](const float* pcm,double now) {
        if (frame == input.lead && !input.previous.empty()) show(input.preset,input.blend);
        if (frame == input.lead + input.gap && !input.next.empty()) show(input.next,input.blend);
        ++frame;
        gpu.output(surface.draw.Get(),false);
        require(engine.render(pcm,size.width,size.height,44100,now),"Render failed");
        d.context->CopyResource(staging.Get(),target.Get());
        D3D11_MAPPED_SUBRESOURCE mapped{};
        check(d.context->Map(staging.Get(),0,D3D11_MAP_READ,0,&mapped));
        for (int y=0;y<size.height;y++) {
            auto* row = pixels.data()+y*size.width*4;
            std::memcpy(row,static_cast<const uint8_t*>(mapped.pData)+y*mapped.RowPitch,size.width*4);
            for (int x=0;x<size.width;x++) std::swap(row[4*x],row[4*x+2]);
        }
        d.context->Unmap(staging.Get(),0);
        check(d.device->GetDeviceRemovedReason());
    },[&]{ return pixels; });
    return 0;
}

int wmain(int argc, wchar_t** argv) try {
    using namespace milk;
    using namespace milk::d3d;
    check(CoInitializeEx(nullptr,COINIT_MULTITHREADED));
    if (argc > 1 && std::wstring(argv[1]) == L"--capture") return captureCorpus(argc-1,argv+1);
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
    auto capture = [&] {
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
    };
    tests::scenes(engine,frame,load,[&](bool limit) { gpu.output(surface->draw.Get(),limit); },capture);
    std::vector<fs::path> paths;
    for (auto& f : fs::directory_iterator("Sources/MilkDropKit/Resources/Presets"))
        if (f.path().extension() == ".milk") paths.push_back(f.path());
    std::sort(paths.begin(), paths.end());
    // A 120 Hz display shows 60 steps per second: every other picture is the mean of its neighbors.
    require(load(paths.front(),0) == 1,"Missing preset for the step test");
    std::vector<float> stereo(4096);
    std::array<tests::Frame,3> shown;
    int mixtures = 0, moved = 0;
    for (int i = 0; i < 180; ++i) {
        for (int k = 0; k < 4096; ++k) stereo[k] = .4f * std::sin((i * 367 + k / 2) * .05f);
        gpu.output(surface->draw.Get(),false);
        require(engine.render(stereo.data(),tests::W,tests::H,44100,100 + i / 120.,Pace{60}),"Paced render failed");
        if (i < 140) continue;
        shown = {std::move(shown[1]),std::move(shown[2]),capture()};
        if (shown[0].empty()) continue;
        int most = 0, change = 0;
        for (size_t k = 0; k < shown[0].size(); ++k) {
            most = std::max(most,std::abs(shown[0][k] + shown[2][k] - 2 * shown[1][k]));
            change = std::max(change,std::abs(shown[0][k] - shown[2][k]));
        }
        mixtures += most <= 2;
        moved += change > 8;
    }
    require(mixtures >= 19 && mixtures < 38 && moved > 30,"Pictures between two steps are not their mean");
    std::cout << "120 Hz display with 60 steps passed" << std::endl;
    int total = 0, failed = 0;
    for (const auto& file : paths) {
        if (argc > 1 && total >= std::wcstol(argv[1],nullptr,10)) break;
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
