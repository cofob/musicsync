#pragma once
#include <stdint.h>

// Every span is borrowed only for the duration of a synchronous callback.
// No GPU pointers are retained by the Swift renderer.
#ifdef __cplusplus
extern "C" {
#endif

enum { MD_D3D = 1, MD_GLES = 2, MD_WARP = 0, MD_COMP = 1 };
enum { MD_POINT = 0, MD_LINE = 1, MD_STRIP = 2, MD_TRIANGLE = 3 };
enum { MD_PLAIN = 0, MD_CLAMP = 1, MD_WRAP = 2 };
enum { MD_UNIFORM_BYTES = 2304, MD_MESH_STRIDE = 48, MD_GEOMETRY_STRIDE = 32 };

typedef struct {
    int32_t primitive, first, count, additive, sampling;
    float offsetX, offsetY, pointSize;
} MDDraw;

typedef struct {
    void* user;
    // The slot order matches MSLPreamble. Slots 4..8 hold generated noise.
    void (*noise)(void*, int32_t slot, const uint8_t* rgba, int32_t size, int32_t depth);
    void (*indices)(void*, int32_t stage, const uint32_t* data, int32_t count);
} MDResources;

typedef struct {
    void* user;
    // Return 0 if compilation failed. The caller can still try the default
    // shader for this pass without losing the previous preset.
    int32_t (*compile)(void*, int32_t stage, const char* text);
    // Return texture dimensions packed as (width << 32) | height.
    uint64_t (*texture)(void*, int32_t stage, int32_t slot, const char* name);
} MDCompiler;

typedef struct {
    int32_t mode, peaks, segmented, limit, palette;
    float falloff, scale;
} MDClassic;

typedef struct {
    void* user;
    void (*mesh)(void*, int32_t stage, int32_t oldPreset, int32_t wrap, const float* vertices,
                 int32_t count, const void* uniforms);
    void (*blur)(void*, int32_t level, float scale, float bias, float edge);
    void (*geometry)(void*, const void* vertices, int32_t count, const MDDraw* draws, int32_t drawCount);
    void (*title)(void*, const float* vertices, const uint16_t* indices, int32_t count, float opacity, int32_t feedback);
} MDFrame;

#ifndef __swift__
void* md_create(uint32_t seed, uint32_t memoryKiB, const MDResources* resources);
void md_destroy(void* engine);
// Compile can run independently. show commits a prepared preset on the render thread.
void* md_compile(const uint8_t* bytes, int32_t length, int32_t language, const MDCompiler* compiler);
void md_release_preset(void* prepared);
// Returns 0 on failure, 1 for both requested shaders, 2 for a fallback shader.
int32_t md_show(void* engine, void* prepared, double seconds);
#ifndef __ANDROID__
void md_demo_audio(int32_t frame, float* stereo1024);
void* md_measure_begin(void);
void md_measure_add(void* clip, const uint8_t* bgra320x180, int32_t pitch);
// Always releases clip. Pass nullptr to discard an incomplete measurement.
int32_t md_measure_end(void* clip, double* output7);
int32_t md_match(const double* candidates, int32_t count, const double* partAndSong, double random);
#endif
void md_title(void* engine, double seconds);
int32_t md_classic(void* engine, const float* stereo2048, int32_t width, int32_t height,
                   double sampleRate, double now, const MDClassic* config, const MDFrame* output);
int32_t md_render_projector(void* engine, const float* stereo2048, int32_t width, int32_t height,
                            double sampleRate, double now, const MDFrame* output);
int32_t md_render(void* engine, const float* stereo1024, int32_t width, int32_t height,
                  double sampleRate, double now, const MDFrame* output);
#endif

#ifdef __cplusplus
}
#endif
