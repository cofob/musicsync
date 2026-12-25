#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// What butterchurn draws over the warped picture. y = 1 is the first row of the picture on screen.
enum BCGeometry {
    typealias Vertex = PMVertex

    static func color(_ r: Double, _ g: Double, _ b: Double, _ a: Double) -> SIMD4<Float> { SIMD4(Float(r), Float(g), Float(b), Float(a)) }

    /// Thick lines and dots are four draws, one pixel apart in one or both directions.
    /// `pointSize` 0: butterchurn does not set one, so the driver decides.
    static func thick(_ primitive: PMBatch.Primitive, _ corners: [Vertex], _ blend: PMBatch.Blend, texture: Int32, times: Int, size: SIMD2<Int>,
                      pointSize: Float = 1, into batch: inout PMBatch) {
        let x = Float(2 / Double(size.x)), y = Float(2 / Double(size.y))
        for offset in [SIMD2(0, 0), SIMD2(x, 0), SIMD2(0, y), SIMD2(x, y)].prefix(times) {
            batch.add(primitive, corners.map { corner in
                var corner = corner
                corner.x += offset.x
                corner.y += offset.y
                return corner
            }, blend, texture: texture, pointSize: pointSize)
        }
    }

    /// The curve through the points of a wave, with a point between each two.
    static func smoothed(_ points: [Vertex]) -> [Vertex] {
        guard let last = points.last else { return [] }
        var result: [Vertex] = []
        result.reserveCapacity(2 * points.count - 1)
        var before = 0, after = 1
        for i in 0..<(points.count - 1) {
            let next = after
            after = min(points.count - 1, i + 2)
            var middle = points[i]
            func between(_ a: Float, _ b: Float, _ c: Float, _ d: Float) -> Float {
                Float(0.5 * (-0.15 * Double(a) + 1.15 * Double(b) + 1.15 * Double(c) + -0.15 * Double(d)))
            }
            let a = points[before], b = points[next], c = points[after]
            middle.x = between(a.x, points[i].x, b.x, c.x)
            middle.y = between(a.y, points[i].y, b.y, c.y)
            result.append(points[i])
            result.append(middle)
            before = i
        }
        result.append(last)
        return result
    }

    /// `values`: mv_a, mv_x, mv_y, mv_dx, mv_dy, mv_l, mv_r, mv_g, mv_b. A vector longer than a pixel gets the wrong length in butterchurn:
    /// one pixel to the right.
    static func motionVectors(_ values: [Double], mesh: [Float], size: SIMD2<Int>, into batch: inout PMBatch) {
        var columns = values[1].rounded(.down), rows = values[2].rounded(.down)
        guard values[0] > 0.001, columns > 0, rows > 0 else { return }
        var restX = values[1] - columns, restY = values[2] - rows
        if columns > 64 { (columns, restX) = (64, 0) }
        if rows > 48 { (rows, restY) = (48, 0) }
        let least = 1 / Double(size.x), color = color(values[6], values[7], values[8], values[0])
        var points: [Vertex] = []
        for row in 0..<Int(rows) {
            let y = (Double(row) + 0.25) / (rows + restY + 0.25 - 1) - values[4]
            guard y > 0.0001, y < 0.9999 else { continue }
            for column in 0..<Int(columns) {
                let x = (Double(column) + 0.25) / (columns + restX + 0.25 - 1) + values[3]
                guard x > 0.0001, x < 0.9999 else { continue }
                let from = source(mesh, x, y)
                var dx = (from.x - x) * values[5], dy = (from.y - y) * values[5]
                let length = (dx * dx + dy * dy).squareRoot()
                if length < least, length > 1e-8 {
                    dx *= least / length
                    dy *= least / length
                } else { dx = least }
                points.append(Vertex(x: Float(2 * x - 1), y: Float(2 * y - 1), color: color))
                points.append(Vertex(x: Float(2 * (x + dx) - 1), y: Float(2 * (y + dy) - 1), color: color))
            }
        }
        if !points.isEmpty { batch.add(.lines, points, texture: PMBatch.flat) }
    }

    private static func source(_ mesh: [Float], _ x: Double, _ y: Double) -> SIMD2<Double> {
        let size = BCContext.mesh, width = size.x + 1
        let column = Int(x * Double(size.x)), row = Int(y * Double(size.y))
        let u = x * Double(size.x) - Double(column), v = y * Double(size.y) - Double(row)
        func value(_ axis: Int) -> Double {
            func at(_ i: Int) -> Double { Double(mesh[3 * i + axis]) }
            let first = row * width + column
            return at(first) * (1 - u) * (1 - v) + at(first + 1) * u * (1 - v) + at(first + width) * (1 - u) * v + at(first + width + 1) * u * v
        }
        return SIMD2(value(0), 1 - value(1))
    }

    static func border(_ color: [Double], size: Double, inside: Double, into batch: inout PMBatch) {
        guard size > 0, color[3] > 0 else { return }
        // The outer and the inner edge of the frame.
        let a = 2 * (inside / 2), b = 2 * (size / 2 + inside / 2)
        let color = Self.color(color[0], color[1], color[2], color[3])
        func point(_ x: Double, _ y: Double) -> Vertex { Vertex(x: Float(x), y: Float(y), color: color) }
        var corners: [Vertex] = []
        func strip(_ l: Vertex, _ m: Vertex, _ u: Vertex, _ g: Vertex, _ isTurned: Bool) { corners += isTurned ? [l, m, g, m, u, g] : [g, m, l, g, u, m] }
        strip(point(-1 + a, -1 + b), point(-1 + a, 1 - b), point(-1 + b, 1 - b), point(-1 + b, -1 + b), false)
        strip(point(1 - a, -1 + b), point(1 - a, 1 - b), point(1 - b, 1 - b), point(1 - b, -1 + b), true)
        strip(point(-1 + a, -1 + a), point(-1 + a, b - 1), point(1 - a, b - 1), point(1 - a, -1 + a), false)
        strip(point(-1 + a, 1 - a), point(-1 + a, 1 - b), point(1 - a, 1 - b), point(1 - a, 1 - a), true)
        batch.add(.triangles, corners, texture: PMBatch.flat)
    }

    static func darkenCenter(_ aspect: Double, into batch: inout PMBatch) {
        let x = Float(0.05 * aspect), y = Float(0.05), clear = SIMD4<Float>(0, 0, 0, 0)
        batch.add(.fan, [Vertex(color: SIMD4(0, 0, 0, 3 / 32))] + [(-x, 0), (0, -y), (x, 0), (0, y), (-x, 0)].map { Vertex(x: $0.0, y: $0.1, color: clear) })
    }

    /// The wave of the preset itself. `old`: the mode of the preset that fades out, and the part of the new one.
    static func basicWave(_ value: (String) -> Double, audio: BCAudio, context: BCContext, old: (mode: Double, share: Double)? = nil, into batch: inout PMBatch) {
        guard (value("bass") + value("mid") + value("treb")) / 3 > -0.01, value("wave_a") > 0.001 else { return }
        func mode(_ number: Double) -> Double { fmod(number.rounded(.down), 8) }
        let new = mode(value("wave_mode"))
        guard var (lines, alpha) = basicLines(new, value, audio, context) else { return }
        if let old, mode(old.mode) != new {
            let isDouble = mode(old.mode) == 7
            if let (before, covers) = basicLines(mode(old.mode), value, audio, context) {
                alpha = old.share * alpha + (1 - old.share) * covers
                let from = before[0], count = lines[0].count
                /// The points of the new wave come from places on the old one, `step` points apart.
                func move(_ line: Int, _ count: Int, _ step: Double, first: Int = 0) {
                    for i in 0..<count {
                        let place = Double(i + first) * step, k = Int(place), part = place - Double(k)
                        for axis in 0..<2 {
                            let start = Double(from[k][axis]) * (1 - part) + Double(from[k + 1][axis]) * part
                            lines[line][i][axis] = Float(Double(lines[line][i][axis]) * old.share + start * (1 - old.share))
                        }
                    }
                }
                if new == 7 {
                    let step = Double(from.count - 1) / Double(2 * count)
                    move(0, count, step)
                    move(1, count, step, first: count)
                } else if isDouble {
                    // The other half stays: butterchurn has it for a second line that it then does not draw.
                    move(0, (count + 1) / 2, Double(from.count - 1) / (Double(count) / 2))
                } else { move(0, count, Double(from.count - 1) / Double(count)) }
            } else { alpha = value("wave_a") }
        }

        var color = ["wave_r", "wave_g", "wave_b"].map { BCMath.clamp(value($0), 0, 1) }
        if value("wave_brighten") != 0 {
            let most = color.reduce(-.infinity, BCMath.most)
            if most > 0.01 { color = color.map { $0 / most } }
        }
        let shown = Self.color(color[0], color[1], color[2], alpha), hasDots = value("wave_dots") != 0
        for line in lines {
            thick(hasDots ? .points : .lineStrip, Self.smoothed(line.map { Vertex(x: $0.x, y: -$0.y, color: shown) }), value("additivewave") != 0 ? .add : .mix,
                  texture: PMBatch.flat, times: hasDots || value("wave_thick") != 0 ? 4 : 1, size: context.size, pointSize: hasDots ? 0 : 1, into: &batch)
        }
    }

    /// The lines of a mode and how much they cover. nil for a mode that butterchurn does not have.
    private static func basicLines(_ mode: Double, _ value: (String) -> Double, _ audio: BCAudio, _ context: BCContext) -> (lines: [[SIMD2<Float>]], alpha: Double)? {
        let volume = (value("bass") + value("mid") + value("treb")) / 3
        var alpha = value("wave_a")
        let scale = value("wave_scale") / 128, smooth = value("wave_smoothing")
        func smoothed(_ wave: [Float]) -> [Double] {
            var result = [Double(wave[0]) * scale]
            for i in 1..<wave.count { result.append(Double(wave[i]) * (scale * (1 - smooth)) + result[i - 1] * smooth) }
            return result
        }
        let left = smoothed(audio.waveLeft), right = smoothed(audio.waveRight), count = left.count
        let x = 2 * value("wave_x") - 1, y = 2 * value("wave_y") - 1, time = value("time")
        var mystery = value("wave_mystery")
        if [0, 1, 4].contains(mode), mystery < -1 || mystery > 1 {
            mystery = 0.5 * mystery + 0.5
            mystery = 2 * abs(mystery - mystery.rounded(.down)) - 1
        }
        let width = context.size.x, aspect = context.aspect, step = width < 1024 ? 0 : width < 2048 ? 1 : 2
        if mode == 1 { alpha *= 1.25 }
        if mode == 2 || mode == 5 { alpha *= [0.09, 0.11, 0.13][step] }
        if mode == 3 {
            alpha *= [0.15, 0.22, 0.33][step]
            alpha *= 1.3
            alpha *= value("treb") * value("treb")
        }
        if value("modwavealphabyvolume") > 0 { alpha *= (volume - value("modwavealphastart")) / (value("modwavealphaend") - value("modwavealphastart")) }
        alpha = BCMath.clamp(alpha, 0, 1)

        var lines: [[SIMD2<Float>]] = [[]]
        func add(_ x: Double, _ y: Double, _ line: Int = 0) { lines[line].append(SIMD2(Float(x), Float(y))) }
        switch mode {
        case 0:
            let points = count / 2 + 1, share = 1 / Double(points - 1), start = (count - points) / 2
            for i in 0..<(points - 1) {
                var radius = 0.5 + 0.4 * right[i + start] + mystery
                let angle = Double(i) * share * 2 * .pi + 0.2 * time
                if Double(i) < Double(points) / 10 {
                    // The start meets the end of the wave.
                    let mix = 0.5 - 0.5 * ExactMath.cosine(Double(i) / (0.1 * Double(points)) * .pi)
                    let other = 0.5 + 0.4 * right[i + points + start] + mystery
                    radius = (1 - mix) * other + radius * mix
                }
                add(radius * BCMath.cosine(angle) * aspect.y + x, radius * BCMath.sine(angle) * aspect.x + y)
            }
            lines[0].append(lines[0][0])
        case 1:
            for i in 0..<(count / 2) {
                let radius = 0.53 + 0.43 * right[i] + mystery, angle = 0.5 * left[i + 32] * .pi + 2.3 * time
                add(radius * BCMath.cosine(angle) * aspect.y + x, radius * BCMath.sine(angle) * aspect.x + y)
            }
        case 2, 3:
            for i in 0..<count { add(right[i] * aspect.y + x, left[(i + 32) % count] * aspect.x + y) }
        case 4:
            let points = Double(count) > Double(width) / 3 ? width / 3 : count, share = 1 / Double(points), start = (count - points) / 2
            let old = 0.45 + 0.5 * (0.5 * mystery + 0.5), new = 1 - old
            for i in 0..<points {
                var px = 2 * Double(i) * share + (x - 1) + 0.44 * right[(i + 25 + start) % count], py = 0.47 * left[i + start] + y
                if i > 1 {
                    // It goes on in the direction of the two points before it.
                    let a = lines[0][i - 1], b = lines[0][i - 2]
                    px = px * new + old * (2 * Double(a.x) - Double(b.x))
                    py = py * new + old * (2 * Double(a.y) - Double(b.y))
                }
                add(px, py)
            }
        case 5:
            let c = BCMath.cosine(0.3 * time), s = BCMath.sine(0.3 * time)
            for i in 0..<count {
                let j = (i + 32) % count
                let a = right[i] * left[j] + left[i] * right[j], b = right[i] * right[i] - left[j] * left[j]
                add((a * c - b * s) * (aspect.y + x), (a * s + b * c) * (aspect.x + y))
            }
        case 6, 7:
            let points = Double(count / 2) > Double(width) / 3 ? width / 3 : count / 2, start = (count - points) / 2
            let (from, to) = ends(x, 0.5 * .pi * mystery)
            let dx = (to.x - from.x) / Double(points), dy = (to.y - from.y) / Double(points)
            let angle = ExactMath.arcTangent(dy, dx), c = BCMath.cosine(angle + 0.5 * .pi), s = BCMath.sine(angle + 0.5 * .pi)
            if mode == 6 {
                for i in 0..<points {
                    let sample = left[i + start]
                    add(from.x + dx * Double(i) + 0.25 * c * sample, from.y + dy * Double(i) + 0.25 * s * sample)
                }
            } else {
                let gap = BCMath.power(0.5 * y + 0.5, 2)
                lines.append([])
                for i in 0..<points {
                    let sample = left[i + start]
                    add(from.x + dx * Double(i) + c * (0.25 * sample + gap), from.y + dy * Double(i) + s * (0.25 * sample + gap))
                }
                for i in 0..<points {
                    let sample = right[i + start]
                    add(from.x + dx * Double(i) + c * (0.25 * sample - gap), from.y + dy * Double(i) + s * (0.25 * sample - gap), 1)
                }
            }
        default: return nil
        }
        return (lines, alpha)
    }

    /// The ends of the straight line of the modes 6 and 7, cut at the edges of the picture.
    private static func ends(_ x: Double, _ angle: Double) -> (SIMD2<Double>, SIMD2<Double>) {
        let c = BCMath.cosine(angle), s = BCMath.sine(angle), across = angle + 0.5 * .pi
        var ends = [SIMD2(x * BCMath.cosine(across) - 3 * c, x * BCMath.sine(across) - 3 * s), SIMD2(x * BCMath.cosine(across) + 3 * c, x * BCMath.sine(across) + 3 * s)]
        for i in 0..<2 {
            for (axis, edge) in [(0, 1.1), (0, -1.1), (1, 1.1), (1, -1.1)] {
                let other = ends[1 - i]
                guard edge > 0 ? ends[i][axis] > edge : ends[i][axis] < edge else { continue }
                let share = (edge - other[axis]) / (ends[i][axis] - other[axis])
                ends[i] = SIMD2(other.x + (ends[i].x - other.x) * share, other.y + (ends[i].y - other.y) * share)
            }
        }
        return (ends[0], ends[1])
    }
}

/// A wave with code of its own.
final class BCCustomWave {
    private let scope: BCScope
    /// Of the file: the code of the preset cannot change it for these waves.
    private let scale: Double
    private var firstT: [Double] = [], firstRegisters: [Double] = []
    private let samples, sep, scaling, spectrum, smoothing, usedots, thick, additive, sample, value1, value2, x, y: Int
    private let color: [Int]

    init(_ scope: BCScope, scale: Double) {
        self.scope = scope
        self.scale = scale
        let s = scope.slot
        (samples, sep, scaling, spectrum, smoothing) = (s("samples"), s("sep"), s("scaling"), s("spectrum"), s("smoothing"))
        (usedots, thick, additive, sample, value1, value2) = (s("usedots"), s("thick"), s("additive"), s("sample"), s("value1"), s("value2"))
        (x, y) = (s("x"), s("y"))
        color = ["r", "g", "b", "a"].map(s)
    }

    /// After its first code.
    func begin() { (firstT, firstRegisters) = (scope.numbers(scope.t), scope.numbers(scope.register)) }

    /// `registers`: nil for a preset that fades out, which has those of its first code. `share`: how much of the wave to show.
    func draw(_ values: [String: Double], q: [Double], registers: [Double]?, share: Double, context: BCContext, audio: BCAudio, into batch: inout PMBatch) {
        let before = scope.state
        scope.reset(values)
        scope.set(scope.q, q)
        scope.set(scope.t, firstT)
        scope.set(scope.register, registers ?? firstRegisters)
        scope.run(scope.frame)
        let most = scope[samples], gap = scope[sep].rounded(.down)
        var number = (most > 512 ? 512 : most).rounded(.down)
        number -= gap
        guard number >= 2 || scope[usedots] != 0 && number >= 1 else { return scope.keep(before) }
        // More samples than the arrays have places for: the code runs, but WebGL refuses the draw.
        let count = Int(min(number, 4096)), isSpectrum = scope[spectrum] != 0
        let (left, right) = isSpectrum ? (audio.spectrumLeft, audio.spectrumRight) : (audio.waveLeft, audio.waveRight)
        let loudness = (isSpectrum ? 0.15 : 0.004) * scope[scaling] * scale
        let startLeft = isSpectrum ? 0 : ((512 - number) / 2 - gap / 2).rounded(.down), startRight = isSpectrum ? 0 : ((512 - number) / 2 + gap / 2).rounded(.down)
        let step = isSpectrum ? (512 - gap) / number : 1
        let old = BCMath.power(0.98 * scope[smoothing], 0.5), new = 1 - old
        func points(_ from: [Float], _ start: Double) -> [Float] {
            func at(_ place: Double) -> Double { place >= 0 && place < 512 ? Double(from[Int(place)]) : .nan }
            var result = [Float](repeating: .nan, count: count)
            // A 32-bit array with 512 places: what is behind them gets lost.
            let kept = min(count, 512)
            result[0] = Float(at(start))
            for i in 1..<max(kept, 1) { result[i] = Float(at((Double(i) * step + start).rounded(.down)) * new + Double(result[i - 1]) * old) }
            for i in stride(from: min(count - 2, 511), through: 0, by: -1) { result[i] = Float(Double(result[i]) * new + (i + 1 < 512 ? Double(result[i + 1]) : .nan) * old) }
            for i in 0..<kept { result[i] = Float(Double(result[i]) * loudness) }
            return result
        }
        let sides = [points(left, startLeft), points(right, startRight)], shown = scope.numbers(color), aspect = context.aspect
        var corners: [PMVertex] = []
        corners.reserveCapacity(count)
        for i in 0..<count {
            let a = Double(sides[0][i]), b = Double(sides[1][i])
            scope[sample] = Double(i) / (number - 1)
            scope[value1] = a
            scope[value2] = b
            scope[x] = 0.5 + a
            scope[y] = 0.5 + b
            scope.set(color, shown)
            scope.run(scope.point)
            corners.append(PMVertex(x: Float((2 * scope[x] - 1) / aspect.x), y: Float((-2 * scope[y] + 1) / aspect.y),
                                    color: BCGeometry.color(scope[color[0]], scope[color[1]], scope[color[2]], scope[color[3]] * share)))
        }
        guard count <= 512 else { return }
        let hasDots = scope[usedots] != 0, isThick = scope[thick] != 0
        BCGeometry.thick(hasDots ? .points : .lineStrip, hasDots ? corners : BCGeometry.smoothed(corners), scope[additive] != 0 ? .add : .mix, texture: PMBatch.plain,
                         times: isThick && !hasDots ? 4 : 1, size: context.size, pointSize: hasDots ? (isThick ? 2 : 1) + (context.size.x >= 1024 ? 1 : 0) : 1, into: &batch)
    }
}

/// A polygon with code of its own.
final class BCCustomShape {
    private let scope: BCScope
    private var firstT: [Double] = [], firstRegisters: [Double] = []
    private let instance, instances, sides, thick, textured, additive: Int
    /// x, y, rad, ang, tex_zoom, tex_ang, and then the three colors. Each copy of the shape starts with those of the file.
    private let own: [Int], restored: [Int]

    init(_ scope: BCScope) {
        self.scope = scope
        let s = scope.slot
        (instance, instances, sides) = (s("instance"), s("num_inst"), s("sides"))
        (thick, textured, additive) = (s("thickoutline"), s("textured"), s("additive"))
        own = ["x", "y", "rad", "ang", "tex_zoom", "tex_ang", "r", "g", "b", "a", "r2", "g2", "b2", "a2", "border_r", "border_g", "border_b", "border_a"].map(s)
        restored = own + [thick, textured, additive]
    }

    /// After its first code.
    func begin() { (firstT, firstRegisters) = (scope.numbers(scope.t), scope.numbers(scope.register)) }

    /// As `BCCustomWave.draw`.
    func draw(_ values: [String: Double], q: [Double], registers: [Double]?, share: Double, context: BCContext, into batch: inout PMBatch) {
        scope.reset(values)
        scope.set(scope.q, q)
        scope.set(scope.t, firstT)
        scope.set(scope.register, registers ?? firstRegisters)
        let count = BCMath.clamp(scope[instances], 1, 1024), first = scope.numbers(restored), aspect = context.aspect.y
        var number = 0
        while Double(number) < count {
            scope[instance] = Double(number)
            number += 1
            scope.set(restored, first)
            scope.run(scope.frame)
            let v = scope.numbers(own), corners = BCMath.clamp(scope[sides], 3, 100).rounded(.down)
            guard corners.isFinite else { continue }
            let x = 2 * v[0] - 1, y = -2 * v[1] + 1, radius = v[2], turn = 0.25 * Double.pi
            let inner = BCGeometry.color(v[6], v[7], v[8], v[9] * share), outer = BCGeometry.color(v[10], v[11], v[12], v[13] * share)
            let line = BCGeometry.color(v[14], v[15], v[16], v[17] * share)
            let hasPicture = abs(scope[textured]) >= 1
            var points = [PMVertex(x: Float(x), y: Float(y), u: 0.5, v: 0.5, color: inner)]
            for i in 0...Int(corners) {
                let part = 2 * (Double(i) / corners) * .pi, angle = part + v[3] + turn
                var point = PMVertex(x: Float(x + radius * BCMath.cosine(angle) * aspect), y: Float(y + radius * BCMath.sine(angle)), color: outer)
                if hasPicture {
                    let angle = part + v[5] + turn
                    point.u = Float(0.5 + 0.5 * BCMath.cosine(angle) / v[4] * aspect)
                    point.v = Float(0.5 + 0.5 * BCMath.sine(angle) / v[4])
                }
                points.append(point)
            }
            batch.add(.fan, points, abs(scope[additive]) >= 1 ? .add : .mix, texture: hasPicture ? registers == nil ? PMBatch.oldPicture : PMBatch.picture : PMBatch.plain)
            guard v[17] * share > 0 else { continue }
            // butterchurn wants to draw a thick border like the other thick lines, but it asks the wrong shader for the shift: all four are at one place.
            // The border keeps the blending of the shape.
            for _ in 0..<(abs(scope[thick]) >= 1 ? 4 : 1) {
                batch.add(.lineStrip, points.dropFirst().map { PMVertex(x: $0.x, y: $0.y, color: line) }, abs(scope[additive]) >= 1 ? .add : .mix, texture: PMBatch.flat)
            }
        }
    }
}
