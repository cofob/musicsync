#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// Numbers as JavaScript has them.
enum BCMath {
    static func least(_ x: Double, _ y: Double) -> Double { x.isNaN || y.isNaN ? .nan : min(x, y) }
    static func most(_ x: Double, _ y: Double) -> Double { x.isNaN || y.isNaN ? .nan : max(x, y) }
    static func clamp(_ x: Double, _ low: Double, _ high: Double) -> Double { least(high, most(low, x)) }
    /// A power of 1 with an endless exponent is not a number, unlike in C.
    static func power(_ x: Double, _ y: Double) -> Double { y.isNaN || abs(x) == 1 && y.isInfinite ? .nan : ExactMath.power(x, y) }
    static func sine(_ x: Double) -> Double { x.isFinite ? ExactMath.sine(x) : .nan }
    static func cosine(_ x: Double) -> Double { x.isFinite ? ExactMath.cosine(x) : .nan }
    /// The places of a mesh from -1 to 1.
    static func place(_ i: Int, of count: Int) -> Double { Double(i) * (2 / Double(count)) - 1 }
}

/// What butterchurn's code gets from outside in a frame.
struct BCContext {
    static let mesh = SIMD2(48, 36)
    var size = SIMD2(1024, 768)
    var time = 0.0, fps = 60.0, frame = 0

    /// 1 for the longer side.
    var aspect: SIMD2<Double> {
        let x = Double(size.x), y = Double(size.y)
        return SIMD2(y > x ? x / y : 1, x > y ? y / x : 1)
    }

    func values(_ audio: BCAudio) -> [String: Double] {
        ["frame": Double(frame), "time": time, "fps": fps, "bass": Double(audio.now[0]), "mid": Double(audio.now[1]), "treb": Double(audio.now[2]),
         "bass_att": Double(audio.slow[0]), "mid_att": Double(audio.slow[1]), "treb_att": Double(audio.slow[2]), "meshx": Double(Self.mesh.x),
         "meshy": Double(Self.mesh.y), "aspectx": 1 / aspect.x, "aspecty": 1 / aspect.y, "pixelsx": Double(size.x), "pixelsy": Double(size.y)]
    }
}

/// The code of a preset, or of one of its waves or shapes, and the variables that its blocks share.
final class BCScope {
    // Not in one declaration: Swift 6 then uses the first closure for all three.
    static let qs = (1...32).map { "q\($0)" }
    static let registers = (0..<100).map { ($0 < 10 ? "reg0" : "reg") + String($0) }
    static let ts = (1...8).map { "t\($0)" }

    private let names: BCNames
    let start: BCCode?, frame: BCCode?, point: BCCode?
    /// The places of the numbers that come from outside: q1…q32, reg00…reg99, t1…t8.
    let q: [Int], register: [Int], t: [Int]
    private let zeros: [Int], base: [(slot: Int, value: Double)], given: [(name: String, slot: Int)]
    private(set) var state: BCState
    private let random: () -> Double

    enum Kind { case preset, wave, shape }

    init(_ part: BCFile.Part, _ kind: Kind, isOld: Bool, globals: BCMemory, budget: EELBudget, random: @escaping () -> Double) {
        let names = BCNames()
        (self.names, self.random) = (names, random)
        q = Self.qs.map(names.slot)
        register = Self.registers.map(names.slot)
        t = Self.ts.map(names.slot)
        base = part.values.map { (names.slot($0.key), $0.value) }
        given = BCKeys.always.map { ($0, names.slot($0)) }
        /// MilkDrop leaves out a block with an error. The converter of butterchurn refuses the whole preset.
        func code(_ text: String) -> BCCode? {
            (try? BCCode(BCFile.code(text), isOld: isOld, names: names)).flatMap { $0.isEmpty ? nil : $0 }
        }
        (start, frame, point) = (code(part.start), code(part.frame), code(part.point))
        let functions = BCCompiler.functions.keys
        func unknown(_ code: BCCode?, _ known: Set<String>) -> Set<String> {
            (code?.used ?? []).subtracting(known).subtracting(BCKeys.always).subtracting(functions)
        }
        var new: Set<String>
        switch kind {
        case .preset: new = unknown(frame, BCKeys.inFrame).union(unknown(point, BCKeys.inPixel))
        case .wave: new = unknown(frame, BCKeys.inWave).union(unknown(point, BCKeys.inPoint)).subtracting(Self.registers)
        case .shape: new = unknown(frame, BCKeys.inShape).subtracting(Self.registers)
        }
        new.subtract(["megabuf", "gmegabuf"])
        zeros = new.map(names.slot)
        state = BCState(0, memory: BCMemory(budget: budget), globals: globals)
    }

    /// The place of a variable that butterchurn itself reads or sets. All of these are asked for before `begin`.
    func slot(_ name: String) -> Int { names.slot(name) }

    /// Before the first code of the preset.
    func begin() { state = BCState(names.count, memory: state.memory, globals: state.globals) }

    /// The numbers of the file and those from outside replace what the code has set. Everything else stays.
    func reset(_ values: [String: Double]) {
        for (slot, value) in base { state.values[slot] = value }
        for (name, slot) in given { if let value = values[name] { state.values[slot] = value } }
    }

    func setZeros() { for slot in zeros { state.values[slot] = 0 } }
    func run(_ code: BCCode?) { code?.run(&state, random: random) }
    func run(_ code: BCCode?, _ other: inout BCState) { code?.run(&other, random: random) }

    subscript(slot: Int) -> Double {
        get { state.values[slot] }
        set { state.values[slot] = newValue }
    }

    func numbers(_ slots: [Int]) -> [Double] { slots.map { state.values[$0] } }
    func set(_ slots: [Int], _ values: [Double]) { for (slot, value) in zip(slots, values) { state.values[slot] = value } }
    func keep(_ other: BCState) { state = other }
}

/// A preset that runs. The order of the steps, and what survives them, follow `presetEquationRunner.js`.
final class BCPreset {
    let main: BCScope, waves: [BCCustomWave?], shapes: [BCCustomShape?]
    /// Of the file.
    let waveMode: Double
    private let startNumbers: [Float], presetNumbers: [Float]
    private let firstQ: [Double]
    /// reg00…reg99 as the last frame left them. Waves and shapes read them but cannot change them.
    private var registers: [Double]
    private let random: () -> Double

    private struct Slots {
        let zoom, zoomexp, rot, warp, cx, cy, dx, dy, sx, sy, warpanimspeed, warpscale, x, y, rad, ang: Int
    }
    private let slots: Slots, restored: [Int]
    /// The angles of the corners of the mesh, which change only with the shape of the picture.
    private var angles: (aspect: SIMD2<Double>, values: [Double]) = (.zero, [])
    private let named: [String: Int]

    init(_ prepared: BCPrepared, context: BCContext, audio: BCAudio, budget: EELBudget, random: @escaping () -> Double) {
        let file = prepared.file, globals = BCMemory(budget: budget)
        self.random = random
        func four() -> [Float] { (0..<4).map { _ in Float(random()) } }
        waveMode = file.main.values["wave_mode"] ?? 0
        startNumbers = four()
        presetNumbers = four()
        let main = BCScope(file.main, .preset, isOld: file.isOld, globals: globals, budget: budget, random: random)
        self.main = main
        let s = main.slot
        slots = Slots(zoom: s("zoom"), zoomexp: s("zoomexp"), rot: s("rot"), warp: s("warp"), cx: s("cx"), cy: s("cy"), dx: s("dx"), dy: s("dy"),
                      sx: s("sx"), sy: s("sy"), warpanimspeed: s("warpanimspeed"), warpscale: s("warpscale"), x: s("x"), y: s("y"), rad: s("rad"), ang: s("ang"))
        restored = [slots.zoom, slots.zoomexp, slots.rot, slots.warp, slots.cx, slots.cy, slots.dx, slots.dy, slots.sx, slots.sy]
        named = Dictionary(uniqueKeysWithValues: BCKeys.always.union(BCKeys.preset.keys).map { ($0, main.slot($0)) })

        let values = context.values(audio)
        main.begin()
        main.reset(values)
        main.setZeros()
        main.run(main.start)
        firstQ = main.numbers(main.q)
        main.reset(values)
        main.run(main.frame)
        let q = main.numbers(main.q)
        var registers = main.numbers(main.register)
        let scale = file.main.values["wave_scale"] ?? 1
        func part<T>(_ parts: [BCFile.Part], _ kind: BCScope.Kind, _ make: (BCScope) -> T) -> [T?] {
            parts.map { part in
                guard part.isEnabled else { return nil }
                let scope = BCScope(part, kind, isOld: file.isOld, globals: globals, budget: budget, random: random)
                let result = make(scope)
                scope.begin()
                scope.reset(values)
                scope.set(scope.q, q)
                scope.set(scope.register, registers)
                scope.setZeros()
                scope.run(scope.start)
                registers = scope.numbers(scope.register)
                return result
            }
        }
        waves = part(file.waves, .wave) { BCCustomWave($0, scale: scale) }
        shapes = part(file.shapes, .shape) { BCCustomShape($0) }
        for wave in waves { wave?.begin() }
        for shape in shapes { shape?.begin() }
        self.registers = registers
    }

    subscript(name: String) -> Double { main[named[name]!] }

    /// The code of a frame. A preset that fades out does not get its registers back.
    private func run(_ values: [String: Double], fadesOut: Bool = false) {
        main.reset(values)
        main.set(main.q, firstQ)
        main.set(main.register, fadesOut ? registers.map { _ in .nan } : registers)
        main.run(main.frame)
    }

    /// The levels of the blur. A range under 0.1 loses its lower half.
    private static func levels(_ value: (String) -> Double) -> (low: [Double], high: [Double]) {
        var (low, high) = (["b1n", "b2n", "b3n"].map(value), ["b1x", "b2x", "b3x"].map(value))
        for i in 0..<3 {
            if i > 0 { (low[i], high[i]) = (BCMath.most(low[i - 1], low[i]), BCMath.least(high[i - 1], high[i])) }
            if high[i] - low[i] < 0.1 {
                let middle = 0.5 * (low[i] + high[i])
                (low[i], high[i]) = (middle - 0.05, middle - 0.05)
            }
        }
        return (low, high)
    }

    /// `change`: an old preset is on screen as well.
    func step(_ context: BCContext, _ audio: BCAudio, _ change: BCChange? = nil) -> BCFrame {
        let values = context.values(audio), old = change?.old
        run(values)
        var frame = BCFrame()
        let (places, vertex) = places(context)
        registers = main.register.map { vertex.values[$0] }
        var numbers: [String: Double] = [:], parts: [Float] = []
        frame.mesh.reserveCapacity(3 * places.count)
        if let change, let old {
            old.run(values, fadesOut: true)
            numbers = change.numbers(self)
            for ((new, old), part) in zip(zip(places, old.places(context).places), change.pattern.parts(change.progress)) {
                for axis in 0..<2 { frame.mesh.append(Float(Double(Float(new[axis])) * part + old[axis] * (1 - part))) }
                frame.mesh.append(Float(part))
                parts.append(Float(part))
            }
        } else {
            for place in places { frame.mesh += [Float(place.x), Float(place.y), 1] }
        }
        func value(_ name: String) -> Double { numbers[name] ?? self[name] }
        (frame.wraps, frame.ownWraps) = (value("wrap") != 0, self["wrap"] != 0)

        let (low, high) = Self.levels(value)
        for i in 0..<3 {
            let from = i == 0 ? 0 : (low[i] - low[i - 1]) / (high[i - 1] - low[i - 1]), to = i == 0 ? 1 : (high[i] - low[i - 1]) / (high[i - 1] - low[i - 1])
            let scale = i == 0 ? 1 / (high[0] - low[0]) : 1 / (to - from)
            frame.blurScale[i] = Float(scale)
            frame.blurBias[i] = Float(-(i == 0 ? low[0] : from) * scale)
        }
        (frame.blurEdge, frame.blurRest) = (Float(self["b1ed"]), Float(1 - self["b1ed"]))

        // Each shader gets new random numbers.
        func four() -> [Float] { (0..<4).map { _ in Float(random()) } }
        if let old { frame.old = BCFrame.Old(wraps: old["wrap"] != 0, warpValues: four() + old.shaderValues(context, low, high) { old[$0] }, hues: old.hues()) }
        frame.warpValues = four() + shaderValues(context, low, high, value)
        var batch = PMBatch()
        BCGeometry.motionVectors(["mv_a", "mv_x", "mv_y", "mv_dx", "mv_dy", "mv_l", "mv_r", "mv_g", "mv_b"].map(value), mesh: frame.mesh, size: context.size, into: &batch)
        let share = change?.progress ?? 1
        drawParts(values, registers, share, context, audio, into: &batch)
        old?.drawParts(values, nil, 1 - share, context, audio, into: &batch)
        BCGeometry.basicWave(value, audio: audio, context: context, old: change.map { ($0.old.waveMode, $0.share) }, into: &batch)
        if value("darken_center") != 0 { BCGeometry.darkenCenter(context.aspect.y, into: &batch) }
        BCGeometry.border(["ob_r", "ob_g", "ob_b", "ob_a"].map(value), size: value("ob_size"), inside: 0, into: &batch)
        BCGeometry.border(["ib_r", "ib_g", "ib_b", "ib_a"].map(value), size: value("ib_size"), inside: value("ob_size"), into: &batch)
        frame.geometry = batch
        frame.hues = hues(parts)
        if let old = frame.old { frame.old?.compValues = four() + old.warpValues[4...] }
        frame.compValues = four() + frame.warpValues[4...]
        return frame
    }

    /// The shapes and then the waves with code of their own. `registers`: nil for a preset that fades out.
    private func drawParts(_ values: [String: Double], _ registers: [Double]?, _ share: Double, _ context: BCContext, _ audio: BCAudio, into batch: inout PMBatch) {
        let q = main.numbers(main.q)
        for shape in shapes { shape?.draw(values, q: q, registers: registers, share: share, context: context, into: &batch) }
        for wave in waves { wave?.draw(values, q: q, registers: registers, share: share, context: context, audio: audio, into: &batch) }
    }

    /// Where the corners of the mesh read the last picture, and the variables after the last corner.
    private func places(_ context: BCContext) -> (places: [SIMD2<Double>], end: BCState) {
        let columns = BCContext.mesh.x, rows = BCContext.mesh.y, aspect = context.aspect
        let time = context.time * self["warpanimspeed"], scale = 1 / self["warpscale"]
        let f0 = 11.68 + 4 * BCMath.cosine(1.413 * time + 10), f1 = 8.77 + 3 * BCMath.cosine(1.113 * time + 7)
        let f2 = 10.54 + 3 * BCMath.cosine(1.233 * time + 3), f3 = 11.49 + 4 * BCMath.cosine(0.933 * time + 5)
        if main.point != nil, angles.aspect != aspect { angles = (aspect, Self.angles(aspect)) }
        // The variables go on from corner to corner.
        var vertex = main.state
        let frame = main.state.values
        var result: [SIMD2<Double>] = []
        result.reserveCapacity((columns + 1) * (rows + 1))
        var turn = (angle: 0.0, cosine: 1.0, sine: 0.0)
        for row in 0...rows {
            for column in 0...columns {
                let x = Double(column) / Double(columns) * 2 - 1, y = Double(row) / Double(rows) * 2 - 1
                let radius = (x * x * aspect.x * aspect.x + y * y * aspect.y * aspect.y).squareRoot()
                if main.point != nil {
                    vertex.values[slots.x] = 0.5 * x * aspect.x + 0.5
                    vertex.values[slots.y] = -0.5 * y * aspect.y + 0.5
                    vertex.values[slots.rad] = radius
                    vertex.values[slots.ang] = angles.values[row * (columns + 1) + column]
                    for slot in restored { vertex.values[slot] = frame[slot] }
                    main.run(main.point, &vertex)
                }
                func value(_ slot: Int) -> Double { vertex.values[slot] }
                let warp = value(slots.warp), cx = value(slots.cx), cy = value(slots.cy)
                let zoom = 1 / BCMath.power(value(slots.zoom), BCMath.power(value(slots.zoomexp), 2 * radius - 1))
                var u = 0.5 * x * aspect.x * zoom + 0.5, v = 0.5 * -y * aspect.y * zoom + 0.5
                u = (u - cx) / value(slots.sx) + cx
                v = (v - cy) / value(slots.sy) + cy
                if warp != 0 {
                    u += 0.0035 * warp * BCMath.sine(0.333 * time + scale * (x * f0 - y * f3))
                    v += 0.0035 * warp * BCMath.cosine(0.375 * time - scale * (x * f2 + y * f1))
                    u += 0.0035 * warp * BCMath.cosine(0.753 * time - scale * (x * f1 - y * f2))
                    v += 0.0035 * warp * BCMath.sine(0.825 * time + scale * (x * f0 + y * f3))
                }
                let angle = value(slots.rot)
                if angle != turn.angle { turn = (angle, BCMath.cosine(angle), BCMath.sine(angle)) }
                let du = u - cx, dv = v - cy, c = turn.cosine, s = turn.sine
                u = du * c - dv * s + cx
                v = du * s + dv * c + cy
                u -= value(slots.dx)
                v -= value(slots.dy)
                u = (u - 0.5) / aspect.x + 0.5
                v = (v - 0.5) / aspect.y + 0.5
                result.append(SIMD2(u, v))
            }
        }
        return (result, vertex)
    }

    private static func angles(_ aspect: SIMD2<Double>) -> [Double] {
        let columns = BCContext.mesh.x, rows = BCContext.mesh.y
        return (0...rows).flatMap { row in
            (0...columns).map { column in
                if 2 * row == rows, 2 * column == columns { return 0 }
                let x = Double(column) / Double(columns) * 2 - 1, y = Double(row) / Double(rows) * 2 - 1
                let angle = ExactMath.arcTangent(y * aspect.y, x * aspect.x)
                return angle < 0 ? angle + 2 * .pi : angle
            }
        }
    }

    /// The numbers for the shaders in the order of `MD_CHURN_VALUES`, without the first four.
    private func shaderValues(_ context: BCContext, _ low: [Double], _ high: [Double], _ value: (String) -> Double) -> [Float] {
        func values(_ names: [String]) -> [Double] { names.map(value) }
        var out = presetNumbers.map(Double.init)
        // What is not a number becomes 0.
        out += main.numbers(main.q).map { $0.isNaN ? 0 : $0 }
        let time = value("time"), slow = [0.005, 0.008, 0.013, 0.022], fast = [0.3, 1.3, 5, 20]
        out += slow.map { 0.5 + 0.5 * BCMath.cosine($0 * time) } + fast.map { 0.5 + 0.5 * BCMath.cosine($0 * time) }
        out += slow.map { 0.5 + 0.5 * BCMath.sine($0 * time) } + fast.map { 0.5 + 0.5 * BCMath.sine($0 * time) }
        let aspect = context.aspect, size = SIMD2(Double(context.size.x), Double(context.size.y))
        out += [aspect.x, aspect.y, 1 / aspect.x, 1 / aspect.y, size.x, size.y, 1 / size.x, 1 / size.y]
        let now = values(["bass", "mid", "treb"]), slowly = values(["bass_att", "mid_att", "treb_att"])
        out += now + [(now[0] + now[1] + now[2]) / 3] + slowly + [(slowly[0] + slowly[1] + slowly[2]) / 3]
        out += values(["time", "frame", "fps", "decay"])
        out += [low[0], high[0], low[1], high[1], low[2], high[2], high[0] - low[0], high[1] - low[1], high[2] - low[2]] + low
        out += values(["gammaadj", "echo_zoom", "echo_alpha", "echo_orient", "fshader"])
        // These are whole numbers in the shader.
        out += values(["invert", "brighten", "darken", "solarize"]).map { $0.isFinite ? $0.rounded(.towardZero) : 0 }
        return out.map { Float($0) }
    }

    /// The colors of the corners of the composite. `parts`: how much the preset covers at the corners of the mesh, empty without a blend.
    private func hues(_ parts: [Float] = []) -> [Float] {
        var base: [[Double]] = []
        for i in 0..<4 {
            let corner = Double(i), t = 30 * self["time"], start = startNumbers.map(Double.init)
            var color = [Float(0.6 + 0.3 * BCMath.sine(t * 0.0143 + 3 + 21 * corner + start[3])), Float(0.6 + 0.3 * BCMath.sine(t * 0.0107 + 1 + 13 * corner + start[1])),
                         Float(0.6 + 0.3 * BCMath.sine(t * 0.0129 + 6 + 9 * corner + start[2]))]
            let most = Double(max(color[0], color[1], color[2]))
            for k in 0..<3 {
                color[k] = Float(Double(color[k]) / most)
                color[k] = Float(0.5 + 0.5 * Double(color[k]))
            }
            base.append(color.map(Double.init))
        }
        var result: [Float] = []
        for row in 0...BCFrame.rows {
            for column in 0...BCFrame.columns {
                let x = Double(column) / Double(BCFrame.columns), y = Double(row) / Double(BCFrame.rows)
                for k in 0..<3 { result.append(Float(base[0][k] * x * y + base[1][k] * (1 - x) * y + base[2][k] * x * (1 - y) + base[3][k] * (1 - x) * (1 - y))) }
                result.append(parts.isEmpty ? 1 : Self.part(parts, x, y))
            }
        }
        return result
    }

    /// butterchurn stretches the mesh over the composite by one cell too much.
    private static func part(_ parts: [Float], _ x: Double, _ y: Double) -> Float {
        let mesh = BCContext.mesh, width = mesh.x + 1
        let x = min(x * Double(width), Double(mesh.x - 1)), y = min(y * Double(mesh.y + 1), Double(mesh.y - 1)), first = Int(y) * width + Int(x)
        let u = x - x.rounded(.down), v = y - y.rounded(.down)
        func at(_ i: Int) -> Double { Double(parts[first + i]) }
        return Float(at(0) * (1 - u) * (1 - v) + at(1) * u * (1 - v) + at(width) * (1 - u) * v + at(width + 1) * u * v)
    }
}

/// What the renderer needs for a frame.
struct BCFrame {
    /// Of the mesh of the composite.
    static let columns = 32, rows = 24

    /// Of a preset that fades out.
    struct Old {
        var wraps: Bool, warpValues: [Float], compValues: [Float] = [], hues: [Float]
    }

    /// The place in the last picture and the part of the new preset for each corner.
    var mesh: [Float] = []
    /// Of the shaders and the blur, and of the preset's shapes. They differ only while two presets blend.
    var wraps = false, ownWraps = false
    var blurScale = SIMD3<Float>(repeating: 1), blurBias = SIMD3<Float>(repeating: 0), blurEdge: Float = 0, blurRest: Float = 1
    var geometry = PMBatch()
    var warpValues: [Float] = [], compValues: [Float] = []
    var hues: [Float] = []
    var old: Old?
}
