import Foundation
import MetalKit
import Support
import Observation

/// Runs the visualizer for a view: which preset shows, timed and random changes, the next preset compiled ahead,
/// and one frame per draw. Presets that do not parse or compile leave the list (`failed`).
@Observable @MainActor public final class MilkDropController: MilkDropDrawing {
    public private(set) var presets: [String] = []
    /// The presets of `presets`, with their files and categories, for the preset browser.
    public private(set) var entries: [PresetLibrary.Entry] = []
    public private(set) var current: String?
    /// A frame is on the screen: until then the view shows a placeholder.
    public private(set) var hasFrame = false
    public private(set) var failed: [String] = []
    /// Presets left out for now because they are not measured for flashes yet (only with `reduceFlashing`).
    public private(set) var unmeasured = 0
    /// The samples that play now and their rate; silence when nil.
    @ObservationIgnored public var samples: (() -> (left: [Float], right: [Float], rate: Double))?

    @ObservationIgnored private var library: PresetLibrary
    @ObservationIgnored private var cycler = PresetCycler()
    @ObservationIgnored private var profile = RenderProfile.performance
    /// Renders off the main thread; `device` and `hasRenderer` are the main thread's view of it.
    @ObservationIgnored let loop = RenderLoop()
    @ObservationIgnored private var device: MTLDevice?
    @ObservationIgnored private var hasRenderer = false
    /// A frame is still drawing on the render queue: the next draw skips, so frames never queue up.
    @ObservationIgnored private var rendering = false
    @ObservationIgnored private var compiled: [String: CompiledPreset] = [:]
    @ObservationIgnored private var compiling: Set<String> = []
    /// The change to show once its preset has compiled.
    @ObservationIgnored private var waiting: PresetCycler.Change?
    @ObservationIgnored private var pendingTitle: (String, Double)?
    @ObservationIgnored private let folders: [URL]
    @ObservationIgnored private let textureFolders: [URL]
    /// Opened (read from disk) first by `reload`, off the main thread; shared after that.
    @ObservationIgnored private let indexURL: URL?
    @ObservationIgnored private let measuresURL: URL?
    private var index: CompileIndex? { indexURL.map(CompileIndex.at) }
    private var measures: PresetMeasures? { measuresURL.map(PresetMeasures.at) }
    /// `reload` reading the folders.
    @ObservationIgnored private var listing: Task<Void, Never>?
    /// Moods of the presets that have one, read by `reload`.
    @ObservationIgnored private var moods: [String: Mood] = [:]
    /// The last presets that a mood picked, so they do not come again soon.
    @ObservationIgnored private var recent: [String] = []
    @ObservationIgnored private let clock = ContinuousClock()
    @ObservationIgnored private let start = ContinuousClock.now

    /// `folders`: preset folders besides the bundled ones (searched one level deep), later ones win on equal names.
    /// `index`: where to keep which presets compile (`CompileIndex`), so broken ones stay out from the start.
    /// `measures`: what the demo track showed of each preset (`PresetMeasures`), for flashes and moods.
    public init(folders: [URL] = [], textureFolders: [URL] = [], index: URL? = nil, measures: URL? = nil) {
        self.folders = folders
        self.textureFolders = textureFolders
        indexURL = index
        measuresURL = measures
        library = PresetLibrary(builtIn: nil, folders: [])  // filled by `reload`, at the first `configure`
    }

    private var now: Double { let d = clock.now - start; return Double(d.components.seconds) + Double(d.components.attoseconds) * 1e-18 }

    /// `profile`: only for `Compatibility.original`, as the other engines have one.
    public func configure(_ options: PresetCycler.Options, profile: RenderProfile = .performance) {
        let lists = options.builtIn != cycler.options.builtIn || options.reduceFlashing != cycler.options.reduceFlashing
            || options.broken != cycler.options.broken
        let restyle = options.compatibility != cycler.options.compatibility || profile != self.profile
        self.profile = profile
        let previous = cycler.upcoming
        let change = cycler.follow(options, now: now)
        if restyle {
            compiled = [:]
            if let current { apply(.init(name: current, blend: options.blend)) }
        }
        apply(change)
        if restyle || previous != cycler.upcoming { prepare(cycler.upcoming) }
        if lists || listing == nil { reload() }
    }

    /// Whether the preset flashes too much (`FlashReport`); nil when not measured.
    public func flashes(_ entry: PresetLibrary.Entry) -> Bool? { measures?.isSafe(entry).map { !$0 } }

    /// Shows a preset whose mood is close to `target` and was not shown by a mood lately; one of the closest few, at
    /// random. False (and nothing changes) when too few presets have a mood.
    @discardableResult public func random(matching target: Mood) -> Bool {
        if let own = cycler.options.preferred, cycler.upcoming == own { advance(); return true }
        let eligible = Set(cycler.automaticNames)
        let known = entries.filter { eligible.contains($0.name) }.compactMap { entry in
            moods[entry.name].map { (name: entry.name, mood: $0) }
        }
        guard known.count >= Self.fewestMoods,
              let name = MoodMatcher.pick(known, near: target, avoiding: Set(recent + [current].compactMap { $0 }), random: .random(in: 0..<1))
        else { return false }
        recent = Array((recent + [name]).suffix(Self.fewestMoods / 2))
        apply(cycler.select(name, now: now, automatic: true))
        return true
    }

    /// Fewest presets with a mood for matching to make sense.
    static let fewestMoods = 8

    /// Reads the folders again (new or removed presets) off the main thread: thousands of presets take half a second.
    /// A newer call replaces one still running; `listed()` waits for it.
    public func reload() {
        let folders = folders, indexURL = indexURL, measuresURL = measuresURL, options = cycler.options, known = Set(failed)
        listing?.cancel()
        listing = Task {
            let found = await Task.detached(priority: .userInitiated) {
                let library = PresetLibrary(folders: folders)
                let failed = known.union(indexURL.map { CompileIndex.at($0).failed(in: library) } ?? [])
                return (library, failed, Self.names(library, options, failed: failed, measures: measuresURL.map(PresetMeasures.at)))
            }.value
            guard !Task.isCancelled else { return }
            library = found.0
            failed = Array(Set(failed).union(found.1)).sorted()
            let failedNow = Set(failed)
            unmeasured = found.2.unmeasured
            moods = found.2.moods
            cycler.setNames(found.2.names.filter { !failedNow.contains($0) })
            presets = cycler.names
            entries = presets.compactMap { library.entries[$0] }
            prepare(cycler.upcoming)
            if cycler.options.reduceFlashing || !cycler.options.broken, let current, !cycler.names.contains(current) { advance() }
        }
    }

    public func listed() async { await listing?.value }

    public func step(_ by: Int) { apply(cycler.step(by, now: now)) }
    public func random() { apply(cycler.random(now: now)) }
    public func select(_ name: String) { apply(cycler.select(name, now: now)) }

    /// The projector follows the selection even when there is no local Metal surface.
    public var selectedEntry: PresetLibrary.Entry? {
        guard let name = cycler.current, cycler.names.contains(name) else { return nil }
        return library.entries[name]
    }
    public var manuallySelected: Bool { cycler.manual }
    public var hasAutomaticPreset: Bool { cycler.upcoming != nil }
    public func excludeFromRotation(_ names: Set<String>) { cycler.excludeFromRotation(names) }
    public func advance() { apply(cycler.advance(now: now)) }
    public func tick() {
        if selectedEntry == nil { advance() }
        else { apply(cycler.tick(now: now)) }
    }

    /// MilkDrop's song title animation; the text flies in and melts into the picture.
    public func title(_ text: String, seconds: Double = 4) {
        guard hasRenderer else { pendingTitle = (text, seconds); return }
        let loop = loop, wrap = cycler.options.wrapTitles
        loop.queue.async { loop.renderer?.showTitle(text, seconds: seconds, wrap: wrap) }
    }

    /// Names to show, how many were left out as not measured, and the moods of the measured.
    nonisolated private static func names(_ library: PresetLibrary, _ options: PresetCycler.Options, failed: Set<String>,
                                          measures: PresetMeasures?) -> (names: [String], unmeasured: Int, moods: [String: Mood]) {
        let names = library.names(includingBuiltIn: options.builtIn, broken: options.broken, excluding: failed)
        let measured = names.map { name in library.entries[name].flatMap { measures?.measure($0) } }
        let moods = Dictionary(uniqueKeysWithValues: zip(names, measured).compactMap { name, m in m.map { (name, $0.mood) } })
        guard options.reduceFlashing else { return (names, 0, moods) }
        return (zip(names, measured).filter { $0.1?.flash.isSafe == true }.map(\.0), measured.filter { $0 == nil }.count, moods)
    }

    // MARK: Changes

    private func apply(_ change: PresetCycler.Change?) {
        guard let change else { return }
        if let ready = compiled[change.name], hasRenderer {
            show(ready, change)
        } else {
            waiting = change
            prepare(change.name)
        }
    }

    private func show(_ preset: CompiledPreset, _ change: PresetCycler.Change) {
        let name = change.name, blend = current == nil ? 0 : change.blend, loop = loop
        current = name
        waiting = nil
        // A renderer takes it.
        compiled = compiled.filter { $0.key == cycler.upcoming && $0.key != name }
        prepare(cycler.upcoming)
        // In order with the frames; equations that do not compile drop the preset.
        loop.queue.async {
            do { try loop.show(preset, blend: blend) } catch { Task { @MainActor in self.fail(name) } }
        }
    }

    /// Parses and compiles `name` off the main thread.
    private func prepare(_ name: String?) {
        guard let name, compiled[name] == nil, !compiling.contains(name), let entry = library.entries[name],
              let device = device ?? MTLCreateSystemDefaultDevice() else { return }
        compiling.insert(name)
        let compatibility = cycler.options.compatibility, profile = profile, folders = textureFolders
        Task.detached(priority: .utility) {
            let result = try? await CompiledPreset.compile(PresetFile.load(entry.url, compatibility: compatibility), device: device,
                                                           profile: profile, textureFolders: folders)
            await self.compiled(name, result, compatibility, profile)
        }
    }

    private func compiled(_ name: String, _ result: CompiledPreset?, _ compatibility: Compatibility, _ profile: RenderProfile) {
        compiling.remove(name)
        // The settings changed while it compiled.
        guard (compatibility, profile) == (cycler.options.compatibility, self.profile) else {
            if name == waiting?.name || name == cycler.upcoming { prepare(name) }
            return
        }
        if let entry = library.entries[name], let index {
            index.record(entry, ok: result != nil)
            Task.detached(priority: .utility) { index.save() }  // all records as JSON: ~40 ms with thousands
        }
        guard let result else { return fail(name) }
        // A projector-only session can cycle indefinitely before the first local draw.
        guard name == waiting?.name || name == cycler.upcoming else { return }
        compiled = compiled.filter { $0.key == waiting?.name || $0.key == cycler.upcoming }
        compiled[name] = result
        if waiting?.name == name, let waiting, hasRenderer { show(result, waiting) }
    }

    private func fail(_ name: String) {
        if !failed.contains(name) { failed.append(name) }
        compiled[name] = nil
        let next = cycler.drop(name, now: now)
        presets = cycler.names
        entries.removeAll { $0.name == name }
        if waiting?.name == name { waiting = nil }
        apply(next)
        prepare(cycler.upcoming)
    }

    // MARK: Drawing

    nonisolated static let screenFormat = MTLPixelFormat.bgra8Unorm

    /// On the main thread only the preset changes and the audio snapshot; the frame renders on `loop.queue`.
    public func draw(in view: MTKView) {
        guard let device = view.device, !rendering else { return }
        let loop = loop
        if !hasRenderer {
            hasRenderer = true
            self.device = device
            loop.queue.async { loop.renderer = Renderer(device: device) }
            if let (text, seconds) = pendingTitle { pendingTitle = nil; title(text, seconds: seconds) }
        }
        if let waiting, let ready = compiled[waiting.name] { show(ready, waiting) }
        if current == nil, waiting == nil { advance() }
        else { apply(cycler.tick(now: now)) }
        guard current != nil, let metalLayer = view.layer as? CAMetalLayer else { return }
        let scale = view.bounds.width > 0 ? Double(view.drawableSize.width / view.bounds.width) : 1
        let quality = min(cycler.options.quality, scale)
        let size = Self.capped(SIMD2(Int(Double(view.drawableSize.width) / scale * quality), Int(Double(view.drawableSize.height) / scale * quality)))
        let audio = samples?() ?? (left: [], right: [], rate: 44100)
        let time = now, first = !hasFrame, limit = cycler.options.limitBrightness, effectRate = cycler.options.effectRate
        nonisolated(unsafe) let layer = metalLayer  // only `nextDrawable()`, which any thread may call
        rendering = true
        loop.queue.async {
            defer { Task { @MainActor in self.rendering = false } }
            guard let renderer = loop.renderer, let drawable = layer.nextDrawable(), let buffer = renderer.queue.makeCommandBuffer() else { return }
            renderer.limitsBrightness = limit
            renderer.render(into: drawable.texture, buffer: buffer, size: size, left: audio.left, right: audio.right,
                            sampleRate: audio.rate, now: time, effectRate: effectRate)
            buffer.present(drawable)
            if first { buffer.addCompletedHandler { _ in Task { @MainActor in self.hasFrame = true } } }
            buffer.commit()
        }
    }

    public func sizeChanged(_ size: CGSize, in view: MTKView) {}

    /// At most 2048 px on the longer side: more costs GPU time and memory for little gain.
    static func capped(_ size: SIMD2<Int>) -> SIMD2<Int> {
        let longer = max(size.x, size.y)
        guard longer > 2048 else { return size }
        return SIMD2(size.x * 2048 / longer, size.y * 2048 / longer)
    }
}

/// The renderer and all its state, used only on `queue`: its CPU work (equations, meshes, encoding) would
/// otherwise take the main thread at every frame.
final class RenderLoop: @unchecked Sendable {
    let queue = DispatchQueue(label: "MilkDrop.render", qos: .userInteractive)
    var renderer: Renderer?

    /// A preset of another profile needs another renderer, which starts with a black picture.
    func show(_ preset: CompiledPreset, blend: Double) throws {
        guard let old = renderer else { return }
        if old.profile != preset.profile { renderer = Renderer(device: old.device, profile: preset.profile) }
        try renderer?.show(preset, blend: old.profile == preset.profile ? blend : 0)
    }
}
