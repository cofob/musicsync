// Every product and sum of the engine rounds by itself, as in the original.
#pragma clang fp contract(off)
#include "Context.hpp"
#include "MilkDropMetal.h"
#include "../GLES.hpp"
#import <ImageIO/ImageIO.h>

using namespace milk;

namespace {
void report(const char* what, const std::exception& error) { NSLog(@"MilkDrop %s: %s", what, error.what()); }

/// The functions of this thread draw in `context` with the arithmetic of `profile`.
void enter(metal::Context& context, int32_t profile) {
    context.use();
    gles::fixed::use(profile == MDM_EXACT);
    gles::fixed::keepsOrder() = profile != MDM_FAST;
    gles::fixed::farCorners = metal::Context::setFar;
    context.setExact(profile != MDM_FAST);
}

/// The pixels of an image file as they are, without a change of colors.
gles::ImagePtr load(const fs::path& path) { @autoreleasepool {
    NSURL* url = [NSURL fileURLWithPath:@(path.c_str())];
    CGImageSourceRef source = CGImageSourceCreateWithURL((__bridge CFURLRef)url, nullptr);
    if (!source) return nullptr;
    CGImageRef picture = CGImageSourceCreateImageAtIndex(source, 0, nullptr);
    CFRelease(source);
    if (!picture) return nullptr;
    const size_t w = CGImageGetWidth(picture), h = CGImageGetHeight(picture);
    std::vector<uint8_t> pixels(w * h * 4);
    CGColorSpaceRef colors = CGImageGetColorSpace(picture);
    const bool isColor = colors && CGColorSpaceGetModel(colors) == kCGColorSpaceModelRGB && CGColorSpaceSupportsOutput(colors);
    CGColorSpaceRef own = isColor ? CGColorSpaceRetain(colors) : CGColorSpaceCreateDeviceRGB();
    CGContextRef canvas = CGBitmapContextCreate(pixels.data(), w, h, 8, w * 4, own, uint32_t(kCGImageAlphaPremultipliedLast));
    CGColorSpaceRelease(own);
    if (canvas) {
        CGContextSetBlendMode(canvas, kCGBlendModeCopy);
        CGContextDrawImage(canvas, CGRectMake(0, 0, CGFloat(w), CGFloat(h)), picture);
        CGContextRelease(canvas);
    }
    CGImageRelease(picture);
    if (!canvas) return nullptr;
    for (size_t i = 0; i < pixels.size(); i += 4) if (const int a = pixels[i + 3]; a && a < 255)
        for (size_t c = 0; c < 3; ++c) pixels[i + c] = uint8_t(std::min(255, (pixels[i + c] * 255 + a / 2) / a));
    auto image = std::make_shared<gles::Image>();
    image->initialize(int(w), int(h), pixels.data());
    return image;
} }

/// The queue of the contexts that only compile.
id<MTLCommandQueue> worker(id<MTLDevice> device) {
    static std::mutex lock;
    static NSMutableDictionary<NSNumber*, id<MTLCommandQueue>>* queues = [NSMutableDictionary new];
    std::lock_guard guard(lock);
    id<MTLCommandQueue> known = queues[@(device.registryID)];
    if (!known) queues[@(device.registryID)] = known = [device newCommandQueue];
    return known;
}
}

struct MDMPreset {
    metal::Context context;
    int32_t profile;
    std::unique_ptr<gles::Compiled> preset;
    std::string names[2];
    explicit MDMPreset(id<MTLDevice> device, int32_t kind) : context(worker(device)), profile(kind & ~MDM_TEXTS) {}
    ~MDMPreset() {
        if (!preset) return;
        enter(context, profile);
        preset.reset();
    }
};

struct MDMRenderer {
    metal::Context context;
    int32_t profile;
    // Made in the context.
    struct Engine {
        gles::GPU gpu;
        gles::Engine scene{gpu};
    };
    std::unique_ptr<Engine> engine;
    Dimensions window{};
    explicit MDMRenderer(id<MTLCommandQueue> queue, int32_t kind) : context(queue), profile(kind) {}
    ~MDMRenderer() {
        enter(context, profile);
        engine.reset();
        context.flush();
    }
    template<class Fn> int32_t run(const char* what, Fn&& body) {
        enter(context, profile);
        @autoreleasepool {
            try { return body(); }
            catch (const std::exception& error) { report(what, error); }
        }
        return 0;
    }
};

MDMPreset* mdm_compile(void* device, const uint8_t* bytes, int32_t length, int32_t profile, const char* folders, uint32_t reference) { @autoreleasepool {
    auto result = std::make_unique<MDMPreset>((__bridge id<MTLDevice>)device, profile);
    enter(result->context, result->profile);
    result->context.setTextsOnly(profile & MDM_TEXTS);
    try {
        auto preset = std::make_unique<gles::Compiled>(load);
        auto& directories = preset->shaders.directories;
        directories.referenceMode = reference != 0;
        if (reference) directories.referenceSeed = reference;
        const std::string all = folders;
        for (size_t at = 0; at < all.size();) {
            const size_t end = std::min(all.find('\n', at), all.size());
            if (end > at) directories.add(fs::path(all.substr(at, end - at)));
            at = end + 1;
        }
        preset->start(bytes, size_t(length), MD_GLES);
        if (!preset->finish()) return nullptr;
        for (int stage = 0; stage < 2; ++stage) {
            const auto& shaders = preset->shaders;
            using Kind = gles::Programs::Kind;
            const GLuint id = shaders.kinds[stage] == Kind::projectm ? shaders.layers.stages[stage].id
                : shaders.kinds[stage] == Kind::butterchurn ? shaders.churn.stages[stage].id : shaders.passes[stage].id;
            if (id) result->names[stage] = metal::Context::fragment(id);
        }
        // Another context draws with it.
        glFinish();
        result->preset = std::move(preset);
        return result.release();
    } catch (const std::exception& error) { report("preset", error); }
    return nullptr;
} }
void mdm_preset_free(MDMPreset* preset) { @autoreleasepool { delete preset; } }
const char* mdm_preset_log(const MDMPreset* preset) { return preset->preset->shaders.log.c_str(); }
void* mdm_preset_data(const MDMPreset* preset) { return preset->preset->data.get(); }
const char* mdm_preset_name(const MDMPreset* preset, int32_t stage) { return preset->names[stage & 1].c_str(); }
void mdm_libraries(const char* compiled, const char* texts) { metal::Context::setLibraries(compiled, texts); }

MDMRenderer* mdm_create(void* queue, int32_t profile, uint32_t seed) { @autoreleasepool {
    auto result = std::make_unique<MDMRenderer>((__bridge id<MTLCommandQueue>)queue, profile);
    gles::GPU::mixes = true;
    const bool made = result->run("renderer", [&] {
        result->engine = std::make_unique<MDMRenderer::Engine>();
        result->engine->gpu.initialize();
        result->engine->scene.initialize(seed, 65536);
        result->context.flush();
        return 1;
    });
    return made ? result.release() : nullptr;
} }
void mdm_destroy(MDMRenderer* renderer) { @autoreleasepool { delete renderer; } }
void mdm_reference(MDMRenderer* renderer, int32_t width, int32_t height, double fps) { renderer->engine->scene.referenceSetup(width, height, fps); }

int32_t mdm_show(MDMRenderer* renderer, MDMPreset* preset, double blend) {
    const std::unique_ptr<MDMPreset> own(preset);
    return renderer->run("show", [&] { return renderer->engine->scene.show(std::move(own->preset), blend); });
}

int32_t mdm_render(MDMRenderer* renderer, void* texture, void* buffer, const float* stereo2048, int32_t width, int32_t height,
                   double sampleRate, double now, double effectRate) {
    id<MTLTexture> screen = (__bridge id<MTLTexture>)texture;
    auto& [gpu, scene] = *renderer->engine;
    renderer->context.use();
    renderer->context.setScreen(screen);
    renderer->context.begin((__bridge id<MTLCommandBuffer>)buffer);
    const int32_t drawn = renderer->run("frame", [&] {
        const Dimensions size{int(screen.width), int(screen.height)};
        if (size.w != renderer->window.w || size.h != renderer->window.h) scene.forget();
        renderer->window = size;
        const bool same = size.w == width && size.h == height;
        gpu.setWindow(same ? 0 : size.w, same ? 0 : size.h);
        return scene.render(stereo2048, width, height, sampleRate, now, Pace{effectRate, 4}) ? 1 : 0;
    });
    if (!drawn) {
        glBindFramebuffer(GL_FRAMEBUFFER, 0);
        glClearColor(0, 0, 0, 1);
        glClear(GL_COLOR_BUFFER_BIT);
    }
    @autoreleasepool { renderer->context.end(); }
    renderer->context.setScreen(nil);
    return drawn;
}
void mdm_limit(MDMRenderer* renderer, int32_t on) {
    renderer->run("limit", [&] { renderer->engine->gpu.limitBrightness(on != 0); return 1; });
}
void mdm_title(MDMRenderer* renderer, const uint8_t* rgba, int32_t width, int32_t height, double seconds) {
    renderer->run("title", [&] { renderer->engine->scene.title(rgba, width, height, seconds); return 1; });
}
