// EGL headless validation of the Android backend, including an actual
// fragment shader that places known colours at all four corners.
#include "EGLCompiler.hpp"
#include <thread>
#include "Scenes.hpp"
#include <EGL/egl.h>
#include <cmath>
#include <iostream>

namespace {
void require(bool condition, const char* message) {
    if (!condition) throw std::runtime_error(message);
}

struct Context {
    EGLDisplay display = EGL_NO_DISPLAY;
    EGLSurface surface = EGL_NO_SURFACE;
    EGLContext context = EGL_NO_CONTEXT;
    Context() {
        display = eglGetDisplay(EGL_DEFAULT_DISPLAY);
        require(eglInitialize(display, nullptr, nullptr), "Could not initialize EGL");
        EGLint attributes[] = { EGL_SURFACE_TYPE, EGL_PBUFFER_BIT, EGL_RENDERABLE_TYPE, EGL_OPENGL_ES3_BIT,
                                EGL_RED_SIZE, 8, EGL_GREEN_SIZE, 8, EGL_BLUE_SIZE, 8, EGL_NONE };
        EGLConfig config;
        EGLint count;
        require(eglChooseConfig(display, attributes, &config, 1, &count) && count, "Missing ES3 framebuffer");
        EGLint size[] = {EGL_WIDTH, 1366, EGL_HEIGHT, 768, EGL_NONE};
        surface = eglCreatePbufferSurface(display, config, size);
        EGLint version[] = {EGL_CONTEXT_CLIENT_VERSION, 3, EGL_NONE};
        context = eglCreateContext(display, config, EGL_NO_CONTEXT, version);
        require(eglMakeCurrent(display, surface, surface, context), "Could not make EGL current");
    }
    ~Context() {
        eglMakeCurrent(display, EGL_NO_SURFACE, EGL_NO_SURFACE, EGL_NO_CONTEXT);
        eglDestroySurface(display, surface);
        eglDestroyContext(display, context);
        eglTerminate(display);
    }
};
}

int main(int argc, char** argv) try {
    using namespace milk;
    Context context;
    std::cout << glGetString(GL_RENDERER) << " · " << glGetString(GL_VERSION) << std::endl;
    gles::GPU gpu;
    gpu.initialize();
    gles::Engine engine(gpu);
    engine.initialize(123, 8192);
    gles::Compiler compiler;
    auto load = [&](const fs::path& path, double blend) {
        auto deadline = seconds()+15;
        int result = compiler.poll(engine,path,blend,{},{});
        while (!result && seconds() < deadline) {
            std::this_thread::sleep_for(std::chrono::microseconds(250));
            result = compiler.poll(engine,path,blend,{},{});
        }
        if (!compiler.log.empty()) std::cerr << path << " · " << compiler.log << '\n';
        require(result > 0, "Could not compile MilkDrop shader");
        return result;
    };
    float audio[2048]{};
    int frame = 0;
    auto draw = [&](int width, int height) {
        for (int i = 0; i < 2048; ++i) audio[i] = .42f * std::sin(i * .05f + frame * .6f + (i % 2));
        require(engine.render(audio, width, height, 48000, ++frame / 60.), "Render failed");
        require(glGetError() == GL_NO_ERROR, "GLES state error");
    };
    require(load("Renderer/Tests/Corners.milk", 0) == 1, "Missing reference preset");
    for (auto [w, h] : std::array<Dimensions,7>{{{426,240}, {1366,768}, {360,360}, {240,626}, {870,366}, {1280,510}, {715,461}}}) {
        draw(w, h);
        for (int x : {2, w - 3}) for (int y : {2, h - 3}) {
            uint8_t c[4]{};
            glReadPixels(x, y, 1, 1, GL_RGBA, GL_UNSIGNED_BYTE, c);
            require((x < w/2 ? c[0] < 8 : c[0] > 247) &&
                    (y < h/2 ? c[1] > 247 : c[1] < 8) &&
                    std::abs(int(c[2])-127) < 3, "Missing or misoriented corner after resizing");
        }
    }
    std::cout << "All four corners correct after 7 aspect/size changes" << std::endl;
    auto validate = [&](bool fast) {
        gpu.fastFeedback = fast;
        tests::scenes(engine,frame,load,[&](bool limit) { gpu.limitBrightness(limit); },[&] {
            tests::Frame data(tests::W*tests::H*4);
            glReadPixels(0,0,tests::W,tests::H,GL_RGBA,GL_UNSIGNED_BYTE,data.data());
            require(glGetError() == GL_NO_ERROR,"Failed GLES readback");
            for (int y=0;y<tests::H/2;y++)
                for (int i=0;i<tests::W*4;i++)
                    std::swap(data[y*tests::W*4+i],data[(tests::H-1-y)*tests::W*4+i]);
            return data;
        });
    };
    validate(true);
    validate(false);
    std::vector<fs::path> paths;
    for (auto& f : fs::directory_iterator("Sources/MilkDropKit/Resources/Presets"))
        if (f.path().extension() == ".milk") paths.push_back(f.path());
    std::sort(paths.begin(), paths.end());
    int total = 0, failed = 0;
    for (const auto& file : paths) {
        if (argc > 1 && total >= std::atoi(argv[1])) break;
        try {
            require(load(file, total % 10 == 0 ? .1 : 0) == 1, "Shader fallback");
            gpu.limitBrightness((total/8)%2 != 0);
            draw(320, 180);
            if (total % 10 == 0) draw(320, 180);
        } catch (const std::exception& e) {
            std::cerr << file << " " << e.what() << '\n';
            ++failed;
        }
        ++total;
    }
    if (compiler.asynchronous() && paths.size() > 2) {
        require(compiler.poll(engine,paths[0],0,{},{}) == 0,"Compiler blocked the drawing context");
        draw(320,180);
        gpu.limitBrightness(false);
        require(load("Renderer/Tests/Corners.milk",0) == 1,"Superseded preset request");
        draw(320,180);
        uint8_t c[4]{};
        glReadPixels(2,2,1,1,GL_RGBA,GL_UNSIGNED_BYTE,c);
        if (c[0] >= 8 || c[1] <= 247 || std::abs(int(c[2])-127) >= 3)
            throw std::runtime_error("Expected the latest preset at bottom left, got RGB " +
                std::to_string(c[0])+","+std::to_string(c[1])+","+std::to_string(c[2]));
        std::cout << "Shared EGL worker, continuous draw and latest request passed" << std::endl;
    } else std::cout << "Using single-context compiler fallback" << std::endl;
    std::cout << total << " presets, " << failed << " failed, " << frame << " frames" << std::endl;
    return total && !failed ? 0 : 1;
} catch (const std::exception& e) {
    std::cerr << e.what() << "\n";
    return 2;
}
