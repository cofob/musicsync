#!/bin/bash
# Builds libprojectM 4.1.8 (static) and Tests/MilkDropParityTests/ProjectM/projectm-render.c against it, for
# ProjectMParityTests. Prints the path of the tool. Run again to rebuild only what changed.
#   PROJECTM_CACHE  folder for the download, the build and the tool (default $TMPDIR/projectm-reference)
# Uses cmake and ninja from PATH, else from a venv in the cache folder (pip install cmake ninja).
#
# Patches to projectM, so that frames are repeatable and match MilkDropKit's test setup (every random value 0.5):
#   - the clock steps 1/60 s per frame (projectM 4.1 has no frame-time API), first frame at time 0;
#   - the final image goes to framebuffer `projectm_reference_fbo` (the tool's FBO), not to 0;
#   - rand_preset, rand_frame and the rot_* random values are 0.5; hue offsets are 0.5 (MilkDropKit's rand_start);
#   - EEL rand(n) uses 0.5 in place of the Mersenne Twister value;
#   - random textures and generated noise use seed 1 (the algorithms still differ from MilkDropKit's).
#   - a change of presets counts frames as well, and their number selects its effect and its random numbers.
#   - the incremental corpus suite sets MILKDROP_REFERENCE_SEED=1 to use
#     seeded random streams for equations, shaders and hue as well.
set -euo pipefail

version=4.1.8
platform="$(uname -s)"
cache="${PROJECTM_CACHE:-${TMPDIR:-/tmp}/projectm-reference}"
repo="$(cd "$(dirname "$0")/.." && pwd)"
tool_src="$repo/Tests/MilkDropParityTests/ProjectM/projectm-render.c"
mkdir -p "$cache"
cache="$(cd "$cache" && pwd)"

src="$cache/src/libprojectM-$version"
if [ ! -f "$src/.patched" ]; then
    tarball="$cache/libprojectM-$version.tar.gz"
    [ -f "$tarball" ] || curl -fsSL -o "$tarball" \
        "https://github.com/projectM-visualizer/projectm/releases/download/v$version/libprojectM-$version.tar.gz"
    rm -rf "$cache/src" "$cache/build" "$cache/install"
    mkdir -p "$cache/src"
    tar xzf "$tarball" -C "$cache/src"
    lib="$src/src/libprojectM"
    perl -0pi -e 's/auto currentTime = std::chrono::high_resolution_clock::now\(\);\n\n    double currentFrameTime = std::chrono::duration<double>\(currentTime - m_startTime\).count\(\);/static long calls = -1;\n    double currentFrameTime = static_cast<double>(calls++) \/ 60.0;/' "$lib/TimeKeeper.cpp"
    perl -0pi -e 's/glBindFramebuffer\(GL_DRAW_FRAMEBUFFER, 0\);/glBindFramebuffer(GL_DRAW_FRAMEBUFFER, projectm_reference_fbo);/; s/GLenum backBuf = GL_BACK;/GLenum backBuf = projectm_reference_fbo ? GL_COLOR_ATTACHMENT0 : GL_BACK;/; s/srand\(time\(nullptr\)\)/srand(1)/; s/namespace libprojectM \{/extern "C" { unsigned int projectm_reference_fbo = 0; }\n\nnamespace libprojectM {/' "$lib/ProjectM.cpp"
    perl -pi -e 's/static auto floatRand = \[\]\(\) \{.*\};/static auto floatRand = []() { return 0.5f; };/' "$lib/MilkdropPreset/MilkdropShader.cpp"
    perl -pi -e 's/(hueRandomOffsets\[\d\]) = .*;/$1 = 0.5f;/' "$lib/MilkdropPreset/PresetState.cpp"
    perl -pi -e 's/rndEngine\(rndDevice\(\)\)/rndEngine(1u)/' "$lib/Renderer/TextureManager.cpp"
    perl -pi -e 's/static_cast<uint32_t>\(std::chrono::system_clock::now\(\).time_since_epoch\(\).count\(\)\)/1u/g' "$lib/Renderer/MilkdropNoise.cpp"
    perl -pi -e 's/prjm_eval_genrand_int32\(\) \* \(1.0 \/ \(double\) 0xFFFFFFFF\) \* rand_max/0.5 * rand_max/' \
        "$src/vendor/projectm-eval/projectm-eval/TreeFunctions.c"
    grep -q "calls++" "$lib/TimeKeeper.cpp" && grep -q projectm_reference_fbo "$lib/ProjectM.cpp" \
        && grep -q "return 0.5f" "$lib/MilkdropPreset/MilkdropShader.cpp" && grep -q "= 0.5f" "$lib/MilkdropPreset/PresetState.cpp" \
        && grep -q "rndEngine(1u)" "$lib/Renderer/TextureManager.cpp" \
        && grep -q "0.5 \* rand_max" "$src/vendor/projectm-eval/projectm-eval/TreeFunctions.c" \
        || { echo "patching projectM failed" >&2; exit 1; }
    touch "$src/.patched"
fi

# Also update previously prepared trees. The reference FBO requires a color
# attachment draw buffer on GLES. Noise must not depend on the wall clock.
lib="$src/src/libprojectM"
if [ ! -f "$src/.reference-r2" ]; then
    perl -pi -e 's/GLenum backBuf = GL_BACK;/GLenum backBuf = projectm_reference_fbo ? GL_COLOR_ATTACHMENT0 : GL_BACK;/; s/srand\(time\(nullptr\)\)/srand(1)/' "$lib/ProjectM.cpp"
    perl -pi -e 's/static_cast<uint32_t>\(std::chrono::system_clock::now\(\).time_since_epoch\(\).count\(\)\)/1u/g' "$lib/Renderer/MilkdropNoise.cpp"
    touch "$src/.reference-r2"
fi
if [ ! -f "$src/.reference-r3" ]; then
    perl -0pi -e 's/#include <algorithm>/#include <algorithm>\n#include <cstdlib>\n#include <cstdint>/; s/static auto floatRand = \[\]\(\) \{ return 0.5f; \};/static auto floatRand = []() {\n    if (!std::getenv("MILKDROP_REFERENCE_SEED")) return 0.5f;\n    static uint64_t state = 1;\n    state = state * 6364136223846793005ULL + 1442695040888963407ULL;\n    return static_cast<float>((state >> 11) * 0x1p-53);\n};/' "$lib/MilkdropPreset/MilkdropShader.cpp"
    perl -pi -e 's/#include <random>/#include <random>\n#include <cstdlib>/; s/randomGenerator\(randomDevice\(\)\)/randomGenerator(1u)/; s/hueRandomOffsets\[0\] = 0.5f;/hueRandomOffsets[0] = std::getenv("MILKDROP_REFERENCE_SEED") ? static_cast<float>(distrib(randomGenerator) % 64841L) * 0.01f : 0.5f;/; s/hueRandomOffsets\[1\] = 0.5f;/hueRandomOffsets[1] = std::getenv("MILKDROP_REFERENCE_SEED") ? static_cast<float>(distrib(randomGenerator) % 53751L) * 0.01f : 0.5f;/; s/hueRandomOffsets\[2\] = 0.5f;/hueRandomOffsets[2] = std::getenv("MILKDROP_REFERENCE_SEED") ? static_cast<float>(distrib(randomGenerator) % 42661L) * 0.01f : 0.5f;/; s/hueRandomOffsets\[3\] = 0.5f;/hueRandomOffsets[3] = std::getenv("MILKDROP_REFERENCE_SEED") ? static_cast<float>(distrib(randomGenerator) % 31571L) * 0.01f : 0.5f;/' "$lib/MilkdropPreset/PresetState.cpp"
    perl -pi -e 's/#include <stdint.h>/#include <stdint.h>\n#include <stdlib.h>/; s/uint32_t s = 0x4141f00d;/uint32_t s = 1u;/; s/0.5 \* rand_max/(getenv("MILKDROP_REFERENCE_SEED") ? prjm_eval_genrand_int32() * (1.0 \/ (double) 0xFFFFFFFF) : 0.5) * rand_max/' "$src/vendor/projectm-eval/projectm-eval/TreeFunctions.c"
    touch "$src/.reference-r3"
fi
if [ ! -f "$src/.reference-r4" ]; then
    # 4.1.8 catches these as std::exception, losing the underlying message.
    # Supply it to the failure callback without changing whether a preset loads.
    perl -0pi -e 's/    const std::string& message\(\) const/    const char* what() const noexcept override { return m_message.c_str(); }\n\n    const std::string\& message() const/g' "$lib/MilkdropPreset/MilkdropPresetExceptions.hpp"
    touch "$src/.reference-r4"
fi
if [ ! -f "$src/.reference-r5" ]; then
    # A change of presets counts frames too. The number of the frames before it selects its effect and its random numbers.
    # Its shaders calculate with 32 bits, as on a computer: with the 16 bits of `mediump` the random numbers overflow.
    # These have only 20 bits, because the rest of a division of larger ones depends on the driver.
    perl -0pi -e 's/(projectm_reference_fbo = 0;)/$1 unsigned int projectm_reference_frames = 0;/; s/(void ProjectM::RenderFrame\(\)\n\{)/$1\n    ++projectm_reference_frames;/' "$lib/ProjectM.cpp"
    perl -0pi -e 's/(namespace libprojectM \{)/extern "C" unsigned int projectm_reference_frames;\n\n$1/; s/m_mersenneTwister\(\) % /projectm_reference_frames % /; s/precision mediump float;/precision highp float;\\nprecision highp int;\\nprecision highp sampler2D;/; s/precision mediump sampler3D/precision highp sampler3D/' "$lib/Renderer/TransitionShaderManager.cpp"
    perl -0pi -e 's/(namespace libprojectM \{)/extern "C" unsigned int projectm_reference_frames;\n\n$1/; s/(PresetTransition::PresetTransition.*?)rand32\(m_randomDevice\(\)\);/$1rand32(projectm_reference_frames);\n    m_firstFrame = projectm_reference_frames;/s; s/m_staticRandomValues = .*;/for (int i = 0; i < 4; ++i) m_staticRandomValues[i] = rand32() >> 12;/; s/std::chrono::duration<double>\(std::chrono::system_clock::now\(\) - m_transitionStartTime\).count\(\)/projectm_reference_frames \/ 60.0 - m_firstFrame \/ 60.0/g' "$lib/Renderer/PresetTransition.cpp"
    perl -pi -e 's/^(    double m_durationSeconds\{)/    unsigned int m_firstFrame{};\n$1/' "$lib/Renderer/PresetTransition.hpp"
    grep -q "++projectm_reference_frames" "$lib/ProjectM.cpp" && grep -q "projectm_reference_frames %" "$lib/Renderer/TransitionShaderManager.cpp" \
        && [ "$(grep -c "projectm_reference_frames / 60.0 - m_firstFrame" "$lib/Renderer/PresetTransition.cpp")" = 2 ] \
        && grep -q "m_firstFrame = " "$lib/Renderer/PresetTransition.cpp" || { echo "patching the changes of projectM failed" >&2; exit 1; }
    touch "$src/.reference-r5"
fi
if [ "$platform" = Linux ] && [ ! -f "$src/.gles-patched" ]; then
    # SOIL's GLES3 mode also needs its GLES2 declarations on Linux.
    perl -0pi -e 's/#define SOIL_X11_PLATFORM/#if !defined(SOIL_GLES3)\n\t#define SOIL_X11_PLATFORM\n\t#endif/' "$src/vendor/SOIL2/SOIL2.c"
    perl -0pi -e 's/SOIL_GLES3\n/SOIL_GLES3\n            SOIL_GLES2\n/' "$src/vendor/SOIL2/CMakeLists.txt"
    touch "$src/.gles-patched"
fi

if [ ! -f "$cache/install/lib/libprojectM-4.a" ] || [ "$src/.reference-r5" -nt "$cache/install/lib/libprojectM-4.a" ]; then
    if ! command -v cmake >/dev/null || ! command -v ninja >/dev/null; then
        [ -x "$cache/venv/bin/ninja" ] || { python3 -m venv "$cache/venv" && "$cache/venv/bin/pip" install -q cmake ninja; } >&2
        export PATH="$cache/venv/bin:$PATH"
    fi
    gles=OFF
    [ "$platform" != Linux ] || gles=ON
    cmake -S "$src" -B "$cache/build" -G Ninja -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=OFF -DENABLE_GLES="$gles" \
        -DENABLE_PLAYLIST=OFF -DENABLE_SYSTEM_PROJECTM_EVAL=OFF -DCMAKE_INSTALL_PREFIX="$cache/install" >&2
    cmake --build "$cache/build" >&2
    cmake --install "$cache/build" >&2
fi

tool="$cache/bin/projectm-render"
if [ ! -x "$tool" ] || [ "$tool_src" -nt "$tool" ] || [ "$cache/install/lib/libprojectM-4.a" -nt "$tool" ]; then
    mkdir -p "$cache/bin"
    if [ "$platform" = Darwin ]; then
        libraries=(-lc++ -framework OpenGL -framework CoreGraphics -framework ImageIO -framework CoreFoundation)
    else
        libraries=(-lstdc++ -lGLESv2 -lEGL -ldl -lm -pthread)
    fi
    clang -O2 -std=c11 -Wall -DGL_SILENCE_DEPRECATION -I"$cache/install/include" "$tool_src" -o "$tool" \
        "$cache/install/lib/libprojectM-4.a" "$cache/build/vendor/projectm-eval/projectm-eval/libprojectM_eval.a" "${libraries[@]}" >&2
fi
echo "$tool"
