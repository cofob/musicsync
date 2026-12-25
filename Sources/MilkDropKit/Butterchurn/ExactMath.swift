#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// Sine, exponent and the like with the `Double` nearest to the true value, as Chrome computes them. The C library of
/// each system is wrong in the last bit for some numbers, for others on each, and a preset that puts a result into its
/// next step 500 times a frame shows that. All here comes from a sine, a cosine and an exponent with about 75 bits. A
/// quick path with 65 bits comes first and is enough when the rounding is clear, which it nearly always is.
enum ExactMath {
    /// The sum of two numbers that do not overlap.
    struct Pair {
        var high: Double, low: Double

        init(_ high: Double, _ low: Double = 0) { (self.high, self.low) = (high, low) }

        /// Exact.
        static func sum(_ a: Double, _ b: Double) -> Pair {
            let sum = a + b, part = sum - a
            return Pair(sum, (a - (sum - part)) + (b - part))
        }

        /// Exact for |a| ≥ |b|.
        static func ordered(_ a: Double, _ b: Double) -> Pair {
            let sum = a + b
            return Pair(sum, b - (sum - a))
        }

        /// Exact. Many processors of the other kind have no fused product.
        static func product(_ a: Double, _ b: Double) -> Pair {
            func halves(_ x: Double) -> (Double, Double) {
                let wide = 134_217_729 * x, high = wide - (wide - x)
                return (high, x - high)
            }
            let product = a * b
            #if arch(arm64)
            return Pair(product, (-product).addingProduct(a, b))
            #else
            let (a1, a2) = halves(a), (b1, b2) = halves(b)
            return Pair(product, ((a1 * b1 - product) + a1 * b2 + a2 * b1) + a2 * b2)
            #endif
        }

        static prefix func - (a: Pair) -> Pair { Pair(-a.high, -a.low) }
        static func - (a: Pair, b: Pair) -> Pair { a + -b }
        static func + (a: Pair, b: Pair) -> Pair {
            let high = sum(a.high, b.high), low = sum(a.low, b.low), middle = ordered(high.high, high.low + low.high)
            return ordered(middle.high, middle.low + low.low)
        }

        static func * (a: Pair, b: Pair) -> Pair {
            let high = product(a.high, b.high)
            return ordered(high.high, high.low + (a.high * b.low + a.low * b.high))
        }

        static func / (a: Pair, b: Pair) -> Pair {
            let first = a.high / b.high, rest = a - b * Pair(first), second = rest.high / b.high
            return ordered(first, second) + Pair((rest - b * Pair(second)).high / b.high)
        }
    }

    private static let pi = [0x1.921fb54442d18p+1, 0x1.1a62633145c07p-53, -0x1.f1976b7ed8fbcp-109, 0x1.4cf98e804177dp-163]
    private static let logOf2 = [0x1.62e42fefa39efp-1, 0x1.abc9e3b39803fp-56, 0x1.7b57a079a1934p-111]
    private static let sixth = Pair(1) / Pair(6), twentyFourth = Pair(1) / Pair(24)

    /// The parts of a circle and of a doubling in the tables.
    private static let circleParts = 512, rootParts = 128

    /// Sine and cosine of each part of a circle.
    private nonisolated(unsafe) static let circle: UnsafePointer<(sine: Pair, cosine: Pair)> = {
        let quarter = circleParts / 4, part = Pair(pi[0] * 2 / Double(circleParts), pi[1] * 2 / Double(circleParts))
        let eighth = (0...(quarter / 2)).map { i in
            let x = part * Pair(Double(i)), square = x * x
            var sine = Pair(0), cosine = Pair(0)
            for n in stride(from: 28, through: 2, by: -2) {
                cosine = (Pair(1) + cosine) * square / Pair(-Double(n * (n - 1)))
                sine = (Pair(1) + sine) * square / Pair(-Double(n * (n + 1)))
            }
            return (sine: x + x * sine, cosine: Pair(1) + cosine)
        }
        let result = UnsafeMutablePointer<(sine: Pair, cosine: Pair)>.allocate(capacity: circleParts)
        for i in 0..<circleParts {
            let at = i % quarter, (sine, cosine) = at <= quarter / 2 ? eighth[at] : (eighth[quarter - at].cosine, eighth[quarter - at].sine)
            (result + i).initialize(to: [(sine, cosine), (cosine, -sine), (-sine, -cosine), (-cosine, sine)][i / quarter])
        }
        return UnsafePointer(result)
    }()

    /// 2 to the power of 0 to 1.
    private nonisolated(unsafe) static let roots: UnsafePointer<Pair> = {
        let result = UnsafeMutablePointer<Pair>.allocate(capacity: rootParts)
        for i in 0..<rootParts {
            let x = Pair(logOf2[0], logOf2[1]) * Pair(Double(i) / Double(rootParts))
            (result + i).initialize(to: stride(from: 30, through: 1, by: -1).reduce(Pair(1)) { Pair(1) + $0 * x / Pair(Double($1)) })
        }
        return UnsafePointer(result)
    }()

    /// The part of a table as three numbers. The first two have 33 bits, so their products with a count below 2²⁰ are exact.
    private static func steps(_ parts: [Double], _ count: Int) -> (Double, Double, Double) {
        func short(_ x: Double) -> Double {
            let wide = 1_048_577 * x
            return wide - (wide - x)
        }
        let first = short(parts[0]), rest = Pair.sum(parts[0] - first, parts[1]), second = short(rest.high), scale = 1 / Double(count)
        return (first * scale, second * scale, ((rest.high - second) + rest.low) * scale)
    }
    private static let circleSteps = steps(pi, circleParts / 2), rootSteps = steps(logOf2, rootParts)

    /// `x` minus `count` steps, for a count below 2²⁰.
    @inline(__always) private static func rest(_ x: Double, _ count: Double, _ steps: (Double, Double, Double)) -> Pair {
        let near = Pair.sum(x - count * steps.0, -(count * steps.1))
        return Pair(near.high, near.low - count * steps.2)
    }

    /// `x` minus `count` times the constant whose parts are given, divided by `scale`.
    private static func rest(_ x: Pair, _ count: Double, _ parts: [Double], _ scale: Double) -> Pair {
        var rest = x
        for part in parts { rest = rest - Pair.product(count, part / scale) }
        return rest
    }

    /// The nearest number, nil when an error of `error` could change it.
    @inline(__always) private static func rounded(_ x: Pair, _ error: Double) -> Double? {
        let low = x.high + (x.low - error)
        return low == x.high + (x.low + error) ? low : nil
    }

    /// The sine of `x` plus `quarters` quarters of a circle.
    @inline(__always) private static func quickSine(_ x: Double, quarters: Int) -> Double? {
        guard abs(x) < 12000 else { return nil }
        let count = (x * (Double(circleParts / 2) / Double.pi)).rounded(), r = rest(x, count, circleSteps), h = r.high, s = h * h
        let start = circle[(Int(count) + quarters * (circleParts / 4)) & (circleParts - 1)], sine = start.sine.high, cosine = start.cosine.high
        let main = Pair.product(cosine, h), sum = Pair.sum(sine, main.high)
        let curve = sine * (s * (-0.5 + s * (1.0 / 24 - s / 720)) - h * r.low) + cosine * h * s * (-1.0 / 6 + s * (1.0 / 120 - s / 5040))
        return rounded(Pair.ordered(sum.high, sum.low + (main.low + start.sine.low + cosine * r.low + start.cosine.low * h + curve)), 0x1p-66)
    }

    /// The exponent of `x`, a pair with an error below 2⁻⁶⁷ of it, as a number near 1 and the power of 2 to multiply it with. For |x| < 700.
    @inline(__always) private static func quickExponent(_ x: Pair) -> (Pair, Int) {
        let count = (x.high * (Double(rootParts) / logOf2[0])).rounded(), r = rest(x.high, count, rootSteps), h = r.high, low = r.low + x.low
        let whole = Int(count), root = roots[whole & (rootParts - 1)], main = Pair.product(root.high, h), sum = Pair.ordered(root.high, main.high)
        let curve = root.high * (h * h * (0.5 + h * (1.0 / 6 + h * (1.0 / 24 + h * (1.0 / 120 + h / 720)))) + low + h * low)
        return (Pair.ordered(sum.high, sum.low + (main.low + root.low + root.low * h + curve)), (whole - whole & (rootParts - 1)) / rootParts)
    }

    /// `x` times 2 to the power of `power`, in two steps: the first alone can be above the largest number.
    @inline(__always) private static func scaled(_ x: Double, _ power: Int) -> Double {
        x * Double(sign: .plus, exponent: power / 2, significand: 1) * Double(sign: .plus, exponent: power - power / 2, significand: 1)
    }

    /// For |x| < 2⁴⁵.
    private static func circular(_ x: Double) -> (sine: Pair, cosine: Pair) {
        let half = Double(circleParts / 2), count = (x * (half / Double.pi)).rounded(), r = rest(Pair(x), count, pi, half), square = r * r, s = square.high
        let forSine = s * (1.0 / 120 + s * (-1.0 / 5040 + s * (1.0 / 362_880 - s / 39_916_800)))
        let forCosine = s * (-1.0 / 720 + s * (1.0 / 40320 + s * (-1.0 / 3_628_800 + s / 479_001_600)))
        let sine = r + r * (square * (Pair(forSine) - sixth))
        let cosine = Pair(1) + square * (Pair(-0.5) + square * (twentyFourth + Pair(forCosine)))
        let start = circle[Int(Int64(count) & Int64(circleParts - 1))]
        return (start.sine * cosine + start.cosine * sine, start.cosine * cosine - start.sine * sine)
    }

    /// For |x| < 700.
    private static func exponent(_ x: Pair) -> Pair {
        let count = (x.high * (Double(rootParts) / logOf2[0])).rounded(), r = rest(x, count, logOf2, Double(rootParts)), h = r.high
        let tail = h * h * h * (1.0 / 6 + h * (1.0 / 24 + h * (1.0 / 120 + h * (1.0 / 720 + h * (1.0 / 5040 + h / 40320)))))
        let whole = Int(count), root = roots[whole & (rootParts - 1)], square = r * r, power = (whole - whole & (rootParts - 1)) / rootParts
        let result = root + root * (r + (Pair(square.high / 2, square.low / 2) + Pair(tail)))
        return Pair(scaled(result.high, power), scaled(result.low, power))
    }

    /// For the numbers from 1e-290 to 1e290.
    private static func logarithm(_ x: Double) -> Pair {
        let near = log(x), error = Pair(x) * exponent(Pair(-near)) - Pair(1)
        return Pair(near) + (error - Pair(error.high * error.high / 2))
    }

    /// `x` to the power of `y` for x above 0.
    @inline(__always) private static func quickPower(_ x: Double, _ y: Double) -> Double? {
        let near = log(x), (back, power) = quickExponent(Pair(-near))
        // x times its exponent back is 1 and the error of `near`.
        let one = Pair.product(scaled(x, power), back.high), error = (one.high - 1) + (one.low + scaled(x, power) * back.low)
        let size = Pair.product(y, near), (result, scale) = quickExponent(Pair.ordered(size.high, size.low + y * error))
        return rounded(result, (abs(y) + 2) * 0x1p-66).map { scaled($0, scale) }
    }

    private static func isUsual(_ x: Double) -> Bool { abs(x) > 1e-290 && abs(x) < 1e290 }

    static func sine(_ x: Double) -> Double {
        guard abs(x) > 1e-8, abs(x) < 0x1p45 else { return sin(x) }
        return quickSine(x, quarters: 0) ?? circular(x).sine.high
    }
    static func cosine(_ x: Double) -> Double {
        guard abs(x) < 0x1p45 else { return cos(x) }
        return quickSine(x, quarters: 1) ?? circular(x).cosine.high
    }
    static func tangent(_ x: Double) -> Double {
        guard abs(x) > 1e-8, abs(x) < 0x1p45 else { return tan(x) }
        let (sine, cosine) = circular(x)
        return (sine / cosine).high
    }

    static func exponent(_ x: Double) -> Double {
        guard abs(x) < 700 else { return exp(x) }
        let (result, power) = quickExponent(Pair(x))
        return rounded(result, 0x1p-66).map { scaled($0, power) } ?? exponent(Pair(x)).high
    }
    static func logarithm(_ x: Double) -> Double { x != 1 && x > 0 && isUsual(x) ? logarithm(x).high : log(x) }

    static func power(_ x: Double, _ y: Double) -> Double {
        if y == 1 || x == 1 { return x }
        let near = pow(x, y)
        guard y != 0, abs(x) != 1, isUsual(x), isUsual(near) else { return near }
        if y == 0.5 { return x.squareRoot() }
        if y == y.rounded(), abs(y) <= 64 {
            var result = Pair(1), step = Pair(x), left = Int(abs(y))
            while left > 0 {
                if left & 1 == 1 { result = result * step }
                left >>= 1
                if left > 0 { step = step * step }
            }
            result = y < 0 ? Pair(1) / result : result
            return result.high.isFinite ? result.high : near
        }
        if let quick = quickPower(abs(x), y) { return near < 0 ? -quick : quick }
        let size = Pair(y) * logarithm(abs(x))
        guard abs(size.high) < 660 else { return near }
        return near < 0 ? -exponent(size).high : exponent(size).high
    }

    static func arcSine(_ x: Double) -> Double {
        let near = asin(x)
        guard abs(x) > 1e-8, abs(x) < 1 else { return near }
        let (sine, cosine) = circular(near)
        return (Pair(near) + (Pair(x) - sine) / cosine).high
    }

    static func arcCosine(_ x: Double) -> Double {
        let near = acos(x)
        guard abs(x) < 1 else { return near }
        let (sine, cosine) = circular(near)
        return (Pair(near) + (cosine - Pair(x)) / sine).high
    }

    static func arcTangent(_ x: Double) -> Double { abs(x) > 1e-8 && isUsual(x) ? arcTangent(x, 1) : atan(x) }

    static func arcTangent(_ y: Double, _ x: Double) -> Double {
        let near = atan2(y, x)
        guard isUsual(x), isUsual(y), abs(near) > 1e-290 else { return near }
        // Of about the same size, so that no product leaves the range.
        let scale = Double(sign: .plus, exponent: -max(x.exponent, y.exponent), significand: 1), x = Pair(x * scale), y = Pair(y * scale)
        let (sine, cosine) = circular(near)
        return (Pair(near) + (y * cosine - x * sine) / (x * cosine + y * sine)).high
    }
}
