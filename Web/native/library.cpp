// The C interface of the web library: the engine and the OpenGL ES renderer of the apps in one WebAssembly module. The module calls
// the OpenGL ES functions of its host, and src/gl.ts gives it those of WebGL 2.
#include "GLES.hpp"

#define EXPORT(name) extern "C" __attribute__((export_name(#name)))

namespace {
using namespace milk;

extern "C" {
/// The pixels of an image that a shader names, from `md_web_alloc`, or null when the host does not have it (yet).
__attribute__((import_name("md_host_image"))) uint8_t* md_host_image(const char* name, int32_t length, int32_t* width, int32_t* height);
}

struct Web {
    gles::GPU gpu;
    gles::Engine scene{gpu};
    std::unique_ptr<gles::Compiled> next;
    Textures images;
    std::string log;
    int32_t missing = 0;
    // The images stay for the next preset with them.
    std::map<fs::path, std::weak_ptr<gles::Image>> uploaded;

    gles::ImagePtr image(const fs::path& path) {
        auto& known = uploaded[path];
        if (auto image = known.lock()) return image;
        const std::string name = path.string();
        int32_t width = 0, height = 0;
        std::unique_ptr<uint8_t, decltype(&std::free)> pixels(md_host_image(name.data(), int32_t(name.size()), &width, &height), std::free);
        if (!pixels || width < 1 || height < 1) {
            ++missing;
            return nullptr;
        }
        auto image = std::make_shared<gles::Image>();
        image->initialize(width, height, pixels.get());
        known = image;
        return image;
    }
};
}

EXPORT(md_web_alloc) void* md_web_alloc(int32_t size) { return std::malloc(size_t(size)); }
EXPORT(md_web_free) void md_web_free(void* memory) { std::free(memory); }

/// The bytes stay in use.
EXPORT(md_web_original_shaders) int32_t md_web_original_shaders(const uint8_t* bytes, int32_t length) { return md_original_shaders(bytes, length); }

/// `seed` 0: random. `profile` 0: the compiler of the browser may change the order of the operations. 1: it may not. 2: the shaders
/// calculate the picture of the original on any GPU, which is slow.
EXPORT(md_web_create) Web* md_web_create(uint32_t seed, int32_t profile) {
    gles::fixed::use(profile == 2);
    gles::fixed::keepsOrder() = profile > 0;
    gles::GPU::mixes = true;
    auto* web = new Web;
    web->gpu.initialize();
    web->scene.initialize(seed, 65536);
    return web;
}
EXPORT(md_web_destroy) void md_web_destroy(Web* web) { delete web; }

/// The engine whose pictures the next presets give. 0: MilkDrop, 1: projectM, 2: butterchurn.
EXPORT(md_web_mode) void md_web_mode(int32_t mode) { md_set_compat(mode); }

/// See `Scene::referenceSetup`.
EXPORT(md_web_reference) void md_web_reference(Web* web, int32_t width, int32_t height, double fps) {
    web->images.referenceMode = true;
    web->scene.referenceSetup(width, height, fps);
}

/// An image that `md_host_image` can give, by the name of its file.
EXPORT(md_web_image) void md_web_image(Web* web, const char* name, int32_t length) {
    const std::string text(name, size_t(length));
    web->images.add(fs::path(text).stem().string(), text);
}

/// Starts to compile the bytes of a .milk file. Returns how many images it wants from a host that does not have them yet, and then
/// nothing compiles: give the host those of `md_host_image` and call with `again`, which keeps the random images.
EXPORT(md_web_load) int32_t md_web_load(Web* web, const uint8_t* bytes, int32_t length, int32_t again) {
    if (!again || !web->next) {
        web->next = std::make_unique<gles::Compiled>([web](const fs::path& path) { return web->image(path); });
        web->next->shaders.directories = web->images;
    }
    auto& preset = *web->next;
    web->missing = 0;
    preset.shaders.asking = true;
    preset.start(bytes, size_t(length), MD_GLES);
    if (web->missing) return web->missing;
    preset.shaders.begin();
    return 0;
}

/// Whether `md_web_show` does not wait for the compiler.
EXPORT(md_web_ready) int32_t md_web_ready(Web* web) {
    if (!web->next) return 1;
    const auto& shaders = web->next->shaders;
    for (const GLuint id : {shaders.passes[0].id, shaders.passes[1].id, shaders.layers.stages[0].id, shaders.layers.stages[1].id,
                            shaders.churn.stages[0].id, shaders.churn.stages[1].id})
        if (id && !gles::programs::ready(id)) return 0;
    return 1;
}

/// Shows the loaded preset. 0: it has an error, 2: one of its shaders does not compile, and a plain one takes its place.
EXPORT(md_web_show) int32_t md_web_show(Web* web, double blend) {
    auto next = std::move(web->next);
    if (!next) return 0;
    const bool made = next->finish();
    web->log = next->shaders.log;
    return made ? web->scene.show(std::move(next), blend) : 0;
}

/// Why a shader did not compile.
EXPORT(md_web_log) const char* md_web_log(Web* web) { return web->log.c_str(); }

EXPORT(md_web_limit) void md_web_limit(Web* web, int32_t on) { web->gpu.limitBrightness(on != 0); }

/// Draws on the canvas, from the last 2048 pairs of samples. `effectRate`: the steps of the effect in a second, or 0 for one in
/// each picture. Returns 0 without a preset.
EXPORT(md_web_render) int32_t md_web_render(Web* web, const float* stereo, int32_t width, int32_t height, double rate, double now, double effectRate) {
    return web->scene.render(stereo, width, height, rate, now, Pace{effectRate, 4});
}

/// Draws the last picture again. Returns 0 without one.
EXPORT(md_web_repeat) int32_t md_web_repeat(Web* web) { return web->gpu.repeat(); }

/// One step from 1024 pairs, as the tests of the other renderers draw it.
EXPORT(md_web_step) int32_t md_web_step(Web* web, const float* stereo, int32_t width, int32_t height, double rate, double now) {
    return web->scene.render(stereo, width, height, rate, now);
}

/// The picture that the next frame warps, with the top row first. Returns 0 when there is none or it has another size.
EXPORT(md_web_feedback) int32_t md_web_feedback(Web* web, uint8_t* rgba, int32_t width, int32_t height) {
    const auto* image = web->gpu.feedback();
    if (!image || !image->fbo || image->width != width || image->height != height) return 0;
    glBindFramebuffer(GL_FRAMEBUFFER, image->fbo);
    glReadPixels(0, 0, width, height, GL_RGBA, GL_UNSIGNED_BYTE, rgba);
    glBindFramebuffer(GL_FRAMEBUFFER, 0);
    return 1;
}

/// Shows a picture with a caption: white, with its shape in the alpha.
EXPORT(md_web_title) void md_web_title(Web* web, const uint8_t* rgba, int32_t width, int32_t height, double seconds) {
    web->scene.title(rgba, width, height, seconds);
}
