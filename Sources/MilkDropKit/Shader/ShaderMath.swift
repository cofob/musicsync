/// Float functions with the results of Direct3D 9, for which presets were written: there 0 times infinity is 0, so
/// `0 / 0`, `normalize(0)` and `pow(0, 0)` give numbers, while newer rules give NaN and a black (or stuck) picture.
/// Infinities become 1e30, which gives the same without a test at each multiplication, and leaves room: presets add and
/// scale such values before they multiply them by 0.
enum ShaderMath {
    static func source(_ language: ShaderLanguage) -> String {
        (1...4).map { n in
            let t = n == 1 ? "float" : "float\(n)"
            // Metal does not mix scalars with vectors in calls.
            func c(_ value: String) -> String { language == .metal ? "\(t)(\(value))" : value }
            let zero = c("0.0"), big = c("1e30"), small = c("-1e30"), f = language == .metal ? "inline \(t)" : t
            // Direct3D 9 has no negative zero: 0 times a negative number is 0, and 1 divided by it is positive.
            let inverse = "clamp(1.0 / b, \(small), \(big))"
            let reciprocal = switch language {
            case .metal: "select(\(inverse), \(big), b == \(zero))"
            default: "(b == 0.0 ? \(big) : \(inverse))"
            }
            // Mobile GPUs feel each step, and one test serves for 0 and for a quotient that is too large.
            let quotient = switch language {
            case .gles where n > 1: "a * MD_RCP(mix(b, \(t)(1e-30), lessThan(abs(b), \(t)(1e-30))))"
            case .gles: "a * MD_RCP(abs(b) < 1e-30 ? 1e-30 : b)"
            default: "a * \(reciprocal)"
            }
            var lines = [
                "\(f) md_div(\(t) a, \(t) b) { return clamp(\(quotient), \(small), \(big)); }",
                "\(f) md_exp(\(t) x) { return min(exp(x), \(big)); }",
                "\(f) md_exp2(\(t) x) { return min(exp2(x), \(big)); }",
                // As the compiler of Direct3D 9 writes them: the scalar instruction after a range reduction, and for
                // vectors a polynomial, whose sine of 0 is 7e-7.
                "\(f) md_sinReduced(\(t) x) { return sin(fract(x * 0.159154937 + 0.5) * 6.28318548 - 3.14159274); }",
                "\(f) md_cosReduced(\(t) x) { return cos(fract(x * 0.159154937 + 0.5) * 6.28318548 - 3.14159274); }",
                n == 1 ? "\(f) md_sin(\(t) x) { return md_sinReduced(x); }" : "\(f) md_sin(\(t) x) { \(Self.cosine("0.25", t)) }",
                n == 1 ? "\(f) md_cos(\(t) x) { return md_cosReduced(x); }" : "\(f) md_cos(\(t) x) { \(Self.cosine("0.5", t)) }",
                "\(f) md_tan(\(t) x) { return md_div(md_sin(x), md_cos(x)); }",
                // The compiler's polynomial, with 0 for (0, 0), where some drivers give NaN.
                "\(f) md_atan2(\(t) y, \(t) x) { \(t) a = abs(x); \(t) b = abs(y); \(t) r = md_div(min(a, b), max(a, b)); \(t) s = r * r; "
                    + "r = ((((0.0208350997 * s - 0.0851330012) * s + 0.180141002) * s - 0.330299497) * s + 0.999866009) * r; "
                    + "r += (1.0 - step(b, a)) * (1.57079637 - 2.0 * r); r -= (1.0 - step(\(zero), x)) * 3.14159274; "
                    + "return r * (1.0 - 2.0 * (1.0 - step(\(zero), min(x, y))) * step(\(zero), max(x, y))); }",
                "\(f) md_atan(\(t) x) { return md_atan2(x, \(language == .gles ? "\(t)(1.0)" : c("1.0"))); }",
                "\(f) md_log(\(t) x) { return max(log(abs(x)), \(small)); }",
                "\(f) md_log2(\(t) x) { return max(log2(abs(x)), \(small)); }",
                "\(f) md_log10(\(t) x) { return max(log10(abs(x)), \(small)); }",
                "\(f) md_inverseRoot(\(t) x) { return min(rsqrt(abs(x)), \(c("1e19"))); }",
                // Direct3D 9 has no square root: its compiler takes the reciprocal of the reciprocal root. The last bit differs.
                "\(f) md_sqrt(\(t) x) { return \(language == .metal ? "sqrt(abs(x))" : language == .d3d ? "rcp(rsqrt(abs(x)))" : "MD_RCP(rsqrt(abs(x)))"); }",
                // `md_pow` for exponents that can be 0.
                "\(f) md_pow0(\(t) x, \(t) y) { return md_exp2(y * md_log2(x)); }",
                "\(f) md_pow2(\(t) x) { return x * x; }",
                "\(f) md_pow3(\(t) x) { return x * x * x; }",
                "\(f) md_pow5(\(t) x) { return x * x * x * x * x; }",
                // A constant vector of exponents: the 1s keep the sign of x.
                "\(f) md_powSigned(\(t) x, \(t) y) { return mix(md_exp2(y * md_log2(x)), x, step(abs(y - 1.0), y * 0.0 + 0.0001)); }",
                "\(f) md_fmod(\(t) x, \(t) y) { \(t) r = md_div(x, y); return y * sign(r) * fract(abs(r)); }",
                // Infinity and a missing number have no fraction, and the result is missing (`MSLGenerator.placeFunction`).
                // `md_acos` has no result for minus infinity only, and `md_sinOrNone` and the others for both.
                "\(f) md_frac(\(t) x) { return fract(x) - 1e35 * step(\(c("1e20")), abs(x)); }",
                "\(f) md_sinOrNone(\(t) x) { return md_sin(x) - 1e35 * step(\(c("1e20")), abs(x)); }",
                "\(f) md_cosOrNone(\(t) x) { return md_cos(x) - 1e35 * step(\(c("1e20")), abs(x)); }",
                "\(f) md_tanOrNone(\(t) x) { return md_tan(x) - 1e35 * step(\(c("1e20")), abs(x)); }",
                // Not to even, as newer versions do.
                "\(f) md_round(\(t) x) { return floor(x + 0.5); }",
                // The compiler's own approximation, which goes on past 1.
                "\(f) md_acos(\(t) x) { \(t) a = min(abs(x), \(c("1e9"))); \(t) r = md_sqrt(1.0 - a) * (((-0.0187293 * a + 0.0742610) * a - 0.2121144) * a + 1.5707288); "
                    + "return mix(3.14159265 - r, r, step(\(zero), x)) - 1e35 * step(\(c("1e20")), -x); }",
                "\(f) md_asin(\(t) x) { return 1.57079633 - md_acos(x); }",
            ]
            // The instructions of Direct3D 9 that `OriginalCodeWriter` writes.
            // `EndlessValues` tells where a number can be infinite or missing.
            let (one, missing) = switch language {
            case .d3d: ("rcp(x)", "asfloat(0x7fc00000)")
            case .gles: ("MD_RCP(x)", "uintBitsToFloat(0x7fc00000u)")
            case .metal: ("1.0 / x", "\(t)(NAN)")
            }
            lines.append("\(f) md_bounded(\(t) x) { return " + (language == .metal ? "select(x, \(missing), abs(x) > \(c("1e20")))"
                : language == .gles && n > 1 ? "mix(x, \(t)(\(missing)), greaterThan(abs(x), \(t)(1e20)))" : "abs(x) > 1e20 ? \(missing) : x") + "; }")
            lines.append("\(f) md_unless(\(t) a, \(t) b) { return " + (language == .metal ? "select(a, \(zero), b == \(zero))"
                : language == .gles && n > 1 ? "mix(a, \(t)(0.0), equal(b, \(t)(0.0)))" : "b == 0.0 ? 0.0 : a") + "; }")
            if language == .d3d { lines.append("\(f) md_minus(\(t) x) { return asfloat(asuint(x) ^ 0x80000000u); }") }
            if n == 1 {
                let bits = switch language {
                case .d3d: "asuint"
                case .gles: "floatBitsToUint"
                case .metal: "as_type<uint>"
                }
                lines.append("\(f) md_kept(float a, float x) { return (\(bits)(x) & 0x7fffffffu) > 0x7f800000u ? x : a; }")
                lines.append("\(language == .metal ? "inline " : "")bool md_reaches(float x) { return (\(bits)(x) & 0x7fffffffu) <= 0x7f800000u && x >= 0.0; }")
                lines.append("\(f) md_inverse(float x) { return \(one); }")
                lines.append("\(f) md_power(float x, float y) { float l = log2(abs(x)); return exp2(md_unless(l, y) * md_unless(y, l)); }")
                if language == .gles { lines.append("float md_exponent(float x, float y) { float l = log2(abs(x)); return md_unless(l, y) * md_unless(y, l); }") }
                lines += ["\(f) md_rcp(float x) { return x == 0.0 ? 1e30 : \(one); }", "\(f) md_rsq(float x) { return min(rsqrt(abs(x)), 1e19); }"]
            }
            if n > 1 {
                let one = language == .metal ? "inline float" : "float"
                lines += ["\(f) md_normalize(\(t) v) { return v * min(rsqrt(abs(dot(v, v))), 1e19); }",
                          "\(one) md_length(\(t) v) { return md_sqrt(dot(v, v)); }", "\(one) md_inverseLength(\(t) v) { return md_inverseRoot(dot(v, v)); }"]
            }
            return lines.joined(separator: "\n") + "\n"
        }.joined()
    }

    private typealias Line = (text: String, name: String, uses: Set<String>)
    private static let d3d = lines(.d3d), gles = lines(.gles)
    private static func lines(_ language: ShaderLanguage) -> [Line] {
        source(language).split(separator: "\n").map { line in
            (line + "\n", String(line[..<line.firstIndex(of: "(")!].split(separator: " ").last!), names([String(line)]))
        }
    }

    /// Only the functions with these names, and those that they use. Drivers of mobile GPUs need long for the others.
    static func source(_ language: ShaderLanguage, for names: Set<String>) -> String {
        let lines = language == .d3d ? d3d : gles
        var used = names, count = 0
        while used.count != count {
            count = used.count
            for line in lines where used.contains(line.name) { used.formUnion(line.uses) }
        }
        return lines.filter { used.contains($0.name) }.map(\.text).joined()
    }

    /// The names that start with `md_`. Bytes, because characters are slow on small devices.
    static func names(_ code: [String]) -> Set<String> {
        var result = Set<String>()
        for text in code {
            let bytes = Array(text.utf8)
            var i = 0
            while i < bytes.count {
                let start = i
                while i < bytes.count, bytes[i] == 95 || (48...57).contains(bytes[i]) || (65...90).contains(bytes[i]) || (97...122).contains(bytes[i]) { i += 1 }
                if i - start > 3, bytes[start] == 109, bytes[start + 1] == 100, bytes[start + 2] == 95 {
                    result.insert(String(decoding: bytes[start..<i], as: UTF8.self))
                }
                if i == start { i += 1 }
            }
        }
        return result
    }

    /// The cosine of `x` − (0.5 − `turns`) turns.
    private static func cosine(_ turns: String, _ type: String) -> String {
        "\(type) t = fract(x * 0.159154937 + \(turns)) * 6.28318548 - 3.14159274; t *= t; "
            + "return ((((-2.52398507e-7 * t + 2.47609005e-5) * t - 0.00138883968) * t + 0.0416666418) * t - 0.5) * t + 1.0;"
    }
}
