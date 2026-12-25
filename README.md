<p align="center"><img src="docs/icon.png" width="112" alt="MusicSync icon"></p>

<h1 align="center">MusicSync</h1>

<p align="center">A native music player for Navidrome and other OpenSubsonic servers.<br>Mac · iPad · Windows · Android projector</p>

<p align="center">
  <a href="https://github.com/cofob/musicsync/releases/latest">Download</a> ·
  <a href="Windows/README.md">Windows</a> ·
  <a href="Android/README.md">Android projector</a> ·
  <a href="Web/README.md">Web renderer</a>
</p>

![MilkDrop visualizer on Windows](docs/windows-visualizer.webp)

<p>
  <img src="docs/windows.webp" width="49%" alt="Home on Windows">
  <img src="docs/screenshot.webp" width="49%" alt="Library on the Mac">
</p>

## MilkDrop, to the pixel

The visualizer is our own MilkDrop engine for Direct3D 11, Metal, OpenGL ES and WebGL 2. We drew 10,347 presets with the same sound and compared 91 frames of each with the original MilkDrop 2.25c:

| Engine | Presets drawn | Presets equal in every pixel |
|---|--:|--:|
| **MusicSync** | **10,347** | **10,347** |
| projectM 4.1.8 | 10,269 | 25 |
| Butterchurn 2.6.7 | 8,923 | 31 |

It is the closest to the original of the engines that we tested. We did not test MilkDrop3, foo_vis_milk2 or MDropDX12.

<sub>December 2026, 256×192, RTX 5080, Direct3D 11 and OpenGL ES in the Exact profile. On Metal, 2,096 presets were compared, all equal. The default Performance profile is faster and can differ a little. [Method and limits](Renderer/PARITY.md).</sub>

- A frame takes 0.49 ms at 1080p, against 1.32 ms in the original ([measurements](Renderer/PARITY.md#speed-against-the-other-engines)).
- 550 presets are included, and 9,795 more download with their shaders already compiled.
- Modes that follow projectM and Butterchurn.
- Presets that fit the mood of the song, and options against flashing.
- The picture on an [Android projector](Android/README.md), with sound if you want.

<img src="docs/windows-presets.webp" width="100%" alt="Preset browser on Windows">

## Player

- Gapless playback, crossfade, beat-matched AutoMix, equalizer and ReplayGain.
- Synced lyrics, music videos, podcasts and internet radio.
- Mixes, stations and AutoPlay that are made on your device.
- Offline downloads, smart playlists and a remote control in the browser.
- Sync to an iPod classic with its stock firmware (Mac and Windows).

## Install

All files are in the [latest release](https://github.com/cofob/musicsync/releases/latest). Update the projector and the desktop app together.

| | File | Needs |
|---|---|---|
| Mac | `MusicSync.zip` | macOS 15, [FFmpeg](https://ffmpeg.org) for conversion |
| iPad | `MusicSync-iPad.ipa` | iPadOS 26, a sideloading tool |
| Windows | `MusicSync-Setup-x64.msi` or `MusicSync-win-x64.zip` | Windows 11, build 22621. Includes FFmpeg under the GPL |
| Projector or TV | `MusicSync-Android.apk` | Android 11 |

### Mac

This installs or updates the app. It is not notarized, but macOS does not block a file from `curl`:

```sh
curl -fLo /tmp/MusicSync.zip https://github.com/cofob/musicsync/releases/latest/download/MusicSync.zip && { pkill -x MusicSyncApp; while pgrep -xq MusicSyncApp; do sleep 1; done; } && rm -rf /Applications/MusicSync.app && ditto -xk /tmp/MusicSync.zip /Applications && open /Applications/MusicSync.app
```

### iPad

The app is not signed. Install it with [AltStore](https://altstore.io), [SideStore](https://sidestore.io) or [Sideloadly](https://sideloadly.io) and your Apple ID. Then turn on Developer Mode in Settings > Privacy & Security, and trust your Apple ID in Settings > General > VPN & Device Management. With a free Apple ID, refresh the app every 7 days.

## Build

For the Mac, with Xcode:

```sh
swift test
./scripts/bundle.sh   # build/MusicSync.app
```

For the iPad, open `iPad/MusicSync.xcodeproj`. The other parts have their own instructions: [Windows](Windows/README.md), [Android](Android/README.md), [web](Web/README.md), [renderer](Renderer/README.md).

## License

[cofob.dev License](https://cofob.dev/license/): non-commercial use with credit. See [LICENSE](LICENSE).
