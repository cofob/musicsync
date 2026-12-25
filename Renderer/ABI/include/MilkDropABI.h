#pragma once
#include <stdint.h>

// Every span is borrowed only for the duration of a synchronous callback.
// No GPU pointers are retained by the Swift renderer.
#ifdef __cplusplus
extern "C" {
#endif

enum { MD_D3D = 1, MD_GLES = 2, MD_WARP = 0, MD_COMP = 1 };
// first and count are vertices, but indices for MD_FAN: triangles whose corners are shared.
enum { MD_POINT = 0, MD_LINE = 1, MD_STRIP = 2, MD_TRIANGLE = 3, MD_FAN = 4 };
enum { MD_PLAIN = 0, MD_CLAMP = 1, MD_WRAP = 2 };
enum { MD_USER_TEXSIZE_OFFSET = 2048, MD_FIRST_USER_TEXTURE = 9 };
// comp_a, comp_b and comp_flags of ShaderUniforms: four floats each.
enum { MD_FIXED_OFFSET = 464 };
enum { MD_UNIFORM_BYTES = 2304, MD_MESH_STRIDE = 48, MD_GEOMETRY_STRIDE = 32 };

typedef struct {
    int32_t primitive, first, count, additive, sampling;
    float offsetX, offsetY, pointSize;
} MDDraw;

typedef struct {
    void* user;
    // The slot order matches MSLPreamble. Slots 4..8 hold generated noise.
    void (*noise)(void*, int32_t slot, const uint8_t* rgba, int32_t size, int32_t depth);
    // Called for each mesh that the engine can draw. The largest index tells the number of its vertices.
    void (*indices)(void*, int32_t stage, const uint32_t* data, int32_t count);
    // 1: a mesh with fewer cells, for a slow processor. The picture is then not the one of MilkDrop.
    int32_t coarse;
} MDResources;

// A shader for MDFrame.layers: HLSL with the function PS, and the names of its samplers without "sampler_", each with a line end.
// Those of the picture end in "main", those of its blurs in "blur1"..."blur3".
typedef struct {
    const char* text;
    const char* samplers;
} MDLayerShader;

typedef struct {
    void* user;
    // Return 0 if compilation failed. The caller can still try the default
    // shader for this pass without losing the previous preset.
    int32_t (*compile)(void*, int32_t stage, const char* text);
    // Return texture dimensions packed as (width << 32) | height.
    uint64_t (*texture)(void*, int32_t stage, int32_t slot, const char* name);
    // The same as compile for MDFrame.layers. NULL when the backend does not have them: every preset then gets the picture of the original.
    int32_t (*layer)(void*, int32_t stage, const MDLayerShader* shader);
} MDCompiler;

typedef struct {
    int32_t mode, peaks, segmented, limit, palette;
    float falloff, scale;
} MDClassic;

// A frame of a preset in projectM's mode (ProjectM/PMScene.swift). The backend keeps the pictures of each preset itself.
enum { MD_TRIANGLES_FAN = 5, MD_LINE_LOOP = 6, MD_TRIANGLES_STRIP = 7 };
enum { MD_LAYER_MIX = 0, MD_LAYER_ADD, MD_LAYER_REPLACE, MD_LAYER_SUM, MD_LAYER_INVERSE, MD_LAYER_SQUARE, MD_LAYER_DARK, MD_LAYER_DOUBLE };
enum { MD_WARP_STRIDE = 56, MD_GRID_STRIDE = 40 };
// rand_frame, rand_preset, _c0..._c13, _qa..._qh, and then 24 rotations of 12 numbers from rot_s1 to rot_rand4.
enum { MD_LAYER_VECTORS = 24, MD_LAYER_MATRICES = 24, MD_LAYER_VALUES = 384 };
typedef struct {
    // texture: 0 for none, 1 for the picture.
    int32_t primitive, first, count, blend, texture;
    float pointSize;
} MDLayer;

typedef struct {
    // While two presets blend, the old one's frame comes first, and share is that of the new one.
    int32_t old;
    float share;
    // Of each corner of the mesh: place, radius, angle, zoom, its exponent, rotation, warp, center, shift, stretch.
    const float* mesh;
    int32_t columns, rows, wrap;
    float aspect[4], warpFactors[4], warpTime, warpScale, decay;
    // The starts of the motion vectors.
    const float* vectors;
    int32_t vectorCount;
    float vectorColor[4], vectorLength, vectorMinimum;
    float blurScale[3], blurBias[3], blurEdge;
    // Place, texture coordinates and color of each corner. The draws of the composite follow those over the warped picture.
    const float* vertices;
    int32_t vertexCount;
    const MDLayer* draws;
    int32_t drawCount, compositeCount;
    // MD_LAYER_VALUES numbers for each shader of the preset, NULL without the shader. With one for the composite, there are no draws of it.
    const float *warpValues, *compValues;
    // The mesh of the composite: place, color, texture coordinates, radius and angle.
    const float* grid;
    const uint32_t* gridOrder;
    int32_t gridCount, gridOrderCount;
} MDLayers;

typedef struct {
    void* user;
    // last: the composite samples the last frame, not the new one.
    void (*mesh)(void*, int32_t stage, int32_t oldPreset, int32_t wrap, int32_t last, const float* vertices,
                 int32_t count, const void* uniforms);
    void (*blur)(void*, int32_t level, float scale, float bias, float edge);
    void (*geometry)(void*, const void* vertices, int32_t count, const uint32_t* indices, int32_t indexCount, const MDDraw* draws,
                     int32_t drawCount);
    void (*title)(void*, const float* vertices, const uint16_t* indices, int32_t count, float opacity, int32_t feedback);
    // Motion vectors. Called before the warp meshes, only when there are any. Draws on the last frame.
    void (*vectors)(void*, const void* vertices, int32_t count, const uint32_t* indices, int32_t indexCount, const MDDraw* draws,
                    int32_t drawCount);
    // Ends a step without a composite. The passes that follow are the next step's.
    void (*step)(void*);
    // A whole frame in projectM's mode, in place of the others.
    void (*layers)(void*, const MDLayers* frame);
} MDFrame;

// How the steps of an effect meet the frames of a display (EffectClock.swift).
typedef struct {
    // In: steps per second. 0 makes one for each call.
    double rate;
    // In: the most steps drawn in one call. Earlier ones only run the audio and the per-frame code.
    int32_t drawn;
    // In: the backend can mix the pictures of the last two steps. Otherwise every call makes a step.
    // Out: it has to, by phase. Both are set before the first callback.
    int32_t mixes;
    // Out: the share of the newest picture.
    double phase;
} MDPace;

// Presets are the first 8 bytes of the asset digest, big-endian. old is 0 unless two presets blend.
typedef struct {
    uint64_t current, old;
    // Names the caption whose picture the title passes need.
    uint32_t title;
    // The size the frame was computed for. It can be drawn at another one.
    uint16_t width, height;
} MDSceneInfo;

#ifndef __swift__
void* md_create(uint32_t seed, uint32_t memoryKiB, const MDResources* resources);
void md_destroy(void* engine);
// Set the fixed clock and canvas before showing the first preset in a capture.
void md_reference_setup(void* engine, int32_t width, int32_t height, double fps);
// The code of the original's compiler for known presets (OriginalShaders.bin). Only Android needs this call: the library finds the
// file next to the program elsewhere. Call it before the first md_compile. The bytes must stay valid. Returns 0 for another file.
int32_t md_original_shaders(const uint8_t* bytes, intptr_t length);
// Compile can run independently. show commits a prepared preset on the render thread.
void* md_compile(const uint8_t* bytes, int32_t length, int32_t language, const MDCompiler* compiler);
void md_release_preset(void* prepared);
// Returns 0 on failure, 1 for both requested shaders, 2 for a fallback shader.
int32_t md_show(void* engine, void* prepared, double seconds);
// Compatibility of the presets compiled from now on. 0: MilkDrop, 1: projectM, 2: Butterchurn.
void md_set_compat(int32_t mode);
#ifndef __ANDROID__
void md_demo_audio(int32_t frame, float* stereo1024);
void* md_measure_begin(void);
void md_measure_add(void* clip, const uint8_t* bgra320x180, int32_t pitch);
// Always releases clip. Pass nullptr to discard an incomplete measurement.
int32_t md_measure_end(void* clip, double* output7);
int32_t md_match(const double* candidates, int32_t count, const double* partAndSong, double random);
#endif
// The noise of MDFrame.layers as RGBA: noise_lq_lite (32 x 32), noise_lq, noise_mq and noise_hq (256 x 256), noisevol_lq and
// noisevol_hq (32 x 32 x 32). reference: the same numbers each time.
enum { MD_LAYER_NOISES = 6 };
void md_layer_noise(int32_t index, int32_t reference, uint32_t* rgba);
void md_title(void* engine, double seconds);
int32_t md_classic(void* engine, const float* stereo2048, int32_t width, int32_t height,
                   double sampleRate, double now, const MDClassic* config, const MDFrame* output);
// Returns 0 on failure, 2 while two presets blend, 3 when no step is due and the last pictures only mix, else 1.
int32_t md_render_steps(void* engine, const float* stereo2048, int32_t width, int32_t height,
                        double sampleRate, double now, MDPace* pace, const MDFrame* output);
int32_t md_render(void* engine, const float* stereo1024, int32_t width, int32_t height,
                  double sampleRate, double now, const MDFrame* output);

// Frames computed on another computer (SceneCodec.swift). Both calls return 0 for an invalid packet and may run
// without an engine. draw returns 2 while two presets blend. The sizes of user textures in the uniforms are the
// caller's to fill in, from MD_USER_TEXSIZE_OFFSET.
// Only equal versions understand each other's packets.
int32_t md_scene_version(void);
int32_t md_scene_info(const uint8_t* packet, int32_t length, MDSceneInfo* info);
int32_t md_scene_draw(const uint8_t* packet, int32_t length, int32_t width, int32_t height, const MDFrame* output);
#ifndef __ANDROID__
// A seed repeats the random values of md_create with the same one. 0: random.
void* md_scene_create(uint32_t seed);
void md_scene_destroy(void* scene);
int32_t md_scene_show(void* scene, const uint8_t* preset, int32_t length, uint64_t id, double blend);
void md_scene_title(void* scene, uint32_t caption, double seconds);
// Returns the packet's length, 0 when it is too large to send, -1 when the preset failed. effectRate and drawn: as in MDPace.
int32_t md_scene_render(void* scene, const float* stereo2048, int32_t width, int32_t height, double sampleRate,
                        double now, double effectRate, int32_t drawn, uint8_t* packet, int32_t capacity);
#endif
#endif

#ifdef __cplusplus
}
#endif
