import MilkDropABI

extension BCPrepared: LayerPreset {
    func scene(budget: EELBudget, random: @escaping () -> Double, referenceFPS: Double?) -> any LayerScene {
        BCScene(budget: budget, random: random, referenceFPS: referenceFPS)
    }
}

/// The frames of butterchurn. Its time and its number of the frame go on when the preset changes.
final class BCScene: LayerScene {
    /// The preset on screen, and the change to it as long as the old one is there as well.
    private var current: BCPreset?, change: BCChange?
    private var start = 0.0, duration = 0.0

    private let budget: EELBudget, random: () -> Double
    private var audio = BCAudio()
    /// The count of the frames, and the time of the last one.
    private var frame = 0, seconds = 0.0
    private var last: Double?
    /// Of a comparison with butterchurn: the time is that of the frame's number.
    private let referenceFPS: Double?

    init(budget: EELBudget, random: @escaping () -> Double, referenceFPS: Double?) {
        self.budget = budget
        self.referenceFPS = referenceFPS
        guard referenceFPS != nil else { self.random = random; return }
        // A comparison has the numbers of Web/test/butterchurn.html.
        var numbers = BCReference()
        self.random = { numbers.next() }
    }

    func show(_ prepared: any LayerPreset, blend: Double, size: SIMD2<Int>, fps: Double, length: Double) throws -> Bool {
        guard let prepared = prepared as? BCPrepared else { return false }
        // The first code of a preset runs with the numbers of the last frame.
        let context = BCContext(size: size, time: seconds, fps: referenceFPS ?? fps, frame: max(frame - 1, 0))
        let pattern = BCPattern(aspect: context.aspect, random: random)
        let preset = BCPreset(prepared, context: context, audio: audio, budget: budget, random: random)
        change = blend > 0 ? current.map { BCChange(old: $0, pattern: pattern, progress: 0) } : nil
        (start, duration) = (seconds, blend)
        current = preset
        return true
    }

    func draw(_ output: MDFrame, _ input: LayerInput) -> Bool? {
        guard let current, let layers = output.layers else { return nil }
        let step = min(max(last.map { input.now - $0 } ?? 0, 0), 1)
        last = input.now
        seconds = referenceFPS.map { Double(frame) / $0 } ?? seconds + step
        audio.update(left: input.left, right: input.right, sampleRate: input.sampleRate, fps: referenceFPS ?? input.fps, frame: frame)
        change?.progress = (seconds - start) / duration
        if let progress = change?.progress, progress > 1 { change = nil }
        let context = BCContext(size: input.size, time: seconds, fps: referenceFPS ?? input.fps, frame: frame)
        current.step(context, audio, change).draw { frame in withUnsafePointer(to: frame) { layers(output.user, $0) } }
        frame += 1
        return budget.exhausted ? nil : change != nil
    }
}

extension BCFrame {
    /// Passes the frame to `use` in the layout of the C interface.
    fileprivate func draw(_ use: (MDLayers) -> Void) {
        func three(_ v: SIMD3<Float>) -> (Float, Float, Float) { (v.x, v.y, v.z) }
        let commands = geometry.draws.map {
            MDLayer(primitive: $0.primitive.rawValue, first: Int32($0.first), count: Int32($0.count), blend: $0.blend.rawValue, texture: $0.texture, pointSize: $0.pointSize)
        }
        mesh.withUnsafeBufferPointer { mesh in
            geometry.vertices.withUnsafeBytes { vertices in
                commands.withUnsafeBufferPointer { commands in
                    warpValues.withUnsafeBufferPointer { warp in
                        compValues.withUnsafeBufferPointer { comp in
                            hues.withUnsafeBufferPointer { hues in
                                var out = MDLayers()
                                out.mode = Int32(MD_MODE_BUTTERCHURN)
                                out.mesh = mesh.baseAddress
                                (out.columns, out.rows) = (Int32(BCContext.mesh.x), Int32(BCContext.mesh.y))
                                (out.wrap, out.ownWrap) = (wraps ? 1 : 0, ownWraps ? 1 : 0)
                                (out.blurScale, out.blurBias) = (three(blurScale), three(blurBias))
                                (out.blurEdge, out.blurRest) = (blurEdge, blurRest)
                                out.vertices = vertices.bindMemory(to: Float.self).baseAddress
                                out.vertexCount = Int32(geometry.vertices.count)
                                out.draws = commands.baseAddress
                                out.drawCount = Int32(geometry.draws.count)
                                (out.warpValues, out.compValues) = (warp.baseAddress, comp.baseAddress)
                                out.grid = hues.baseAddress
                                out.gridCount = Int32((BCFrame.columns + 1) * (BCFrame.rows + 1))
                                guard let old else { return use(out) }
                                out.oldWrap = old.wraps ? 1 : 0
                                old.warpValues.withUnsafeBufferPointer { warp in
                                    old.compValues.withUnsafeBufferPointer { comp in
                                        old.hues.withUnsafeBufferPointer { hues in
                                            (out.oldWarpValues, out.oldCompValues, out.oldGrid) = (warp.baseAddress, comp.baseAddress, hues.baseAddress)
                                            use(out)
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}
