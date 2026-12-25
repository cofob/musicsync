#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
import Synchronization
#endif

/// A prepared preset on any backend: what the simulation needs besides the GPU programs.
protocol PresetShaders: AnyObject, Sendable {
    var preset: Preset { get }
    var warp: TranslatedShader { get }
    var comp: TranslatedShader { get }
    /// Sizes of the user textures of the warp and the comp shader.
    var sizes: [[SIMD2<Float>]] { get }
}

extension PresetShaders {
    /// Highest blur level the shaders sample.
    var blurLevel: Int { max(warp.blurLevel, comp.blurLevel) }
    /// MilkDrop's composite shaders sample the last frame, in step with the blur levels. Its composite for presets
    /// without one draws the new frame.
    var composesLastFrame: Bool { !preset.comp.isEmpty }
}

/// Keep deadlines anchored to the audio clock across uneven presentation
/// intervals. After a stall, sample the latest PCM once instead of catching up.
struct AnalysisClock {
    private var next: Double?
    private(set) var count = 0

    mutating func tick(_ now: Double) -> Bool {
        let period = 1.0 / 60
        let due = next ?? now
        guard now + 0.001 >= due else { return false }
        next = (now - due >= period ? now : due) + period
        count += 1
        return true
    }
}

/// Everything of a frame that needs no GPU: clock, audio, equations, meshes, shapes, waves and shader values.
/// `SceneFrame` carries it to the backends and to a projector.
public class SceneSimulation {
    /// Cells of the warp mesh and of the comp grid.
    struct Grid {
        /// Cells per side. `comp` has an even number of vertices.
        let warp: SIMD2<Int>, comp: SIMD2<Int>
        static let desktop = Grid(warp: SIMD2(48, 36), comp: SIMD2(31, 23))
        /// Projectors evaluate EEL per vertex on a weak CPU, twice during a blend.
        /// Keep an even grid with a center vertex for radial effects.
        static let projector = Grid(warp: SIMD2(32, 24), comp: SIMD2(23, 17))
        #if PROJECTOR_GRID  // for Linux tests of the projector's meshes
        static let native = projector
        #else
        static let native = desktop
        #endif
    }

    let grid: Grid
    let geometry = FrameGeometry()
    #if !canImport(Metal)
    /// The spectrum and the oscilloscope. The apps for Apple's systems draw them in other views.
    let classic = ClassicRenderer()
    #endif
    var announcement: (start: Double, duration: Double)?
    var frameSize = SIMD2<Int>(1, 1)
    var mesh: WarpMesh
    private var vectorSize: SIMD2<Int>?
    let audio = AudioLevels()
    let globals = EELGlobals()
    /// Every random value comes from here, so tests can make frames repeatable.
    let random: RandomStreams

    /// A preset on screen: compiled shaders, its equations and its random values.
    final class Active {
        let compiled: any PresetShaders
        let equations: PresetEquations
        let geometry: PresetGeometry
        let random: PresetRandom, usesRotations: Bool
        /// When it came on the screen. The `time` of its shaders starts there.
        var start = 0.0
        /// While it blends in: the values of the file ease from those of the preset before.
        private var easing: (start: Float, duration: Float, from: [String: Float])?
        /// Values of the preset before that replace those of the file.
        private var kept: [String: Float] = [:]
        /// Transparency and orientation of the echo in the file of the preset before.
        private(set) var echoBefore: SIMD2<Float> = .zero
        let layouts: RegisterLayouts
        var readsRegisters: Bool { compiled.warp.readsRegisters || compiled.comp.readsRegisters }
        init(_ compiled: any PresetShaders, _ equations: PresetEquations, _ geometry: PresetGeometry, random: RandomStreams) {
            self.compiled = compiled
            self.equations = equations
            self.geometry = geometry
            self.random = PresetRandom(random)
            layouts = RegisterLayouts(compiled.preset, [compiled.warp, compiled.comp])
            usesRotations = [compiled.preset.warp, compiled.preset.comp].contains { $0.contains("rot_") }
        }

        /// Values that per-frame code can change and that do not move pixels.
        static let easedValues = [
            "decay", "wave_a", "wave_r", "wave_g", "wave_b", "wave_x", "wave_y", "wave_mystery", "ob_size", "ob_r", "ob_g", "ob_b",
            "ob_a", "ib_size", "ib_r", "ib_g", "ib_b", "ib_a", "mv_x", "mv_y", "mv_dx", "mv_dy", "mv_l", "mv_r", "mv_g", "mv_b", "mv_a",
            "echo_zoom", "echo_alpha", "gamma", "blur1_min", "blur2_min", "blur3_min", "blur1_max", "blur2_max", "blur3_max",
            "blur1_edge_darken",
        ]
        /// Settings that the code cannot reach.
        static let easedSettings = ["wave_scale", "wave_smoothing", "modwavealphastart", "modwavealphaend", "warpscale", "fshader"]

        private func file(_ key: String) -> Float { kept[key] ?? Float(compiled.preset.values[key] ?? 0) }

        func ease(from old: Active, at time: Double, duration: Double) {
            echoBefore = SIMD2(old.file("echo_alpha"), old.file("echo_orient"))
            var from = Dictionary(uniqueKeysWithValues: (Self.easedSettings + Self.easedValues).map { ($0, old.setting($0, at: time)) })
            // Motion vectors that fade out stay where they are, in both presets and also after the blend.
            if file("mv_a") < 0.001, old.file("mv_a") >= 0.001 {
                for key in ["mv_x", "mv_y", "mv_dx", "mv_dy", "mv_l", "mv_r", "mv_g", "mv_b"] {
                    guard let value = from.removeValue(forKey: key) else { continue }
                    keep(key, value)
                    old.keep(key, value)
                }
            }
            easing = (Float(time), Float(duration), from)
        }

        private func keep(_ key: String, _ value: Float) {
            kept[key] = value
            easing?.from[key] = nil
            equations.setFile(key, Double(value))
        }

        func runFrame(_ globals: FrameGlobals, at time: Double) {
            var eased: [String: Float] = [:]
            if let easing, Float(time) <= easing.start + easing.duration {
                for key in Self.easedValues where easing.from[key] != nil { eased[key] = setting(key, at: time) }
            }
            equations.runFrame(globals, eased: eased)
        }

        /// The original's `CBlendableFloat::eval`.
        func setting(_ key: String, at time: Double) -> Float {
            let value = file(key), now = Float(time)
            guard let easing, let from = easing.from[key], now >= easing.start, now <= easing.start + easing.duration else { return value }
            let mix = (now - easing.start) / easing.duration
            return from * (1 - mix) + value * mix
        }
    }

    private(set) var current: Active?
    private(set) var previous: Active?
    /// nil unless a preset on screen reads registers that it does not set.
    private var registers: ConstantRegisters?
    /// Otherwise: the registers of an earlier time, and what the presets since then wrote. Nobody reads what older ones left.
    private var registersBefore = ConstantRegisters(), writes: [RegisterWrites] = [], written = RegisterWrites()
    private var pattern: BlendPattern
    private var blendStart = 0.0, blendDuration = 0.0, shownAt = 0.0
    /// How long presets show, for the variable `progress`; as in `PresetCycler` unless the owner sets it.
    #if os(Android) || os(WASI)
    var presetSeconds = 20.0  // the receiver and the web library have no cycler
    #else
    var presetSeconds = PresetCycler.Options().seconds
    #endif
    private(set) var time = 0.0, fps = 30.0, frame = 0
    private var lastNow: Double?
    var clock = EffectClock()
    private var timeHistory = [0.0]
    private var referenceFPS: Double?
    var isReference: Bool { referenceFPS != nil }

    /// Set the clock and canvas before executing preset init equations in a
    /// reproducible offscreen comparison. Normal playback keeps its live clock.
    func prepareReference(size: SIMD2<Int>, fps: Double) {
        referenceFPS = fps
        self.fps = fps
        frameSize = size
    }

    private var equationFrame: Double { Double(referenceFPS == nil ? frame : max(0, frame - 1)) }

    init(random: RandomStreams = RandomStreams { .random(in: 0..<1) }, grid: Grid = .native) {
        self.random = random
        self.grid = grid
        mesh = WarpMesh(size: grid.warp)
        pattern = BlendPattern(width: grid.warp.x, height: grid.warp.y, aspect: SIMD2(1, 1), random: random.stream(.blend))
    }

    /// Shows `compiled`, mixing it in over `blend` seconds. Throws when its equations do not compile.
    func show(_ compiled: any PresetShaders, blend: Double) throws {
        var preset = compiled.preset
        preset.values["old_wave_mode"] = current?.compiled.preset.values["wave_mode"] ?? preset.values["wave_mode"]
        let blends = blend > 0 && current != nil
        let equations = try PresetEquations(preset, globals: globals, frame: frameGlobals, blank: blends, random: random.code)
        let shapes = try PresetGeometry(preset, globals: globals, q: equations.q, frame: frameGlobals, blank: blends, random: random.code)
        previous = blends ? current : nil
        let active = Active(compiled, equations, shapes, random: random)
        changeRegisters(to: active)
        active.start = time
        if let previous { active.ease(from: previous, at: time, duration: blend) }
        current = active
        shownAt = time
        blendStart = time
        blendDuration = blend
        pattern = BlendPattern(width: grid.warp.x, height: grid.warp.y, aspect: SIMD2(Float(aspect.x), Float(aspect.y)), random: random.stream(.blend))
    }

    private func changeRegisters(to active: Active) {
        if let registers {
            registersBefore = registers
        } else {
            writes = writes.suffix(3) + [written]
        }
        written = RegisterWrites()
        registers = nil
        guard active.readsRegisters || previous?.readsRegisters == true else { return }
        for frame in writes { frame.replay(into: &registersBefore, size: frameSize) }
        writes = []
        registers = registersBefore
    }

    /// While the preset on screen has the mode of another engine, this makes the frames.
    var layers: (any LayerScene)?

    func show(_ prepared: any LayerPreset, blend: Double) throws {
        if try layers?.show(prepared, blend: blend, size: frameSize, fps: fps, length: presetSeconds) == true { return }
        let scene = prepared.scene(budget: globals.budget, random: random.code, referenceFPS: referenceFPS)
        _ = try scene.show(prepared, blend: blend, size: frameSize, fps: fps, length: presetSeconds)
        layers = scene
    }

    /// One timeline for Metal, Direct3D and OpenGL ES. Both presets see the
    /// same audio window, equation globals, mesh and blend progress.
    struct FramePlan {
        /// A warp or composite pass.
        struct Pass {
            let active: Active, old: Bool
            let values: [String: Double]
            let cover: PassCover
        }
        let old: Active?
        let globals: FrameGlobals
        let progress: Float
        let mixed: [String: Double]
        /// In drawing order.
        let warps: [Pass], comps: [Pass]
        /// How many blur levels this frame makes.
        let blurLevel: Int
        /// Whether textured shapes and the composite without a shader repeat the picture. MilkDrop sets no address mode for
        /// them. They get that of the pass before: blur, else warp.
        let wraps: Bool
    }

    /// The highest blur level that the last composite read. MilkDrop learns from the passes that it draws which levels it
    /// needs: the warp of this frame and the composite of the frame before.
    private var composedBlur = 0

    private var analysisClock = AnalysisClock()

    /// Computes the steps of one display frame and passes each picture to `use`. `stereo`: the 2048 frames before `now`.
    /// `drawn`: the most pictures. The steps before them only run the audio and the per-frame code, so a slow device
    /// still sees every beat. Returns the last picture, nil when the preset failed.
    func run(_ steps: EffectClock.Steps, stereo: UnsafePointer<Float>, sampleRate: Double, rate: Double, drawn: Int,
             _ use: (SceneFrame) -> Void) -> SceneFrame? {
        guard let current else { return nil }
        let now = steps.times.last ?? 0
        var result: SceneFrame?
        for (i, step) in steps.times.enumerated() {
            let start = 2 * (1024 - min(1024, max(0, Int(((now - step) * sampleRate).rounded()))))
            func channel(_ c: Int) -> [Float] { (0..<1024).map { stereo[start + 2 * $0 + c] } }
            let left = steps.times.count - i
            if left > max(1, drawn) {
                advanceTime(step)
                audio.update(left: channel(0), right: channel(1), sampleRate: sampleRate, fps: min(60, fps), frame: frame)
                let g = frameGlobals
                current.runFrame(g, at: time)
                if time < blendStart + blendDuration { previous?.runFrame(g, at: time) }
                continue
            }
            guard let frame = SceneFrame(self, left: channel(0), right: channel(1), sampleRate: sampleRate, now: step,
                                         desktop: rate <= 0 || rate > 61, composes: left == 1) else { return nil }
            use(frame)
            result = frame
        }
        return result
    }

    func beginFrame(_ current: Active, left: @autoclosure () -> [Float], right: @autoclosure () -> [Float],
                    sampleRate: Double, now: Double, desktop: Bool = false) -> FramePlan {
        advanceTime(now)
        var analyze = true, analysisFPS = fps, analysisFrame = frame
        if desktop {
            analyze = analysisClock.tick(now)
            analysisFPS = min(60, fps)
            analysisFrame = referenceFPS == nil ? analysisClock.count : max(0, frame - 1)
        }
        if analyze {
            audio.update(left: left(), right: right(), sampleRate: sampleRate, fps: analysisFPS, frame: analysisFrame)
        }
        written.nextFrame()
        let g = frameGlobals
        let progress = blendDuration > 0 ? Float(time - blendStart) / Float(blendDuration) : 1
        if progress > 1 || blendDuration <= 0 { previous = nil }
        let old = previous
        current.runFrame(g, at: time)
        var mixed = current.equations.values
        if let old {
            old.runFrame(g, at: time)
            mixed = mix(progress, current, old)
        }
        // MilkDrop clears the last frame after it draws the vectors of the first frame of a size.
        geometry.vectors.reset()
        if vectorSize == frameSize { geometry.buildVectors(mixed: mixed, frame: g, mesh: mesh) }
        vectorSize = frameSize
        // Both presets move by the waves of the new one.
        let waves = WarpMesh.Waves(speed: current.setting("warpanimspeed", at: time), scale: current.setting("warpscale", at: time))
        mesh.update(current.equations, time: time, aspect: aspect, waves: waves)
        if let old { mesh.update(old.equations, time: time, aspect: aspect, waves: waves, blend: (pattern, progress, frameSize)) }
        let warps = Self.passes(current, old, mixed) { !$0.warp.isEmpty }, comps = Self.composites(current, old, mixed)
        let level = max(composedBlur, warps.map(\.active.compiled.warp.blurLevel).max() ?? 0)
        composedBlur = comps.map(\.active.compiled.comp.blurLevel).max() ?? 0
        return FramePlan(old: old, globals: g, progress: progress, mixed: mixed, warps: warps, comps: comps, blurLevel: min(level, 3),
                         wraps: level == 0 && current.compiled.preset.wrapsWarp(mixed))
    }

    /// The passes of one stage. A preset without a shader for it gets the mixed values. When both have none, the values and the
    /// mesh do the whole blend, and one pass is enough.
    private static func passes(_ current: Active, _ old: Active?, _ mixed: [String: Double], hasShader: (Preset) -> Bool) -> [FramePlan.Pass] {
        guard let old, hasShader(old.compiled.preset) || hasShader(current.compiled.preset) else {
            return [FramePlan.Pass(active: current, old: false, values: mixed, cover: .all)]
        }
        return [FramePlan.Pass(active: old, old: true, values: hasShader(old.compiled.preset) ? old.equations.values : mixed, cover: .all),
                FramePlan.Pass(active: current, old: false, values: mixed, cover: .new)]
    }

    private static func composites(_ current: Active, _ old: Active?, _ mixed: [String: Double]) -> [FramePlan.Pass] {
        let passes = passes(current, old, mixed) { !$0.comp.isEmpty }
        guard passes.count == 2, let old, current.compiled.preset.comp.isEmpty else { return passes }
        // MilkDrop always draws the composite without a shader first and over the whole picture. Here it is that of the new preset.
        return [FramePlan.Pass(active: current, old: false, values: mixed, cover: .all),
                FramePlan.Pass(active: old, old: true, values: old.equations.values, cover: .old)]
    }

    func shaderFrame(_ v: [String: Double], _ active: Active, user: [SIMD2<Float>]) -> ShaderFrame {
        var f = ShaderFrame()
        let size = frameSize
        f.size = SIMD2(Float(size.x), Float(size.y))
        f.aspect = SIMD2(Float(aspect.x), Float(aspect.y))
        (f.time, f.fps, f.frame, f.progress) = (Float(time), Float(fps), Float(equationFrame), Float(presetProgress))
        f.presetTime = Float(time - active.start).truncatingRemainder(dividingBy: 10000)
        (f.bass, f.mid, f.treb) = (audio.bass, audio.mid, audio.treb)
        (f.bassAtt, f.midAtt, f.trebAtt) = (audio.bassAtt, audio.midAtt, audio.trebAtt)
        // MilkDrop means the mean of the three, but a comma in `0.3333f*(bass, mid, treb)` leaves the last one.
        (f.vol, f.volAtt) = (0.3333 * f.treb, 0.3333 * f.trebAtt)
        f.q = active.equations.q.map(Float.init)
        f.randPreset = active.random.shader
        var frameRandom = random.stream(.frame(Int(equationFrame)))
        f.randFrame = frameRandom.unit4()
        if active.usesRotations {
            f.rotations = active.random.matrices(time: f.time, frame: Int(equationFrame), random).map(ShaderUniforms.rotation)
        }
        if active.compiled.preset.comp.isEmpty { (f.passRepeats, f.passColors) = Self.fixedPasses(hueBase, v) }
        let n = { (key: String, fallback: Double) in Float(v[key] ?? fallback) }
        (f.decay, f.gammaAdj) = (n("decay", 0.98), n("gamma", 2))
        let echo = Self.echo(v)
        (f.echoZoom, f.echoOrient) = (echo.x, echo.y)
        // The fixed-function warp multiplies feedback by the byte in the
        // mesh's diffuse color. Some presets intentionally set decay above 1.
        if active.equations.preset.warp.isEmpty {
            f.decay = milkDropChannel(f.decay)
        }
        (f.echoAlpha, f.fShader) = (n("echo_alpha", 0), n("fshader", 0))
        (f.invert, f.brighten) = (n("invert", 0) != 0, n("brighten", 0) != 0)
        (f.darken, f.solarize) = (n("darken", 0) != 0, n("solarize", 0) != 0)
        (f.blurMin, f.blurMax) = Blur.ranges(v)
        f.userTextureSizes = user
        return f
    }

    var followsRegisters: Bool { registers != nil }

    /// Puts what the shader reads from the registers into its uniforms. Call it for each pass in drawing order, also for
    /// a composite that is not drawn.
    func bindRegisters(_ active: Active, comp: Bool, _ uniforms: inout ShaderUniforms) {
        let stage = comp ? 1 : 0
        if registers == nil { return written.pass(active.layouts, stage: stage, uniforms) }
        registers?.bind(active.layouts.all[stage], textures: active.layouts.textures[stage], &uniforms)
    }

    /// The same for the blur passes.
    func blurRegisters(scale: [Float], bias: [Float], edge: Float) {
        if registers == nil { return written.blurred(scale: scale, bias: bias, edge: edge) }
        registers?.blur(size: frameSize, scale: scale, bias: bias, edge: edge)
    }

    func compVertices(_ pass: FramePlan.Pass) -> [Float] {
        corners(pass.active).vertices(size: grid.comp, pixels: frameSize, aspect: SIMD2(Float(aspect.x), Float(aspect.y)), mesh: mesh, cover: pass.cover,
                                      echo: Self.echo(pass.values))
    }

    /// Zoom and orientation (0...3) of the video echo.
    static func echo(_ values: [String: Double]) -> SIMD2<Float> {
        // MilkDrop's `(int)value % 4`.
        SIMD2(Float(values["echo_zoom"] ?? 2), fmodf(Float(values["echo_orient"] ?? 0).rounded(.towardZero), 4))
    }

    func corners(_ active: Active) -> CompCorners {
        active.compiled.preset.comp.isEmpty ? CompCorners(fixed: true, colors: []) : CompCorners(fixed: false, colors: hueBase)
    }

    /// The corner colors of the composite without a shader, with brightness and hue. MilkDrop adds the picture up in
    /// passes and packs each pass's color into bytes, which wrap: a hue above 1 gives inverted colors. The frame buffer
    /// rounds every pass, so their sum is not one color.
    ///
    /// All passes of a layer but the last have the same color. `colors`: of the picture's first passes, of its last one,
    /// and the same of the echo. Their alpha is 0 for a black pass.
    static func fixedPasses(_ hue: [Float], _ values: [String: Double]) -> (repeats: Float, colors: [SIMD4<Float>]) {
        let v = { (key: String, fallback: Double) in Float(values[key] ?? fallback) }
        let gamma = v("gamma", 2), echo = v("echo_alpha", 0), amount = v("fshader", 0), limit: Float = 1e6
        func colors(_ brightness: Float) -> [SIMD4<Float>] {
            let corners = (0..<4).map { corner in
                (0..<3).map { milkDropChannel(brightness * (amount > 0.001 ? hue[corner * 3 + $0] * amount + (1 - amount) : 1)) }
            }
            // The alpha tells the shader whether the pass draws anything.
            let visible: Float = corners.contains { $0.contains { $0 != 0 } } ? 1 : 0
            return corners.map { SIMD4($0[0], $0[1], $0[2], visible) }
        }
        if echo > 0.001 {
            let more = gamma > 0.001 ? Int(min(gamma, limit) - 0.0001) : 0, last = more > 0 ? gamma - Float(more) : 0
            return (Float(max(1, more)), colors(1 - echo) + colors(last * (1 - echo)) + colors(echo) + colors(last * echo))
        }
        let count = max(0, gamma > -limit ? Int(min(gamma, limit) - 0.001) + 1 : 0)
        return (Float(max(0, count - 1)), colors(1) + colors(count > 0 ? gamma - Float(count - 1) : 0))
    }

    /// Four slowly changing corner colors. MilkDrop has random phases for them but never sets them (nothing calls
    /// `CPlugin::Randomize`), so the colors depend on the time only.
    var hueBase: [Float] {
        var e = [Float](repeating: 1, count: 12)
        // In the order of the original and in 32 bits: a color close to the next byte shows the difference.
        let t = Float(time) * 30
        for i in 0..<4 {
            e[3 * i] = 0.6 + 0.3 * roundedSin(t * 0.0143 + 3 + Float(i * 21))
            e[3 * i + 1] = 0.6 + 0.3 * roundedSin(t * 0.0107 + 1 + Float(i * 13))
            e[3 * i + 2] = 0.6 + 0.3 * roundedSin(t * 0.0129 + 6 + Float(i * 9))
            let m = max(e[3 * i], e[3 * i + 1], e[3 * i + 2])
            for r in 0..<3 { e[3 * i + r] = 0.5 + 0.5 * e[3 * i + r] / m }
        }
        return e
    }

    // MARK: Frame state

    /// Butterchurn's `aspectx`/`aspecty`: the shorter side over the longer one, 1 for the longer side.
    var aspect: SIMD2<Double> {
        let s = frameSize, w = Double(s.x), h = Double(s.y)
        return SIMD2(h > w ? w / h : 1, w > h ? h / w : 1)
    }

    /// The part of its time the preset has shown. The reference renders have no next preset.
    private var presetProgress: Double { referenceFPS == nil ? min((time - shownAt) / presetSeconds, 1) : 0 }

    var frameGlobals: FrameGlobals {
        FrameGlobals(time: time, fps: fps, frame: equationFrame, progress: presetProgress,
                     bass: Double(audio.bass), mid: Double(audio.mid), treb: Double(audio.treb),
                     bassAtt: Double(audio.bassAtt), midAtt: Double(audio.midAtt), trebAtt: Double(audio.trebAtt), trebleSum: Double(audio.trebleSum),
                     meshSize: grid.warp, aspect: aspect, pixels: frameSize)
    }

    /// Butterchurn's `calcTimeAndFPS`: time moves by 1/fps, fps follows the frame times of the last 120 frames.
    private func advanceTime(_ now: Double) {
        if let referenceFPS {
            time = Double(Float(Double(frame) / referenceFPS))  // the original's precision
            fps = referenceFPS
            lastNow = now
            frame += 1
            return
        }
        var dt = lastNow.map { now - $0 } ?? 1.0 / 60
        if dt > 1 || dt < 0 { dt = 1.0 / 30 }
        lastNow = now
        time += 1 / fps
        let sum = (timeHistory.last ?? 0) + dt
        timeHistory.append(sum)
        if timeHistory.count > 120 { timeHistory.removeFirst() }
        fps = 0.93 * fps + 0.07 * Double(timeHistory.count) / (sum - timeHistory[0])
        frame += 1
    }

    /// The original's `CosineInterp`.
    static func eased(_ progress: Float) -> Float { 0.5 - 0.5 * roundedCos(progress * 3.1415926535898) }

    /// The per-frame values while two presets blend, as the original's `RunPerFrameEquations`: numbers ease across, switches
    /// flip halfway. When only one preset has a composite shader, the switches have its values during the whole blend.
    private func mix(_ progress: Float, _ current: Active, _ old: Active) -> [String: Double] {
        let e = current.equations.values, i = old.equations.values
        let shaders = (old: !old.compiled.preset.comp.isEmpty, new: !current.compiled.preset.comp.isEmpty)
        let snap = Double(shaders.old == shaders.new ? 0.5 : shaders.old ? -0.01 : 1.01 as Float)
        let s = Double(Self.eased(progress)), r = 1 - s
        var a = e
        for key in Active.easedValues {
            a[key] = s * (e[key] ?? 0) + r * (i[key] ?? 0)
        }
        for key in ["echo_orient", "wave_usedots", "wave_thick", "wave_additive", "wave_brighten", "darken_center", "wrap", "invert",
                    "brighten", "darken", "solarize"] {
            a[key] = s < snap ? i[key] : e[key]
        }
        // MilkDrop compares `wrap` with the point of the flip too, so it is off while a preset with a composite shader comes and
        // on while one goes.
        a["wrap"] = (a["wrap"] ?? 1) > snap ? 1 : 0
        for key in Active.easedSettings { a[key] = Double(current.setting(key, at: time)) }
        // An echo that changes its orientation fades out and in again.
        let echo = SIMD2(Float(current.compiled.preset.values["echo_alpha"] ?? 0), Float(current.compiled.preset.values["echo_orient"] ?? 0))
        if current.setting("echo_alpha", at: time) > 0.01, current.echoBefore.x > 0.01, echo.y != current.echoBefore.y {
            let alpha = Float(a["echo_alpha"] ?? 0), share = 2 * Self.eased(progress)
            if Double(progress) < snap {
                a["echo_orient"] = Double(current.echoBefore.y)
                a["echo_alpha"] = Double(alpha * (1 - share))
            } else {
                a["echo_alpha"] = Double(alpha * (share - 1))
            }
        }
        return a
    }
}

/// The part of the picture that a pass draws while two presets blend: all of it, or the share of one of them. The alpha of the
/// vertices is the share of the new one, also for `old`.
enum PassCover: UInt8 { case all, new, old }

/// The corner colors of a composite pass. They and the warp mesh of the frame give its whole grid.
struct CompCorners {
    /// The preset has no composite shader.
    let fixed: Bool
    /// Four RGB colors. None with `fixed`, whose colors are in the uniforms.
    let colors: [Float]

    static func count(fixed: Bool) -> Int { fixed ? 0 : 12 }

    private struct Key: Equatable { var size: SIMD2<Int>, pixels: SIMD2<Int>, aspect: SIMD2<Float> }
    /// The vertices of a composite with a shader, without the colors.
    private static let known = Mutex(Recent<Key, [Float]>())

    /// The comp grid as `MDVertex`, one per grid vertex (drawn with `indices`), with row 0 and v 0 at the top.
    /// `mesh`: has the new preset's shares, which go into alpha unless `cover` is `all`.
    ///
    /// `echo`: zoom and orientation of the video echo, for a composite without a shader. Its place in the picture is the
    /// second pair of coordinates: MilkDrop has it in the vertices too, and a formula in the shader gives other last bits.
    ///
    /// The grid is MilkDrop's: denser at the center, and with two middle columns and rows, because the angle jumps
    /// there. Colors and polar coordinates are exact at the vertices only.
    func vertices(size: SIMD2<Int>, pixels: SIMD2<Int>, aspect: SIMD2<Float>, mesh: WarpMesh, cover: PassCover, echo: SIMD2<Float> = SIMD2(1, 0)) -> [Float] {
        let (w, h) = (size.x, size.y), n = WarpMesh.floatsPerVertex
        if fixed { return Self.fixedVertices(size: size, pixels: pixels, echo: echo) }
        let us = (0...w).map { Self.line($0, w) }, vs = (0...h).map { Self.line($0, h) }, half = 0.5 / SIMD2(Float(pixels.x), Float(pixels.y))
        var out = Self.known.withLock {
            $0.value(Key(size: size, pixels: pixels, aspect: aspect)) { Self.places(us, vs, half: half, aspect: aspect) }
        }
        let hue = (0..<4).map { SIMD3(colors[3 * $0], colors[3 * $0 + 1], colors[3 * $0 + 2]) }
        let xs = us.map { (($0 - half.x) * 2 - 1) * 0.5 + 0.5 }, ys = vs.map { -(($0 - half.y) * 2 - 1) * 0.5 + 0.5 }
        out.withUnsafeMutableBufferPointer { out in
            for row in 0...h {
                for col in 0...w {
                    let o = (row * (w + 1) + col) * n, x = xs[col], y = ys[row]
                    let c = hue[0] * x * y + hue[1] * (1 - x) * y + hue[2] * x * (1 - y) + hue[3] * (1 - x) * (1 - y)
                    (out[o + 8], out[o + 9], out[o + 10]) = (milkDropChannel(c.x), milkDropChannel(c.y), milkDropChannel(c.z))
                    if cover != .all { out[o + 11] = Self.share(mesh, x, y) }
                }
            }
        }
        return out
    }

    private static func places(_ us: [Float], _ vs: [Float], half: SIMD2<Float>, aspect: SIMD2<Float>) -> [Float] {
        let (w, h) = (us.count - 1, vs.count - 1), pi: Float = 3.1415926535898, radius = (aspect.x * aspect.x + aspect.y * aspect.y).squareRoot()
        return (0...h).flatMap { row in
            (0...w).flatMap { col -> [Float] in
                let u = us[col], v = vs[row]
                // Without the half pixel that the renderer adds.
                let place = SIMD2((u - half.x) * 2 - 1, -((v - half.y) * 2 - 1))
                let px = (u * 2 - 1) * aspect.x, py = (v * 2 - 1) * aspect.y
                let right = col > w / 2, below = row > h / 2, middle = (col == w / 2 || col == w / 2 + 1, row == h / 2 || row == h / 2 + 1)
                let ang: Float = switch middle {
                case (true, true): pi * (below ? (right ? 0.25 : 0.75) : (right ? 1.75 : 1.25))
                case (true, false): pi * (below ? 0.5 : 1.5)
                case (false, true): right ? (below ? 0 : pi * 2) : pi
                default: roundedAtan2(py, px) + (py < 0 ? 6.2831853071796 : 0)
                }
                return [place.x, place.y, u, v, u, v, (px * px + py * py).squareRoot() / radius, ang, 0, 0, 0, 1]
            }
        }
    }

    /// The composite without a shader is two triangles that meet on the diagonal from the top left, one pixel
    /// larger than the screen and against wrapped edges. All cells but the one with that diagonal are empty.
    private static func fixedVertices(size: SIMD2<Int>, pixels: SIMD2<Int>, echo: SIMD2<Float>) -> [Float] {
        let (w, h) = (size.x, size.y), n = WarpMesh.floatsPerVertex
        let stretch = SIMD2(1 + 1 / Float(pixels.x), 1 + 1 / Float(pixels.y))
        let us = (0...w).map { $0 == w ? 1 : 0 as Float }, vs = (0...h).map { min(Float($0), 1) }
        let echoes = (echoed(us, echo.x, echo.y.truncatingRemainder(dividingBy: 2) != 0), echoed(vs, echo.x, echo.y >= 2))
        return [Float](unsafeUninitializedCapacity: (w + 1) * (h + 1) * n) { out, count in
            var o = 0
            for row in 0...h {
                for col in 0...w {
                    let u = us[col], v = vs[row]
                    let place = SIMD2((u * 2 - 1) * stretch.x, (1 - v * 2) * stretch.y)
                    (out[o], out[o + 1], out[o + 2], out[o + 3]) = (place.x, place.y, u, v)
                    (out[o + 4], out[o + 5]) = (echoes.0[col], echoes.1[row])
                    for i in 6..<11 { out[o + i] = 0 }
                    out[o + 11] = 1
                    o += n
                }
            }
            count = o
        }
    }

    /// The coordinates of the echo at `lines`, in the steps of the original.
    private static func echoed(_ lines: [Float], _ zoom: Float, _ flipped: Bool) -> [Float] {
        let size = 0.5 / zoom, half = size.isFinite ? size : 1e30, low = 0.5 - half, high = 0.5 + half
        return lines.map { line in
            let x = line == 0 ? low : line == 1 ? high : low + (high - low) * line
            return flipped ? 1 - x : x
        }
    }

    /// Position of grid line `i` of 0…`last`.
    private static func line(_ i: Int, _ last: Int) -> Float {
        let x = Float(i - i / ((last + 1) / 2)) * (1 / Float(last - 1))
        return x > 0.5 ? roundedPow(x * 2 - 1, 3) * 0.5 + 0.5 : (1 - roundedPow(1 - x * 2, 3)) * 0.5
    }

    /// The triangles of the grid. In each quarter the cells are cut toward the center, which suits the angle.
    static func indices(_ size: SIMD2<Int>) -> [UInt32] {
        let (w, h) = (size.x, size.y)
        var out: [UInt32] = []
        for y in 0..<h where y != h / 2 {
            for x in 0..<w where x != w / 2 {
                let a = UInt32(y * (w + 1) + x), b = a + UInt32(w + 1)
                let odd = (x <= w / 2) != (y <= h / 2)
                // The first cell of the last quarter is cut the other way.
                let flipped = x == w / 2 + 1 && y == h / 2 + 1
                out += odd != flipped ? [a, a + 1, b + 1, b + 1, b, a] : [b, a, a + 1, a + 1, b + 1, b]
            }
        }
        return out
    }

    /// The share of the new preset at a place of the comp grid, from the bytes of the mesh around it.
    /// (0, 0) is the bottom left corner. MilkDrop multiplies with one line more than the mesh has.
    private static func share(_ mesh: WarpMesh, _ u: Float, _ v: Float) -> Float {
        let mw = mesh.size.x, mh = mesh.size.y
        let x = max(min(u * Float(mw + 1), Float(mw - 1)), 0), y = max(min(v * Float(mh + 1), Float(mh - 1)), 0)
        let ix = Int(x), iy = Int(y), fx = Double(x - Float(ix)), fy = Double(y - Float(iy))
        func byte(_ c: Int, _ r: Int) -> Double { Double((mesh.alphas[r * (mw + 1) + c] * 255).rounded()) }
        let sum = byte(ix, iy) * (1 - fx) * (1 - fy) + byte(ix + 1, iy) * fx * (1 - fy) + byte(ix, iy + 1) * (1 - fx) * fy + byte(ix + 1, iy + 1) * fx * fy
        return milkDropChannel(sum / 255)
    }
}
