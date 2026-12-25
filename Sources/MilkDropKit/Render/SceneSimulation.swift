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
/// `Renderer` draws it with Metal, `SceneFrame` carries it to the other backends and to a projector.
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
        /// The registers of the warp and the comp shader. Only made when needed: that parses both.
        lazy var constants = [(compiled.preset.warp, ShaderStage.warp, compiled.preset.warpVersion, compiled.warp),
                              (compiled.preset.comp, .comp, compiled.preset.compVersion, compiled.comp)].map { source, stage, version, shader in
            if let code = OriginalCode.find(source, stage, version: version) { return ConstantLayout(code, missing: shader.missing) }
            guard !source.isEmpty, let program = try? HLSLParser.parse(source) else { return ConstantLayout() }
            return ConstantLayout(HLSLAssignments.reachable(program), missing: shader.missing)
        }
        var readsRegisters: Bool { compiled.warp.readsRegisters || compiled.comp.readsRegisters }
        init(_ compiled: any PresetShaders, _ equations: PresetEquations, _ geometry: PresetGeometry, random: RandomStreams) {
            self.compiled = compiled
            self.equations = equations
            self.geometry = geometry
            self.random = PresetRandom(random)
            usesRotations = [compiled.preset.warp, compiled.preset.comp].contains { $0.contains("rot_") }
        }
    }

    private(set) var current: Active?
    private(set) var previous: Active?
    /// nil unless a preset on screen reads registers that it does not set.
    private var registers: ConstantRegisters?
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
        let equations = try PresetEquations(preset, globals: globals, frame: frameGlobals, random: random.code)
        let shapes = try PresetGeometry(preset, blurs: compiled.blurLevel > 0, globals: globals, q: equations.q, frame: frameGlobals, random: random.code)
        previous = blend > 0 ? current : nil
        let active = Active(compiled, equations, shapes, random: random)
        if previous?.readsRegisters != true { registers = active.readsRegisters ? ConstantRegisters() : nil }
        current = active
        shownAt = time
        blendStart = time
        blendDuration = blend
        pattern = BlendPattern(width: grid.warp.x, height: grid.warp.y, aspect: SIMD2(Float(aspect.x), Float(aspect.y)), random: random.stream(.blend))
    }

    /// While the preset on screen has projectM's mode, this makes the frames.
    var layers: PMScene?

    func show(_ prepared: PMPrepared, blend: Double) throws {
        let scene = layers ?? PMScene(budget: globals.budget, random: random.code, referenceFPS: referenceFPS)
        try scene.show(prepared, blend: blend, size: frameSize, fps: fps, length: presetSeconds)
        layers = scene
    }

    /// One timeline for Metal, Direct3D and OpenGL ES. Both presets see the
    /// same audio window, equation globals, mesh and blend progress.
    struct FramePlan {
        let old: Active?
        let globals: FrameGlobals
        let progress: Double
        let mixed: [String: Double]
    }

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
                current.equations.runFrame(g)
                if time < blendStart + blendDuration { previous?.equations.runFrame(g) }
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
        let g = frameGlobals
        let progress = blendDuration > 0 ? (time - blendStart) / blendDuration : 1
        if progress >= 1 { previous = nil }
        let old = previous
        current.equations.runFrame(g)
        var mixed = current.equations.values
        if let old {
            old.equations.runFrame(g)
            mixed = Self.mix(progress, new: mixed, old: old.equations.values)
        }
        // MilkDrop clears the last frame after it draws the vectors of the first frame of a size.
        geometry.vectors.reset()
        if vectorSize == frameSize { geometry.buildVectors(mixed: mixed, frame: g, mesh: mesh) }
        vectorSize = frameSize
        mesh.update(current.equations, time: time, aspect: aspect)
        if let old {
            mesh.update(old.equations, time: time, aspect: aspect, blend: (pattern, Float(progress)))
        }
        return FramePlan(old: old, globals: g, progress: progress, mixed: mixed)
    }

    func shaderFrame(_ v: [String: Double], _ active: Active, mins: SIMD3<Float>, maxs: SIMD3<Float>, user: [SIMD2<Float>]) -> ShaderFrame {
        var f = ShaderFrame()
        let size = frameSize
        f.size = SIMD2(Float(size.x), Float(size.y))
        f.aspect = SIMD2(Float(aspect.x), Float(aspect.y))
        (f.time, f.fps, f.frame, f.progress) = (Float(time), Float(fps), Float(equationFrame), Float(presetProgress))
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
        (f.blurMin, f.blurMax) = (mins, maxs)
        f.userTextureSizes = user
        return f
    }

    var followsRegisters: Bool { registers != nil }

    /// Puts what the shader reads from the registers into its uniforms. Call it for each pass in drawing order, also for
    /// a composite that is not drawn.
    func bindRegisters(_ active: Active, comp: Bool, _ uniforms: inout ShaderUniforms) {
        guard registers != nil else { return }
        let shader = comp ? active.compiled.comp : active.compiled.warp
        registers?.bind(active.constants[comp ? 1 : 0], textures: shader.userTextures, &uniforms)
    }

    /// The same for the blur passes.
    func blurRegisters(scale: [Float], bias: [Float], edge: Float) {
        registers?.blur(size: frameSize, scale: scale, bias: bias, edge: edge)
    }

    func compVertices(_ active: Active, values: [String: Double], blend: Bool) -> [Float] {
        corners(active, values: values).vertices(size: grid.comp, pixels: frameSize, aspect: SIMD2(Float(aspect.x), Float(aspect.y)), blend: blend ? mesh : nil,
                                                     echo: Self.echo(values))
    }

    /// Zoom and orientation (0...3) of the video echo.
    static func echo(_ values: [String: Double]) -> SIMD2<Float> {
        // MilkDrop's `(int)value % 4`.
        SIMD2(Float(values["echo_zoom"] ?? 2), fmodf(Float(values["echo_orient"] ?? 0).rounded(.towardZero), 4))
    }

    func corners(_ active: Active, values: [String: Double]) -> CompCorners {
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

    /// Butterchurn's `mixFrameEquations`: numbers ease across, switches flip halfway.
    static func mix(_ t: Double, new e: [String: Double], old i: [String: Double]) -> [String: Double] {
        let s = 0.5 - 0.5 * cos(t * .pi), r = 1 - s
        var a = e
        for key in ["decay", "wave_a", "wave_r", "wave_g", "wave_b", "wave_x", "wave_y", "wave_mystery", "ob_size", "ob_r", "ob_g",
                    "ob_b", "ob_a", "ib_size", "ib_r", "ib_g", "ib_b", "ib_a", "mv_x", "mv_y", "mv_dx", "mv_dy", "mv_l", "mv_r", "mv_g",
                    "mv_b", "mv_a", "echo_zoom", "echo_alpha", "echo_orient", "blur1_min", "blur2_min", "blur3_min", "blur1_max", "blur2_max", "blur3_max", "blur1_edge_darken"] {
            a[key] = s * (e[key] ?? 0) + r * (i[key] ?? 0)
        }
        for key in ["wave_usedots", "wave_thick", "wave_additive", "wave_brighten", "darken_center", "gamma", "wrap", "invert",
                    "brighten", "darken", "solarize"] {
            a[key] = s < 0.5 ? i[key] : e[key]
        }
        return a
    }
}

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
    /// `blend`: the warp mesh with the new preset's shares, which go into alpha, or nil for 1 everywhere.
    ///
    /// `echo`: zoom and orientation of the video echo, for a composite without a shader. Its place in the picture is the
    /// second pair of coordinates: MilkDrop has it in the vertices too, and a formula in the shader gives other last bits.
    ///
    /// The grid is MilkDrop's: denser at the center, and with two middle columns and rows, because the angle jumps
    /// there. Colors and polar coordinates are exact at the vertices only.
    func vertices(size: SIMD2<Int>, pixels: SIMD2<Int>, aspect: SIMD2<Float>, blend: WarpMesh?, echo: SIMD2<Float> = SIMD2(1, 0)) -> [Float] {
        let (w, h) = (size.x, size.y), n = WarpMesh.floatsPerVertex
        if fixed { return fixedVertices(size: size, pixels: pixels, blend: blend, echo: echo) }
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
                    if let blend { out[o + 11] = Self.share(blend, us[col], vs[row]) }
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
                #if !canImport(Metal)
                // Without the half pixel that the renderer adds.
                let place = SIMD2((u - half.x) * 2 - 1, -((v - half.y) * 2 - 1))
                #else
                let place = SIMD2(u * 2 - 1, 1 - v * 2)
                #endif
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
    private func fixedVertices(size: SIMD2<Int>, pixels: SIMD2<Int>, blend: WarpMesh?, echo: SIMD2<Float>) -> [Float] {
        let (w, h) = (size.x, size.y), n = WarpMesh.floatsPerVertex, quad = blend == nil
        let stretch = SIMD2(1 + 1 / Float(pixels.x), 1 + 1 / Float(pixels.y))
        let us = (0...w).map { quad ? ($0 == w ? 1 : 0) : Self.line($0, w) }, vs = (0...h).map { quad ? min(Float($0), 1) : Self.line($0, h) }
        let echoes = (Self.echoed(us, echo.x, echo.y.truncatingRemainder(dividingBy: 2) != 0), Self.echoed(vs, echo.x, echo.y >= 2))
        return [Float](unsafeUninitializedCapacity: (w + 1) * (h + 1) * n) { out, count in
            var o = 0
            for row in 0...h {
                for col in 0...w {
                    let u = us[col], v = vs[row]
                    #if !canImport(Metal)
                    let place = SIMD2((u * 2 - 1) * stretch.x, (1 - v * 2) * stretch.y)
                    #else
                    let place = SIMD2(u * stretch.x * 2 - 1, 1 - v * stretch.y * 2)
                    #endif
                    (out[o], out[o + 1], out[o + 2], out[o + 3]) = (place.x, place.y, u, v)
                    (out[o + 4], out[o + 5]) = (echoes.0[col], echoes.1[row])
                    for i in 6..<11 { out[o + i] = 0 }
                    out[o + 11] = blend.map { Self.share($0, u, v) } ?? 1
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

    /// The warp mesh alpha at (u, v) of the comp grid, as butterchurn's `generateCompColors`.
    private static func share(_ mesh: WarpMesh, _ u: Float, _ v: Float) -> Float {
        let mw = mesh.size.x, mh = mesh.size.y
        let x = min(max(u * Float(mw + 1), 0), Float(mw - 1)), y = min(max(v * Float(mh + 1), 0), Float(mh - 1))
        let ix = Int(x), iy = Int(y), fx = x - Float(ix), fy = y - Float(iy)
        let a = { (c: Int, r: Int) in mesh.alphas[r * (mw + 1) + c] }
        return a(ix, iy) * (1 - fx) * (1 - fy) + a(ix + 1, iy) * fx * (1 - fy) + a(ix, iy + 1) * (1 - fx) * fy + a(ix + 1, iy + 1) * fx * fy
    }
}
