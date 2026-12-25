#pragma once
#include <stdint.h>

// The renderer that Windows, Android and the web library have too, on Metal. Swift sees only this header (Renderer.swift).
#ifdef __cplusplus
extern "C" {
#endif

// How a renderer calculates. The first is the fastest. MDM_ORDERED keeps the order of the operations in the shaders of the preset.
// MDM_EXACT gives the pictures of the original to the last bit, which takes several times longer.
enum { MDM_FAST = 0, MDM_ORDERED = 1, MDM_EXACT = 2 };
// Added to a profile for mdm_compile: only writes the texts of the shaders for mdm_libraries and compiles nothing. The preset has the
// names of its shaders but no picture.
enum { MDM_TEXTS = 4 };

typedef struct MDMPreset MDMPreset;
typedef struct MDMRenderer MDMRenderer;

// Compiles the bytes of a .milk file for the renderers of an id<MTLDevice>, on any thread, and waits for the result. NULL: it has an error.
// folders: those with images, each with a line end. Later ones win on equal names. reference: 0, or the seed of a test, which then
// gets the images that the original picks.
MDMPreset* mdm_compile(void* device, const uint8_t* bytes, int32_t length, int32_t profile, const char* folders, uint32_t reference);
void mdm_preset_free(MDMPreset* preset);
// Why shaders of the preset did not compile. A plain one takes the place of each.
const char* mdm_preset_log(const MDMPreset* preset);
// What md_compile gave for it.
void* mdm_preset_data(const MDMPreset* preset);
// The names of the fragment shaders for mdm_libraries, the warp's first and then the composite's. Empty for one that the preset lacks.
const char* mdm_preset_name(const MDMPreset* preset, int32_t stage);

// A fragment shader with the name X comes from the file X.metallib of the first folder, when it is there. The text of another one goes to
// X.metal in the second folder. Empty: none.
void mdm_libraries(const char* compiled, const char* texts);

// Draws with an id<MTLCommandQueue>. seed 0: random. Only one thread at a time may use a renderer.
MDMRenderer* mdm_create(void* queue, int32_t profile, uint32_t seed);
void mdm_destroy(MDMRenderer* renderer);
// See md_reference_setup.
void mdm_reference(MDMRenderer* renderer, int32_t width, int32_t height, double fps);
// Takes the preset, also when it fails. Returns 0 on failure, 2 when a plain shader takes the place of one.
int32_t mdm_show(MDMRenderer* renderer, MDMPreset* preset, double blend);
// Adds the commands of a picture to an id<MTLCommandBuffer>. It fills the id<MTLTexture>. width and height are the size of the frames
// inside. stereo2048: the samples until now, left and right in turn. effectRate: steps in a second, or 0 for one in each call.
// Returns 0 when there is no preset, and the picture is black.
int32_t mdm_render(MDMRenderer* renderer, void* texture, void* buffer, const float* stereo2048, int32_t width, int32_t height,
                   double sampleRate, double now, double effectRate);
void mdm_limit(MDMRenderer* renderer, int32_t on);
// Shows a caption: white pixels with its shape in the alpha, the top row first.
void mdm_title(MDMRenderer* renderer, const uint8_t* rgba, int32_t width, int32_t height, double seconds);

#ifdef __cplusplus
}
#endif
