# MusicSync for Windows

MusicSync for Windows 11 x64 uses WinUI 3 and .NET 10. The shared Swift libraries supply MilkDropKit, recommendations, beat and mood analysis, transition planning, iPod database and artwork support, lyrics parsing and browser remote logic. A native Direct3D 11 renderer drives a resize-aware DXGI swap chain.

## Install

Choose one installer for **Windows 11 x64, build 22621 or later**. Both install MusicSync under `%LOCALAPPDATA%\Programs\MusicSync` for the current user. Use the same format for updates and close the app first. To switch formats, uninstall MusicSync in **Settings → Apps → Installed apps** first. Uninstalling keeps the library, downloads and preferences.

- `MusicSync-Setup-x64.msi` uses Windows Installer and supports repair. For silent installation use `msiexec.exe /i MusicSync-Setup-x64.msi /qn /norestart`.
- `MusicSync-Setup-x64.exe` offers English and Russian setup screens and an optional desktop shortcut. Use `/S` to install silently. To extract a copy without registration, run `MusicSync-Setup-x64.exe /S /PORTABLE /D=C:\MusicSync-Test`. Supply an empty destination as the last argument.
- The ZIP can also be extracted into an empty folder. Run `MusicSync.exe` there.

## Try the public demo

Choose **MusicSync – Navidrome Demo** in the Start menu or run `MusicSync.exe --public-demo` from the application folder. It connects to the [public Navidrome demo](https://navidrome.org/demo/) in a separate read-only profile. Downloads, preferences and listening history stay on this computer. `--public-demo --preview` uses another isolated profile for comparing builds. Run without arguments for your own server.

## Player and library

- Select the artwork or title in the floating player to open Now Playing. Escape returns to the library. F11 toggles full screen. Open Lyrics or Up Next alongside the player. The gear menu switches between moving cover colors, a still background, a plain backdrop, blurred MilkDrop and synchronized muted server video.
- MiniPlayer hides the main window. Move the pointer over the square cover to reveal transport controls. Use the pin to toggle always-on-top, the queue button to expand the list, and Escape to return.
- Home uses the shared Swift recommendation engine. Open a mix to play, shuffle or save its songs. Choose **New mixes** to refresh the selection. **Not for Me** and its undo action affect suggestions for this account on this PC. Use **Ctrl+F** for search and **Alt+Left** to go back.
- Click the tray icon for artwork, playback, volume, a seek bar and the next five songs. Right-click for window actions. Record system-wide shortcuts or restore the defaults in **Settings → Shortcuts**.
- On Songs, select a heading to sort, drag to reorder, or right-click a heading to choose columns. Select multiple rows using Shift or Ctrl. **Ctrl+I** opens song information. Favorite and rating edits require a writable account.
- Drag songs or albums to Up Next, Downloads, a playlist or iPod. Change an owned playlist's order by dragging rows with its search cleared. Use the playlist menu to rename, edit visibility or delete. Removal and deletion require confirmation.
- Use **Ctrl+,** to open Settings. Search by page or control. Appearance controls the sidebar, cover size and row spacing. Playback includes equalizer, transition, output and loudness choices.
- **Library** shows sync progress, the last successful refresh, database size and any skipped items. Background checks run while the app is open on an unmetered connection. Enable thumbnail and lyric downloads separately. **Advanced** controls cache limits, network permissions, diagnostics and the settings reset.
- **Smart playlists** supports nested rules, sorting, limits, live matching and frozen results. Pin an album or playlist for offline use. **Downloads** includes manual and automatic transfers, pause, retry and storage budgets. Automatic cleanup protects files saved or pinned manually.
- **Internet radio** plays station streams. **Podcasts** supports episode downloads and resume positions. Editing requires server permissions.
- Select songs to save originals or convert with FFmpeg. Use the Windows share sheet for files or MusicSync links. Public links require a writable server with sharing support. Review and revoke them in **Settings → Sharing**.

## Visualizer

Click the visualizer icon on the player bar or in Now Playing or MiniPlayer. Move the pointer or tap to reveal playback, seek, mode, lyrics and preset controls. Right-click MilkDrop or open **Presets** to browse the collection, adjust rotation or import presets and textures. Hover over a thumbnail for a live preview. The main preset keeps rendering while you browse.

| Shortcut | Action |
| --- | --- |
| Ctrl+T | Open the playback visualizer in its own window |
| Ctrl+Shift+T | Open the standalone source picker |
| P | Pin or auto-hide visualizer controls |
| I | Show or hide resolution and frame rate |
| B | Browse MilkDrop presets |
| Left / Right / R | Previous, next or random preset |
| F or F11 | Toggle full screen in the visualizer window |
| O | Load one local preset in the separate window |
| Ctrl+F, arrows, Home, End, Page Up, Page Down | Search and navigate the preset browser |
| Enter / Escape | Choose a preset or dismiss the browser |

The normal visualizer follows MusicSync through its playback mixer or Windows process loopback. Standalone capture requires choosing system audio or a microphone. The standalone window has its own audio source. **Settings → Visualizer** controls frame rate, scale, blending, preset packs, announcements, synced lyrics and brightness limiting. **Wrap long titles and lyrics** shows long MilkDrop text on several lines, also on a projector. It is off by default because the original MilkDrop cuts such text with “…”. **Match display** follows the monitor refresh rate when the GPU can keep up. **Effect rate** (30, 60 or 120 steps per second, default 60) sets how fast and strong MilkDrop effects are. It is the same on a monitor and a projector. A faster monitor shows mixtures of the last two steps.

The Windows renderer caches compiled Direct3D shaders and can precompile imported presets or generate previews from Settings. **Get more presets** downloads the chosen categories from `musicsync-cache.cfb.wtf` with their compiled shaders, pictures and measurements. If that server has nothing for this version, the app downloads the collection from GitHub and prepares it itself. The preview device runs independently of the player.

Preset rotation supports manual steps, a timer, detected song sections and mood matching. Local analysis of streamed tracks can temporarily download audio over an unmetered connection. The timer provides a fallback when a song cannot be analyzed. Reduce flashing excludes unmeasured presets and those flagged during a test clip. Different music can produce different results. Presets with damaged code, missing shaders or images, or an empty picture stay hidden. Turn on **Include broken presets** to load them. The preset browser then shows what is wrong with each one. **Compatibility** selects MilkDrop Original, projectM or Butterchurn. The last two show presets as projectM 4 does and as Butterchurn does in a browser. The choice also applies to projectors. Direct3D 11 always draws every pixel of MilkDrop Original, so only projectors have a render profile (below). Import only trusted files.

## Comparing the interfaces

Run `dotnet run --file Windows/CompareUI.cs` from the repository root with .NET 10. Open `build/UI-comparison.html` to browse the numbered Swift and WinUI sources side by side. `Windows/UI-map.txt` records the entry points and current differences for each view. The report checks for missing mappings and stale method names. Text matches help find controls with the same label. They cannot establish semantic or visual parity. The report contains source code and stays out of the app package.

## Try the local demo

Run `MusicSync.exe --demo` from the published folder. The app starts a temporary OpenSubsonic test server on a random loopback port. Double-click a song to play. Try Albums, Favorites, Playlists, Up Next and Downloads. The 24 short instrumental tracks, cover art and example lyrics are generated locally. Server changes reset on exit. The demo has separate local storage and never needs real credentials. Share links from the demo work only while the local server is running on this PC. The video fixture runs in the smoke test. Server jukebox playback requires a compatible server.

Run without arguments for a real account. Enter the server base URL, username and password. Prefer HTTPS. The app uses Windows PasswordVault and an account-specific SQLite mirror under LocalAppData.

## Build from a Windows checkout

Use a native Windows filesystem and a fresh PowerShell session with Git, Swift 6.3 or later for Windows, .NET 10 SDK, Visual Studio 2022 C++ x64 Build Tools, Windows 11 SDK, and CMake 3.24 or newer. Ensure Swift's runtime directory is on PATH.

```powershell
./Windows/build.ps1 -FFmpeg C:/tools/ffmpeg.exe -FFmpegLicense C:/tools/LICENSE -SmokeTest -RendererTest
```

The script tests the shared Swift package and .NET integration, publishes a portable build and ZIP, and creates `build/MusicSync.msix`. Use the ZIP for direct execution. To distribute an installable MSIX, pass a matching `-Publisher` and `-CertificateThumbprint`. FFmpeg and the license path are optional. Providing them enables conversion tests and includes them with the app.

To create the MSI and EXE, install NSIS 3 with Unicode support and the WiX command line tool with its matching UI extension. Run the following in the repository root with .NET 10. Either compiler option can be omitted. `-CertificateThumbprint` signs all requested installers. Local builds without a signing certificate can trigger an unknown publisher warning.

```powershell
dotnet tool install wix --version 5.0.2 --tool-path build/wix
./build/wix/wix.exe extension add WixToolset.UI.wixext/5.0.2
./Windows/build.ps1 -Wix ./build/wix/wix.exe -MakeNSIS "C:/Program Files (x86)/NSIS/makensis.exe" -FFmpeg C:/tools/ffmpeg.exe -FFmpegLicense C:/tools/LICENSE
```

Both installers package the same publish folder. If bundling FFmpeg, include its matching license. For a build from a previously published folder, use `dotnet run --file Windows/BuildInstaller.cs -- <folder> <output.msi> <path-to-wix.exe>` or pass an `.exe` destination and `makensis.exe`. The output must be outside the source folder.

Run `-SmokeTest` on an interactive desktop for an isolated test of WinUI, settings, playlists, queue, playback, lyrics and MiniPlayer. FFmpeg enables the generated audio and video fixtures. `-RendererTest` also tests the preset collection, live resizing, full-screen presentation, the preset browser and controls. See [renderer checks](../Renderer/README.md) for cross-platform frame comparisons. Test screenshots and results go under `%TEMP%\MusicSync-smoke-<pid>`. Swift 6.4.4 uses `swift test --build-system native` to discover the Windows tests.

## Playback and remotes

- Select a WASAPI output in **Settings → Playback**. These modes, device conversion and Android projection require FFmpeg beside the executable or on PATH. Playback starts as soon as the first second is decoded, while the rest of the track still downloads. The mixer keeps decoded tracks in memory, which can be expensive for long recordings. Tracks longer than about 12 minutes use Windows playback instead.
- In MilkDrop, open **Presets → Browse presets** and star any thumbnail. Choose **Favorites** to search your saved presets. The Presets menu also lets you star the current preset and enable **Rotate favorites only**. Manual selection stays available for other presets. If no favorites are eligible, rotation uses the available library.
- Open **Settings → Projector** on a trusted LAN. Open the [Android receiver](../Android/README.md), choose its name from the mDNS list or enter its address. Compare the codes, select **Allow** on the projector, then **Codes match** on Windows. The PC opens a TCP connection to port 8687 on Android. It has no encryption. Both apps must use projector protocol 3. No inbound desktop TCP rule is needed. The receiver gets audio samples even in desktop-only mode. Projector scripts are optional local programs.
- With Android receiver 1.1, the mixer reads ahead automatically and uses the WASAPI playback position to schedule sound and visuals. Projector settings show the round trip, jitter and requested lead in milliseconds. Estimated skew is positive when Android expects to play late. Extra processing inside the display or speakers can still add delay. Older receivers continue to work without scheduled playback.
- Browser remote uses unencrypted HTTP on TCP 49807. Use only on a trusted network. Swift is required for pairing.
- Open **Manage queue → Server queue** to save or restore a queue. Saving replaces the server queue. Automatic queue saving is opt-in. The player can offer to resume a newer server queue and remembers dismissed offers.

### Text font

**Settings → Visualizer** has separate **Lyrics text** and **Announcement text** settings: font, size and style. They apply to all visualizer styles, here and on projectors. The projector does not need the font, because this PC sends the drawn text as a small picture. An older Android receiver keeps its own font.

### Several projectors

Choose **Settings → Projector → Add projector…** for each device. **Several projectors → Picture** sets what they show:

- **Same picture** (default): this PC draws once and sends the same H.264 frames to all projectors for the same moment. The slowest projector limits the bitrate and the size.
- **Same preset, drawn separately**: the presets change together. Each projector has its own rendering location and resolution, so small random details can differ.
- **Separate presets**: each projector has its own rotation. **Preset control** selects one of them for manual changes.

Each projector has its own sound switch. Playback scripts run once for each connected projector. macOS supports one projector.

## Projector presets

Use **Settings → Visualizer → Preset library → Import…** to select a .milk file and its PNG, JPEG or BMP textures together. Files with existing names are skipped. **Get more presets** downloads additional collections. Select an entry and choose **Show on projector**. In **Settings → Projector → Projector presets**, search or double-click a preset, step backward or forward, or choose Random. The rotation schedule, favorites, blending and brightness controls also affect the desktop visualizer.

Android requests the selected preset over the paired connection on a cache miss. The receiver caches up to 16 packages. The desktop can include up to eight referenced textures from the import folder in a 2 MiB package. **Compile ahead** prepares the desktop renderer. With a compatible receiver, Windows also predicts the next rotation entry, translates the shader stages for GLES, and sends the package in the background. The Android GPU driver links the program. Check **Next preset ready** in projector settings.

**Render profile** in **Settings → Projector → Rendering location** applies to MilkDrop Original when the projector draws. **Performance** (default) uses the fast functions of its GPU and looks about the same. **Original** has the full mesh of MilkDrop and the order of its calculations. **Exact (slow)** gives every pixel of the original, many times slower. The last two do not use frames computed on this PC. With automatic rendering a preset that is too slow then moves to video. The learned speeds and skipped presets are kept for each profile.

For native rendering, choose **Automatic** under **Resolution**. The mixer prepares 300–480 ms of audio for the paired receiver. Under **Rendering location**, **Automatic** draws on the projector while it is fast enough, then computes on this PC, then streams video. Before a preset starts, the PC has measured its work: shader operations, texture reads, painted area, lines, processor time and network size. From that it predicts the time on the projector and chooses the place and the resolution. It learns the speed of this projector, single presets and the load at which it gets hot from the reports of the projector (`projector-model.json`). **Reset** under **Performance history** clears this. **Priority** decides what gives way first: balanced, picture quality (at least 854 px on the projector, 1280 × 720 video), low network use or low load on this PC (both 640 × 360 video). The picture fades between the places. **Compute on this PC** analyzes the sound and runs the preset code, waves and shapes on the PC. The projector only draws the result, at its own resolution. This helps with presets that are too slow for its CPU. It needs a receiver with this feature. The projector computes the preset itself if the frames stop or a preset is too large for the network. Slow presets have a separate history in this mode. **Load** shows the network traffic and the CPU and GPU use of the projector and this PC in every mode. To render on the PC, choose **Stream video from this PC** and select 640 × 360, 854 × 480, or 1280 × 720. The PC uses H.264 at 30 FPS. With PC-only audio, no sound goes to the projector while it shows video or computed frames. With a compatible receiver the video renders 460–640 ms ahead of playback. **Video bitrate** limits the stream to 1–20 Mbit/s. **Automatic** follows the size and the priority: 2.5, 4 or 7 Mbit/s, up to 14 Mbit/s for picture quality and from 1.2 Mbit/s for low network use. It goes down before the size does when the stream cannot keep up. Live loopback cannot supply future samples. The video status shows queued frames and late frames discarded in the latest reporting period. Lower the resolution if the link cannot sustain the stream.

## Device testing

Back up the device and close other music managers first. Open iPod to inspect capacity and search a stock iPod database by song, album, artist or playlist selection. Open a collection or drop tracks on iPod to review a transfer. Inspect album art and play tracks directly from a connected device. Choose encoding, conversion workers, lyrics, Sound Check and reserved free space in **Settings → iPod Sync**. Stock firmware needs a Windows-writable disk, an existing supported iTunesDB and a 16-digit FireWire GUID. Use AAC for stock firmware or FLAC/Opus for a device with a .rockbox directory. Transfers are additive. Syncing a named playlist to Rockbox also creates or updates an M3U8 file under Playlists/MusicSync. Verify the files and eject via Windows. Fixture tests cover transfers and backups. Physical device compatibility is unverified.
