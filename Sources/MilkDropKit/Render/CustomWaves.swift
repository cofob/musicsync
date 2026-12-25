#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// MilkDrop's DrawCustomWaves uses separate frame and point VMs. The point
/// VM keeps its private variables and local memory across points and frames.
final class CustomWave: GeometryElement {
    private enum Key: Int, CaseIterable {
        case r, g, b, a, sample, value1, value2, x, y
    }

    let eq: ElementEquations
    let pointScope: EELScope
    let programs: [EELProgram], isIndependent: Bool
    var scope: EELScope { pointScope }
    var cost: Int { pointCode.code.count + 10 }
    private let settings: [String: Double]
    private let spectrum: Bool, dots: Bool, thick: Bool, additive: Bool
    private let transfers: [(frame: Int, point: Int)], globalSlots: [Int]
    private let frameCode: EELProgram, pointCode: EELProgram
    private let slots: [Int], colorSlots: [Int], samplesSlot: Int
    private var left = [Float](repeating: 0, count: 512), right = [Float](repeating: 0, count: 512)
    private var scale: Float = 0, samples = 0
    private let points = UnsafeMutablePointer<GeometryVertex>.allocate(capacity: 512)

    init(_ wave: Preset.Wave, globals: EELGlobals, q: [Double] = [], frame: FrameGlobals, blank: Bool = false, random: @escaping () -> Double) throws {
        let settings = wave.values
        self.settings = settings
        func isOn(_ key: String) -> Bool { settings[key, default: 0] != 0 }
        (spectrum, dots, thick, additive) = (isOn("spectrum"), isOn("usedots"), isOn("thick"), isOn("additive"))
        let inputs = wave.values.filter { ["r", "g", "b", "a", "samples"].contains($0.key) }
        let eq = try ElementEquations(values: inputs, initCode: wave.initCode, globals: globals, q: q, frame: frame, blank: blank, random: random)
        self.eq = eq
        frameCode = eq.scope.compileOrSkip(wave.frameCode)
        let point = EELScope(memory: EELMemory(budget: globals.budget), globals: globals, random: random)
        pointScope = point
        pointCode = point.compileOrSkip(wave.pointCode)
        programs = [frameCode, pointCode]
        slots = Key.allCases.map { point.slot("\($0)") }
        isIndependent = pointCode.isIndependent(fresh: Set(slots), results: slots)
        colorSlots = ["r", "g", "b", "a"].map(eq.scope.slot)
        samplesSlot = eq.scope.slot("samples")
        globalSlots = frame.elementNamed.map { point.slot($0.0) }
        let shared = PresetEquations.qNames + (1...8).map { "t\($0)" }
        transfers = shared.map { (eq.scope.slot($0), point.slot($0)) }
        points.initialize(repeating: GeometryVertex(position: .zero, color: .zero), count: 512)
    }

    deinit { points.deallocate() }

    /// Adds the wave. `q`: the main preset's; `waveScale`: its file `wave_scale`; `alpha`: the preset's share.
    func add(to batch: GeometryBatch, q: [Double], waveScale: Double, frame: FrameGlobals, audio: AudioLevels, alpha: Double) {
        add(to: batch, ElementFrame(q: q, waveScale: waveScale, frame: frame, audio: audio, alpha: alpha))
    }

    func begin(_ now: ElementFrame) -> Int {
        let frame = now.frame
        samples = 0
        eq.beginFrame(q: now.q, frame: frame)
        eq.scope.run(frameCode)
        guard let audio = now.audio, let sep = settings["sep"]?.truncatedInt, let total = eq.scope[samplesSlot].truncatedInt else { return 0 }
        // sep shifts the channels. The frame program supplies the final count.
        let samples = min(total, 512)
        guard samples >= 2 || (dots && samples >= 1) else { return 0 }
        self.samples = samples
        for (slot, value) in zip(globalSlots, frame.elementNamed) { pointScope[slot] = value.1 }
        for pair in transfers { pointScope[pair.point] = eq.scope[pair.frame] }
        // 32-bit numbers as in MilkDrop: code can enlarge a rounding difference until it shows.
        scale = Float(spectrum ? 0.15 : 0.004) * Float(settings["scaling", default: 1]) * Float(now.waveScale)
        let (l, r) = spectrum ? (audio.waveSpectrum.left, audio.waveSpectrum.right) : (audio.alignedWaveLeft, audio.alignedWaveRight)
        let center = (AudioLevels.alignedWaveCount - samples) / 2
        let startL = spectrum ? 0 : center - sep / 2
        let startR = spectrum ? 0 : center + sep / 2
        let step = spectrum ? Float(512 - sep) / Float(samples) : 1
        let w = (Float(settings["smoothing", default: 0.5]) * 0.98).squareRoot(), u = 1 - w
        // With more than 480 samples, 512 by default, MilkDrop starts before the wave, and with a large sep it goes on
        // after it. Its memory has averages of the loudness, the left channel, the right one and the two spectra.
        let spectra = spectrum ? [] : audio.waveSpectrum.left
        func at(_ data: [Float], before: [Float], after: [Float], _ i: Int) -> Float {
            if data.indices.contains(i) { return data[i] }
            if i >= data.count { return i - data.count < after.count ? after[i - data.count] : 0 }
            return before.indices.contains(before.count + i) ? before[before.count + i] : 0
        }
        left[0] = at(l, before: audio.beforeWave, after: r, startL)
        right[0] = at(r, before: l, after: spectra, startR)
        for m in 1..<samples {
            let offset = Int(Float(m) * step)
            left[m] = at(l, before: audio.beforeWave, after: r, offset + startL) * u + left[m - 1] * w
            right[m] = at(r, before: l, after: spectra, offset + startR) * u + right[m - 1] * w
        }
        for m in stride(from: samples - 2, through: 0, by: -1) {
            left[m] = left[m] * u + left[m + 1] * w
            right[m] = right[m] * u + right[m + 1] * w
        }
        return samples
    }

    func run(_ range: Range<Int>, _ scope: EELScope, _ now: ElementFrame, to batch: GeometryBatch) {
        func v(_ key: Key) -> Double { scope[slots[key.rawValue]] }
        func set(_ key: Key, _ value: Double) { scope[slots[key.rawValue]] = value }
        let color = colorSlots.map { eq.scope[$0] }, alpha = now.alpha, step = 1 / Float(samples - 1)
        let inv = SIMD2(1 / Float(now.frame.aspect.x), 1 / Float(now.frame.aspect.y))
        for m in range {
            let d = left[m] * scale, e = right[m] * scale
            set(.sample, Double(samples > 1 ? Float(m) * step : 0))
            set(.value1, Double(d)); set(.value2, Double(e))
            set(.x, Double(0.5 + d)); set(.y, Double(0.5 + e))
            set(.r, color[0]); set(.g, color[1]); set(.b, color[2]); set(.a, color[3])
            scope.run(pointCode)
            let place = SIMD2(Float(v(.x) * 2 - 1), Float(v(.y) * -2 + 1))
            points[m] = GeometryVertex(position: place * inv, color: milkDropColor(v(.r), v(.g), v(.b), v(.a), share: alpha))
        }
    }

    func end(_ now: ElementFrame, to batch: GeometryBatch) {
        guard samples > 0 else { return }
        let points = UnsafeBufferPointer(start: points, count: samples), pixels = now.frame.pixels
        let big: Float = pixels.x >= 1024 ? 1 : 0, start = batch.vertices.count
        if dots {
            batch.append(contentsOf: points)
            batch.draw(.point, from: start, additive: additive, pointSize: (thick ? 2 : 1) + big)
        } else {
            Self.smooth(points, into: batch)
            batch.draw(.lineStrip, from: start, additive: additive, thick: thick ? SIMD2(2 / Float(pixels.x), 2 / Float(pixels.y)) : nil)
        }
    }

    /// Butterchurn's `smoothWaveAndColor`: a point between each pair, from the four around it; it takes the color of
    /// the point before it.
    static func smooth(_ p: UnsafeBufferPointer<GeometryVertex>, into batch: GeometryBatch) {
        let n = p.count
        var before = 0, next = 1
        for i in 0..<n - 1 {
            let after = next
            next = min(n - 1, i + 2)
            batch.append(p[i])
            let outer: (SIMD2<Float>, SIMD2<Float>) = (p[before].position, p[next].position)
            let mid: SIMD2<Float> = 0.5 * (-0.15 * outer.0 + 1.15 * p[i].position + 1.15 * p[after].position - 0.15 * outer.1)
            batch.append(GeometryVertex(position: mid, color: p[i].color))
            before = i
        }
        batch.append(p[n - 1])
    }
}
