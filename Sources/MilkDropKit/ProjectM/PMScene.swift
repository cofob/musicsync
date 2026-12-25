#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif
import MilkDropABI

/// A preset that is ready to show in projectM's mode.
final class PMPrepared: LayerPreset {
    let file: PMFile
    /// Which stages have a shader on the GPU. Without one, the warp and the composite are the fixed ones.
    let hasWarp: Bool, hasComp: Bool
    /// How often projectM made the random numbers of a shader before it got the one of the composite, which has the last ones. The
    /// numbers of a shader that does not compile are lost.
    let drawsBefore: Int, hasWarpNumbers: Bool

    /// Asks `compile` for the shaders of the preset. nil for a file without any key.
    init?(_ text: String, compile: (PMShader, ShaderStage) -> Bool) {
        guard let file = PMFile(text) else { return nil }
        self.file = file
        let warp = file.code("warp_"), comp = file.code("comp_")
        hasWarpNumbers = file.shaderVersion(.warp) > 0 && !warp.isEmpty
        hasWarp = hasWarpNumbers && PMShader(warp, .warp).map { compile($0, .warp) } ?? false
        hasComp = file.shaderVersion(.comp) > 0
        var draws = 0
        if hasComp {
            var shader = PMShader.plain
            if !comp.isEmpty {
                if let own = PMShader(comp, .comp) { shader = own } else { draws += 1 }
            }
            if !compile(shader, .comp) {
                draws += 1
                // The driver of a GPU can refuse even this one. The picture then stays black.
                _ = compile(.plain, .comp)
            }
        }
        drawsBefore = draws
    }

    func scene(budget: EELBudget, random: @escaping () -> Double, referenceFPS: Double?) -> any LayerScene {
        PMScene(budget: budget, random: random, referenceFPS: referenceFPS)
    }
}

/// The frames of projectM.
final class PMScene: LayerScene {
    private struct Shown {
        let preset: PMPreset
        /// The clock at its start.
        let start: Double
        /// Where its colors start.
        let hues: [Float]
    }

    private let budget: EELBudget, random: () -> Double
    private var audio = PMAudio()
    private var current: Shown?
    /// The preset that goes away, the way it does so, and how long that takes.
    private var previous: Shown?, effect: PMEffect?, duration = 0.0
    private var frame = 0, last: Double?, seconds = 0.0
    /// Of a comparison with projectM: the time is that of the frame's number.
    private let referenceFPS: Double?
    /// The random numbers of the shaders.
    private let shaderRandom: () -> Float

    init(budget: EELBudget, random: @escaping () -> Double, referenceFPS: Double?) {
        self.budget = budget
        self.random = random
        self.referenceFPS = referenceFPS
        // A comparison has the numbers of scripts/projectm-reference.sh.
        var state: UInt64 = 1
        shaderRandom = referenceFPS == nil ? { Float(random()) } : {
            state = state &* 6_364_136_223_846_793_005 &+ 1_442_695_040_888_963_407
            return Float(Double(state >> 11) * 0x1p-53)
        }
    }

    /// Whole numbers of 32 bits. A comparison has the first ones of the generator of the C++ library with this seed.
    private func numbers(_ count: Int, seed: Int) -> [UInt32] {
        let next = referenceFPS == nil ? random : RandomStreams.mersenneTwister(UInt32(seed))
        return (0..<count).map { _ in UInt32((next() * 4_294_967_295).rounded()) }
    }

    /// The time in the frame to come, for what lasts.
    private var clock: Double { referenceFPS.map { Double(frame + 1) / $0 } ?? seconds }

    /// `isFirst`: for the first code of a preset, which runs before its first frame.
    private func context(_ size: SIMD2<Int>, fps: Double, length: Double, isFirst: Bool = false) -> PMContext {
        var result = PMContext()
        result.size = size
        result.fps = Float(fps)
        result.frame = frame
        result.time = Float(referenceFPS.map { Double(isFirst ? frame - 1 : frame) / $0 } ?? seconds)
        // While two presets are on screen, both see the end of the old one.
        let now = referenceFPS.map { Double(isFirst ? frame : frame + 1) / $0 } ?? seconds, start = current?.start ?? now
        result.progress = previous != nil ? 1 : Float(min((now - start) / (referenceFPS == nil ? length : 1e6), 1))
        return result
    }

    func show(_ prepared: any LayerPreset, blend: Double, size: SIMD2<Int>, fps: Double, length: Double) throws -> Bool {
        guard let prepared = prepared as? PMPrepared else { return false }
        let context = context(size, fps: fps, length: length, isFirst: true)
        let preset = try PMPreset(prepared, random: random, shaderRandom: shaderRandom, budget: budget, context: context, audio: audio)
        previous = blend > 0 ? current : nil
        if previous != nil {
            // In a comparison the numbers are small, because the rest of a division of large ones depends on the driver.
            let two = numbers(2, seed: frame).map { Int32(bitPattern: referenceFPS == nil ? $0 : $0 >> 12) }, kinds = PMEffect.Kind.allCases
            effect = PMEffect(kinds[referenceFPS == nil ? min(Int(random() * Double(kinds.count)), kinds.count - 1) : frame % kinds.count], two[0], two[1])
            duration = blend
        }
        // The distribution of projectM drops the last bit.
        let hues = zip([64841, 53751, 42661, 31571], numbers(4, seed: 1)).map { (most: UInt32, number) in Float(number >> 1 % most) * 0.01 }
        current = Shown(preset: preset, start: referenceFPS.map { Double(frame) / $0 } ?? seconds, hues: hues)
        return true
    }

    func draw(_ output: MDFrame, _ input: LayerInput) -> Bool? {
        guard let current, let layers = output.layers else { return nil }
        let step = referenceFPS.map { 1 / $0 } ?? min(max(last.map { input.now - $0 } ?? 1 / 60, 0), 1)
        last = input.now
        seconds += step
        audio.update(left: input.left, right: input.right, seconds: step, frame: frame)
        let part = previous == nil ? 1 : (clock - current.start) / duration
        if part >= 1 { previous = nil }
        let progress = PMEffect.progress(part), numbers = effect?.numbers(progress) ?? SIMD3()
        for shown in [current, previous].compactMap(\.self) {
            let context = context(input.size, fps: input.fps, length: input.length)
            shown.preset.step(context, audio, hue: hue(context.time, shown.hues)).draw { frame in
                var frame = frame
                if let effect, previous != nil {
                    (frame.old, frame.effect, frame.progress) = (shown.preset === current.preset ? 0 : 1, effect.kind.rawValue, progress)
                    frame.effectNumbers = (numbers.x, numbers.y, numbers.z)
                }
                frame.columns = Int32(context.mesh.x)
                frame.rows = Int32(context.mesh.y)
                withUnsafePointer(to: frame) { layers(output.user, $0) }
            }
        }
        frame += 1
        return budget.exhausted ? nil : previous != nil
    }

    /// The colors of the corners of the picture. Each channel has the start of another one's phase.
    private func hue(_ time: Float, _ hues: [Float]) -> [SIMD3<Float>] {
        (0..<4).map { i in
            let corner = Float(i), t = time * 30
            var color = SIMD3(0.6 + 0.3 * sinf(t * 0.0143 + 3 + corner * 21 + hues[3]), 0.6 + 0.3 * sinf(t * 0.0107 + 1 + corner * 13 + hues[1]),
                              0.6 + 0.3 * sinf(t * 0.0129 + 6 + corner * 9 + hues[2]))
            let most = max(color.x, max(color.y, color.z))
            for k in 0..<3 { color[k] = 0.5 + 0.5 * (color[k] / most) }
            return color
        }
    }
}

extension PMFrame {
    /// Passes the frame to `use` in the layout of the C interface.
    fileprivate func draw(_ use: (MDLayers) -> Void) {
        func four(_ v: SIMD4<Float>) -> (Float, Float, Float, Float) { (v.x, v.y, v.z, v.w) }
        func three(_ v: SIMD3<Float>) -> (Float, Float, Float) { (v.x, v.y, v.z) }
        var batch = geometry
        batch.append(composite, flipped: false)
        func pass(_ numbers: [Float], _ then: (UnsafePointer<Float>?) -> Void) {
            if numbers.isEmpty { then(nil) } else { numbers.withUnsafeBufferPointer { then($0.baseAddress) } }
        }
        let commands = batch.draws.map {
            MDLayer(primitive: $0.primitive.rawValue, first: Int32($0.first), count: Int32($0.count), blend: $0.blend.rawValue, texture: $0.texture, pointSize: $0.pointSize)
        }
        mesh.withUnsafeBufferPointer { mesh in
            vectors.withUnsafeBufferPointer { vectors in
                batch.vertices.withUnsafeBytes { vertices in
                    commands.withUnsafeBufferPointer { commands in
                        var out = MDLayers()
                        out.mode = Int32(MD_MODE_PROJECTM)
                        out.mesh = mesh.baseAddress
                        out.wrap = wraps ? 1 : 0
                        out.aspect = four(aspect)
                        out.warpFactors = four(warpFactors)
                        (out.warpTime, out.warpScale, out.decay) = (warpTime, warpScale, decay)
                        out.vectors = vectors.baseAddress
                        out.vectorCount = Int32(vectors.count / 2)
                        out.vectorColor = four(vectorColor)
                        (out.vectorLength, out.vectorMinimum) = (vectorLength, vectorMinimum)
                        (out.blurScale, out.blurBias, out.blurEdge) = (three(blurScale), three(blurBias), blurEdge)
                        out.vertices = vertices.bindMemory(to: Float.self).baseAddress
                        out.vertexCount = Int32(batch.vertices.count)
                        out.draws = commands.baseAddress
                        (out.drawCount, out.compositeCount) = (Int32(geometry.draws.count), Int32(composite.draws.count))
                        (out.gridCount, out.gridOrderCount) = (Int32(PMGrid.width * PMGrid.height), Int32(PMGrid.indices.count))
                        pass(warpValues) { out.warpValues = $0
                            pass(compValues) { out.compValues = $0
                                pass(grid) { out.grid = $0
                                    PMGrid.indices.withUnsafeBufferPointer { out.gridOrder = $0.baseAddress; use(out) }
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}
