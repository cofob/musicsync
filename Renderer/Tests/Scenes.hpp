#pragma once
#include <cstdint>
#include <vector>
#include <iostream>
#include <cmath>
#include <fstream>
#include <cstdlib>

// Read back only test frames. Test work uses the same scene state, texture
// lifetime and shader code paths as the platform presentation adapters.
namespace milk::tests {
constexpr int W = 320, H = 180;
using Frame = std::vector<uint8_t>; // RGBA, top row first

inline void record(const std::string& name, const Frame& pixels) {
    const char* folder = std::getenv("MUSICSYNC_TEST_FRAMES");
    if (!folder) return;
    std::ofstream file(fs::path(folder)/(name+".rgba"),std::ios::binary);
    file.write(reinterpret_cast<const char*>(pixels.data()),pixels.size());
    if (!file) throw std::runtime_error("Can't save comparison frame");
}

template<class Engine,class Load,class Output,class Capture>
void scenes(Engine& scene, int& time, Load load, Output output, Capture capture) {
    float audio[4096]{};
    for (int i=0;i<2048;i++) {
        audio[2*i] = .45f * std::sin(i*.1f);
        audio[2*i+1] = .32f * std::cos(i*.13f);
    }
    auto check = [](bool condition,const char* message) {
        if (!condition) throw std::runtime_error(message);
    };
    auto draw = [&](bool limit) {
        output(limit);
        check(scene.render(audio+2048,W,H,48000,++time/60.),"Test scene render failed");
    };
    auto center = [](const Frame& data) -> int { return data[(W*H/2+W/2)*4]; };
    check(load("Renderer/Tests/Dark.milk",0) == 1,"Missing dark preset");
    draw(true);
    check(center(capture()) == 0,"First limited frame should be black");
    check(load("Renderer/Tests/Light.milk",0) == 1,"Missing light preset");
    draw(true);
    int value = center(capture());
    check(value >= 2 && value <= 5,"First limited frame changed too quickly");
    for (int i=0;i<29;i++) draw(true);
    value = center(capture());
    check(value >= 94 && value <= 110,"Limiter does not follow elapsed time");
    draw(false);
    check(center(capture()) >= 253,"Disabling brightness limiter failed");

    check(load("Renderer/Tests/Dark.milk",0) == 1,"Missing title background");
    draw(true);
    check(center(capture()) == 0,"Limiter retained stale history");
    // Only the upper left quarter is white, which shows a mirrored title.
    std::vector<uint8_t> title(64*32*4);
    for (int y=0;y<16;y++) std::fill_n(title.begin()+y*64*4,32*4,255);
    scene.title(title.data(),64,32,.5);
    for (int i=0;i<15;i++) draw(false);
    auto text = capture();
    int quarters[4]{};
    for (int i=0;i<W*H;i++) if (text[i*4]>100) ++quarters[(i%W >= W/2) + 2*(i/W >= H/2)];
    check(quarters[0]>100,"GPU title missing");
    check(quarters[0] > 20*(quarters[1]+quarters[2]+quarters[3]),"GPU title mirrored");
    record("title",text);
    scene.title(nullptr,0,0,0);
    draw(false);
    check(center(capture()) == 0,"Title failed to clear");

    for (int mode : {0,1}) {
        output(false);
        MDClassic params{mode,1,1,1,0,1.6f,1};
        for (int i=0;i<16;++i)
            check(scene.classic(audio,W,H,48000,++time/60.,params),"Classic render failed");
        auto picture = capture();
        int top = 0, bottom = 0;
        for (int i=0;i<W*H;i++)
            if (picture[i*4+1]>90 || picture[i*4]>90 || picture[i*4+2]>90)
                ++(i < W*H/2 ? top : bottom);
        check(bottom>120 && top>40,"Missing spectrum or scope channel");
        record(mode == 0 ? "spectrum" : "scope",picture);
    }
    std::cout << "Brightness, title, spectrum and stereo scope passed" << std::endl;

    // Asymmetric, multi-pass content distinguishes accidentally mirrored
    // feedback from a correctly oriented final composite.
    check(load("Renderer/Tests/Probe.milk",0) == 1,"Missing feedback probe");
    for (int i=0;i<32;++i) draw(false);
    auto probe = capture();
    record("probe",probe);
    auto pixel = [&](int x,int y,int c) { return int(probe[4*(y*W+x)+c]); };
    check(pixel(280,90,0)-pixel(40,90,0)>135,"Feedback horizontal axis");
    check(pixel(160,160,1)-pixel(160,20,1)>135,"Feedback vertical axis");
    // CustomShapes uses 1 - 2*y in GL clip space. The Metal geometry pass
    // negates that y before the comp pass samples row zero at the top.
    check(pixel(88,146,0)-pixel(88,34,0)>50,"Mirrored shape");

    // Both polar spaces use the original MilkDrop aspect adjustment. Warp
    // angles are signed and point up; composite angles wrap and point down.
    constexpr double pi = 3.14159265358979323846;
    for (bool warp : {true,false}) {
        check(load(warp ? "Renderer/Tests/PolarWarp.milk" : "Renderer/Tests/PolarComp.milk",0) == 1,
              "Missing polar coordinate probe");
        draw(false);
        auto picture = capture();
        for (int x : {W/4, W*3/4}) for (int y : {H/4, H*3/4}) {
            double px = (x+.5)/W*2-1;
            double py = ((y+.5)/H*2-1)*H/W;
            double radius = std::sqrt(px*px+py*py)/(warp ? std::sqrt(2.) : std::sqrt(1.+double(H)*H/(W*W)));
            double angle = std::atan2(warp ? -py : py,px)/(2*pi);
            if (warp) angle += .5;
            else if (angle < 0) angle += 1;
            size_t i = 4*(y*W+x);
            check(std::abs(picture[i]-255*radius)<3 && std::abs(picture[i+1]-255*angle)<3,
                  "Incorrect shader polar coordinates");
        }
        record(warp ? "polar-warp" : "polar-comp",picture);
    }
    // Run the same unmodified presets through both native backends.
    for (auto [file, name] : { std::pair{"Geiss - Myriad Spirals.milk","spirals"},
                               std::pair{"martin - crystal palace.milk","crystal"} }) {
        check(load(fs::path("Sources/MilkDropKit/Resources/Presets")/file,.35)==1,"Preset regression");
        for (int i=0;i<48;++i) {
            draw(false);
            if (i==10) record(std::string(name)+"-blend",capture());
        }
        record(name,capture());
    }
    std::cout << "Warp, blurs, geometry, noise and preset transitions passed" << std::endl;
}
}
