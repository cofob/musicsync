#!/bin/bash
# Compiles the engine (Swift) and the renderer (C++) of the apps into one WebAssembly module, dist/milkdrop.wasm.
#
# Wants the Swift 6.3 toolchain in PATH and the official SDK of the same version for WebAssembly
# (swift-6.3-RELEASE_wasm.artifactbundle.tar.gz from swift.org). WASM_SDK is its folder wasm32-unknown-wasip1.
set -euo pipefail
cd "$(dirname "$0")/../.."
sdk="${WASM_SDK:-$PWD/build/web-tools/swift-sdk/swift-6.3-RELEASE_wasm.artifactbundle/swift-6.3-RELEASE_wasm/wasm32-unknown-wasip1}"
[[ -d "$sdk/WASI.sdk" ]] || { echo "No WebAssembly SDK in $sdk" >&2; exit 1; }
swift="$sdk/swift.xctoolchain/usr/lib/swift_static"
out=build/web
mkdir -p "$out" Web/dist

# Without the parts that need Metal, threads, files or the preset library. As Android/scripts/build-renderer.sh.
sources=(Sources/Playback/Visualizer/{Radix2,Spectrum}.swift Sources/MilkDropKit/{Portable,Audio,Butterchurn,EEL,Preset,ProjectM,Shader}/*.swift
  Sources/MilkDropKit/Render/{BasicWave,BlendPattern,Blur,Borders,CustomShapes,CustomWaves,EffectClock,Geometry,LayerScene,MeshPlaces,MotionVectors,Noise,PresetEquations,RandomStreams,SceneFrame,SceneSimulation,TitleMesh,TranslatedPreset,WarpMesh}.swift)

target=(-static-stdlib -target wasm32-unknown-wasip1 -sdk "$sdk/WASI.sdk" -resource-dir "$swift")
newer() { local file="$1"; shift; [[ ! -e "$file" || -n "$(find "$@" -newer "$file" -print -quit)" ]]; }
core() {
  newer "$out/core.o" "${sources[@]}" Renderer/ABI "$0" || return 0
  swiftc -module-name MilkDropKit -parse-as-library -O -whole-module-optimization -enforce-exclusivity=unchecked \
    -emit-object "${target[@]}" -I Renderer/ABI/include "${sources[@]}" -o "$out/core.part"
  mv "$out/core.part" "$out/core.o"
}
native() {
  clang++ --no-default-config --target=wasm32-wasip1 --sysroot="$sdk/WASI.sdk" -std=c++20 -O2 -fno-exceptions -fno-rtti \
    -IWeb/native/include -IRenderer/ABI/include -IRenderer -c "$1" -o "$2"
}
core & first=$!
native Renderer/HLSLParser/Translate.cpp "$out/translate.o" & second=$!
native Web/native/library.cpp "$out/library.o"
wait $first
wait $second
swiftc "${target[@]}" -Xclang-linker --no-default-config -Xclang-linker -mexec-model=reactor -Xclang-linker "-resource-dir=$swift/clang" \
  -emit-executable "$out/core.o" "$out/library.o" "$out/translate.o" -lc++ -lc++abi -Xlinker --allow-undefined -Xlinker --gc-sections \
  -Xlinker --strip-all -Xlinker -z -Xlinker stack-size=1048576 -o "$out/milkdrop.wasm"
cp "$out/milkdrop.wasm" Web/dist/
echo "Web/dist/milkdrop.wasm: $(stat -c %s "$out/milkdrop.wasm") bytes, $(gzip -9 -c "$out/milkdrop.wasm" | wc -c) compressed"
