#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// EEL math with the rules of MilkDrop's own NS-EEL2 (x87) for the edge cases. Infinities and NaN live inside an
/// expression and in compound assignments; `=` stores them as 0.
enum EELMath {
    /// Values closer than this are equal; a value closer than this to 0 is false.
    static let epsilon = 0.00001

    @inline(__always) static func isTrue(_ x: Double) -> Bool { abs(x) >= epsilon }
    @inline(__always) static func bool(_ b: Bool) -> Double { b ? 1 : 0 }

    /// What `=` stores: NS-EEL2 checks the exponent and turns infinities, NaN and denormals into 0.
    @inline(__always) static func stored(_ x: Double) -> Double { x.isNormal ? x : 0 }

    /// A result of `+ - * /` and `sqrt`. MilkDrop sets the x87 to a mantissa of 24 bits and NS-EEL2 to rounding toward
    /// 0, so `(sample * 983624912) % 1000` and code that feeds on itself give other values with full doubles.
    @inline(__always) static func single(_ x: Double) -> Double { Double(bitPattern: x.bitPattern & ~low) }
    private static let low: UInt64 = 0x1FFF_FFFF

    // The x87 cuts the exact result, while a Double is already rounded. That matters when it was rounded up to a number of
    // 24 bits: 1.4 is a little less than 7/5, so 1.4 * 5 is a little less than 7 and the x87 gives 6.9999995.
    /// `x` cut to 24 bits, where the exact result is `x + error()`. `exact`: the error is known to be 0. `finite`: the
    /// operands are, so an infinite `x` is only too large. Rounding toward 0 stops at the largest number: a fractal's
    /// `x = x*x` stays above 4, while an infinity would become 0 and start again.
    @inline(__always) private static func cut(_ x: Double, exact: Bool, finite: @autoclosure () -> Bool, error: () -> Double) -> Double {
        guard x.bitPattern & low == 0 else { return single(x) }
        if x.isInfinite { return finite() ? largest(x) : x }
        guard !exact, x != 0 else { return x }
        return towardZero(x, error())
    }
    /// An infinity that is only a too large result.
    @inline(__always) private static func largest(_ x: Double) -> Double {
        x.isInfinite ? (x < 0 ? -.greatestFiniteMagnitude : .greatestFiniteMagnitude) : x
    }
    @inline(never) private static func towardZero(_ x: Double, _ error: Double) -> Double {
        x > 0 && error < 0 || x < 0 && error > 0 ? single(Double(bitPattern: x.bitPattern - 1)) : x
    }
    /// Products and quotients of two numbers of 24 bits are either exact or not close to one.
    @inline(__always) private static func short(_ a: Double, _ b: Double) -> Bool { (a.bitPattern | b.bitPattern) & low == 0 }

    @inline(__always) static func add(_ a: Double, _ b: Double) -> Double {
        let sum = a + b
        return cut(sum, exact: false, finite: a.isFinite && b.isFinite) {
            let part = sum - a
            return (a - (sum - part)) + (b - part)
        }
    }
    @inline(__always) static func sub(_ a: Double, _ b: Double) -> Double { add(a, -b) }
    @inline(__always) static func mul(_ a: Double, _ b: Double) -> Double {
        let product = a * b
        return cut(product, exact: short(a, b), finite: a.isFinite && b.isFinite) { (-product).addingProduct(a, b) }
    }
    @inline(__always) static func div(_ a: Double, _ b: Double) -> Double {
        let quotient = a / b
        return cut(quotient, exact: short(a, b), finite: a.isFinite && b != 0) {
            let rest = a.addingProduct(-quotient, b)
            return b < 0 ? -rest : rest
        }
    }
    @inline(__always) static func sqrt(_ a: Double) -> Double {
        let root = a.squareRoot()
        return cut(root, exact: short(a, a), finite: false) { a.addingProduct(-root, root) }
    }

    /// A result that is never exact. The x87 rounds it toward 0 as well, so the sine of (nearly) half a turn is a little less
    /// than 1, and 255 times it is 254. Doubles round it to 1.
    @inline(__always) static func transcendental(_ x: Double) -> Double {
        x.bitPattern & low == 0 && x != 0 && abs(x) < 0x1p63 ? Double(bitPattern: x.bitPattern - 1) : x
    }

    /// An angle of 2^63 or more comes back unchanged from the sine of the x87.
    @inline(__always) static func sine(_ x: Double) -> Double {
        abs(x) < 1e5 || !x.isFinite ? sin(x) : abs(x) < 0x1p63 ? LargeAngle(x).sine : x
    }
    @inline(__always) static func cosine(_ x: Double) -> Double {
        abs(x) < 1e5 || !x.isFinite ? cos(x) : abs(x) < 0x1p63 ? LargeAngle(x).cosine : x
    }
    /// 2^63 and more give no result.
    @inline(__always) static func tangent(_ x: Double) -> Double {
        guard abs(x) >= 1e5 else { return tan(x) }
        guard abs(x) < 0x1p63 else { return .nan }
        let angle = LargeAngle(x)
        return angle.sine / angle.cosine
    }

    /// NS-EEL2's estimate with one Newton step; off by up to 0.2 %.
    static func invsqrt(_ x: Double) -> Double {
        let bits = Int32(bitPattern: Float(single(x)).bitPattern)
        let y = Double(Float(bitPattern: UInt32(bitPattern: 0x5F37_59DF &- bits >> 1)))
        return mul(add(mul(mul(single(x * -0.5), y), y), 1.5), y)
    }

    // The x87 compare sets the same flag for "less" and "unordered", so NaN is below, above and equal to everything,
    // and neither <=, >= nor != to anything.
    @inline(__always) static func below(_ a: Double, _ b: Double) -> Bool { !(a >= b) }
    @inline(__always) static func equal(_ a: Double, _ b: Double) -> Bool { !(abs(single(a - b)) >= epsilon) }

    @inline(__always) static func mod(_ a: Double, _ b: Double) -> Double {
        // NS-EEL2 applies fabs to both operands before an unsigned 32-bit division. A value that does not fit becomes
        // 2^31, the x87 "integer indefinite". Presets make noise out of this.
        @inline(__always) func integer(_ x: Double) -> UInt32 { abs(x) < 2_147_483_648 ? UInt32(abs(x)) : 2_147_483_648 }
        let d = integer(b)
        return d == 0 ? 0 : Double(integer(a) % d)
    }

    @inline(__always) static func pow(_ a: Double, _ b: Double) -> Double {
        #if os(Android)
        let x = Android.pow(a, b)
        #elseif os(WASI)
        let x = WASILibc.pow(a, b)
        #else
        let x = Foundation.pow(a, b)
        #endif
        // Unlike the other functions, the original's `pow` rounds to the nearest: the fraction of the exponent of 2, and
        // then the power of it. Code like `(pow(rad, 1.8) + .05) / rad` can enlarge the difference.
        if x.isInfinite, a != 0, a.isFinite, b.isFinite { return largest(x) }
        let size = abs(x)
        guard size < 1e308, size > 1e-307, a != 0, b != 0 else { return x }
        let exponent = b * log2(abs(a)), whole = exponent.rounded(.toNearestOrEven)
        // 1 to the power of infinity is 1, but gets here as 0 * infinity.
        guard whole.isFinite else { return x }
        let power = Double(Float(exp2(Double(Float(exponent - whole)))))
        return Double(sign: x < 0 ? .minus : .plus, exponent: Int(whole), significand: 1) * power
    }

    @inline(__always) static func exponential(_ x: Double) -> Double { x.isFinite ? largest(exp(x)) : exp(x) }

    /// The other side of a right triangle, for `asin` and `acos`. The original takes both from an arctangent, with 24-bit
    /// steps rounded to the nearest.
    @inline(__always) private static func side(_ x: Double) -> Double {
        let below = Float(1 - x), above = Float(1 + x)
        return Double((below * above).squareRoot())
    }

    @inline(__always) static func asin(_ x: Double) -> Double { atan2(x, side(x)) }
    @inline(__always) static func acos(_ x: Double) -> Double { atan2(side(x), x) }

    @inline(__always) static func sigmoid(_ a: Double, _ b: Double) -> Double {
        // Measured in the original: the sum has 24 bits, but the product and the quotient all bits. `1 - sigmoid(x, 100)` shows them.
        let t = add(1, exp(-a * b))
        return abs(t) > epsilon ? 1 / t : 0
    }

    @inline(__always) static func sign(_ x: Double) -> Double { x > 0 ? 1 : x == 0 ? 0 : -1 }

    /// A random number in `0..<max(floor(n), 1)`, not rounded: MilkDrop builds ns-eel2 without
    /// NSEEL_EEL1_COMPAT_MODE, so `nseel_int_rand` returns `genrand * x` (projectM agrees; butterchurn floors it).
    @inline(__always) static func rand(_ n: Double, _ random: () -> Double) -> Double {
        random() * max(n.rounded(.down), 1)
    }

    /// The integer `&` and `|` work on: 64 bits, rounded toward 0.
    @inline(__always) static func integer(_ x: Double) -> Int64 { abs(x) < 0x1p63 ? Int64(x) : .min }

    /// The cell of `megabuf(x)`: -1 is cell 0. A value that does not fit becomes the "integer indefinite".
    @inline(__always) static func index(_ x: Double) -> Int32 {
        let i = add(x, epsilon)
        return abs(i) < 0x1p31 ? Int32(i) : .min
    }

    /// How often `loop(x, ...)` runs.
    @inline(__always) static func iterations(_ x: Double) -> Double {
        x >= 1 ? Swift.min(x.rounded(.down), EELCompiler.maxIterations) : 0
    }
}

/// The operations that depend on the rounding of the x87.
protocol EELRounding {
    static func add(_ a: Double, _ b: Double) -> Double
    static func sub(_ a: Double, _ b: Double) -> Double
    static func mul(_ a: Double, _ b: Double) -> Double
    static func div(_ a: Double, _ b: Double) -> Double
    static func sqrt(_ a: Double) -> Double
    static func invsqrt(_ x: Double) -> Double
    static func equal(_ a: Double, _ b: Double) -> Bool
    static func mod(_ a: Double, _ b: Double) -> Double
    static func integer(_ x: Double) -> Int64
    static func index(_ x: Double) -> Int32
    static func iterations(_ x: Double) -> Double
    static func transcendental(_ x: Double) -> Double
}

/// Rounding toward 0, which NS-EEL2 sets for each block of code.
extension EELMath: EELRounding {}

/// Rounding to the nearest. `pow` with NaN goes through the C library's error handling, which leaves the x87 like this
/// until the block of code ends. Presets do that with 0 / 0 in the first frames.
enum EELNearest: EELRounding {
    /// `x` rounded to 24 bits, where the exact result is `x + error()`.
    @inline(__always) private static func round(_ x: Double, _ error: () -> Double) -> Double {
        let low: UInt64 = 0x1FFF_FFFF, half: UInt64 = 0x1000_0000, bits = x.bitPattern, rest = bits & low
        guard x.isFinite, rest != 0 else { return x }
        var up = rest > half
        if rest == half {
            let e = x < 0 ? -error() : error()
            up = e > 0 || e == 0 && bits & (low + 1) != 0
        }
        return Double(bitPattern: (bits & ~low) + (up ? low + 1 : 0))
    }

    static func add(_ a: Double, _ b: Double) -> Double {
        let sum = a + b
        return round(sum) {
            let part = sum - a
            return (a - (sum - part)) + (b - part)
        }
    }
    static func sub(_ a: Double, _ b: Double) -> Double { add(a, -b) }
    static func mul(_ a: Double, _ b: Double) -> Double {
        let product = a * b
        return round(product) { (-product).addingProduct(a, b) }
    }
    static func div(_ a: Double, _ b: Double) -> Double {
        let quotient = a / b
        return round(quotient) {
            let rest = a.addingProduct(-quotient, b)
            return b < 0 ? -rest : rest
        }
    }
    static func sqrt(_ a: Double) -> Double {
        let root = a.squareRoot()
        return round(root) { a.addingProduct(-root, root) }
    }
    static func invsqrt(_ x: Double) -> Double {
        let bits = Int32(bitPattern: Float(x).bitPattern)
        let y = Double(Float(bitPattern: UInt32(bitPattern: 0x5F37_59DF &- bits >> 1)))
        return mul(add(mul(mul(mul(x, -0.5), y), y), 1.5), y)
    }
    static func equal(_ a: Double, _ b: Double) -> Bool { !(abs(sub(a, b)) >= EELMath.epsilon) }
    static func mod(_ a: Double, _ b: Double) -> Double { EELMath.mod(a.rounded(.toNearestOrEven), b.rounded(.toNearestOrEven)) }
    static func integer(_ x: Double) -> Int64 { EELMath.integer(x.rounded(.toNearestOrEven)) }
    static func index(_ x: Double) -> Int32 {
        let i = add(x, EELMath.epsilon).rounded(.toNearestOrEven)
        return abs(i) < 0x1p31 ? Int32(i) : .min
    }
    static func iterations(_ x: Double) -> Double { EELMath.iterations(x.rounded(.toNearestOrEven)) }
    static func transcendental(_ x: Double) -> Double { x }
}

/// The sine and cosine of a large angle as the x87 gives them. It takes turns off the angle with a pi of 66 bits. For 10^17 the
/// sine differs in the fourth digit, and presets with `pow(6.28, 21)` make noise that way.
///
/// The x87 leaves 2^63 and more to the program. The C library of the original takes the rest of a division by its 64-bit pi
/// times 2^62 there, for the quotient that is nearest.
struct LargeAngle {
    private var angle: Double, more: Double

    init(_ x: Double) {
        (angle, more) = (x, 0)
        if abs(x) >= 0x1p63, x.isFinite {
            let divisor: UInt64 = 0xC90F_DAA2_2168_C235
            var rest = x.significandBitPattern | 1 << 52, shift = Int(x.exponent) - 52
            while shift > 0 {
                let step = min(shift, 63)
                rest = divisor.dividingFullWidth(rest.multipliedFullWidth(by: 1 << UInt64(step))).remainder
                shift -= step
            }
            let nearest = rest > divisor / 2 ? -Int64(divisor - rest) : Int64(rest)
            // The rest has up to 63 bits, and a Double holds 53.
            angle = Double(nearest)
            more = Double(nearest - Int64(angle))
            if x < 0 { (angle, more) = (-angle, -more) }
        }
        more += angle * 1.2874146789751208e-21 // pi / (its first 66 bits) - 1
    }

    var sine: Double { sin(angle) * cos(more) + cos(angle) * sin(more) }
    var cosine: Double { cos(angle) * cos(more) - sin(angle) * sin(more) }
}
