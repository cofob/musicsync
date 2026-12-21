# MilkDrop renderers

MusicSync uses the Swift engine in `Sources/MilkDropKit` on macOS, Windows and the Android projector. Metal, Direct3D 11 and OpenGL ES 3 handle textures, buffers, rasterization, mipmaps, blending and presentation. The app does not stream finished video between devices.

- `Render/Renderer.swift` advances the audio analysis, EEL state, blend pattern, uniforms, warp mesh and composite mesh. The Metal renderer consumes that state directly. The shared geometry routines also emit shapes, waveforms, borders and motion vectors.
- `Shader/NativeShader.swift` emits D3D shader model 5 or GLSL ES 3.00 using the same preset parser, type checker and conversions as Metal. A failed shader can use the default pass. The regression suites treat a fallback as a failure.
- `Portable/RendererABI.swift` implements the C interface in [MilkDropABI.h](ABI/include/MilkDropABI.h). Buffers passed through callbacks are borrowed. A scene and its render callbacks belong to one rendering thread.
- `Scene.hpp` implements the native callbacks and texture lookup. Windows uses `Direct3D.hpp` and a DXGI swap chain attached to WinUI. Android uses `GLES.hpp` on the GLSurfaceView thread. Both preserve feedback during a resize. The brightness limiter runs after the final composite so it cannot change the preset's feedback loop.
- Windows compiles preset shaders on a worker and caches the compiled code on disk. A missing or corrupt entry is rebuilt from the generated shader. Android uses a shared EGL context to prepare the next shader program while the previous preset keeps drawing. Drivers without a suitable second context compile on the rendering thread.
- `Portable/Classic.swift` supplies spectrum and oscilloscope geometry. `Render/TitleMesh.swift` animates a title texture drawn using the platform's fonts. Font metrics, input timing, random texture choices, floating point math and mip filtering can differ across devices.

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
c++ -std=c++20 -O2 -IRenderer/ABI/include -IRenderer Renderer/Tests/GLES.cpp \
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

For the network path, `Tests/ProjectorHost` starts a loopback-only Windows sender with a temporary identity, synthetic PCM and controlled mode changes. It prints a temporary port, certificate prefix and code for an isolated receiver. Forward device port 8687 to the printed host port with `adb reverse` and pair using 127.0.0.1. Do not publish the connection details.
