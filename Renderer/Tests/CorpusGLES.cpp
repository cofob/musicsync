// Standalone, fault-isolated capture for the same GLES scene used on Android.
// Build with stb_image.h (for example from the pinned projectM dependency).
#define MILKDROP_CAPTURE_TELEMETRY
#ifdef _WIN32
#include <string>
#include "WindowsGLES.hpp"
#endif
#ifdef __APPLE__
#include "Metal/Context.hpp"
#endif
#include "GLES.hpp"
#include "CorpusCapture.hpp"
#if !defined(_WIN32) && !defined(__APPLE__)
#include <EGL/egl.h>
#endif
#define STB_IMAGE_IMPLEMENTATION
#define STBI_NO_PKM
#include <stb_image.h>

#ifdef _WIN32
using milk::windows::Context;
#elif defined(__APPLE__)
namespace {
/// Draws into a texture in place of a window.
struct Context : milk::metal::Context {
    Context(int width, int height) : milk::metal::Context([MTLCreateSystemDefaultDevice() newCommandQueue]) {
        use();
        setExact(milk::gles::fixed::enabled() || !std::getenv("MILKDROP_FAST"));
        milk::gles::fixed::farCorners = setFar;
        MTLTextureDescriptor* d = [MTLTextureDescriptor texture2DDescriptorWithPixelFormat:MTLPixelFormatRGBA8Unorm width:NSUInteger(width) height:NSUInteger(height) mipmapped:NO];
        d.usage = MTLTextureUsageRenderTarget | MTLTextureUsageShaderRead;
        d.storageMode = MTLStorageModePrivate;
        setScreen([MTLCreateSystemDefaultDevice() newTextureWithDescriptor:d]);
    }
};
}
#else
namespace {
using namespace milk;
struct Context {
    EGLDisplay display = EGL_NO_DISPLAY;
    EGLSurface surface = EGL_NO_SURFACE;
    EGLContext context = EGL_NO_CONTEXT;
    Context(int width, int height) {
        display = eglGetDisplay(EGL_DEFAULT_DISPLAY);
        EGLConfig configs[128];
        EGLint count;
        const EGLint attr[] = {EGL_SURFACE_TYPE,EGL_PBUFFER_BIT,EGL_RENDERABLE_TYPE,EGL_OPENGL_ES3_BIT,
                               EGL_RED_SIZE,8,EGL_GREEN_SIZE,8,EGL_BLUE_SIZE,8,EGL_NONE};
        const EGLint size[] = {EGL_WIDTH,width,EGL_HEIGHT,height,EGL_NONE};
        const EGLint version[] = {EGL_CONTEXT_CLIENT_VERSION,3,EGL_NONE};
        if (!eglInitialize(display,nullptr,nullptr) || !eglChooseConfig(display,attr,configs,128,&count) || !count)
            throw std::runtime_error("Cannot initialize EGL");
        // EGL lists the configurations with more bits first. A copy to 10 bits and back changes the picture by one step.
        EGLConfig config = configs[0];
        for (EGLint i = 0, bits = 0; i < count; ++i)
            if (eglGetConfigAttrib(display,configs[i],EGL_RED_SIZE,&bits) && bits == 8) { config = configs[i]; break; }
        surface = eglCreatePbufferSurface(display,config,size);
        context = eglCreateContext(display,config,EGL_NO_CONTEXT,version);
        if (!eglMakeCurrent(display,surface,surface,context)) throw std::runtime_error("Cannot make GLES context current");
    }
    ~Context() {
        eglMakeCurrent(display,EGL_NO_SURFACE,EGL_NO_SURFACE,EGL_NO_CONTEXT);
        eglDestroySurface(display,surface);
        eglDestroyContext(display,context);
        eglTerminate(display);
    }
};
}
#endif

int main(int argc, char** argv) try {
    using namespace milk;
    corpus::Input input(argc,argv);
    const corpus::Bench size;
    Context context(size.width,size.height);
    std::cout << glGetString(GL_RENDERER) << ' ' << glGetString(GL_VERSION) << '\n';
#ifndef __APPLE__
    if (const char* folder = std::getenv("MILKDROP_PROGRAMS")) gles::programs::use(folder);
#endif
    gles::GPU gpu;
    gpu.initialize();
    gles::Engine engine(gpu);
    engine.initialize(input.seed,32768);
    engine.referenceSetup(size.width,size.height,60);
    std::ofstream telemetry(input.out / "telemetry.tsv");
    corpus::telemetryHeader(telemetry);
    if (!size) engine.captureUniforms = &telemetry;
    auto load = [](const fs::path& path) -> gles::ImagePtr {
        int w,h,n;
        std::unique_ptr<unsigned char, decltype(&stbi_image_free)> pixels(stbi_load(path.string().c_str(),&w,&h,&n,4),stbi_image_free);
        if (!pixels) throw std::runtime_error("Cannot decode texture: "+path.string());
        auto image = std::make_shared<gles::Image>();
        image->initialize(w,h,pixels.get());
        return image;
    };
    auto show = [&](const fs::path& path,double blend) {
        auto preset = std::make_unique<gles::Compiled>(load);
        for (auto& dir : input.textures) preset->shaders.directories.add(dir);
        preset->shaders.directories.referenceMode = true;
        preset->shaders.directories.referenceSeed = input.seed;
        bool loaded = preset->load(path,MD_GLES);
        if (!preset->shaders.log.empty()) std::cerr << preset->shaders.log << '\n';
        if (!loaded) throw std::runtime_error("Cannot compile preset");
        int status = engine.show(std::move(preset),blend);
        if (status != 1 && !(status == 2 && corpus::allowsFallback())) throw std::runtime_error(status == 2 ? "Shader fallback" : "Cannot show preset");
    };
    gpu.limitBrightness(false);
    if (size) {
        corpus::bench(input,size,[&]{ show(input.preset,0); },[&](const float* pcm,double now) {
            if (!engine.render(pcm,size.width,size.height,44100,now)) throw std::runtime_error("Render failed");
        },[]{ glFinish(); });
        if (glGetError() != GL_NO_ERROR) throw std::runtime_error("GLES error");
        return 0;
    }
    show(input.previous.empty() ? input.preset : input.previous,0);
    int frame = 0;
    corpus::capture(input,[&](const float* pcm,double now) {
        if (frame == input.lead && !input.previous.empty()) show(input.preset,input.blend);
        if (frame == input.lead + input.gap && !input.next.empty()) show(input.next,input.blend);
        ++frame;
        if (!engine.render(pcm,size.width,size.height,44100,now)) throw std::runtime_error("Render failed");
        glFinish();
        if (glGetError() != GL_NO_ERROR) throw std::runtime_error("GLES error");
    },[&] {
        corpus::Pixels pixels(size.width*size.height*4);
        glReadPixels(0,0,size.width,size.height,GL_RGBA,GL_UNSIGNED_BYTE,pixels.data());
        if (glGetError() != GL_NO_ERROR) throw std::runtime_error("Readback failed");
        for (int y=0;y<size.height/2;++y)
            std::swap_ranges(pixels.begin()+y*size.width*4,pixels.begin()+(y+1)*size.width*4,pixels.begin()+(size.height-1-y)*size.width*4);
        return pixels;
    });
    return 0;
} catch (const std::exception& e) {
    std::cerr << e.what() << '\n';
    return 1;
}
