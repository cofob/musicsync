#!/usr/bin/env bash
# Builds one statically linked Swift runtime per ABI. No Swift installation
# is needed on the Android device. See Android/README.md for SDK setup.
set -euo pipefail
cd "$(dirname "$0")/../.."
: "${ANDROID_NDK_HOME:?Set ANDROID_NDK_HOME to an Android NDK r27 installation}"
: "${SWIFT_ANDROID_SDK:?Set SWIFT_ANDROID_SDK to swift-android in the matching SDK bundle}"
sdk=$SWIFT_ANDROID_SDK
ndk=("$ANDROID_NDK_HOME"/toolchains/llvm/prebuilt/*)
clang=("${ndk[0]}"/lib/clang/*)
export PATH="${ndk[0]}/bin:$PATH"
test -d "$sdk/ndk-sysroot" || { echo "Run the Android Swift SDK setup script first." >&2; exit 1; }
sources=(Sources/Playback/Visualizer/{Radix2,Spectrum}.swift Sources/MilkDropKit/{Portable,Audio,Butterchurn,EEL,Preset,ProjectM,Shader}/*.swift
    Sources/MilkDropKit/Render/{BasicWave,BlendPattern,Blur,Borders,CustomShapes,CustomWaves,EffectClock,Geometry,LayerScene,MeshPlaces,MotionVectors,Noise,PresetEquations,RandomStreams,SceneFrame,SceneSimulation,TitleMesh,TranslatedPreset,WarpMesh}.swift)
abis=("$@")
if [[ ${#abis[@]} == 0 ]]; then abis=(arm64-v8a armeabi-v7a x86_64); fi
for abi in "${abis[@]}"; do
    case "$abi" in
        arm64-v8a) arch=aarch64 ;;
        armeabi-v7a) arch=armv7 ;;
        x86_64) arch=x86_64 ;;
        *) echo "Unsupported ABI $abi" >&2; exit 1 ;;
    esac
    dir="${RENDERER_OUT:-$PWD/Android/app/build/swift}/$abi"
    mkdir -p "$dir"
    echo "Building MilkDropKit for $abi"
    swiftc -module-name MilkDropKit -parse-as-library -O -whole-module-optimization -enforce-exclusivity=unchecked \
        -emit-library -static-stdlib -target "$arch-unknown-linux-android30" \
        -sdk "$sdk/ndk-sysroot" -resource-dir "$sdk/swift-resources/usr/lib/swift_static-$arch" \
        -Xclang-linker -fuse-ld=lld -Xclang-linker "-resource-dir=${clang[0]}" \
        -Xlinker -z -Xlinker max-page-size=16384 -Xlinker --no-undefined \
        -Xlinker -soname -Xlinker libMilkDropCore.so -Xlinker --gc-sections \
        -Xlinker --exclude-libs=ALL -Xlinker --strip-all -Xcc -fPIC \
        -I Renderer/ABI/include "${sources[@]}" -o "$dir/libMilkDropCore.so"
done
