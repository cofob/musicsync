#!/usr/bin/env bash
# Package the same EGL scene suite that also runs under Linux/Mesa.
# This script only builds the test input. Run it on a chosen device separately.
set -euo pipefail
cd "$(dirname "$0")/../.."
: "${ANDROID_NDK_HOME:?Set ANDROID_NDK_HOME to an Android NDK r27 installation}"
abi=${1:-x86_64}
case "$abi" in
    x86_64) compiler=x86_64-linux-android; arch=x86_64-linux-android ;;
    arm64-v8a) compiler=aarch64-linux-android; arch=aarch64-linux-android ;;
    armeabi-v7a) compiler=armv7a-linux-androideabi; arch=arm-linux-androideabi ;;
    *) echo "Unsupported ABI $abi" >&2; exit 1 ;;
esac
ndk=("$ANDROID_NDK_HOME"/toolchains/llvm/prebuilt/*)
bin=${ndk[0]}/bin
runtime=${ndk[0]}/sysroot/usr/lib/$arch
out="build/renderer-test-$abi"
mkdir -p "$out"/{Renderer/Tests,Sources/MilkDropKit/Resources,frames}
cp "${RENDERER_OUT:-Android/app/build/swift}/$abi/libMilkDropCore.so" "$runtime/libc++_shared.so" "$out/"
cp Renderer/Tests/*.milk "$out/Renderer/Tests/"
cp -R Sources/MilkDropKit/Resources/Presets "$out/Sources/MilkDropKit/Resources/"
"$bin/${compiler}30-clang++" -std=c++20 -O2 -Wall -Wextra -IRenderer/ABI/include -IRenderer \
    Renderer/Tests/GLES.cpp Renderer/HLSLParser/Translate.cpp -o "$out/gles-test" -L"$out" -lMilkDropCore -lEGL -lGLESv3 \
    -Wl,-z,max-page-size=16384
tar -C "$out" -cf "$out.tar" Renderer Sources frames gles-test libMilkDropCore.so libc++_shared.so
echo "Created $out.tar"
