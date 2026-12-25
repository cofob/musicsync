#if os(macOS)
import CryptoKit
import Foundation
import MilkDropKit
import Observation
import Playback
import Support

/// Owns the visualizer while projecting, even without an open player window.
@MainActor @Observable final class Projector {
    unowned let app: AppModel
    let server = ProjectorServer()
    let hooks = ProjectorHooks()
    let controller = MilkDrop.app()
    var enabled = UserDefaults.app.bool(forKey: "projectorEnabled") {
        didSet {
            UserDefaults.app.set(enabled, forKey: "projectorEnabled")
            start()
        }
    }
    private(set) var metrics = ""
    private(set) var timing = ""
    private(set) var load = ""
    /// Where the projector's frames are computed, while the setting is on.
    private(set) var sceneReport = ""
    @ObservationIgnored private var scene: ProjectorScene?
    @ObservationIgnored private var loadReport: [String: Any] = [:]
    @ObservationIgnored private var sceneTarget = ProjectorScene.Target()
    @ObservationIgnored private var sceneCaption = ""
    @ObservationIgnored private var sceneLine = -1
    /// The digest of the preset that the projector must compute.
    @ObservationIgnored private var refused = ""
    @ObservationIgnored private var preset = Data()
    @ObservationIgnored private var schedule = ProjectorSchedule()
    private var nowMs: Int64 { Int64(DispatchTime.now().uptimeNanoseconds / 1_000_000) }
    private(set) var excluded = Set<String>()
    private(set) var audioError = ""
    private(set) var fallback = false
    var device: String { server.device }

    @ObservationIgnored private var task: Task<Void, Never>?
    @ObservationIgnored private var lyricsTask: Task<Void, Never>?
    @ObservationIgnored private var lyrics: Lyrics?
    @ObservationIgnored private var track: String?
    @ObservationIgnored private var section: Int?
    @ObservationIgnored private var announced = Date.distantPast
    @ObservationIgnored private var playing = false
    @ObservationIgnored private var pausedAt: Date?
    @ObservationIgnored private var pausedTrack: String?
    @ObservationIgnored private var lastState = Data()
    @ObservationIgnored private var reloadTask: Task<Void, Never>?
    @ObservationIgnored private var loadingAsset = false
    @ObservationIgnored private var lastChange = Date.distantPast
    @ObservationIgnored private var entry: PresetLibrary.Entry?
    @ObservationIgnored private var asset = ""
    @ObservationIgnored private var digest = ""
    @ObservationIgnored private var historyKey = ""
    @ObservationIgnored private var history: [String: String] = [:]
    @ObservationIgnored private var lastOptions: PresetCycler.Options?
    @ObservationIgnored private var lastPosition: Double?
    @ObservationIgnored private var stamp: Int64 = 0
    @ObservationIgnored private var output = AudioCapture()
    @ObservationIgnored private var cursor: Int64 = 0
    @ObservationIgnored private var ready = Date.distantPast
    /// Automatic: this Mac computes the present preset, because the projector was too slow.
    @ObservationIgnored private var moved = false
    /// The projector needs no sound while computed frames arrive.
    @ObservationIgnored private var silent = false
    @ObservationIgnored private var audioMode = "desktop"
    @ObservationIgnored private var retry = Date.distantPast

    init(app: AppModel) { self.app = app }

    func start() {
        task?.cancel()
        reloadTask?.cancel()
        task = nil
        server.stop()
        playing = false
        pausedAt = nil
        pausedTrack = nil
        guard enabled else { return }
        server.onChange = { [weak self] connected in self?.connection(connected) }
        server.onMessage = { [weak self] message in self?.receive(message) }
        server.start()
        reloadTask = Task { [weak self] in
            for await _ in NotificationCenter.default.notifications(named: VisualizerSettings.presetsChanged) {
                guard let self, !Task.isCancelled else { break }
                self.controller.reload()
                self.entry = nil
            }
        }
        task = Task { [weak self] in
            var tick = 0
            while !Task.isCancelled {
                guard let self else { return }
                if tick == 0 { update() }
                let streaming = playing && server.connected
                if streaming && app.player.isPlaying { packet() }
                tick = streaming ? (tick + 1) % 5 : 0
                try? await Task.sleep(for: .milliseconds(streaming ? 20 : 100))
            }
        }
    }

    private func resetScene() {
        scene = nil
        sceneTarget = .init()
        (sceneCaption, sceneLine) = ("", -1)
        refused = ""
    }

    private func connection(_ connected: Bool) {
        resetScene()
        sceneReport = ""
        app.player.visualizers += connected ? 1 : -1
        app.player.mixer.equalizer.projectsAudio = connected && server.scheduled
        schedule = ProjectorSchedule()
        timing = ""
        loadReport = [:]
        lastState = Data()
        entry = nil
        digest = ""
        metrics = ""
        track = nil
        loadingAsset = false
        lastPosition = nil
        ready = .distantPast
        lastOptions = nil
        if !connected {
            setAudio("desktop")
            controller.excludeFromRotation([])
            excluded = []
            historyKey = ""
            fallback = false
            lyricsTask?.cancel()
        } else {
            update()
        }
    }

    private func update() {
        let player = app.player
        let nowPlaying = player.isPlaying && player.remote == nil && player.current != nil
        // Debounce deck handovers and seeks before treating a gap as a pause.
        if nowPlaying {
            if !playing {
                hooks.run(pausedTrack == player.current?.id ? .resume : .start, device: device)
                pausedTrack = nil
                lastPosition = nil
            }
            playing = true
            pausedAt = nil
        } else if playing {
            if pausedAt == nil { pausedAt = Date() }
            guard let pausedAt, -pausedAt.timeIntervalSinceNow > 0.45 else { return }
            playing = false
            pausedTrack = player.current?.id
            hooks.run(pausedTrack == nil ? .stop : .pause, device: device)
        } else if pausedTrack != nil && player.current == nil {
            hooks.run(.stop, device: device)
            pausedTrack = nil
        }
        guard server.connected else { return }
        let d = UserDefaults.app
        let audible = d.string(forKey: "projectorOutput") ?? "desktop"
        let muted = audible == "projector" && -ready.timeIntervalSinceNow < 2
        setAudio(!playing || audible == "desktop" ? "desktop" : (muted ? "projector" : "both"))
        let profile = d.object(forKey: "projectorProfile") as? Int ?? -1
        let avoid = d.object(forKey: "projectorAvoid") as? Bool ?? true
        let automatic = d.bool(forKey: "projectorAuto")
        let compatibility = Compatibility(rawValue: d.integer(forKey: VisualizerSettings.compatibility)) ?? .original
        // The other engines have one profile.
        let renderProfile = compatibility == .original ? RenderProfile(rawValue: d.integer(forKey: VisualizerSettings.projectorRenderProfile)) ?? .performance : .performance
        // Computed frames have no place for the pictures of other engines, and their mesh is coarser than the original's.
        let computable = server.drawsScenes && compatibility == .original && renderProfile == .performance
        let computes = (automatic ? moved : d.bool(forKey: "projectorCompute")) && computable
        // Presets too slow for the projector alone can be fast when this Mac computes them.
        let key = "projector.1.MilkDropKit.\(server.pin).\(profile).\(avoid)" + (automatic ? ".auto" : computes ? ".mac" : "") + (compatibility == .original ? "" : ".\(compatibility)") + (renderProfile == .performance ? "" : ".\(renderProfile)")
        if historyKey != key {
            historyKey = key
            history = avoid ? (d.dictionary(forKey: key) as? [String:String] ?? [:]) : [:]
            applyHistory()
            entry = nil
        }
        let mode = d.string(forKey: VisualizerSettings.mode) ?? "milkdrop"
        let limit = d.object(forKey: VisualizerSettings.limitBrightness) as? Bool ?? VisualizerSettings.systemReducesMotion
        let follows = d.bool(forKey: VisualizerSettings.sections)
        var options = PresetCycler.Options()
        options.cycle = (d.object(forKey: VisualizerSettings.cycle) as? Bool ?? true) && !(follows && !(player.sections ?? []).isEmpty)
        options.seconds = d.object(forKey: VisualizerSettings.cycleSeconds) as? Double ?? 20
        options.blend = d.object(forKey: VisualizerSettings.blend) as? Double ?? 2.7
        options.shuffle = d.object(forKey: VisualizerSettings.shuffle) as? Bool ?? true
        options.builtIn = d.object(forKey: VisualizerSettings.builtIn) as? Bool ?? true
        options.broken = d.bool(forKey: VisualizerSettings.broken)
        options.compatibility = compatibility
        options.favorites = PresetFavorites.shared.rotation
        if case .server(let song)? = player.current {
            options.preferred = SongPresets.name(for: [song.title, song.album, song.artist])
        }
        options.reduceFlashing = VisualizerSettings.reducesFlashing
        options.limitBrightness = limit
        options.quality = d.object(forKey: VisualizerSettings.quality) as? Double ?? 1
        options.effectRate = d.object(forKey: VisualizerSettings.effectRate) as? Double ?? 60
        if options != lastOptions {
            if options.reduceFlashing, lastOptions?.reduceFlashing != true {
                Task {
                    await MilkDrop.fetchBuiltIn()
                    MilkDrop.precompiler.compileAll(finished: { self.controller.reload() }, progress: { self.controller.reload() })
                }
            }
            // The visualizer window shares the controller.
            controller.configure(options, profile: RenderProfile(rawValue: d.object(forKey: VisualizerSettings.renderProfile) as? Int ?? -1) ?? VisualizerSettings.defaultRenderProfile)
            lastOptions = options
        }
        let newTrack = track != player.current?.id
        if newTrack {
            track = player.current?.id
            announced = Date()
            lyricsTask?.cancel()
            lyrics = nil
            if case .server(let song)? = player.current {
                lyricsTask = Task {
                    let result = await app.lyrics(for: song)
                    if !Task.isCancelled { lyrics = result }
                }
            }
        }
        let part = player.sections.map { $0.lastIndex { $0 <= player.elapsed } ?? -1 }
        if playing && mode == "milkdrop" {
            if follows && (newTrack || (part != nil && part != section)) {
                if d.bool(forKey: VisualizerSettings.mood), let (mood,song) = player.analysis?.moods(at: player.elapsed),
                   controller.random(matching: mood.mixed(with: song, 0.3)) {
                    // Selection already made by the mood matcher.
                } else { controller.advance() }
            }
            controller.tick()
            if !controller.manuallySelected, let selected = controller.selectedEntry, excluded.contains(selected.name),
               -lastChange.timeIntervalSinceNow >= 10, controller.hasAutomaticPreset {
                lastChange = Date()
                controller.advance()
            }
        }
        section = part
        fallback = mode == "milkdrop" && !controller.hasAutomaticPreset && !controller.manuallySelected && !excluded.isEmpty
        let selected = mode == "milkdrop" && !fallback ? controller.selectedEntry : nil
        if selected != entry { setEntry(selected) }
        if loadingAsset && playing { return }
        var caption = "", captionSeconds = 4.0, line = -1
        if (d.object(forKey: VisualizerSettings.announce) as? Bool ?? true), -announced.timeIntervalSinceNow < 4,
           let current = player.current {
            caption = [current.artist, current.title].compactMap { $0 }.joined(separator: " – ")
        } else if (d.object(forKey: VisualizerSettings.lyrics) as? Bool ?? true), let lyrics,
                  let i = lyrics.line(at: player.elapsed + (sceneTarget.live ? Double(schedule.lead) / 1000 : 0)) {
            caption = lyrics.lines[i].text
            line = i
            if let start = lyrics.lines[i].start, i+1 < lyrics.lines.count, let next = lyrics.lines[i+1].start {
                captionSeconds = min(max(next - start - 0.2, 2), 10)
            }
        }
        let sends = computes && mode == "milkdrop" && !fallback && (digest.isEmpty || digest != refused)
        if !computes {
            if scene != nil { resetScene() }
            sceneReport = automatic || server.drawsScenes ? "The projector computes this preset." : d.bool(forKey: "projectorCompute") ? "Update MusicSync on the projector and this Mac to the same release to compute presets here." : ""
        } else if scene == nil {
            scene = ProjectorScene(send: { [weak self] in self?.server.scene($0, at: $1) },
                                   refuse: { [weak self] in self?.refused = $0 })
        }
        if !sends, computes { sceneReport = "The projector computes this preset." }
        if caption != sceneCaption || line != sceneLine {
            (sceneCaption, sceneLine) = (caption, line)
            scene?.title(caption, seconds: captionSeconds)
        }
        sceneTarget.blend = options.blend
        if sceneTarget.effect != options.effectRate {
            sceneTarget.effect = options.effectRate
            scene?.aim(sceneTarget)
        }
        silent = sends && server.drawsSilently
        let moves = automatic && !moved && computable && !digest.isEmpty
        let state: [String: Any] = [
            "scene":sends ? 1 : 0, "moves":moves,
            "floor":moves && profile < 0 && d.integer(forKey: "projectorPriority") == 1 ? 2 : 0,
            "type":"state", "playing":playing, "mode":fallback ? "spectrum" : mode, "profile":profile,
            "idle":d.object(forKey: "projectorIdle") as? Int ?? 60,
            "awake":d.object(forKey: "projectorAwake") as? Bool ?? true, "caption":caption, "captionSeconds":captionSeconds, "line":line,
            "wrap":d.bool(forKey: VisualizerSettings.wrapTitles), "compat":compatibility.rawValue,
            // `exact` is for receivers that do not know `renderProfile`. `profile` is the resolution.
            "renderProfile":renderProfile.rawValue, "exact":renderProfile == .exact,
            "audio":audible != "desktop" && audioError.isEmpty, "volume":1.0, "id":digest,
            "blend":options.blend, "effect":Int(options.effectRate), "limit":limit, "peaks":d.object(forKey: VisualizerSettings.peaks) as? Bool ?? true,
            "segmented":d.object(forKey: VisualizerSettings.segmented) as? Bool ?? true,
            "falloff":d.object(forKey: VisualizerSettings.falloff) as? Double ?? 1.6
        ]
        if let data = try? JSONSerialization.data(withJSONObject: state, options: .sortedKeys), data != lastState {
            lastState = data
            server.send(state)
        }
    }

    private func setEntry(_ selected: PresetLibrary.Entry?) {
        entry = selected
        moved = selected.map { places.contains($0.name) } ?? false
        loadingAsset = selected != nil
        digest = ""
        asset = ""
        preset = Data()
        guard let selected else { return }
        Task {
            let result = await Task.detached(priority: .utility) {
                ProjectorAsset(selected, textures: MilkDrop.userFolder)
            }.value
            guard entry == selected else { return }
            loadingAsset = false
            guard let result else { metrics = "Cannot read preset"; return }
            (asset,digest,preset) = (result.encoded, result.digest, result.preset)
            if let old = history[selected.name], old != digest {
                history[selected.name] = nil
                applyHistory()
            }
        }
    }

    /// Runs while the settings are open. Reports the network, processor and graphics use of both devices.
    func measureLoad() async {
        var usage = SystemUsage(), bytes = server.traffic, time = Date()
        defer { load = "" }
        while !Task.isCancelled {
            do { try await Task.sleep(for: .seconds(1)) } catch { return }
            let now = server.traffic, seconds = max(0.1, -time.timeIntervalSinceNow), mac = usage.sample()
            func rate(_ n: Int) -> Double { Double(n) * 8 / 1e6 / seconds }
            var lines: [String] = []
            if server.connected {
                lines.append(String(format: "Network: %.1f Mbit/s to the projector · %.2f Mbit/s back",
                                    rate(now.sent - bytes.sent), rate(now.received - bytes.received)))
                if let cpu = loadReport["cpu"] as? Int {
                    let gpu = (loadReport["gpu"] as? Int).map { "\(min(100, max(0, $0)))%" } ?? "not measured"
                    lines.append("Projector: processor \(min(100, max(0, cpu)))% · graphics \(gpu)")
                }
            }
            lines.append(String(format: "This Mac: processor %.1f%% MusicSync, %.0f%% total", mac.app, mac.total)
                + (mac.graphics.map { " · graphics \($0)% total" } ?? ""))
            load = lines.joined(separator: "\n")
            (bytes, time) = (now, Date())
        }
    }

    /// Presets that were too slow for the projector, so that Automatic computes them here at once.
    private var places: Set<String> {
        get { Set(UserDefaults.app.stringArray(forKey: historyKey + ".places") ?? []) }
        set { UserDefaults.app.set(newValue.sorted(), forKey: historyKey + ".places") }
    }

    func resetHistory() {
        places = []
        moved = false
        history = [:]
        applyHistory()
        UserDefaults.app.removeObject(forKey: historyKey)
    }

    private func applyHistory() {
        excluded = Set(history.keys)
        controller.excludeFromRotation(excluded)
    }

    private func receive(_ msg: [String: Any]) {
        switch msg["type"] as? String {
        case "ready": ready = Date()
        case "usage": loadReport = msg
        case "timing":
            guard server.scheduled, let lead = msg["lead"] as? Int, let rtt = msg["rtt"] as? Int,
                  let jitter = msg["jitter"] as? Int else { return }
            schedule.update(requested: lead)
            timing = "RTT \(max(0,min(999,rtt))) ms · jitter \(max(0,min(200,jitter))) ms · lead \(schedule.lead) ms"
            if let skew = msg["skew"] as? Int {
                timing += " · est. skew \(max(-500, min(500, skew))) ms"
            }
        case "clock":
            guard let echo = msg["sent"] as? Int64 else { return }
            server.send(["type":"clock", "sent":echo, "mac":DispatchTime.now().uptimeNanoseconds / 1_000_000])
        case "asset":
            guard !digest.isEmpty, msg["id"] as? String == digest else { return }
            server.send(["type":"asset", "id":digest, "data":asset])
        case "scene":
            guard let scene, let width = msg["width"] as? Int, let height = msg["height"] as? Int, let fps = msg["fps"] as? Int else { return }
            // Until the shaders of the next preset are ready, continue with the last one.
            if !digest.isEmpty, msg["id"] as? String == digest { (sceneTarget.id, sceneTarget.preset) = (digest, preset) }
            sceneTarget.width = max(16, min(4096, width))
            sceneTarget.height = max(16, min(4096, height))
            sceneTarget.fps = max(5, min(60, fps))
            sceneTarget.live = msg["live"] as? Int == 1
            sceneTarget.steps = min(4, max(1, msg["steps"] as? Int ?? 4))
            scene.aim(sceneTarget)
            if digest != refused {
                sceneReport = sceneTarget.live ? "Computed on this Mac · \(sceneTarget.width) × \(sceneTarget.height) · \(sceneTarget.fps) FPS"
                    : "The projector computes this preset."
            }
        case "performance":
            guard let entry, !digest.isEmpty, msg["id"] as? String == digest,
                  let fps = msg["fps"] as? Int, let width = msg["width"] as? Int else { return }
            let failed = msg["failed"] as? Bool == true, hot = msg["heat"] as? Int ?? 0 > 0
            if !failed, !moved, server.drawsScenes, UserDefaults.app.bool(forKey: "projectorAuto"), hot || msg["heavy"] as? Bool == true {
                // Heat passes, so it only counts until the next preset.
                moved = true
                if !hot { places.insert(entry.name) }
                return
            }
            metrics = failed ? "Cannot load \(entry.name)" : "\(width) px • \(fps) FPS"
            if let memory = msg["memoryMiB"] as? Int, memory > 0 { metrics += " • \(memory) MiB" }
            guard failed || msg["heavy"] as? Bool == true,
                  UserDefaults.app.object(forKey: "projectorAvoid") as? Bool ?? true else { return }
            history[entry.name] = digest
            UserDefaults.app.set(history, forKey: historyKey)
            applyHistory()
        default: break
        }
    }

    private func setAudio(_ mode: String) {
        guard mode != audioMode, mode == "desktop" || retry < Date() else { return }
        output.stop()
        audioMode = "desktop"
        audioError = ""
        cursor = output.samples.writePosition
        stamp += 48000
        schedule.reset()
        ready = .distantPast
        guard mode != "desktop" else { return }
        do {
            try output.startPlayer(muted: mode == "projector")
            audioMode = mode
            if mode == "projector" { ready = Date() }
        } catch {
            audioError = "Cannot capture MusicSync audio. Check macOS audio capture permissions."
            retry = Date().addingTimeInterval(10)
        }
    }

    private func packet() {
        let player = app.player
        let position = player.mixer.time
        guard position.isFinite else { return }
        if lastPosition == nil || abs(position - (lastPosition ?? position)) > 0.2 {
            stamp += 48000
            cursor = output.samples.writePosition
            schedule.reset()
        }
        lastPosition = position
        let manual = UserDefaults.app.double(forKey: "projectorOffset") / 1000
        if server.scheduled && audioMode != "projector" {
            // Use decoded future audio from AVFoundation. Keep retrying a
            // short buffer until its deadline instead of replaying one block.
            for _ in 0..<4 {
                let now = nowMs
                guard let target = schedule.due(now: now) else { return }
                let ahead = Double(target - now) / 1000
                let both = audioMode == "both"
                if let packet = player.mixer.projectorPacket(ahead: ahead + (both ? 0 : manual), audible: both) {
                    if both { cursor = output.samples.writePosition }
                    schedule.advance(from: target)
                    send(packet, at: target)
                } else {
                    if target > now + 15 { return }
                    if both {
                        // A stream without an item tap still has process audio.
                        guard let packet = output.samples.packet(cursor: &cursor) else { return }
                        send(packet, at: target)
                    } else {
                        send(visualPacket(position + manual + ahead + 0.020), at: target)
                    }
                    schedule.advance(from: target)
                }
            }
        } else if audioMode != "desktop" {
            var blocks: [Data] = []
            for _ in 0..<3 {
                guard let packet = output.samples.packet(cursor: &cursor) else { break }
                blocks.append(packet)
            }
            for (i, packet) in blocks.enumerated() {
                let at = server.scheduled ? schedule.captured(now: nowMs, backlog: Int64(blocks.count - i - 1) * 20) : nil
                send(packet, at: at)
            }
        } else {
            send(visualPacket(position + manual), at: nil)
        }
    }

    private func visualPacket(_ time: Double) -> Data {
        let tap = app.player.mixer.equalizer.samples
        let count = min(max(Int(tap.sampleRate / 50),1),4096)
        let samples = tap.latest(count, at: time)
        return ProjectorPCM.encode(frames: count) { (samples.left[$0], samples.right[$0]) }
    }

    private func send(_ pcm: Data, at presentation: Int64?) {
        // The projector says at once when the computed frames stop. Then it needs the sound for its own picture.
        if !silent || !sceneTarget.live || audioMode != "desktop" {
            server.audio(ProjectorSchedule.packet(pcm, frame: stamp, sent: nowMs, playAt: presentation))
        }
        stamp += Int64(ProjectorPCM.frames)
        if let presentation { scene?.push(pcm, at: presentation) }
    }
}
#endif
