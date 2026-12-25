# MusicSync Projector

![Android projector connected to the Windows sender](../docs/projector.png)

The Android receiver runs fullscreen on Android 11 or later with OpenGL ES 3.0. It accepts a connection from one Mac or Windows PC on the same LAN. MusicSync sends samples from its own player, the selected preset and the settings it needs to draw. Server jukebox playback and the standalone microphone or other-app visualizer are outside this session.

## Internet radio and MPD on Android 1.3

Open **Internet radio** on the receiver and enter a direct HTTP or HTTPS audio URL or an HLS playlist ending in `.m3u8`. A web player page will not work. The app remembers the last URL on this device. Radio Play returns to the live stream after a pause.

For **MPD**, enter the server name or IP and control port (usually 6600). Enter an optional password for this session. Use a trusted network because MPD commands and the password travel in plain text. The audio URL must point to a separate stream. Leave it empty to use `http://<host>:8000/`. One example for an MPD build with the LAME encoder is

```conf
audio_output {
    type "httpd"
    name "MusicSync"
    encoder "lame"
    port "8000"
    bitrate "192"
    format "48000:16:2"
}
```

Enable the output and make sure the receiver can reach both ports. See the [MPD HTTP output reference](https://mpd.readthedocs.io/en/stable/plugins.html#httpd). Connect follows the current MPD state. Play, Pause, Previous and Next affect the server queue. **Stop listening** only disconnects this receiver.

Press OK or Menu to show controls. Cycle between MilkDrop, Spectrum and Oscilloscope with the visualizer button. Choose **Preset** to browse the bundled library. **Preset → More presets** downloads categories of the Cream of the Crop collection from `musicsync-cache.cfb.wtf`, about 6 KB for each preset. Their shaders are already translated, but the driver of the device still compiles them. They stay on the device until you clear their mark. An update of the app with another renderer removes them, because they would not work. Left and Right change the MilkDrop preset in full screen. The visualizer samples decoded PCM using the audio output clock. No microphone permission is needed.

Standalone playback runs in the foreground. It suspends desktop discovery and playback until you stop listening. Back opens the controls, then Back again returns to the paired receiver. Pairing is preserved.

## Pairing

1. Update both apps. Protocol 3 does not connect to earlier releases, and devices paired with them need to be paired again. Open MusicSync on the projector and keep it in the foreground.
2. On the computer, open **Settings → Projector**. Enable projection on macOS. Select the projector from the mDNS list or enter the IP shown on Android. The desktop initiates TCP 8687 to Android. No inbound TCP rule is needed on the computer.
3. Check that the same 6 digits appear on both screens. Select **Allow** on the projector, then **Codes match** on the computer. Reject unexpected requests. A black screen is normal when music is paused.
4. Start playback on the desktop. Use **Settings → Visualizer** and the normal desktop visualizer controls to change the picture. The Mac window can be closed. Press Menu or the D-pad center to open connection settings, and Info for display diagnostics.

Both devices remember a random identifier of the other device. To change computers, choose **Forget computer** on Android. To change projectors, forget the saved projector on the desktop. The connection has no encryption. Anyone on the same network can read the music and track names, or copy an identifier and pose as the paired computer. Keep the projector on a trusted LAN. Even with **Desktop only**, the paired device receives reconstructable music samples. Only pair a device you control.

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
| `MUSICSYNC_RECEIVER_ID` | Random identifier of the paired device, Windows only |
| `MUSICSYNC_RECEIVER_HOSTS` | Addresses of all connected projectors, separated by commas, Windows only |

With several projectors, Windows runs the script once for each one. Use the host or the identifier to wake the right device, because devices of one model have the same name.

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

The receiver uses the shared [MilkDropKit renderer](../Renderer/README.md) with its own GLES 3 shader, mesh, feedback, title, blur and brightness passes. Spectrum and the stereo oscilloscope use the same Swift geometry as Windows. The desktop selects the preset and sends caption timing, palette and rendering options. With `wrap` in the state, a caption that is too wide breaks into lines instead of ending with “…”. Standalone playback has the same option in the MilkDrop preset list under **Options**. **Compatibility** there is the state field `compat`: 0 MilkDrop Original, 1 projectM, 2 Butterchurn. **Render profile** is `renderProfile`, only for MilkDrop Original: 0 Performance (default), 2 Exact. With Exact the shaders calculate the original MilkDrop picture bit for bit on any GPU, which is many times slower. The receiver also takes 1, which keeps the order of the original's calculations. With OpenGL ES 3.2 that draws the same as 0, so no app offers it for the receiver. `profile` is the resolution. Senders also set `exact` for receivers that do not know `renderProfile`, and the receiver reads it when `renderProfile` is missing. `OriginalShaders.bin` in the package has the original's shader code for the bundled presets. Timing and local random choices may give slightly different pictures.

The Android engine has an 8 MiB EEL page budget. Custom preset files are limited to 1 MiB. Up to eight referenced local textures are resized to at most 512 pixels per side, within a 2 MiB combined asset limit. The receiver caches 16 preset packages. Use trusted presets.

Automatic normally starts at a 640-pixel long edge. During playback it checks short windows of at least 350 ms, including preset blends. It steps down below 34 FPS on a 60 Hz display, or when sustained throughput leaves little headroom. It can step up after 20 seconds of smooth playback. After an overload it waits 90 seconds before it retries that resolution. On the Rockchip `rk3326_rgo` Projector the panel is limited to 30 FPS even though Android reports 60 Hz. This model renders on alternate display ticks in all profiles. Automatic starts at 426 px, evaluates 500 ms windows at a threshold of 27.6 FPS and can increase to 640 px if the SoC sensor is readable. Other models allow up to 60 FPS on the three lowest tiers. When EGL presentation timestamps are available, this projector schedules each frame four compositor ticks ahead and uses the same delay for PCM sampling. On other models severe thermal pressure caps rendering at 24 FPS. Android thermal events and the ten-second forecast trigger the cap. The forecast threshold is 0.85 to enter and 0.75 to exit. If the device has no thermal sensor, the frame budget still applies. Native display preserves the aspect ratio within 4096 pixels on the long edge and 3840 × 2160 total pixels.

The Rockchip projector uses Android thermal events. Firmware 31 provides these events even when the app cannot read the SoC sensor directly. Automatic reduces the long edge to 320 px at MODERATE. SEVERE limits native rendering to 20 FPS and video presentation to about 15 FPS. CRITICAL limits native rendering to 10 FPS and admits only independent video frames. Audio continues. Recovery has a 15-second hold to reduce oscillation. If the SoC sensor is readable, 74.5, 78 and 79.5 °C also trigger these stages. The app does not change the fan or the device shutdown threshold.

Independent per-pixel equations can run in four parallel row bands. Programs that depend on the previous vertex, write shared state or use random numbers run sequentially. Simple transforms also stay on the render thread.

In the profile **Performance**, Android uses a 32 × 24 warp grid and a 24 × 18 composition grid. The profiles **Original** and **Exact** have the grids of MilkDrop. Automatic up to 854 px skips the mip chain on the feedback surface. This can change fine details in effects that sample smaller mip levels. In this mode the brightness limiter builds its mip chain from a filtered image at one quarter of each dimension. The final limit still applies to every pixel of the original frame. Other profiles use the full mip chain. Automatic shortens blends to at most 650 ms at 640 px and 250 ms at 426 px.

At the lowest automatic tier a sustained rate below 30 FPS (28 FPS on this projector) can trigger a slow preset report after warm-up. Fixed profiles use 20 FPS for five seconds. Manual selections stay until the next selection or scheduled change. An unavailable preset falls back to Spectrum. Reset history after replacing an excluded preset or changing projector hardware.

## Protocol and checks

Android advertises `_msdisplay._tcp` via DNS-SD. The Mac or PC opens a plain TCP connection. Its hello has `id` (64 random hex digits, saved) and `code` (6 random digits, shown on both screens while pairing). The receiver answers with its own saved `id` after **Allow**. Both sides save the other `id` and refuse a different one. Each frame starts with a signed big-endian 32-bit length. Positive lengths carry UTF-8 JSON, starting with hello v3 and sync 1. A length of −3864 identifies a PCM packet. State snapshots carry playback status, mode, caption, asset digest, audio routing and display options. An asset request can retrieve the current or announced next SHA-256 digest. With `prepare=1`, Windows can send an MSG1 package with translated GLES stages and the original source. Android links the shaders on a shared EGL context before the switch. The decoded package contains the preset followed by zero or more filename and image pairs. Each field starts with a big-endian unsigned 32-bit length.

Each PCM packet has three big-endian 64-bit values. These are the frame counter, monotonic send time and first-sample presentation time in desktop milliseconds. The payload holds 960 interleaved stereo frames at 48 kHz, signed 16-bit little-endian. Counter discontinuities flush buffered samples. Android measures clock offset, round trip, jitter, render time and audio output delay. With `buffered=1`, Windows reserves 300–480 ms of PCM. Network bursts raise the requested margin. It decays after ten quiet seconds. Legacy timing requests use 40–240 ms. Android corrects drift gradually. Positive estimated skew means Android expects to play late. Extra processing inside the projector or speakers can still add delay. Performance reports identify the rendered asset and report FPS, width, PSS memory, thermal status and failure or overload.

With `avc=1`, Windows can send Annex B H.264 access units of up to 1 MiB. The legacy length is −65536 minus the payload size. With `buffered=1`, a length of −2097152 minus the payload size precedes two big-endian 64-bit desktop timestamps in milliseconds (send and presentation), then the payload. Android holds up to 32 encoded frames, feeds MediaCodec near the deadline, and discards late output without breaking reference frames. Queue overflow waits for a new IDR.

The hello field `scene` is the version of the frame format (`SceneCodec.version`). A desktop with the same version can compute MilkDrop frames. The state then has `scene=1`. A length of −4194304 minus the payload size precedes the same two timestamps and one frame of at most 384 KiB. `SceneCodec.swift` defines the frame: a 36-byte header, then LZ4 data with one to four effect steps. Each step has its uniforms, warp coordinates, shapes and waves. Each frame is complete, so a late one can be dropped. The receiver reports `{"type":"scene"}` about once per second and after each change, with the digest of the preset whose shaders are ready, the canvas size, the wanted FPS, the most steps it can draw per frame, the queue and late frames. The desktop shows a new preset only after that report. With `overlap=1` in hello, the desktop sends no PCM while `live=1`, unless the projector plays the sound. After 500 ms without a frame the receiver reports `live=0` at once and computes the preset itself. It returns to the desktop frames when three are waiting. The desktop sends one step per frame for a preset that needs more than 20 Mbit/s. If that is still too much, the receiver computes the preset.

The `timing` message has `refresh`, the measured time between two panel refreshes in microseconds. The desktop makes frames for a whole number of refreshes, if that is within 3% of the wanted rate. The Rockchip panel runs at 60.38 Hz, so the video has 30.19 FPS. The receiver releases each video picture for every second refresh. A picture goes to the decoder 160 ms before its time, so that a large one is not late.

A receiver with `titles=1` in its hello accepts `{"type":"title","id":…,"data":…}` before a state. The data is a base64 PNG with white text on a transparent 16:9 canvas. The state field `title` has the same identifier. If it is empty or unknown, the receiver draws `caption` with its own font.

The state field `effect` is the number of effect steps per second (default 60). A 30 FPS projector draws two steps per frame, so effects are as strong as on a monitor. If a preset stays too slow at the lowest resolution, the receiver draws one step. Audio and per-frame code still run for every step.

Every two seconds the receiver sends `{"type":"usage"}` with the CPU load of all cores in percent, the Android thermal status and, if the GPU has a timer, the GPU load. A new connection from the paired computer replaces the old one at once. The desktop retries after one second.

With `overlap=1` a change between native drawing and video has no gap. The desktop starts the encoder in advance and sends `videoWidth` together with the preset. The receiver draws on, fades the first decoded picture in and reports `{"type":"picture","video":640}`. Then the desktop drops the preset. On the way back it keeps sending video until the receiver has drawn the preset and reports `video` 0. The state fields `floor` (lowest automatic quality level) and `moves` (the desktop can take over a slow preset) serve the automatic place. Performance reports add `target` FPS and the `heat` stage. They also carry `gpuUs` and `cpuUs` for each frame, `headroom` (100 is severe throttling, -1 unknown), the `steps` limit and the `screen` width. The state field `start` is the quality level that the desktop predicts for the preset. The state field `line` numbers the lyric line, so that two equal lines both appear. The desktop draws the text into video. The receiver draws it in every other mode.

MediaCodec sends video directly to a SurfaceView. The receiver stops native frame callbacks and PCM visualization while video hides them. It smooths small timing errors at 30 FPS and follows timestamp jumps of 20 ms or more immediately. The Windows encoder repeats headers and an IDR every 15 frames, or 30 with low network use. After critical thermal pressure, dependent frames resume only after the next IDR.

For hardware acceptance, try all three modes, manual and automatic preset changes, pause/resume, a seek, loss of Wi-Fi and projector sleep. Check audio fallback by disconnecting during projector-only playback. Record `adb shell dumpsys meminfo dev.cofob.projector` while idle, after startup and after two hours of cycling. Compare PSS with the intended 30 MiB idle, 80 MiB active and 120 MiB peak targets. Measure on the target GPU before relying on these budgets.

## Windows desktop

Enable **Connect at startup** to reconnect using the saved address. If the address changes, disconnect and select the projector again.

Projection uses the Windows mixer with FFmpeg. Pairing during a track switches to the mixer and restores the playback position and pause state. Press **Ctrl+T** to open the visualizer. The arrow keys step through presets, **B** opens the preset browser and **F** toggles full screen. Mode and preset changes also reach the receiver. **Ctrl+Shift+T** starts an independent local visualizer for a microphone or system audio.

Under **Settings → Projector**, select a local .exe or .ps1 file and save. PowerShell scripts use the normal Windows execution policy. The environment variables above are available. The projector connection must be enabled for automatic hook execution.
