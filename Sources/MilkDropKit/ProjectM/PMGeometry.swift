#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// A corner of a shape, a line or a point: place, texture coordinates and color.
struct PMVertex {
    var x: Float = 0, y: Float = 0, u: Float = 0, v: Float = 0
    var color = SIMD4<Float>(1, 1, 1, 1)
}

/// What projectM draws over the warped picture, and its composite without a shader. butterchurn uses the same lists.
struct PMBatch {
    /// The numbers of the C interface.
    enum Primitive: Int32 { case points = 0, lines = 1, lineStrip = 2, triangles = 3, fan = 5, lineLoop = 6, strip = 7 }
    enum Blend: Int32 { case mix = 0, add, replace, sum, inverse, square, darkInverse, double }
    /// The texture of a draw. Others are images of shapes, counted from `image`.
    static let plain: Int32 = 0, picture: Int32 = 1, image: Int32 = 2
    /// butterchurn: the first corner has the color of all.
    static let flat: Int32 = -1
    /// butterchurn: the picture as the preset that fades out reads it.
    static let oldPicture: Int32 = 2

    struct Draw {
        var primitive: Primitive, first: Int, count: Int, blend: Blend, texture = PMBatch.plain, pointSize: Float = 1
    }

    var vertices: [PMVertex] = [], draws: [Draw] = []

    mutating func add(_ primitive: Primitive, _ corners: [PMVertex], _ blend: Blend = .mix, texture: Int32 = plain, pointSize: Float = 1) {
        draws.append(Draw(primitive: primitive, first: vertices.count, count: corners.count, blend: blend, texture: texture, pointSize: pointSize))
        vertices += corners
    }

    /// A thick line is four lines. Each starts from the places of the one before it, with their rounding.
    mutating func add(_ primitive: Primitive, _ corners: [PMVertex], _ blend: Blend, thick: Bool, step: SIMD2<Float>, pointSize: Float = 1) {
        add(primitive, corners, blend, pointSize: pointSize)
        guard thick else { return }
        var corners = corners
        for part in 1...3 {
            for i in corners.indices {
                switch part {
                case 1: corners[i].x += step.x
                case 2: corners[i].y += step.y
                default: corners[i].x -= step.x
                }
            }
            add(primitive, corners, blend, pointSize: pointSize)
        }
    }

    /// A number between two others where MilkDrop packs a color into a byte: 1.01 is 0.006.
    static func channel(_ value: Double) -> Float {
        let most: Float = 256 / 255
        return fmodf(fmodf(Float(value), most) + most, most)
    }

    /// MilkDrop's curve through the points of a wave, with a point between each two.
    static func smoothed(_ points: [PMVertex]) -> [PMVertex] {
        guard points.count > 1 else { return points }
        let far: Float = -0.15, near: Float = 1.15, share = 1 / (far + near + near + far), last = points.count - 1
        var result: [PMVertex] = []
        result.reserveCapacity(points.count * 2 - 1)
        var before = 0, after = 1
        for i in 0..<last {
            let next = after
            after = min(last, i + 2)
            var middle = points[i]
            middle.x = (far * points[before].x + near * points[i].x + near * points[next].x + far * points[after].x) * share
            middle.y = (far * points[before].y + near * points[i].y + near * points[next].y + far * points[after].y) * share
            result.append(points[i])
            result.append(middle)
            before = i
        }
        result.append(points[last])
        return result
    }
}

/// The wave of the preset itself. projectM has seven more modes than MilkDrop, and takes the mode, the thickness and the kind
/// of the drawing from the file only.
struct PMBasicWave {
    struct Settings {
        var mode: Int, isAdditive: Bool, hasDots: Bool, isThick: Bool
        var scale: Float, smoothing: Float
        /// The brightness follows the volume between these two.
        var followsVolume: Bool, quiet: Float, loud: Float
    }

    struct Values {
        var x: Float, y: Float, mystery: Float
        var color: SIMD3<Float>, alpha: Float, isBright: Bool
    }

    let settings: Settings
    /// Samples of the last frame stay behind those that a mode reads anew, and the smoothing runs over them.
    private var left = [Float](repeating: 0, count: 512), right = [Float](repeating: 0, count: 512)

    init(_ settings: Settings) { self.settings = settings }

    private var mode: Int { settings.mode % 16 }

    mutating func draw(_ values: Values, audio: PMAudio, time: Float, size: SIMD2<Int>, into batch: inout PMBatch) {
        guard mode >= 0 else { return }
        read(audio)
        let count = SIMD2(Float(size.x), Float(size.y))
        let aspect = size.x > size.y ? SIMD2(1, count.y / count.x) : SIMD2(count.x / count.y, 1)
        var x = values.x, y = values.y, mystery = values.mystery
        (x, y) = (2 * x - 1, 2 * y - 1)
        if [0, 1, 4].contains(mode), mystery < -1 || mystery > 1 {
            mystery = mystery * 0.5 + 0.5
            mystery = fabsf(mystery - floorf(mystery)) * 2 - 1
        }
        let color = SIMD4(self.color(values), alpha(values, audio, max(size.x, size.y)))
        let kind: PMBatch.Primitive = settings.hasDots ? .points : [0, 1, 13, 14].contains(mode) ? .lineLoop : .lineStrip
        for line in lines(at: SIMD2(x, y), mystery: mystery, aspect: aspect, time: time, width: size.x, values, audio) {
            let points = line.map { PMVertex(x: $0.x, y: $0.y, color: color) }
            batch.add(kind, PMBatch.smoothed(points), settings.isAdditive ? .add : .mix, thick: settings.isThick || settings.hasDots, step: 2 / count)
        }
    }

    private mutating func read(_ audio: PMAudio) {
        let isSpectrum = mode == 8
        left.replaceSubrange(0..<(isSpectrum ? 512 : 480), with: isSpectrum ? audio.spectrumLeft : audio.waveLeft)
        right.replaceSubrange(0..<(isSpectrum ? 512 : 480), with: isSpectrum ? audio.spectrumRight : audio.waveRight)
        let scale = settings.scale / 128, old = settings.smoothing, new = scale * (1 - old)
        left[0] *= scale
        right[0] *= scale
        for i in 1..<512 {
            left[i] = left[i] * new + left[i - 1] * old
            right[i] = right[i] * new + right[i - 1] * old
        }
    }

    private func color(_ values: Values) -> SIMD3<Float> {
        guard values.isBright else { return values.color }
        let c = values.color
        var most = c.x
        if most < c.y { most = c.y }
        if most < c.z { most = c.z }
        return most > 0.01 ? SIMD3(c.x / most + c.x * 0, c.y / most + c.y * 0, c.z / most + c.z * 0) : c
    }

    private func alpha(_ values: Values, _ audio: PMAudio, _ size: Int) -> Float {
        var alpha = values.alpha
        let step = size <= 256 ? 0 : size <= 512 ? 1 : size <= 1024 ? 2 : size <= 2048 ? 3 : 4
        if mode == 2 || mode == 5 { alpha *= [0.07, 0.09, 0.11, 0.13, 0.15][step] }
        if mode == 3 {
            alpha *= [0.075, 0.15, 0.22, 0.33, 0.44][step]
            alpha *= 1.3
            alpha *= powf(audio.treb, 2)
        }
        if settings.followsVolume {
            if audio.volume <= settings.quiet { alpha = 0 } else if audio.volume >= settings.loud { alpha = values.alpha } else {
                alpha = values.alpha * ((audio.volume - settings.quiet) / (settings.loud - settings.quiet))
            }
        }
        if alpha < 0 { alpha = 0 }
        if alpha > 1 { alpha = 1 }
        return alpha
    }

    /// One or two lines, which have not been smoothed yet.
    private func lines(at place: SIMD2<Float>, mystery: Float, aspect: SIMD2<Float>, time: Float, width: Int, _ values: Values,
                       _ audio: PMAudio) -> [[SIMD2<Float>]] {
        let all = 480
        func around(_ angle: Float, _ radius: Float) -> SIMD2<Float> {
            SIMD2(radius * cosf(angle) * aspect.y + place.x, radius * sinf(angle) * aspect.x + place.y)
        }
        /// A third of the points, for narrow pictures.
        func fewer(_ count: Int) -> Int { count > width / 3 ? count / 3 : count }
        switch mode {
        case 0:
            let count = all / 2, start = (all - count) / 2, step = 1 / Float(count)
            return [(0..<count).map { i in
                var radius = 0.5 + 0.4 * right[i + start] + mystery
                let angle = Float(i) * step * 6.28 + time * 0.2
                if i < count / 10 {
                    var mix = Float(i) / (Float(count) * 0.1)
                    mix = 0.5 - 0.5 * cosf(mix * 3.1416)
                    let end = 0.5 + 0.4 * right[i + count + start] + mystery
                    radius = end * (1 - mix) + radius * mix
                }
                return around(angle, radius)
            }]
        case 1: return [(0..<all / 2).map { around(left[$0 + 32] * 1.57 + time * 2.3, 0.53 + 0.43 * right[$0] + mystery) }]
        case 2, 3: return [(0..<all).map { SIMD2(right[$0] * aspect.y + place.x, left[$0 + 32] * aspect.x + place.y) }]
        case 4:
            let count = fewer(all), start = (all - count) / 2, step = 1 / Float(count)
            let speed = 0.45 + 0.5 * (mystery * 0.5 + 0.5), rest = 1 - speed
            var line: [SIMD2<Float>] = []
            for i in 0..<count {
                var point = SIMD2(-1 + 2 * (Float(i) * step) + place.x, left[i + start] * 0.47 + place.y)
                point.x += right[i + 25 + start] * 0.44
                if i > 1 {
                    let (a, b) = (line[i - 1], line[i - 2])
                    point = SIMD2(point.x * rest + speed * (a.x * 2 - b.x), point.y * rest + speed * (a.y * 2 - b.y))
                }
                line.append(point)
            }
            return [line]
        case 5:
            let c = cosf(time * 0.3), s = sinf(time * 0.3)
            return [(0..<all).map { i in
                let x = right[i] * left[i + 32] + left[i] * right[i + 32], y = right[i] * right[i] - left[i + 32] * left[i + 32]
                return SIMD2((x * c - y * s) * aspect.y + place.x, (x * s + y * c) * aspect.x + place.y)
            }]
        case 6, 7, 9:
            let count = fewer(all / 2), edge = Edge(angle: 1.57 * mystery, count: count, x: place.x)
            if mode == 7 {
                let apart = powf(place.y * 0.5 + 0.5, 2)
                return [edge.line(left, count, amount: 0.25, shift: apart), edge.line(right, count, amount: 0.25, shift: -apart)]
            }
            let line = edge.line(left, count, amount: mode == 6 ? 0.25 : 0.35)
            return mode == 6 ? [line] : [line, [SIMD2<Float>](repeating: .zero, count: count)]
        case 8:
            let count = 256, edge = Edge(angle: 1.57 * mystery, count: count, x: place.x)
            return [(0..<count).map { i in
                let height = 0.1 * logf(left[i * 2] + left[i * 2 + 1])
                return SIMD2(edge.start.x + edge.step.x * Float(i) + edge.across.x * height, edge.start.y + edge.step.y * Float(i) + edge.across.y * height)
            }]
        case 10:
            let count = fewer(all / 2)
            return [(-0.75, left), (0.75, right)].map { Edge(angle: $0 + mystery * 3.15, count: count, x: place.x).line($1, count, amount: 0.35) }
        case 11:
            let count = fewer(all / 2), edge = Edge(angle: 1.57, count: count, x: place.x)
            return [edge.line(left, count, amount: 0.35, aside: -0.45), edge.line(right, count, amount: 0.35, aside: 0.45)]
        case 12:
            var turn = values.alpha * 1.25
            if settings.followsVolume { turn *= audio.volume }
            turn = max(0, min(1, turn))
            return [(0..<all / 2).map { i in
                let radius = 0.63 + 0.23 * right[i] + mystery, angle = left[i + 32] * 0.9 + time * 3.3
                return SIMD2(radius * cosf(angle + turn) * aspect.y + place.x, radius * sinf(angle) * aspect.x + place.y)
            }]
        case 13, 14:
            let count = all / 2, start = (all - count) / 2, step = 1 / Float(count - 1), isFlower = mode == 14
            let size: (Float, Float, Float) = isFlower ? (0.7, 0.7, 0.7) : (0.4, 0.5, 0.5)
            return [(0..<count).map { i in
                var radius = 0.7 + size.0 * right[i + start] + mystery
                let angle = Float(i) * step * 6.28 + time * 0.2
                if Float(i) < Float(count) / radius {
                    var mix = Float(i) / (Float(count) * 0.1)
                    mix = size.1 - size.1 * cosf(mix * 3.1416)
                    let end = size.2 + size.0 * right[i + count - start] + mystery
                    radius = isFlower ? end * (1 - mix) + radius * mix * 0.25 : end * (1 - mix) + radius * mix
                }
                guard isFlower else { return around(angle, radius) }
                return SIMD2(radius * cosf(angle * 3.1416) * aspect.y / 1.5 + place.x * cosf(3.1416),
                             radius * sinf(angle - time / 3) * aspect.x / 1.5 + place.y * cosf(3.1416))
            }]
        default:
            return [(0..<all / 2).map { i in
                let angle = left[i + 32] * 1.57 + time * 2
                return SIMD2(cosf(time) / 2 + cosf(angle * 2 + tanf(time / angle)), sinf(time) * 2 * sinf(angle * 3.14) * aspect.x / 2.8 + place.y)
            }]
        }
    }

    /// A straight line through the picture, which waves follow. Both of its places come from the x of the wave, as in MilkDrop.
    private struct Edge {
        var start: SIMD2<Float>, step: SIMD2<Float>, across: SIMD2<Float>

        init(angle: Float, count: Int, x: Float) {
            let along = SIMD2(cosf(angle), sinf(angle)), middle = SIMD2(x * cosf(angle + 1.57), x * sinf(angle + 1.57))
            var ends = [middle - along * 3, middle + along * 3]
            for i in 0..<2 {
                for side in 0..<4 {
                    let axis = side / 2, border: Float = side % 2 == 0 ? 1.1 : -1.1, other = ends[1 - i]
                    guard side % 2 == 0 ? ends[i][axis] > border : ends[i][axis] < border else { continue }
                    let part = (border - other[axis]) / (ends[i][axis] - other[axis]), way = ends[i] - other
                    ends[i] = other + way * part
                }
            }
            start = ends[0]
            step = (ends[1] - ends[0]) / Float(count)
            let turned = atan2f(step.y, step.x)
            across = SIMD2(cosf(turned + 1.57), sinf(turned + 1.57))
        }

        func line(_ samples: [Float], _ count: Int, amount: Float, shift: Float? = nil, aside: Float? = nil) -> [SIMD2<Float>] {
            let first = (480 - count) / 2
            return (0..<count).map { i in
                let sample = samples[i + first], x = aside.map { start.x + $0 } ?? start.x
                if let shift {
                    let height = amount * sample + shift
                    return SIMD2(x + step.x * Float(i) + across.x * height, start.y + step.y * Float(i) + across.y * height)
                }
                return SIMD2(x + step.x * Float(i) + across.x * amount * sample, start.y + step.y * Float(i) + across.y * amount * sample)
            }
        }
    }
}
