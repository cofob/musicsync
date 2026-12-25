# MilkDrop renderers

MusicSync uses the Swift engine in `Sources/MilkDropKit` on macOS, iPadOS, Windows, the Android projector and the web. Metal, Direct3D 11, OpenGL ES 3 and WebGL 2 handle textures, buffers, rasterization, mipmaps, blending and presentation. `SceneSimulation` computes a frame without a GPU. `SceneFrame` holds its draw commands. In the projector's **Compute on this PC** mode, the desktop encodes that frame with `SceneCodec` and the projector draws it with `Scene::replay`.

- `Render/SceneSimulation.swift` advances the audio analysis, EEL state, blend pattern, uniforms, warp mesh and composite mesh. The shared geometry routines also emit shapes, waveforms, borders and motion vectors.
- `Render/EffectClock.swift` decides how many effect steps a display frame gets. `md_render` always makes one, for tests and thumbnails.
- `Shader/NativeShader.swift` emits D3D shader model 5 or GLSL ES 3.00 using the same preset parser, type checker and conversions. A failed shader can use the default pass. The regression suites treat a fallback as a failure.
- `Portable/RendererABI.swift` implements the C interface in [MilkDropABI.h](ABI/include/MilkDropABI.h). Buffers passed through callbacks are borrowed. A scene and its render callbacks belong to one rendering thread.
- `Scene.hpp` implements the native callbacks and texture lookup. Windows uses `Direct3D.hpp` and a DXGI swap chain attached to WinUI. Android uses `GLES.hpp` on the GLSurfaceView thread. Both preserve feedback during a resize. The brightness limiter runs after the final composite so it cannot change the preset's feedback loop.
- Macs and iPads run the same C++ as Android. `Metal/GL.mm` implements the OpenGL ES functions that `GLES.hpp` calls, and `Metal/GLSL.hpp` translates the finished GLSL to Metal. `Metal/include/MilkDropMetal.h` is the C interface over them, and `Sources/MilkDropKit/Metal/Renderer.swift` wraps it for the apps. The setting "Render profile" selects the profile (`RenderProfile`). `performance` is the default.
- Windows compiles preset shaders on a worker and caches the compiled code on disk. A missing or corrupt entry is rebuilt from the generated shader. Android uses a shared EGL context to prepare the next shader program while the previous preset keeps drawing. Drivers without a suitable second context compile on the rendering thread.
- `Portable/Classic.swift` supplies spectrum and oscilloscope geometry. `Render/TitleMesh.swift` animates a title texture drawn using the platform's fonts. Font metrics, input timing, random texture choices, floating point math and mip filtering can differ across devices.

## Preset cache

`scripts/preset-cache.sh` puts presets that are ready on a server, so that apps do not compile, draw and measure thousands of them. `Sources/MilkDropKit/CacheVersion.swift` has its versions: raise `renderer` there and in `PresetCache.cs`, `PresetPacks.java` and `cache.ts` when a translator or a picture changes. A test compares the four.

| Platform | List | What a preset has |
|---|---|---|
| Mac, iPad | `manifest.json.gz`, and `macos.json.gz` or `ios.json.gz` | `.milk` file, picture, measurements, compiled Metal shaders |
| Windows | `windows.json.gz` | `.milk` file, picture, measurements, compiled Direct3D 11 shaders for any graphics card |
| Android | `gles.json.gz` | The preset with its translated texts. The linked program depends on the driver, so each device makes and keeps its own |
| Web | `gles.json.gz` | The same, picture, measurements. `PresetCache.find` looks for a file by its content |

The set has the shaders for every mode and profile:

- **Metal:** five variants (`PresetVariant`): MilkDrop Original in its three profiles, projectM and Butterchurn. An app downloads only those of the variant that it shows, and those of another one when the user changes the mode or the profile.
- **Direct3D 11:** the three modes, and the second warp shader for corners without a place. An app downloads all of them, since they are small.
- **OpenGL ES and WebGL:** one file for all modes. `MSG2` has the results of `HLSLParser` for projectM and Butterchurn, then `MSG1` with both shaders of the original and the `.milk` file. The profiles change the texts only on the device.

The pictures and measurements are those of MilkDrop Original, as in the preset lists of the apps.

1. On Windows, run `scripts/preset-cache-windows.ps1`. It compiles the Direct3D shaders and translates those for OpenGL ES. All 10,348 presets take about a minute on 14 threads.
2. Copy its output to a Mac with the Metal Toolchain (`xcodebuild -downloadComponent MetalToolchain`) and run `scripts/preset-cache.sh --shaders FOLDER`. It draws the pictures, measures the presets, compiles the Metal shaders, packs everything and uploads it. `--dry-run` uploads nothing. The first run takes hours, the next ones do only what is missing.

A browser on another site can read the files only if the bucket allows it (CORS: `GET` from any origin and the header `Range`). The bucket has this rule.

The lists have the SHA-256 of each `.milk` file (`gles.json.gz` its first 16 digits), so a client can find a preset by its content under any name. The files of the cache have the hash of their own content as a name. Sets can share them: before you delete an old set, keep every chunk that the lists of the other sets name.

## Run the regression scenes

Run from the repository root. See the [Windows build](../Windows/README.md) and [Android build](../Android/README.md) for toolchains. The tests initialize the shared engine with a fixed seed, check all four corners after changing aspect ratio, exercise brightness history, title, spectrum, scope, warp, shapes, blur and noise, and draw the bundled preset collection. `MUSICSYNC_TEST_FRAMES` enables optional raw RGBA captures. Normal playback does not read back the final frame.

### Windows

```powershell
$env:MUSICSYNC_TEST_FRAMES = (New-Item -ItemType Directory -Force build/frames-d3d).FullName
./Windows/build.ps1 -RendererTest
```

The build also tests a live SwapChainPanel on an interactive desktop. To rerun just the scene checks after building, put `Windows/runtime` on PATH and run `build/direct/runtime/RendererTests.exe` from the repository root.

### Linux with Mesa, EGL and GLES development headers

```sh
swift build --product MilkDropCore
bin="$(swift build --show-bin-path)"
mkdir -p build/frames-gles
c++ -std=c++20 -O2 -IRenderer/ABI/include -IRenderer Renderer/Tests/GLES.cpp Renderer/HLSLParser/Translate.cpp \
  -L"$bin" -lMilkDropCore -lEGL -lGLESv2 -o build/gles-test
EGL_PLATFORM=surfaceless LD_LIBRARY_PATH="$bin:${LD_LIBRARY_PATH:-}" \
  MUSICSYNC_TEST_FRAMES="$PWD/build/frames-gles" build/gles-test
```

### Android test device

Build the Swift libraries first. Choose the test device explicitly and set `abi` to match it. These commands stage files in a dedicated directory under `/data/local/tmp` and do not install or pair the app.

```sh
abi=x86_64
serial=emulator-5554
bash Android/scripts/build-renderer-test.sh "$abi"
base=/data/local/tmp/ms-renderer
adb -s "$serial" shell mkdir -p "$base"
adb -s "$serial" push "build/renderer-test-$abi.tar" "$base/test.tar"
adb -s "$serial" shell "cd $base && tar -xf test.tar && chmod 755 gles-test && \
  LD_LIBRARY_PATH=$base MUSICSYNC_TEST_FRAMES=$base/frames ./gles-test"
adb -s "$serial" pull "$base/frames" build/frames-android
```

To compare two runs, copy the frame folders to one machine and run
`swift Renderer/Tests/CompareFrames.swift build/frames-d3d build/frames-android`.
The report excludes alpha and measures channel differences on a scale of 0–255. Signed bias is reference minus candidate. Small differences can compound across many frames of feedback. The comparison is diagnostic and does not establish pixel equivalence with Metal.

The capture programs (`Tests/CorpusGLES.cpp`, `Tests/Direct3D.cpp` and the original's `Tests/MilkDropOriginal.cpp`) read these variables:

| Variable | Effect |
| --- | --- |
| `MILKDROP_EXACT=1` | GLES and Metal: the shaders calculate like the reference GPU, so each GPU gives the picture of the original. An app calls `gles::fixed::use(true)` before it makes the engine. |
| `MILKDROP_SIZE=1024x768` | The size of the pictures, in place of 256×192. |
| `MILKDROP_BENCH=1920x1080x300` | Measures the time of 300 frames after 60 frames of warm-up. It saves no pictures. A fourth number, as in `640x360x60x20`, is the count of frames for one wait for the GPU. Use it on a phone. |
| `MILKDROP_PROGRAMS=folder` | GLES only: keeps the linked programs in this folder. An app calls `gles::programs::use(folder)` before it makes the engine. |
| `MILKDROP_FAST=1` | Metal only: the compiler may change the order of the operations, as in the profile `performance` of the apps. |
| `MILKDROP_COMPAT=1` | The picture of projectM, with `2` that of butterchurn. |
| `MILKDROP_AUDIO_U8=file` | Mono 8-bit PCM in place of the synthetic audio. |
| `MILKDROP_ORIGINAL_SHADERS=file` | `OriginalShaders.bin`, where the library does not find it (Android). |

### macOS

```sh
swift test --build-system native --filter MilkDropKitTests
```

`CorpusMetalCaptureTests` in `MilkDropParityTests` saves frames of one preset from the renderer that the app uses. `scripts/metal-render.py` calls it. `Tests/CorpusGLES.cpp` also builds on a Mac, with `Metal/GL.mm` and without Swift's `Renderer`.

For the incremental six-backend corpus comparison, including the original MilkDrop 2 renderer, see [Corpus parity](PARITY.md).

`Tests/Scene.cpp` draws each preset once with the local engine and once from encoded frames, then compares the pixels. Build the library with `-Xswiftc -DPROJECTOR_GRID` outside Android. Arguments: part, parts, presets, frames. It gives each texture a picture. A sender does not know which textures the projector lacks, so a preset without its texture can look different there: the original gives other constants to such a shader.

For the network path, `Tests/ProjectorHost` starts a loopback-only Windows sender with a temporary identity, synthetic PCM and controlled mode changes. Use `adb forward tcp:8687 tcp:8687` on an isolated receiver. Compare the displayed codes, approve the computer on Android and enter the code in the fixture. Forget the temporary computer on Android after the run.
