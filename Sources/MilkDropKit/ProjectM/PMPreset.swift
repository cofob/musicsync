#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// The time and the picture that a preset draws in.
struct PMContext {
    var size = SIMD2<Int>(1, 1), mesh = SIMD2<Int>(48, 36)
    var time: Float = 0, progress: Float = 0, fps: Float = 60
    /// Frames of all presets before this one.
    var frame = 0

    /// The shorter side over the longer one, and 1.
    var aspect: SIMD2<Float> {
        let (w, h) = (Float(size.x), Float(size.y))
        return SIMD2(size.y > size.x ? w / h : 1, size.x > size.y ? h / w : 1)
    }
    var inverseAspect: SIMD2<Float> { 1 / aspect }
}

/// Everything that the GPU needs for one frame of one preset.
struct PMFrame {
    /// How the picture moves, `PMPreset.meshStride` numbers for each corner of the mesh.
    var mesh: [Float] = []
    var wraps = true, aspect = SIMD4<Float>(1, 1, 1, 1)
    var warpTime: Float = 0, warpScale: Float = 1, warpFactors = SIMD4<Float>(), decay: Float = 1
    /// The starts of the motion vectors, two numbers each.
    var vectors: [Float] = [], vectorColor = SIMD4<Float>(), vectorLength: Float = 0, vectorMinimum: Float = 0
    var blurScale = SIMD3<Float>(), blurBias = SIMD3<Float>(), blurEdge: Float = 0
    var geometry = PMBatch(), composite = PMBatch()
    /// The numbers of the shaders of the preset, and the mesh of its composite. Empty without them.
    var warpValues: [Float] = [], compValues: [Float] = [], grid: [Float] = []
}

/// A preset with the variables, the code and the numbers that projectM gives it.
final class PMPreset {
    static let meshStride = 14
    typealias Place = UnsafeMutablePointer<Double>

    let file: PMFile
    private let warpValues: PMShaderValues?, compValues: PMShaderValues?
    private let shaderRandom: () -> Float
    private let globals: PMGlobals
    private let frame: PMScope, pixel: PMScope
    private let start: [(place: Place, value: Double)]
    private var frameCode: PMCode?, pixelCode: PMCode?
    private var q = [Double](repeating: 0, count: 32), qNow = [Double](repeating: 0, count: 32)
    private var waves: [Wave] = [], shapes: [Shape] = []
    private var wave: PMBasicWave
    private let named: Named, inPixel: InPixel
    private let warpSpeed: Float, warpScale: Float, waveScale: Float

    /// Places of variables that are read or set in each frame.
    private struct Named {
        let places: [String: Place]
        let q: [Place]
        func number(_ name: String) -> Double { places[name]!.pointee }
        func float(_ name: String) -> Float { Float(number(name)) }
        func set(_ name: String, _ value: Double) { places[name]!.pointee = value }
        init(_ scope: PMScope, _ names: [String]) {
            places = Dictionary(uniqueKeysWithValues: names.map { ($0, scope.variable($0)) })
            q = scope.variables("q", 32)
        }
    }

    private struct InPixel {
        let x: Place, y: Place, radius: Place, angle: Place
        /// zoom … sy, in the order of the mesh.
        let motion: [Place]
        let q: [Place]
    }

    private static let sound = ["bass", "mid", "treb", "bass_att", "mid_att", "treb_att"], clock = ["time", "fps", "frame", "progress"]
    private static let canvas = ["meshx", "meshy", "pixelsx", "pixelsy", "aspectx", "aspecty"]
    private static let motion = ["zoom", "zoomexp", "rot", "warp", "cx", "cy", "dx", "dy", "sx", "sy"]

    /// Throws when any code of the preset has an error, as projectM then does not show it.
    init(_ prepared: PMPrepared, random: @escaping () -> Double, shaderRandom: @escaping () -> Float, budget: EELBudget, context: PMContext, audio: PMAudio) throws {
        let file = prepared.file
        self.file = file
        self.shaderRandom = shaderRandom
        let warpNumbers = prepared.hasWarpNumbers ? PMShaderValues(shaderRandom) : nil
        warpValues = prepared.hasWarp ? warpNumbers : nil
        if prepared.hasComp {
            for _ in 0..<prepared.drawsBefore { _ = PMShaderValues(shaderRandom) }
            compValues = PMShaderValues(shaderRandom)
        } else {
            compValues = nil
        }
        globals = PMGlobals(budget: budget, random: random)
        frame = PMScope(globals, budget: budget)
        pixel = PMScope(globals, budget: budget)
        warpSpeed = file.number("fWarpAnimSpeed", 1)
        warpScale = file.number("fWarpScale", 1)
        waveScale = file.number("fWaveScale", 1)
        wave = PMBasicWave(.init(mode: file.whole("nWaveMode", 0), isAdditive: file.flag("bAdditiveWaves", false), hasDots: file.flag("bWaveDots", false),
                                 isThick: file.flag("bWaveThick", false), scale: waveScale, smoothing: file.number("fWaveSmoothing", 0.75),
                                 followsVolume: file.flag("bModWaveAlphaByVolume", false), quiet: file.number("fModWaveAlphaStart", 0.75),
                                 loud: file.number("fModWaveAlphaEnd", 0.95)))
        let values = Self.startValues(file)
        let scope = frame
        start = values.map { (scope.variable($0), $1) }
        named = Named(frame, values.map(\.0) + Self.sound + Self.clock + Self.canvas)
        inPixel = InPixel(x: pixel.variable("x"), y: pixel.variable("y"), radius: pixel.variable("rad"), angle: pixel.variable("ang"),
                          motion: Self.motion.map(pixel.variable), q: pixel.variables("q", 32))

        load(context, audio)
        let initCode = file.code("per_frame_init_")
        if !initCode.isEmpty {
            try PMCode.compile(initCode, in: frame)?.run()
            q = named.q.map(\.pointee)
            qNow = q
        }
        frameCode = try PMCode.compile(file.code("per_frame_"), in: frame)
        pixelCode = try PMCode.compile(file.code("per_pixel_"), in: pixel)
        waves = try (0..<4).map { try Wave(file, $0, globals, budget, waveScale: waveScale, named.q.map(\.pointee), context, audio) }
        shapes = try (0..<4).map { try Shape(file, $0, globals, budget, qNow, context, audio) }
    }

    /// What each frame starts from, by the names of the variables.
    private static func startValues(_ file: PMFile) -> [(String, Double)] {
        let numbers: [(String, String, Float)] = [
            ("zoom", "zoom", 1), ("zoomexp", "fZoomExponent", 1), ("rot", "rot", 0), ("warp", "warp", 1), ("cx", "cx", 0.5), ("cy", "cy", 0.5),
            ("dx", "dx", 0), ("dy", "dy", 0), ("sx", "sx", 1), ("sy", "sy", 1), ("decay", "fDecay", 0.98), ("wave_a", "fWaveAlpha", 0.8),
            ("wave_r", "wave_r", 1), ("wave_g", "wave_g", 1), ("wave_b", "wave_b", 1), ("wave_x", "wave_x", 0.5), ("wave_y", "wave_y", 0.5),
            ("wave_mystery", "fWaveParam", 0), ("ob_size", "ob_size", 0.01), ("ob_r", "ob_r", 0), ("ob_g", "ob_g", 0), ("ob_b", "ob_b", 0),
            ("ob_a", "ob_a", 0), ("ib_size", "ib_size", 0.01), ("ib_r", "ib_r", 0.25), ("ib_g", "ib_g", 0.25), ("ib_b", "ib_b", 0.25),
            ("ib_a", "ib_a", 0), ("mv_x", "nMotionVectorsX", 12), ("mv_y", "nMotionVectorsY", 9), ("mv_dx", "mv_dx", 0), ("mv_dy", "mv_dy", 0),
            ("mv_l", "mv_l", 0.9), ("mv_r", "mv_r", 1), ("mv_g", "mv_g", 1), ("mv_b", "mv_b", 1), ("mv_a", "mv_a", file.flag("bMotionVectorsOn", false) ? 1 : 0),
            ("echo_zoom", "fVideoEchoZoom", 2), ("echo_alpha", "fVideoEchoAlpha", 0), ("gamma", "fGammaAdj", 2),
            ("blur1_min", "b1n", 0), ("blur2_min", "b2n", 0), ("blur3_min", "b3n", 0), ("blur1_max", "b1x", 1), ("blur2_max", "b2x", 1),
            ("blur3_max", "b3x", 1), ("blur1_edge_darken", "b1ed", 0.25),
        ]
        let flags: [(String, String, Bool)] = [
            ("wave_usedots", "bWaveDots", false), ("wave_thick", "bWaveThick", false), ("wave_additive", "bAdditiveWaves", false),
            ("wave_brighten", "bMaximizeWaveColor", true), ("darken_center", "bDarkenCenter", false), ("wrap", "bTexWrap", true),
            ("invert", "bInvert", false), ("brighten", "bBrighten", false), ("darken", "bDarken", false), ("solarize", "bSolarize", false),
        ]
        return numbers.map { ($0, Double(file.number($1, $2))) } + flags.map { ($0, file.flag($1, $2) ? 1 : 0) }
            + [("wave_mode", Double(file.whole("nWaveMode", 0))), ("echo_orient", Double(file.whole("nVideoEchoOrientation", 0)))]
    }

    fileprivate static func loadClock(_ context: PMContext, _ audio: PMAudio) -> [Double] {
        [Double(context.time), Double(context.fps), Double(context.frame), Double(context.progress), Double(audio.bass), Double(audio.mid),
         Double(audio.treb), Double(audio.bassAtt), Double(audio.midAtt), Double(audio.trebAtt)]
    }

    fileprivate static let clockNames = clock + sound

    private func load(_ context: PMContext, _ audio: PMAudio) {
        for (place, value) in start { place.pointee = value }
        for (name, value) in zip(Self.clockNames, Self.loadClock(context, audio)) { named.set(name, value) }
        for (place, value) in zip(named.q, q) { place.pointee = value }
        let size = [context.mesh.x, context.mesh.y, context.size.x, context.size.y].map(Double.init)
        let aspect = context.aspect, inverse = context.inverseAspect
        for (name, value) in zip(Self.canvas, size + [Double(inverse.x), Double(inverse.y)]) { named.set(name, value) }
        for (name, value) in zip(Self.clockNames, Self.loadClock(context, audio)) { pixel.variable(name).pointee = value }
        for (name, value) in zip(Self.canvas, size + [Double(aspect.x), Double(aspect.y)]) { pixel.variable(name).pointee = value }
    }

    // MARK: Frame

    /// `hue`: four colors for the corners of the composite.
    func step(_ context: PMContext, _ audio: PMAudio, hue: [SIMD3<Float>]) -> PMFrame {
        load(context, audio)
        frameCode?.run()
        for i in 0..<32 {
            qNow[i] = named.q[i].pointee
            inPixel.q[i].pointee = qNow[i]
        }
        var out = PMFrame()
        vectors(context, &out)
        warp(context, &out)
        (out.blurScale, out.blurBias) = blurs()
        out.blurEdge = named.float("blur1_edge_darken")
        for (values, path) in [(warpValues, \PMFrame.warpValues), (compValues, \.compValues)] {
            guard let values else { continue }
            out[keyPath: path] = values.frame(context, audio, q: qNow, blurs: blurRanges, shaderRandom)
        }
        let size = SIMD2(Float(context.size.x), Float(context.size.y))
        for shape in shapes { shape.draw(qNow, context, audio, into: &out.geometry) }
        for wave in waves { wave.draw(named.q, Self.clockNames.map { named.places[$0]!.pointee }, context, audio, into: &out.geometry) }
        wave.draw(.init(x: named.float("wave_x"), y: named.float("wave_y"), mystery: named.float("wave_mystery"),
                        color: SIMD3(named.float("wave_r"), named.float("wave_g"), named.float("wave_b")), alpha: named.float("wave_a"),
                        isBright: named.number("wave_brighten") > 0), audio: audio, time: context.time, size: context.size, into: &out.geometry)
        if named.number("darken_center") > 0 { darken(context.aspect.y, &out.geometry) }
        borders(&out.geometry)
        if compValues != nil { out.grid = PMGrid.vertices(context, hue) } else { out.composite = composite(size, context, hue) }
        return out
    }

    private func warp(_ context: PMContext, _ out: inout PMFrame) {
        let (w, h) = (context.mesh.x, context.mesh.y), aspect = context.aspect, inverse = context.inverseAspect
        let common = Self.motion.map { named.number($0) }, floats = common.map(Float.init), variables = inPixel
        out.mesh = [Float](unsafeUninitializedCapacity: (w + 1) * (h + 1) * Self.meshStride) { mesh, count in
            for row in 0...h {
                for column in 0...w {
                    let x = Float(column) / Float(w) * 2 - 1, y = Float(row) / Float(h) * 2 - 1
                    let radius = hypotf(x * aspect.x, y * aspect.y)
                    let angle = row == h / 2 && column == w / 2 ? 0 : atan2f(y * aspect.y, x * aspect.x)
                    (mesh[count], mesh[count + 1], mesh[count + 2], mesh[count + 3]) = (x, y, radius, angle)
                    if let pixelCode {
                        variables.x.pointee = Double(x * 0.5 * aspect.x + 0.5)
                        variables.y.pointee = Double(y * 0.5 * aspect.y + 0.5)
                        variables.radius.pointee = Double(radius)
                        variables.angle.pointee = Double(-angle)
                        for i in 0..<10 { variables.motion[i].pointee = common[i] }
                        pixelCode.run()
                        for i in 0..<10 { mesh[count + 4 + i] = Float(variables.motion[i].pointee) }
                    } else {
                        for i in 0..<10 { mesh[count + 4 + i] = floats[i] }
                    }
                    count += Self.meshStride
                }
            }
        }
        out.wraps = named.number("wrap") > Double(0.0001 as Float)
        out.aspect = SIMD4(aspect.x, aspect.y, inverse.x, inverse.y)
        let time = context.time * warpSpeed
        out.warpTime = time
        out.warpScale = 1 / warpScale
        out.warpFactors = SIMD4(11.68 + 4 * cosf(time * 1.413 + 10), 8.77 + 3 * cosf(time * 1.113 + 7),
                                10.54 + 3 * cosf(time * 1.233 + 3), 11.49 + 4 * cosf(time * 0.933 + 5))
        let decay = named.float("decay")
        out.decay = 1 < decay ? 1 : decay
    }

    private func vectors(_ context: PMContext, _ out: inout PMFrame) {
        let alpha = named.number("mv_a")
        if alpha < Double(0.0001 as Float) { return }
        /// The number of the vectors, and the share of one that is missing.
        func grid(_ name: String, most: Int) -> (count: Int, rest: Float) {
            let count = Int(PMCode.int32(named.number(name)))
            if count > most { return (most, 0) }
            var rest = named.float(name) - Float(count)
            if rest < 0 { rest = 0 }
            if rest > 1 { rest = 1 }
            return (count, rest)
        }
        let columns = grid("mv_x", most: 64), rows = grid("mv_y", most: 48)
        guard columns.count > 0, rows.count > 0 else { return }
        let dx = named.float("mv_dx"), dy = named.float("mv_dy")
        func isInside(_ x: Float) -> Bool { x > 0.0001 && x < 0.9999 }
        let xs = (0..<columns.count).map { (Float($0) + 0.25) / (Float(columns.count) + columns.rest + 0.25 - 1) + dx }.filter(isInside)
        let ys = (0..<rows.count).map { (Float($0) + 0.25) / (Float(rows.count) + rows.rest + 0.25 - 1) - dy }.filter(isInside)
        out.vectors.reserveCapacity(xs.count * ys.count * 4)
        for y in ys { for x in xs { out.vectors += [x, y, x, y] } }
        let w = 1.25 / Float(context.size.x), h = 1.25 / Float(context.size.y)
        out.vectorMinimum = (w * w + h * h).squareRoot()
        out.vectorLength = named.float("mv_l")
        out.vectorColor = SIMD4(named.float("mv_r"), named.float("mv_g"), named.float("mv_b"), Float(alpha))
    }

    /// The ranges of the three blur levels. A range that is too small becomes empty, where MilkDrop makes it 0.1 wide.
    private(set) var blurRanges = (low: SIMD3<Float>(), high: SIMD3<Float>(1, 1, 1))

    private func blurs() -> (SIMD3<Float>, SIMD3<Float>) {
        var low = SIMD3(named.float("blur1_min"), named.float("blur2_min"), named.float("blur3_min"))
        var high = SIMD3(named.float("blur1_max"), named.float("blur2_max"), named.float("blur3_max"))
        let least: Float = 0.1
        for i in 0..<3 {
            if i > 0 {
                high[i] = high[i] < high[i - 1] ? high[i] : high[i - 1]
                low[i] = low[i - 1] < low[i] ? low[i] : low[i - 1]
            }
            if high[i] - low[i] < least {
                let middle = (low[i] + high[i]) * 0.5
                low[i] = middle - least * 0.5
                high[i] = middle - least * 0.5
            }
        }
        blurRanges = (low, high)
        var scale = SIMD3<Float>(), bias = scale
        scale.x = 1 / (high.x - low.x)
        bias.x = -low.x * scale.x
        for i in 1..<3 {
            let from = (low[i] - low[i - 1]) / (high[i - 1] - low[i - 1]), to = (high[i] - low[i - 1]) / (high[i - 1] - low[i - 1])
            scale[i] = 1 / (to - from)
            bias[i] = -from * scale[i]
        }
        return (scale, bias)
    }

    private func darken(_ aspect: Float, _ batch: inout PMBatch) {
        let half: Float = 0.05, clear = SIMD4<Float>(0, 0, 0, 0)
        let points: [(Float, Float)] = [(0 - half * aspect, 0), (0, 0 - half), (0 + half * aspect, 0), (0, 0 + half), (0 - half * aspect, 0)]
        batch.add(.fan, [PMVertex(color: SIMD4(0, 0, 0, 3 / 32))] + points.map { PMVertex(x: $0.0, y: -$0.1, color: clear) })
    }

    private func borders(_ batch: inout PMBatch) {
        let outer = named.float("ob_size"), inner = named.float("ib_size")
        for (name, inside, outside) in [("ob", 1 - outer, 1 as Float), ("ib", 1 - outer - inner, 1 - outer)] {
            let color = SIMD4(named.float(name + "_r"), named.float(name + "_g"), named.float(name + "_b"), named.float(name + "_a"))
            guard color.w > 0.001 else { continue }
            var corners = [SIMD2(inside, inside), SIMD2(outside, outside), SIMD2(outside, -outside), SIMD2(inside, -inside)]
            for _ in 0..<4 {
                batch.add(.fan, corners.map { PMVertex(x: $0.x, y: -$0.y, color: color) })
                corners = corners.map { SIMD2(-$0.y, $0.x) }
            }
        }
    }

    // MARK: Composite without a shader

    /// Its numbers come from the file: projectM ignores what the code of the preset sets.
    private func composite(_ size: SIMD2<Float>, _ context: PMContext, _ hue: [SIMD3<Float>]) -> PMBatch {
        var batch = PMBatch()
        let gamma = file.number("fGammaAdj", 2), echo = file.number("fVideoEchoAlpha", 0), zoom = file.number("fVideoEchoZoom", 2)
        let orientation = file.whole("nVideoEchoOrientation", 0) % 4
        let shape = size.x / (size.y * context.inverseAspect.y), one = 1 + 1 / size
        let wide = SIMD2(one.x * (shape > 1 ? 1 : 1 / shape), one.y * (shape > 1 ? shape : 1))
        let places = [SIMD2(-wide.x, wide.y), wide, SIMD2(-wide.x, -wide.y), SIMD2(wide.x, -wide.y)]
        func pass(_ low: Float, _ high: Float, flipX: Bool = false, flipY: Bool = false, _ brightness: [Float], _ blend: PMBatch.Blend) {
            let corners = (0..<4).map { i -> PMVertex in
                let u = i % 2 == 0 ? low : high, v = i < 2 ? low : high
                var color = hue[i]
                // The order of the products of projectM: gamma * mix * shade.
                let factor = brightness.dropFirst().reduce(brightness[0], *)
                color = SIMD3(factor * color.x, factor * color.y, factor * color.z)
                return PMVertex(x: places[i].x, y: -places[i].y, u: flipX ? 1 - u : u, v: flipY ? 1 - v : v, color: SIMD4(color, 1))
            }
            batch.add(.strip, corners, blend, texture: PMBatch.picture)
        }
        let steps = PMCode.int32(Double(gamma - 0.0001))
        if echo > 0.001 {
            for (zoom, isEcho, mix) in [(1, false, 1 - echo), (zoom, true, echo)] {
                let low = 0.5 - 0.5 / zoom, high = 0.5 + 0.5 / zoom, flips = (isEcho && orientation % 2 == 1, isEcho && orientation >= 2)
                pass(low, high, flipX: flips.0, flipY: flips.1, [mix], isEcho ? .sum : .replace)
                guard gamma > 0.001, steps > 0 else { continue }
                for i in 0..<min(steps, 1000) {
                    pass(low, high, flipX: flips.0, flipY: flips.1, [i == steps - 1 ? gamma - Float(steps) : 1, mix], .sum)
                }
            }
        } else if steps >= 0 {
            for i in 0...min(steps, 1000) { pass(0, 1, [i == steps ? gamma - Float(i) : 1], i == 0 ? .replace : .sum) }
        }
        let white = [SIMD2(-one.x, one.y), one, SIMD2(-one.x, -one.y), SIMD2(one.x, -one.y)].map { PMVertex(x: $0.x, y: -$0.y) }
        let filters: [(String, [PMBatch.Blend])] = [("bBrighten", [.inverse, .square, .inverse]), ("bDarken", [.square]), ("bSolarize", [.darkInverse, .double]), ("bInvert", [.inverse])]
        for (key, blends) in filters where file.flag(key, false) { for blend in blends { batch.add(.strip, white, blend) } }
        return batch
    }
}

// MARK: Waves and shapes with code

extension PMPreset {
    /// The values of the clock and the music, q and t of a code context.
    fileprivate struct Common {
        let clock: [Place], q: [Place], t: [Place]
        init(_ scope: PMScope) {
            clock = PMPreset.clockNames.map(scope.variable)
            q = scope.variables("q", 32)
            t = scope.variables("t", 8)
        }
        func load(_ clock: [Double], _ q: [Double], _ t: [Double]) {
            for i in clock.indices { self.clock[i].pointee = clock[i] }
            for i in 0..<32 { self.q[i].pointee = q[i] }
            for i in 0..<8 { self.t[i].pointee = t[i] }
        }
    }

    fileprivate final class Wave {
        private let isOn: Bool, count: Int, separation: Int, isSpectrum: Bool, hasDots: Bool, isThick: Bool, isAdditive: Bool
        private let scale: Float, smoothing: Float, color: [Double]
        private let frame: PMScope, point: PMScope
        private let inFrame: Common, inPoint: Common
        private let frameColor: [Place], samples: Place, pointColor: [Place], x: Place, y: Place, sample: Place, value1: Place, value2: Place
        private var t = [Double](repeating: 0, count: 8)
        private let frameCode: PMCode?, pointCode: PMCode?

        init(_ file: PMFile, _ n: Int, _ globals: PMGlobals, _ budget: EELBudget, waveScale: Float, _ q: [Double], _ context: PMContext, _ audio: PMAudio) throws {
            let key = "wavecode_\(n)_"
            isOn = file.whole(key + "enabled", 0) != 0
            count = file.whole(key + "samples", 512)
            separation = file.whole(key + "sep", 0)
            isSpectrum = file.flag(key + "bSpectrum", false)
            hasDots = file.flag(key + "bUseDots", false)
            isThick = file.flag(key + "bDrawThick", false)
            isAdditive = file.flag(key + "bAdditive", false)
            scale = file.number(key + "scaling", 1) * waveScale * (isSpectrum ? 0.15 : 0.004)
            smoothing = file.number(key + "smoothing", 0.5)
            color = ["r", "g", "b", "a"].map { Double(file.number(key + $0, 1)) }
            frame = PMScope(globals, budget: budget)
            point = PMScope(globals, budget: budget)
            inFrame = Common(frame)
            inPoint = Common(point)
            frameColor = ["r", "g", "b", "a"].map(frame.variable)
            samples = frame.variable("samples")
            pointColor = ["r", "g", "b", "a"].map(point.variable)
            (x, y, sample) = (point.variable("x"), point.variable("y"), point.variable("sample"))
            (value1, value2) = (point.variable("value1"), point.variable("value2"))
            let code = "wave_\(n)_"
            inFrame.load(PMPreset.loadClock(context, audio), q, t)
            for i in 0..<4 { frameColor[i].pointee = color[i] }
            samples.pointee = Double(count)
            try PMCode.compile(file.code(code + "init"), in: frame)?.run()
            t = inFrame.t.map(\.pointee)
            frameCode = try PMCode.compile(file.code(code + "per_frame"), in: frame)
            pointCode = try PMCode.compile(file.code(code + "per_point"), in: point)
        }

        /// `q` and `clock` of the preset's own code, which can have set them.
        func draw(_ q: [Place], _ clock: [Double], _ context: PMContext, _ audio: PMAudio, into batch: inout PMBatch) {
            guard isOn else { return }
            inFrame.load(PMPreset.loadClock(context, audio), q.map(\.pointee), t)
            for i in 0..<4 { frameColor[i].pointee = color[i] }
            samples.pointee = Double(count)
            for i in clock.indices { inPoint.clock[i].pointee = clock[i] }
            frameCode?.run()
            for i in 0..<32 { inPoint.q[i].pointee = inFrame.q[i].pointee }
            for i in 0..<8 { inPoint.t[i].pointee = inFrame.t[i].pointee }
            let count = min(512, max(0, Int(PMCode.int32(samples.pointee))))
            guard count >= 2 else { return }
            let left = smoothed(isSpectrum ? audio.spectrumLeft : audio.waveLeft, count), right = smoothed(isSpectrum ? audio.spectrumRight : audio.waveRight, count)
            let inverse = context.inverseAspect, part = 1 / Float(count - 1)
            let points = (0..<count).map { i -> PMVertex in
                sample.pointee = Double(Float(i) * part)
                value1.pointee = Double(left[i])
                value2.pointee = Double(right[i])
                x.pointee = Double(0.5 + left[i])
                y.pointee = Double(0.5 + right[i])
                for k in 0..<4 { pointColor[k].pointee = frameColor[k].pointee }
                pointCode?.run()
                let color = pointColor.map { PMBatch.channel($0.pointee) }
                return PMVertex(x: Float((x.pointee * 2 - 1) * Double(inverse.x)), y: Float((y.pointee * -2 + 1) * Double(inverse.y)),
                                color: SIMD4(color[0], color[1], color[2], color[3]))
            }
            // Both steps have the width of the picture, not its height.
            let step = 1 / Float(context.size.x)
            var lines = PMBatch()
            lines.add(hasDots ? .points : .lineStrip, PMBatch.smoothed(points), isAdditive ? .add : .mix, thick: isThick && !hasDots,
                      step: SIMD2(step, step), pointSize: isThick ? 2 : 1)
            batch.append(lines, flipped: true)
        }

        private func smoothed(_ input: [Float], _ count: Int) -> [Float] {
            var step: Float = 1
            if isSpectrum { step = Float(input.count - min(count - 1, max(0, separation))) / Float(count) } else if count > input.count {
                step = Float(input.count) / Float(count)
            }
            let old = powf(smoothing * 0.98, 0.5), new = 1 - old
            var result = [Float](repeating: 0, count: count)
            result[0] = input[0]
            for i in 1..<count { result[i] = input[Int(Float(i) * step)] * new + result[i - 1] * old }
            for i in stride(from: count - 2, through: 0, by: -1) { result[i] = result[i] * new + result[i + 1] * old }
            return result.map { $0 * scale }
        }
    }

    fileprivate final class Shape {
        private static let names = ["x", "y", "rad", "ang", "tex_ang", "tex_zoom", "sides", "textured", "instance", "num_inst", "additive", "thick", "r", "g",
                                    "b", "a", "r2", "g2", "b2", "a2", "border_r", "border_g", "border_b", "border_a"]
        private let isOn: Bool, instances: Int, isThick: Bool
        private let scope: PMScope, common: Common
        private let places: [Place], values: [Double]
        private var t = [Double](repeating: 0, count: 8)
        private let code: PMCode?

        init(_ file: PMFile, _ n: Int, _ globals: PMGlobals, _ budget: EELBudget, _ q: [Double], _ context: PMContext, _ audio: PMAudio) throws {
            let key = "shapecode_\(n)_"
            isOn = file.flag(key + "enabled", false)
            instances = file.whole(key + "num_inst", 1)
            isThick = file.flag(key + "thickOutline", false)
            let missing: [String: Float] = ["x": 0.5, "y": 0.5, "rad": 0.1, "tex_zoom": 1, "r": 1, "a": 1, "g2": 1, "border_r": 1, "border_g": 1, "border_b": 1]
            let (count, thick) = (instances, isThick)
            values = Self.names.map { name in
                switch name {
                case "sides": Double(file.whole(key + name, 4))
                case "textured", "additive": file.flag(key + name, false) ? 1 : 0
                case "thick": thick ? 1 : 0
                case "num_inst": Double(count)
                case "instance": 0
                default: Double(file.number(key + name, missing[name] ?? 0))
                }
            }
            scope = PMScope(globals, budget: budget)
            common = Common(scope)
            places = Self.names.map(scope.variable)
            common.load(PMPreset.loadClock(context, audio), q, t)
            for i in values.indices { places[i].pointee = values[i] }
            try PMCode.compile(file.code("shape_\(n)_init"), in: scope)?.run()
            t = common.t.map(\.pointee)
            code = try PMCode.compile(file.code("shape_\(n)_per_frame"), in: scope)
        }

        func draw(_ q: [Double], _ context: PMContext, _ audio: PMAudio, into batch: inout PMBatch) {
            guard isOn, instances > 0 else { return }
            let clock = PMPreset.loadClock(context, audio), aspect = context.aspect.y, pi: Float = 3.141592653589793
            let step = 1 / SIMD2(Float(context.size.x), Float(context.size.y))
            var shapes = PMBatch()
            for instance in 0..<instances {
                common.load(clock, q, t)
                for i in values.indices { places[i].pointee = values[i] }
                places[8].pointee = Double(instance)
                code?.run()
                func value(_ i: Int) -> Double { places[i].pointee }
                func color(_ i: Int) -> SIMD4<Float> {
                    SIMD4(PMBatch.channel(value(i)), PMBatch.channel(value(i + 1)), PMBatch.channel(value(i + 2)), PMBatch.channel(value(i + 3)))
                }
                let sides = min(100, max(3, Int(PMCode.int32(value(6))))), radius = Float(value(2)), angle = Float(value(3)), textured = PMCode.int32(value(7)) != 0
                let center = PMVertex(x: Float(value(0) * 2 - 1), y: Float(value(1) * -2 + 1), u: 0.5, v: 0.5, color: color(12)), edge = color(16)
                let textureAngle = Float(value(4)), zoom = Float(value(5))
                var corners = (0..<sides).map { i -> PMVertex in
                    let way = Float(i) / Float(sides) * pi * 2, turned = way + angle + pi * 0.25
                    var corner = PMVertex(x: center.x + radius * cosf(turned) * aspect, y: center.y + radius * sinf(turned), color: edge)
                    if textured {
                        let turned = way + textureAngle + pi * 0.25
                        corner.u = 0.5 + 0.5 * cosf(turned) / zoom * aspect
                        corner.v = 1 - (0.5 - 0.5 * sinf(turned) / zoom)
                    }
                    return corner
                }
                shapes.add(.fan, [center] + corners + [corners[0]], PMCode.int32(value(10)) != 0 ? .add : .mix, texture: textured ? PMBatch.picture : PMBatch.plain)
                guard value(23) > Double(0.0001 as Float) else { continue }
                let border = SIMD4(Float(value(20)), Float(value(21)), Float(value(22)), Float(value(23)))
                for i in corners.indices { corners[i].color = border }
                shapes.add(.lineLoop, corners, PMCode.int32(value(10)) != 0 ? .add : .mix, thick: isThick, step: step)
            }
            batch.append(shapes, flipped: true)
        }
    }
}

extension PMBatch {
    /// `flipped`: y grows downward in `other`.
    mutating func append(_ other: PMBatch, flipped: Bool) {
        draws += other.draws.map { draw in
            var draw = draw
            draw.first += vertices.count
            return draw
        }
        vertices += flipped ? other.vertices.map { vertex in
            var vertex = vertex
            vertex.y = -vertex.y
            return vertex
        } : other.vertices
    }
}
