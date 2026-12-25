#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif
#if !canImport(Metal)
import MilkDropABI
#endif

/// A preset that is ready to show in projectM's mode.
final class PMPrepared: Sendable {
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
}

/// The frames of projectM: its clock, its sound and one or two presets. `SceneSimulation` does the same for the original.
final class PMScene {
    private struct Shown {
        let preset: PMPreset
        /// The sum of the clock's seconds at its start.
        let start: Double
    }

    private let budget: EELBudget, random: () -> Double
    private var audio = PMAudio()
    private var current: Shown?, previous: Shown?
    private var blend = 0.0
    private var frame = 0, last: Double?, seconds = 0.0
    /// Of a comparison with projectM: the time is that of the frame's number.
    private let referenceFPS: Double?
    private let hues: [Float]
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
        // In a comparison, the first numbers of the generator of the C++ library, of which its distribution drops the last bit.
        let next = referenceFPS == nil ? random : RandomStreams.mersenneTwister(1)
        hues = [64841, 53751, 42661, 31571].map { (most: UInt32) in Float(UInt32((next() * 4_294_967_295).rounded()) >> 1 % most) * 0.01 }
    }

    private func context(_ size: SIMD2<Int>, _ shown: Double, fps: Double, length: Double) -> PMContext {
        var result = PMContext()
        result.size = size
        result.fps = Float(fps)
        result.frame = frame
        if let referenceFPS {
            let time = Double(frame - (shown < 0 ? 1 : 0)) / referenceFPS
            result.time = Float(time)
            result.progress = Float((time + 1 / referenceFPS) / 1e6)
        } else {
            result.time = Float(seconds)
            result.progress = Float(min(max(shown, 0) / length, 1))
        }
        return result
    }

    /// Throws when the code of the preset has an error.
    func show(_ prepared: PMPrepared, blend: Double, size: SIMD2<Int>, fps: Double, length: Double) throws {
        let preset = try PMPreset(prepared, random: random, shaderRandom: shaderRandom, budget: budget, context: context(size, -1, fps: fps, length: length), audio: audio)
        previous = blend > 0 ? current : nil
        self.blend = blend
        current = Shown(preset: preset, start: seconds)
    }

    #if !canImport(Metal)
    /// Draws a frame. false: the code of a preset used up the memory. The result tells whether two presets are on screen.
    func draw(_ output: MDFrame, left: [Float], right: [Float], size: SIMD2<Int>, now: Double, fps: Double, length: Double) -> Bool? {
        guard let current, let layers = output.layers else { return nil }
        let step = referenceFPS.map { 1 / $0 } ?? min(max(last.map { now - $0 } ?? 1 / 60, 0), 1)
        last = now
        seconds += step
        audio.update(left: left, right: right, seconds: step, frame: frame)
        let share = previous == nil ? 1 : min((seconds - current.start) / blend, 1)
        if share >= 1 { previous = nil }
        for (shown, old) in (previous.map { [($0, true)] } ?? []) + [(current, false)] {
            let context = context(size, seconds - shown.start, fps: fps, length: length)
            shown.preset.step(context, audio, hue: hue(context.time)).draw { frame in
                var frame = frame
                frame.old = old ? 1 : 0
                frame.share = Float(share)
                frame.columns = Int32(context.mesh.x)
                frame.rows = Int32(context.mesh.y)
                withUnsafePointer(to: frame) { layers(output.user, $0) }
            }
        }
        frame += 1
        return budget.exhausted ? nil : previous != nil
    }
    #endif

    /// The colors of the corners of the picture. Each channel has the start of another one's phase.
    private func hue(_ time: Float) -> [SIMD3<Float>] {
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

#if !canImport(Metal)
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
#endif
