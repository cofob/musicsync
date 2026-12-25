// Renders a .milk preset with libprojectM 4 offscreen (CGL, OpenGL 4.1 core, FBO) at 256×192, with the audio of
// ParityTests.audio(f) on both channels, and writes the asked frames as <outdir>/<frame>.png (rows top first).
// Usage: projectm-render <preset.milk> <outdir> <frame,frame,...> [texture folder...]
// MILKDROP_PREVIOUS=<file>: this preset is on screen for the first MILKDROP_LEAD frames, then <preset.milk> replaces it within
// MILKDROP_BLEND seconds, 0 for at once. MILKDROP_NEXT=<file> follows after MILKDROP_GAP more frames.
// Build with scripts/projectm-reference.sh, which also patches projectM for fixed time steps and random values.
#ifdef __APPLE__
#include <CoreGraphics/CoreGraphics.h>
#include <ImageIO/ImageIO.h>
#include <OpenGL/OpenGL.h>
#include <OpenGL/gl3.h>
#else
#include <EGL/egl.h>
#include <GLES3/gl3.h>
#endif
#include <math.h>
#include <projectM-4/projectM.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

enum { W = 256, H = 192, SAMPLES = 1024 };
extern unsigned int projectm_reference_fbo;

static void failed(const char* file, const char* message, void* data) {
    fprintf(stderr, "%s\n", message);
    exit(2);
}

#ifdef __APPLE__
static int savePNG(const unsigned char* rgba, const char* path) {
    CFDataRef data = CFDataCreate(NULL, rgba, W * H * 4);
    CGDataProviderRef provider = CGDataProviderCreateWithCFData(data);
    CGColorSpaceRef space = CGColorSpaceCreateDeviceRGB();
    CGImageRef image = CGImageCreate(W, H, 8, 32, W * 4, space, (CGBitmapInfo)kCGImageAlphaNoneSkipLast, provider, NULL,
                                     false, kCGRenderingIntentDefault);
    CFURLRef url = CFURLCreateFromFileSystemRepresentation(NULL, (const UInt8*)path, (CFIndex)strlen(path), false);
    CGImageDestinationRef dest = CGImageDestinationCreateWithURL(url, CFSTR("public.png"), 1, NULL);
    int ok = dest != NULL;
    if (dest) {
        CGImageDestinationAddImage(dest, image, NULL);
        ok = CGImageDestinationFinalize(dest);
        CFRelease(dest);
    }
    CFRelease(url);
    CGImageRelease(image);
    CGColorSpaceRelease(space);
    CGDataProviderRelease(provider);
    CFRelease(data);
    return ok;
}
#endif

static int saveRGBA(const unsigned char* rgba, const char* path) {
    FILE* file = fopen(path, "wb");
    if (!file) return 0;
    int ok = fwrite(rgba, 1, W * H * 4, file) == W * H * 4;
    return fclose(file) == 0 && ok;
}

static double milliseconds(void) {
    struct timespec now;
    clock_gettime(CLOCK_MONOTONIC, &now);
    return 1000. * now.tv_sec + now.tv_nsec / 1e6;
}
static int number(const char* name, int otherwise) {
    const char* text = getenv(name);
    return text ? atoi(text) : otherwise;
}
static int compare(const void* a, const void* b) {
    double x = *(const double*)a, y = *(const double*)b;
    return x < y ? -1 : x > y;
}

// MILKDROP_BENCH=1920x1080x300, as `bench` in Renderer/Tests/CorpusCapture.hpp.
static int bench(projectm_handle pm, const char* preset, int count) {
    static double frames[4096], parts[4096];
    const int warmup = 60;
    const char* path = getenv("MILKDROP_AUDIO_U8");
    FILE* audio = path ? fopen(path, "rb") : NULL;
    if (!audio || count > 4096) return 4;
    glFinish();
    double start = milliseconds();
    projectm_load_preset_file(pm, preset, false);
    glFinish();
    double loaded = milliseconds() - start, first = 0, sum = 0;
    for (int f = 0; f < warmup + count; f++) {
        float pcm[735 * 2];
        for (int i = 0; i < 735; i++) {
            int b = fgetc(audio);
            if (b == EOF) { rewind(audio); b = fgetc(audio); }
            pcm[2 * i] = pcm[2 * i + 1] = (b - 128) / 128.f;
        }
        start = milliseconds();
        projectm_pcm_add_float(pm, pcm, 735, PROJECTM_STEREO);
        projectm_opengl_render_frame(pm);
        double submitted = milliseconds() - start;
        glFinish();
        double total = milliseconds() - start;
        if (!f) first = total;
        if (f >= warmup) { frames[f - warmup] = total; parts[f - warmup] = submitted; sum += total; }
    }
    qsort(frames, count, sizeof(double), compare);
    qsort(parts, count, sizeof(double), compare);
    printf("bench {\"load\": %.3f, \"first\": %.3f, \"median\": %.4f, \"p95\": %.4f, \"mean\": %.4f, \"submit\": %.4f}\n", loaded, first,
           frames[count / 2], frames[count * 95 / 100], sum / count, parts[count / 2]);
    return 0;
}

int main(int argc, char** argv) {
    if (argc < 4) {
        fprintf(stderr, "usage: %s <preset.milk> <outdir> <frame,frame,...> [texture folder...]\n", argv[0]);
        return 1;
    }
    int keep[1024], count = 0, last = 0;
    for (char* s = strtok(argv[3], ","); s && count < 1024; s = strtok(NULL, ",")) {
        keep[count] = atoi(s);
        if (keep[count] > last) last = keep[count];
        count++;
    }

    int width = W, height = H, measured = 0;
    if (getenv("MILKDROP_BENCH")) sscanf(getenv("MILKDROP_BENCH"), "%dx%dx%d", &width, &height, &measured);
#ifdef __APPLE__
    CGLPixelFormatAttribute attributes[] = {kCGLPFAOpenGLProfile, (CGLPixelFormatAttribute)kCGLOGLPVersion_GL4_Core,
                                            kCGLPFAAccelerated, kCGLPFAAllowOfflineRenderers, 0};
    CGLPixelFormatObj format;
    GLint formats;
    CGLContextObj context;
    if (CGLChoosePixelFormat(attributes, &format, &formats) || !format || CGLCreateContext(format, NULL, &context)) {
        fprintf(stderr, "no OpenGL 4.1 core context\n");
        return 3;
    }
    CGLSetCurrentContext(context);
#else
    EGLDisplay display = eglGetDisplay(EGL_DEFAULT_DISPLAY);
    EGLConfig config;
    EGLint configs;
    const EGLint attributes[] = {EGL_SURFACE_TYPE, EGL_PBUFFER_BIT, EGL_RENDERABLE_TYPE, EGL_OPENGL_ES3_BIT,
                                 EGL_RED_SIZE, 8, EGL_GREEN_SIZE, 8, EGL_BLUE_SIZE, 8, EGL_NONE};
    const EGLint dimensions[] = {EGL_WIDTH, width, EGL_HEIGHT, height, EGL_NONE};
    const EGLint version[] = {EGL_CONTEXT_CLIENT_VERSION, 3, EGL_NONE};
    if (!eglInitialize(display, NULL, NULL) || !eglChooseConfig(display, attributes, &config, 1, &configs) || !configs) return 3;
    EGLSurface surface = eglCreatePbufferSurface(display, config, dimensions);
    EGLContext context = eglCreateContext(display, config, EGL_NO_CONTEXT, version);
    if (!eglMakeCurrent(display, surface, surface, context)) return 3;
#endif
    GLuint fbo, color;
    glGenFramebuffers(1, &fbo);
    glBindFramebuffer(GL_FRAMEBUFFER, fbo);
    glGenRenderbuffers(1, &color);
    glBindRenderbuffer(GL_RENDERBUFFER, color);
    glRenderbufferStorage(GL_RENDERBUFFER, GL_RGBA8, width, height);
    glFramebufferRenderbuffer(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_RENDERBUFFER, color);
    if (glCheckFramebufferStatus(GL_FRAMEBUFFER) != GL_FRAMEBUFFER_COMPLETE) {
        fprintf(stderr, "framebuffer incomplete\n");
        return 3;
    }
    projectm_reference_fbo = fbo;

    projectm_handle pm = projectm_create();
    if (!pm) {
        fprintf(stderr, "projectm_create failed\n");
        return 3;
    }
    if (argc > 4) projectm_set_texture_search_paths(pm, (const char**)argv + 4, (size_t)(argc - 4));
    projectm_set_window_size(pm, width, height);
    projectm_set_mesh_size(pm, 48, 36);
    projectm_set_fps(pm, 60);
    projectm_set_preset_locked(pm, true);
    projectm_set_hard_cut_enabled(pm, false);
    projectm_set_preset_duration(pm, 1e6);
    projectm_set_easter_egg(pm, 0);  // else the duration, and with it the progress, is random
    projectm_set_preset_switch_failed_event_callback(pm, failed, NULL);
    srand(1);
    if (measured) return bench(pm, argv[1], measured);
    const char *presets[3], *previous = getenv("MILKDROP_PREVIOUS"), *next = getenv("MILKDROP_NEXT");
    int changes[3], shown = 0, all = 0;
    if (previous) presets[all] = previous, changes[all++] = 0;
    presets[all] = argv[1];
    changes[all++] = previous ? number("MILKDROP_LEAD", 120) : 0;
    if (next) presets[all] = next, changes[all] = changes[all - 1] + number("MILKDROP_GAP", 60), all++;
    double blend = getenv("MILKDROP_BLEND") ? atof(getenv("MILKDROP_BLEND")) : 0;
    projectm_set_soft_cut_duration(pm, blend);

    static float pcm[SAMPLES * 2];
    static unsigned char pixels[W * H * 4], rows[W * H * 4];
    char path[4096];
    const char* audioPath = getenv("MILKDROP_AUDIO_U8");
    FILE* audio = audioPath ? fopen(audioPath, "rb") : NULL;
    if (audioPath && !audio) return 4;
    for (int f = 0; f < last; f++) {
        for (; shown < all && changes[shown] == f; shown++) projectm_load_preset_file(pm, presets[shown], shown && blend > 0);
        int samples = audio ? 735 : SAMPLES;
        for (int i = 0; i < samples; i++) {
            double b = audio ? fgetc(audio) : floor(128 + 100 * sin((double)(f * SAMPLES + i) * 0.05));
            if (b < 0) return 4;
            pcm[2 * i] = pcm[2 * i + 1] = (float)((b - 128) / 128);
        }
        projectm_pcm_add_float(pm, pcm, samples, PROJECTM_STEREO);
        projectm_opengl_render_frame(pm);
        int wanted = 0;
        for (int k = 0; k < count; k++) wanted |= keep[k] == f + 1;
        if (!wanted) continue;
        glBindFramebuffer(GL_READ_FRAMEBUFFER, fbo);
        glPixelStorei(GL_PACK_ALIGNMENT, 1);
        glReadPixels(0, 0, W, H, GL_RGBA, GL_UNSIGNED_BYTE, pixels);
        for (int y = 0; y < H; y++) memcpy(rows + y * W * 4, pixels + (H - 1 - y) * W * 4, W * 4);
        int saved;
#ifdef __APPLE__
        if (!getenv("MILKDROP_RAW_FRAMES")) {
            snprintf(path, sizeof path, "%s/%d.png", argv[2], f + 1);
            saved = savePNG(rows, path);
        } else
#endif
        {
            snprintf(path, sizeof path, "%s/%d.rgba", argv[2], f + 1);
            saved = saveRGBA(rows, path);
        }
        if (!saved) {
            fprintf(stderr, "cannot write %s\n", path);
            return 4;
        }
    }
    GLenum error = glGetError();
    if (audio) fclose(audio);
    projectm_destroy(pm);
#ifdef __APPLE__
    CGLSetCurrentContext(NULL);
    CGLDestroyContext(context);
    CGLDestroyPixelFormat(format);
#else
    eglMakeCurrent(display, EGL_NO_SURFACE, EGL_NO_SURFACE, EGL_NO_CONTEXT);
    eglDestroyContext(display, context);
    eglDestroySurface(display, surface);
    eglTerminate(display);
#endif
    if (error != GL_NO_ERROR) fprintf(stderr, "OpenGL error 0x%x\n", error);
    return error == GL_NO_ERROR ? 0 : 5;
}
