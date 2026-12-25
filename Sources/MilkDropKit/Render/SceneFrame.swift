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

/// Everything the GPU passes of one frame need, in drawing order. The computer that computed it can send it to a
/// projector (`SceneCodec`), which draws it the same way as its own frames.
struct SceneFrame {
    /// A warp or composite pass. While two presets blend, the old one's comes first.
    struct Pass {
        var old = false
        /// `sampler_main` wraps.
        var wrap = false
        /// The composite samples the last frame, not the new one.
        var last = false
        var uniforms: ShaderUniforms
        /// Of the meshes. nil: as in the uniforms, where the shader can read another one from the registers.
        var aspect: SIMD2<Float>?
        /// Of a composite pass.
        var corners: CompCorners?
    }

    struct BlurLevel { var scale: Float, bias: Float, edge: Float }

    struct Batch {
        var vertices: [GeometryVertex] = []
        /// The corners of the draws of `fan`.
        var indices: [UInt32] = []
        var draws: [GeometryBatch.Draw] = []

        /// Joins neighbors that differ only in their range. Presets with many shapes otherwise need thousands of draws.
        mutating func join() {
            var joined: [GeometryBatch.Draw] = []
            for draw in draws {
                if let last = joined.last, draw.primitive != .lineStrip, last.primitive == draw.primitive, last.start + last.count == draw.start,
                   last.additive == draw.additive, last.sampling == draw.sampling, last.offset == draw.offset, last.pointSize == draw.pointSize {
                    joined[joined.count - 1].count += draw.count
                } else {
                    joined.append(draw)
                }
            }
            draws = joined
        }

        /// All of them in one.
        init(_ parts: [Batch]) {
            self = parts.last ?? Batch()
            guard parts.count > 1 else { return }
            (vertices, indices, draws) = ([], [], [])
            for part in parts {
                draws += part.draws.map { draw in
                    var draw = draw
                    draw.start += draw.primitive.isIndexed ? indices.count : vertices.count
                    return draw
                }
                indices += part.indices.map { $0 + UInt32(vertices.count) }
                vertices += part.vertices
            }
        }

        init(vertices: [GeometryVertex] = [], indices: [UInt32] = [], draws: [GeometryBatch.Draw] = []) {
            (self.vertices, self.indices, self.draws) = (vertices, indices, draws)
        }
    }

    struct Title {
        /// Position and uv of each point of the title mesh.
        var points: [SIMD4<Float>]
        var opacity: Float
        /// Drawn on the frame that the next one starts from, not only on the screen.
        var feedback: Bool
    }

    var mesh: WarpMesh
    var compSize: SIMD2<Int>
    var vectors = Batch()
    var warps: [Pass] = []
    var blurs: [BlurLevel] = []
    /// `pieces` come before `geometry`.
    var pieces: [Batch] = [], geometry = Batch()
    var titles: [Title] = []
    var comps: [Pass] = []

    /// Two presets are on screen.
    var blends: Bool { warps.count > 1 }
}

extension SceneFrame {
    init(mesh: WarpMesh, compSize: SIMD2<Int>) {
        self.mesh = mesh
        self.compSize = compSize
    }

    /// Computes the next frame of `engine`. nil without a preset, or when its code used up the memory.
    /// `composes`: false for a step that only the next one sees.
    init?(_ engine: SceneSimulation, left: @autoclosure () -> [Float], right: @autoclosure () -> [Float],
          sampleRate: Double, now: Double, desktop: Bool, composes: Bool = true) {
        guard let current = engine.current else { return nil }
        let plan = engine.beginFrame(current, left: left(), right: right(), sampleRate: sampleRate, now: now, desktop: desktop)
        let (mins, maxs) = Blur.ranges(plan.mixed)
        mesh = engine.mesh
        compSize = engine.grid.comp
        vectors = engine.geometry.vectors.rest

        func pass(_ active: SceneSimulation.Active, old: Bool, comp: Bool) -> Pass {
            let values = old ? active.equations.values : plan.mixed, preset = active.compiled.preset
            var uniforms = ShaderUniforms(engine.shaderFrame(values, active, mins: mins, maxs: maxs, user: active.compiled.sizes[comp ? 1 : 0]))
            // Against flicker on projectors. The original does not have it, so only the coarse mesh gets it, and comparisons leave it out.
            if !comp && !engine.isReference && engine.grid.warp == SceneSimulation.Grid.projector.warp && plan.old == nil && preset.warp.isEmpty && engine.mesh.reflectsHorizontally { uniforms.compB.z = 1 }
            let aspect = engine.followsRegisters ? SIMD2(uniforms.aspect.x, uniforms.aspect.y) : nil
            engine.bindRegisters(active, comp: comp, &uniforms)
            return Pass(old: old, wrap: !comp ? preset.wrapsWarp(values) : !preset.comp.isEmpty || active.geometry.wraps(preset, values),
                        last: comp && active.compiled.composesLastFrame, uniforms: uniforms, aspect: aspect,
                        corners: comp ? engine.corners(active, values: values) : nil)
        }
        let shown = (plan.old.map { [($0, true)] } ?? []) + [(current, false)]
        warps = shown.map { pass($0, old: $1, comp: false) }
        let (scale, bias) = Blur.scaleAndBias(mins: mins, maxs: maxs)
        let edge = Float(current.equations.values["blur1_edge_darken"] ?? 0.25)
        engine.blurRegisters(scale: scale, bias: bias, edge: edge)
        blurs = (0..<min(current.compiled.blurLevel, 3)).map { i in
            BlurLevel(scale: scale[i], bias: bias[i], edge: i == 0 ? edge : 0)
        }
        engine.geometry.build(current: (current.geometry, current.equations), previous: plan.old.map { ($0.geometry, $0.equations) },
                              blendProgress: min(1, plan.progress), mixed: plan.mixed, frame: plan.globals, audio: engine.audio)
        pieces = engine.geometry.batch.pieces
        for i in pieces.indices { pieces[i].join() }
        geometry = engine.geometry.batch.rest
        geometry.join()
        if let info = engine.announcement {
            let t = (engine.time - info.start) / info.duration
            titles = (t < 1 ? [false] : [true, false]).map { feedback in
                Title(points: TitleMesh.vertices(progress: t, intoTarget: feedback, time: engine.time, size: engine.frameSize,
                                                 invAspectY: Float(1 / engine.aspect.y)),
                      opacity: Float(pow(max(t, 0), 0.3)), feedback: feedback)
            }
            if t >= 1 { engine.announcement = nil }
        }
        // A step that is not shown still writes the registers of its composite.
        if composes || engine.followsRegisters { comps = shown.map { pass($0, old: $1, comp: true) } }
        if !composes { comps = []; titles.removeAll { !$0.feedback } }
        if engine.globals.budget.exhausted { return nil }
    }

    #if !canImport(Metal)
    /// Sends the passes to a backend. `pixels`: the size it draws at.
    func draw(_ output: MDFrame, pixels: SIMD2<Int>) {
        func draw(_ pass: Pass) {
            let aspect = pass.aspect ?? SIMD2(pass.uniforms.aspect.x, pass.uniforms.aspect.y)
            let blend = blends && !pass.old
            let vertices = pass.corners?.vertices(size: compSize, pixels: pixels, aspect: aspect, blend: blend ? mesh : nil,
                                                      echo: SIMD2(pass.uniforms.compA.z, pass.uniforms.compB.x))
                ?? mesh.vertices(alpha: blend, pixels: pixels, aspect: aspect)
            vertices.withUnsafeBufferPointer { buffer in
                withUnsafePointer(to: pass.uniforms) {
                    output.mesh?(output.user, pass.corners == nil ? 0 : 1, pass.old ? 1 : 0, pass.wrap ? 1 : 0, pass.last ? 1 : 0,
                                 buffer.baseAddress, Int32(buffer.count / WarpMesh.floatsPerVertex), $0)
                }
            }
        }
        func emit(_ batch: Batch, to callback: (UnsafeMutableRawPointer?, UnsafeRawPointer?, Int32, UnsafePointer<UInt32>?, Int32, UnsafePointer<MDDraw>?, Int32) -> Void) {
            let commands = batch.draws.map { draw -> MDDraw in
                let sampling: Int32 = switch draw.sampling { case .none: 0; case .clamp: 1; case .wrap: 2 }
                return MDDraw(primitive: draw.primitive.rawValue, first: Int32(draw.start), count: Int32(draw.count),
                              additive: draw.additive ? 1 : 0, sampling: sampling, offsetX: draw.offset.x,
                              offsetY: draw.offset.y, pointSize: draw.pointSize)
            }
            batch.vertices.withUnsafeBufferPointer { vertices in
                batch.indices.withUnsafeBufferPointer { indices in
                    commands.withUnsafeBufferPointer { draws in
                        callback(output.user, vertices.baseAddress, Int32(vertices.count), indices.baseAddress, Int32(indices.count),
                                 draws.baseAddress, Int32(draws.count))
                    }
                }
            }
        }
        func title(feedback: Bool) {
            guard let title = titles.first(where: { $0.feedback == feedback }) else { return }
            title.points.withUnsafeBytes { bytes in
                TitleMesh.indices.withUnsafeBufferPointer {
                    output.title?(output.user, bytes.bindMemory(to: Float.self).baseAddress, $0.baseAddress, Int32($0.count),
                                  title.opacity, feedback ? 1 : 0)
                }
            }
        }
        if let callback = output.vectors, !vectors.draws.isEmpty { emit(vectors, to: callback) }
        warps.forEach(draw)
        if let callback = output.geometry { for batch in pieces + [geometry] { emit(batch, to: callback) } }
        title(feedback: true)
        // From the last frame and for the composite, so they can wait. Between the passes above, a mobile GPU would have to store
        // the picture and read it again.
        for (i, blur) in blurs.enumerated() { output.blur?(output.user, Int32(i), blur.scale, blur.bias, blur.edge) }
        comps.forEach(draw)
        title(feedback: false)
    }
    #endif
}
