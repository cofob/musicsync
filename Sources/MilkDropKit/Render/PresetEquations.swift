#if !os(Android) && !os(WASI)
import Foundation
#endif

/// What every equation block sees each frame besides the preset's own variables.
struct FrameGlobals {
    var time = 0.0, fps = 60.0, frame = 0.0, progress = 0.0
    var bass = 1.0, mid = 1.0, treb = 1.0, bassAtt = 1.0, midAtt = 1.0, trebAtt = 1.0
    /// `AudioLevels.trebleSum`, for wave mode 3.
    var trebleSum = 1.0
    var meshSize = SIMD2<Int>(48, 36)
    /// Butterchurn's `aspectx`/`aspecty` (≤ 1); presets get their inverses under these names.
    var aspect = SIMD2<Double>(1, 1)
    var pixels = SIMD2<Int>(1, 1)

    /// What waves and shapes get. To them `aspectx` and the other names below are variables of their own, 0 at first.
    var elementNamed: [(String, Double)] {
        [("time", time), ("fps", fps), ("frame", frame), ("progress", progress), ("bass", bass), ("mid", mid), ("treb", treb),
         ("bass_att", bassAtt), ("mid_att", midAtt), ("treb_att", trebAtt)]
    }

    var named: [(String, Double)] {
        // The original has them as 32-bit floats: 4/3 is 1.3333334.
        let inverse = 1 / SIMD2(Float(aspect.x), Float(aspect.y))
        return elementNamed + [
         ("meshx", Double(meshSize.x)), ("meshy", Double(meshSize.y)), ("aspectx", Double(inverse.x)), ("aspecty", Double(inverse.y)),
         ("pixelsx", Double(pixels.x)), ("pixelsy", Double(pixels.y))]
    }
}

/// MilkDrop's frame and vertex VMs have independent local variables and
/// megabufs. Frame values and q variables are transmitted each frame; vertex
/// temporaries persist in their own VM across vertices and frames.
final class PresetEquations {
    static let qNames = (1...32).map { "q\($0)" }
    let preset: Preset
    let scope: EELScope
    let pixelScope: EELScope
    let memory: EELMemory
    let pixel: EELProgram
    private let frame: EELProgram
    private var base: [(slot: Int, value: Double)]
    private let qSlots: [Int]
    private var qInit: [Double]
    /// q1…q32 after this frame's per-frame code, for waves, shapes and shaders.
    private(set) var q: [Double]
    /// The variables after per-frame code and the settings it cannot reach, read by name.
    private(set) var values: [String: Double] = [:]
    private var valueSlots: [(String, Int)] = []
    private let fileValues: [String: Double]
    /// Per-pixel code may run on copies of `scope` (`EELProgram.isIndependent`); the copies are kept between frames.
    private let pixelIndependent: Bool
    private var pixelCopies: [EELScope] = []

    /// `blank`: the init code finds 0 in all variables. The original gives them their values too late when a preset blends in:
    /// `LoadPerFrameEvallibVars` sets those of the preset that is still on the screen.
    init(_ preset: Preset, globals: EELGlobals, frame now: FrameGlobals, blank: Bool = false, random: @escaping () -> Double = { .random(in: 0..<1) }) throws {
        self.preset = preset
        memory = EELMemory(budget: globals.budget)
        let scope = EELScope(memory: memory, globals: globals, random: random)
        self.scope = scope
        let pixelScope = EELScope(memory: EELMemory(budget: globals.budget), globals: globals, random: random)
        self.pixelScope = pixelScope
        let initCode = scope.compileOrSkip(preset.initCode)
        frame = scope.compileOrSkip(preset.frameCode)
        pixel = pixelScope.compileOrSkip(preset.pixelCode)
        base = preset.values.filter { PresetKeys.variables.contains($0.key) }.map { (scope.slot($0.key), $0.value) }
        qSlots = Self.qNames.map(scope.slot)
        pixelIndependent = pixel.isIndependent(fresh: Set(WarpMesh.pixelInputs.map(pixelScope.slot)))
        valueSlots = PresetKeys.variables.union(Self.qNames).map { ($0, scope.slot($0)) }
        fileValues = preset.values.filter { !PresetKeys.variables.contains($0.key) }
        qInit = Array(repeating: 0, count: 32)
        q = qInit
        if !blank { setBase(now) }
        scope.run(initCode)
        qInit = qSlots.map { scope[$0] }
        // The original executes only per_frame_init at load. A speculative
        // frame here would advance the preset's private counters and registers
        // before any audio or feedback frame exists.
        setBase(now)
        for (slot, value) in zip(qSlots, qInit) { scope[slot] = value }
        refreshFrame(now)
    }

    /// Runs per-frame code; `values` and `q` then hold its results. `eased`: what the code gets instead of the values of the
    /// file while the preset blends in.
    func runFrame(_ now: FrameGlobals, eased: [String: Float] = [:]) {
        setBase(now)
        for (name, value) in eased { scope[name] = Double(value) }
        for (slot, value) in zip(qSlots, qInit) { scope[slot] = value }
        scope.run(frame)
        refreshFrame(now)
    }

    /// Replaces a value of the file for all frames to come.
    func setFile(_ name: String, _ value: Double) {
        let slot = scope.slot(name)
        for i in base.indices where base[i].slot == slot { base[i].value = value }
    }

    private func refreshFrame(_ now: FrameGlobals) {
        q = qSlots.map { scope[$0] }
        values = fileValues
        for (name, slot) in valueSlots { values[name] = scope[slot] }
        values["gamma"] = values["gamma"].map { max(0, min(8, $0)) }
        values["echo_zoom"] = values["echo_zoom"].map { max(0.001, min(1000, $0)) }
        if !pixel.isEmpty {
            for (name, value) in now.named { pixelScope[name] = value }
            for (name, value) in zip(Self.qNames, q) { pixelScope[name] = value }
        }
    }

    /// `count` scopes holding this frame's per-frame results, one per thread, or nil when per-pixel code must run
    /// vertex after vertex on `scope`.
    func pixelScopes(_ count: Int) -> [EELScope]? {
        guard pixelIndependent, count > 1 else { return nil }
        if pixelCopies.count != count || pixelCopies.first?.variableCount != pixelScope.variableCount {
            pixelCopies = (0..<count).map { _ in pixelScope.copy() }
        }
        let snapshot = pixelScope.snapshot()
        for copy in pixelCopies { copy.restore(snapshot) }
        return pixelCopies
    }

    private func setBase(_ now: FrameGlobals) {
        for (slot, value) in base { scope[slot] = value }
        for (name, value) in now.named { scope[name] = value }
    }
}
