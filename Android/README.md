# MusicSync Projector

![Android projector connected to the Windows sender](../docs/projector.png)

The Android receiver runs fullscreen on Android 11 or later with OpenGL ES 3.0. It accepts a connection from one Mac or Windows PC on the same LAN. MusicSync sends samples from its own player, the selected preset and the settings it needs to draw. Server jukebox playback and the standalone microphone or other-app visualizer are outside this session.

## Pairing

1. Update both apps. The new connection direction requires Android 1.1 and Windows 0.1.2 or the updated macOS build. Open MusicSync on the projector and keep it in the foreground.
2. On the computer, open **Settings → Projector**. Enable projection on macOS. Select the projector from the mDNS list or enter the IP shown on Android. The desktop initiates TCP 8687 to Android. No inbound TCP rule is needed on the computer.
3. Check that the same 12 characters appear on both screens. Select **Allow** on the projector, then **Codes match** on the computer. Reject unexpected requests. A black screen is normal when music is paused.
4. Start playback on the desktop. Use **Settings → Visualizer** and the normal desktop visualizer controls to change the picture. The Mac window can be closed. Press Menu or the D-pad center to open connection settings, and Info for display diagnostics.

Both devices remember the other device’s TLS certificate. To change computers, choose **Forget computer** on Android. To change projectors, forget the saved projector on the desktop. Keep the projector on a trusted LAN. Even with **Desktop only**, the paired device receives reconstructable music samples. Only pair a device you control.

## Audio and power

On Windows the player feeds the receiver through its audio mixer. Choose the computer, the projector or both in **Settings → Projector**. Local playback resumes if acknowledgments stop.

On macOS, Desktop only is the default. Visualizer lead adjusts the sample window in milliseconds. A positive value advances the picture where the Mac has buffered samples ahead. Projector only and Both use a macOS Core Audio tap scoped to MusicSync. Grant audio recording access to MusicSync if asked. Projector only waits for an Android audio write acknowledgement before muting the Mac. The Mac resumes local output when acknowledgements stop. Network and audio hardware delays can make Both audible as an echo.

On pause, the receiver immediately clears the audio queue and keeps animating the current visualization with silent input. After the configured pause delay (60 seconds by default), it stops drawing and releases the keep-awake flag. Set the delay to zero for immediate blanking. Resume cancels the timer. Disconnect stops drawing immediately. Android or projector firmware controls actual sleep. If the firmware stops the activity, the wake script may also need to relaunch it. The launcher component is `dev.cofob.projector/.Receiver`.

### Playback scripts

Choose an executable on your computer for start, resume, pause or stop. Choosing a start executable fills an empty resume slot. Clear that slot for start-only behavior. MusicSync launches the file directly with no arguments, including while the receiver is unreachable. On macOS, use a shebang, execute permission and absolute paths. On Windows, select a trusted local executable. Test runs the real command. Set a timeout in Settings.

| Environment variable | Value |
| --- | --- |
| `MUSICSYNC_EVENT` | `playback_started`, `playback_resumed`, `playback_paused` or `playback_stopped` |
| `MUSICSYNC_RECEIVER_HOST` | Last paired host address, possibly empty before pairing |
| `MUSICSYNC_RECEIVER_NAME` | Paired device model, possibly empty |

Example for an existing Home Assistant webhook. Replace the placeholder with your own private URL. Keep secrets out of diagnostic output.

```sh
#!/bin/sh
exec /usr/bin/curl --fail --silent --show-error --max-time 10 \
    --request POST 'https://your-home-assistant.example/api/webhook/replace-me'
```

## Build the receiver

Keep the surrounding repository. The Android app imports Swift code, a C ABI, native renderer headers and texture resources from the parent directories. The project uses JDK 17, Android SDK Platform 35, Build Tools 35.0.0, NDK r27d (27.3.13750724), CMake 3.22.1 and the Gradle wrapper.

Install a matching Swift toolchain and [Swift SDK for Android](https://www.swift.org/documentation/articles/swift-sdk-for-android-getting-started.html) on Linux, macOS or WSL. The tested toolchain is Swift 6.3. Extract the Android artifact bundle and run its setup script against the host NDK. These commands start in the repository root. Adjust the installation paths to your machine.

```sh
export ANDROID_HOME="$HOME/Android/Sdk"
export ANDROID_NDK_HOME="$ANDROID_HOME/ndk/27.3.13750724"
export SWIFT_ANDROID_SDK="$HOME/swift-6.3-RELEASE_android.artifactbundle/swift-android"
bash "$SWIFT_ANDROID_SDK/scripts/setup-android-sdk.sh"
cd Android
./gradlew testDebugUnitTest assembleDebug assembleRelease
```

With `SWIFT_ANDROID_SDK` set, Gradle runs `scripts/build-renderer.sh` before CMake. It compiles the Swift runtime into `libMilkDropCore.so` for arm64-v8a, armeabi-v7a and x86_64. Gradle also packages the NDK C++ runtime. A phone or projector needs no Swift installation.

For a Windows Android Studio build, first run `bash Android/scripts/build-renderer.sh` from the repository root in WSL using the Linux Swift toolchain and Linux NDK. Keep the resulting `Android/app/build/swift` folder in the checkout used by Studio. Open `Android` in Studio or run `.\gradlew.bat testDebugUnitTest assembleDebug assembleRelease` from that folder on Windows with `SWIFT_ANDROID_SDK` unset. Repeat the WSL step after cleaning or changing the shared engine.

Use `adb install -r app/build/outputs/apk/debug/app-debug.apk` from the Android directory for a test device. Updates require the same signing key. The release APK is unsigned. Use Android Studio's signed APK wizard and retain the key for future updates.

## Rendering and limits

The receiver uses the shared [MilkDropKit renderer](../Renderer/README.md) with its own GLES 3 shader, mesh, feedback, title, blur and brightness passes. Spectrum and the stereo oscilloscope use the same Swift geometry as Windows. The desktop selects the preset and sends caption timing, palette and rendering options. Timing and local random choices may give slightly different pictures.

The Android engine has an 8 MiB EEL page budget. Custom preset files are limited to 1 MiB. Up to eight referenced local textures are resized to at most 512 pixels per side, within a 2 MiB combined asset limit. The receiver caches 16 preset packages. Use trusted presets.

Automatic begins at an 854-pixel long edge with a 60 FPS cap. It can step up to 1920 pixels during sustained smooth playback or drop resolution under load. The 426 and 640 pixel settings cap at 24 and 30 FPS. The 1280, 1920 and Native display settings follow display refresh, subject to device performance and thermal limits. Native display preserves the surface aspect ratio up to 4096 pixels on the long edge and the pixel count of 3840 × 2160.

A preset running below 20 FPS for five seconds at the lowest automatic setting, or at fixed quality, can be reported to the desktop for skipping. Manual selections stay until the next selection or scheduled change. An unavailable preset falls back to Spectrum. Reset history after replacing an excluded preset or changing projector hardware.

## Protocol and checks

Android advertises `_msdisplay._tcp` via DNS-SD. The Mac or PC connects with mutual TLS. Compare the first six bytes of SHA-256 over the desktop and receiver DER certificates in that order. Both sides save the full peer fingerprint. Each frame starts with a signed big-endian 32-bit length. Positive lengths carry UTF-8 JSON, starting with hello v2 and sync 1. A length of −3864 identifies a PCM packet. State snapshots carry playback status, mode, caption, asset digest, audio routing and display options. An asset request can only retrieve the currently advertised SHA-256 digest. The decoded package contains the preset followed by zero or more filename and image pairs. Each field starts with a big-endian unsigned 32-bit length.

Each PCM packet has three big-endian 64-bit values. These are the frame counter, monotonic send time and first-sample presentation time in desktop milliseconds. The payload holds 960 interleaved stereo frames at 48 kHz, signed 16-bit little-endian. Counter discontinuities flush buffered samples. Android measures clock offset, round trip, jitter, render time and audio output delay. It requests 40–240 ms of lead and corrects drift gradually. Positive estimated skew means Android expects to play late. Extra processing inside the projector or speakers can still add delay. Performance reports identify the rendered asset and report FPS, width, PSS memory, thermal status and failure or overload.

For hardware acceptance, try all three modes, manual and automatic preset changes, pause/resume, a seek, loss of Wi-Fi and projector sleep. Check audio fallback by disconnecting during projector-only playback. Record `adb shell dumpsys meminfo dev.cofob.projector` while idle, after startup and after two hours of cycling. Compare PSS with the intended 30 MiB idle, 80 MiB active and 120 MiB peak targets. Measure on the target GPU before relying on these budgets.

## Windows desktop

Enable **Connect at startup** to reconnect using the saved address. If the address changes, disconnect and select the projector again.

Projection uses the Windows mixer with FFmpeg. Pairing during a track switches to the mixer and restores the playback position and pause state. Press **Ctrl+T** to open the visualizer. The arrow keys step through presets, **B** opens the preset browser and **F** toggles full screen. Mode and preset changes also reach the receiver. **Ctrl+Shift+T** starts an independent local visualizer for a microphone or system audio.

Under **Settings → Projector**, select a local .exe or .ps1 file and save. PowerShell scripts use the normal Windows execution policy. The same three environment variables as on the Mac are available. The projector connection must be enabled for automatic hook execution.
