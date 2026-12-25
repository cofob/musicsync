import Foundation
@testable import MilkDropKit
import Testing

/// The shaders of known presets come from the code of the original's compiler. These tests write such code as assembly.
@Suite struct OriginalCodeTests {
    /// The instructions of Direct3D 9 for lines such as `mad r0.xy, -r1, c0.x, t0`.
    private static func assemble(_ text: String) throws -> [UInt32] {
        let codes: [String: UInt32] = ["mov": 1, "add": 2, "mad": 4, "mul": 5, "rcp": 6, "rsq": 7, "dp3": 8, "min": 10, "max": 11, "exp": 14, "log": 15,
                                       "lrp": 18, "frc": 19, "pow": 32, "abs": 35, "rep": 38, "endrep": 39, "defi": 48, "texld": 66, "def": 81, "cmp": 88, "dp2add": 90]
        let types: [Character: UInt32] = ["r": 0, "v": 1, "c": 2, "t": 3, "o": 8, "s": 10, "i": 7], letters = Array("xyzw")
        func operand(_ text: Substring, target: Bool = false) throws -> UInt32 {
            let isNegative = text.hasPrefix("-"), parts = text.drop { $0 == "-" }.split(separator: ".")
            let name = parts[0].replacingOccurrences(of: "oC", with: "o"), type = try #require(types[name.first!]), number = try #require(UInt32(name.dropFirst()))
            var token = 1 << 31 | (type & 7) << 28 | (type & 0x18) << 8 | number
            let part = parts.count > 1 ? parts[1].map { UInt32(letters.firstIndex(of: $0)!) } : [0, 1, 2, 3]
            if target { for c in part { token |= 1 << (16 + c) } } else { for n in 0..<4 { token |= part[min(n, part.count - 1)] << UInt32(16 + 2 * n) } }
            return isNegative ? token | 1 << 24 : token
        }
        return try text.split(separator: "\n").flatMap { line -> [UInt32] in
            let words = line.replacingOccurrences(of: ",", with: " ").split(separator: " "), names = words[0].split(separator: "_"), code = try #require(codes[String(names[0])])
            guard words.count > 1 else { return [code] }
            var target = try operand(words[1], target: true)
            if code == 48 { return [code | 5 << 24, target] + (try words.dropFirst(2).map { UInt32(bitPattern: try #require(Int32($0))) }) }
            if names.count > 1 { target |= 1 << 20 } // _sat
            let rest = code == 81 ? try words.dropFirst(2).map { try #require(Float($0)).bitPattern } : try words.dropFirst(2).map { try operand($0) }
            return [code | UInt32(rest.count + 1) << 24, target] + rest
        }
    }

    /// What the renderer gets for this code. `c0` is `_c2` (time ...), `c1` is `_qa`, `s0` the last frame, `s1` a noise.
    private func shader(_ text: String, _ language: ShaderLanguage = .d3d, stage: ShaderStage = .warp, constants: [(String, Int)] = [("_c2", 0), ("_qa", 1)]) throws -> String {
        var code = try #require(OriginalCode([0] + (try Self.assemble(text + "\nmov oC0, r0"))))
        code.samplers = [0: "sampler_main", 1: "sampler_noise_hq"]
        code.constants = constants.map { .init(name: $0.0, first: $0.1, count: 1) }
        let generator = MSLGenerator(allowInternal: false, stage: stage, language: language)
        let all = try generator.generate(code)
        let start = try #require(all.range(of: OriginalCode.marker))
        return String(all[start.lowerBound...])
    }

    @Test func keysAreThoseOfTheTable() {
        // As `key` in scripts/original-shaders.py.
        #expect(OriginalCode.key("shader_body { ret = 1; }", .warp, version: 2) == 0xec2d2f401135ca5)
        #expect(OriginalCode.key("shader_body { ret = 1; }", .comp, version: 3) == 0x6cb6be19968f9163)
    }

    @Test func readsTheTable() throws {
        // A sampler `s` at s3, `_qa` with two registers at c1, then `mov r0, v0`.
        let mov = try Self.assemble("mov r0, v0")
        let code = try #require(OriginalCode([2, 3 << 16 | 3, 1 << 16 | 1, 0x73, 1 << 16 | 2, 2 << 16 | 1, 0x61715F] + mov))
        #expect(code.samplers == [3: "s"])
        #expect(code.constants.map(\.name) == ["_qa"] && code.constants[0].first == 1 && code.constants[0].count == 2)
        #expect(code.words == mov)
        for cut in [[], [1], [1, 3], [1, 3, 1 << 16 | 2, 0x73]] as [[UInt32]] { #expect(OriginalCode(cut) == nil) }
        let bytes = [UInt8]("MDOS".utf8) + [255, 0, 0, 0]
        #expect(bytes.withUnsafeBytes { OriginalCode.use($0) } == false)
    }

    @Test func allLanguagesGetTheSameOperations() throws {
        for language in [ShaderLanguage.d3d, .gles] {
            let code = try shader("mul r1.xy, t0, c0.x\ntexld r1, r1, s0\nadd r0, r1, c1", language)
            #expect(code.contains("r1.xy = ") && code.contains("r0.xyzw = r1.xyzw + c1.xyzw;"))
            #expect(code.contains("#ifdef MD_MISSING"))
        }
        #expect(throws: HLSLError.self) { try shader("texld r0, t0, s7") }
    }

    @Test func sumsOfProductsRoundAsTheDriver() throws {
        // `a * c + b * d`: the first product joins the sum.
        let first = try shader("mul r1.x, t1.x, c0.x\nmul r1.y, t1.y, c0.y\nadd r0.x, r1.x, r1.y")
        #expect(first.contains("s1a = t1.x, s1b = c0.x;") && first.contains("r0.x = mad(s1a, s1b, r1.y);"))
        // Something else reads the first one, so the second one does.
        let second = try shader("mul r1.x, t1.x, c0.x\nmul r1.y, t1.y, c0.y\nadd r0.x, r1.x, r1.y\nadd r0.y, r1.x, c0.z")
        #expect(second.contains("r0.x = r1.x + r1.y;"))
        // `a * s + b * s` is `(a + b) * s` in both drivers.
        #expect(try shader("mul r1.x, t1.x, c0.x\nmul r1.y, t1.y, c0.x\nadd r0.x, r1.x, r1.y").contains("r0.x = r1.x + r1.y;"))
        // Behind the test for a missing factor the driver does not see it, so it is written.
        let tested = try shader("mul r1.x, t0.x, c0.x\nmul r1.y, t0.y, c0.x\nadd r0.x, r1.x, r1.y")
        #expect(tested.contains("s3 = s1a + s2a;") && tested.contains("r0.x = MD_PART(s3, s1b) * MD_PART(s1b, s3);"))
    }

    /// The drivers of GLES join operations as they like, or none, so the code says which.
    @Test func theCodeForGLESWritesEachJoinedOperation() throws {
        func code(_ text: String) throws -> String { try shader(text, .gles) }
        #expect(try code("mad r0.x, t1.x, c0.x, c0.y").contains("r0.x = MD_JOIN(t1.x, c0.x, c0.y);"))
        #expect(try code("mul r1.x, t1.x, c0.x\nadd r0.x, r1.x, c0.y").contains("r0.x = MD_JOIN(s1a, s1b, c0.y);"))
        #expect(try code("mul r1.x, t1.x, c0.x\nadd r0.x, c0.y, -r1.x").contains("r0.x = MD_JOIN(-s1a, s1b, c0.y);"))
        // Sums alone may read it more than once, but nothing else.
        let sums = "mul r1.x, t1.x, c0.x\nadd r0.x, r1.x, c0.y\nadd r0.y, r1.x, c0.z"
        #expect(try code(sums).contains("r0.y = MD_JOIN(s1a, s1b, c0.z);"))
        #expect(try code(sums + "\nfrc r0.z, r1.x").contains("r0.x = r1.x + c0.y;"))
        // A joined operation with a factor of 1 or -1 is such a sum.
        let ones = "def c5, 1, -1, 2, 0\nmul r1.w, t1.x, c0.x\nmad r0.xy, t0, c5, -r1.w"
        #expect(try code(ones).contains("float2(MD_JOIN(-s1a, s1b, t0.x), MD_JOIN(-s1a, s1b, (-t0.y)))"))
        #expect(!(try code(ones + "\nmad r0.z, t0.x, c5.z, -r1.w")).contains("s1a, s1b, t0.x"))
        #expect(try code("mul r1.x, t1.x, c0.x\nmul r1.y, t1.y, c0.x\nadd r0.x, r1.x, r1.y").contains("s3 = s1a + s2a;"))
        #expect(try code("mov r0, t1").contains("MD_EXACT float4 r0"))
    }

    /// What the driver of Direct3D 9 makes of a shader. The one of Direct3D 11 does it by itself, so only the explicit code says it.
    @Test func theCodeForGLESHasTheAlgebraOfTheDriver() throws {
        func code(_ text: String) throws -> String { try shader(text, .gles) }
        // A dot product joins its products one after the other.
        #expect(try code("dp3 r0.x, t1, c0").contains("MD_JOIN(t1.z, c0.z, MD_JOIN(t1.y, c0.y, t1.x * c0.x))"))
        // Two numbers of the code become one.
        let numbers = "def c5, 3, 0.5, 1, 0\n"
        #expect(try code(numbers + "mul r1.x, t1.x, c5.x\nmul r0.x, r1.x, c5.y").contains("1.5"))
        #expect(!(try shader(numbers + "mul r1.x, t1.x, c5.x\nmul r0.x, r1.x, c5.y")).contains("1.5"))
        // The common term of two sums goes away, if nothing else reads them.
        let sums = numbers + "add r1.x, t1.x, c5.z\nadd r1.y, -t1.y, c5.z\nadd r0.x, r1.x, -r1.y"
        #expect(!(try code(sums)).contains("r0.x = r1.x + (-r1.y);"))
        #expect(try code(sums + "\nmov r0.y, r1.x\nmov r0.z, r1.y").contains("r0.x = r1.x + (-r1.y);"))
    }

    @Test func theCodeForGLESWritesShortLoopsOut() throws {
        let loop = "defi i0, 3, 0, 0, 0\nmov r0, t1\nrep i0\nadd r0.x, r0.x, c0.x\nendrep"
        #expect(try shader(loop).contains("for (int n1 = 0; n1 < i0; n1++)"))
        let code = try shader(loop, .gles)
        #expect(!code.contains("for (int") && code.components(separatedBy: "+ c0.x").count == 4)
    }

    @Test func simplifiesAsTheDriver() throws {
        let increment = "def c5, 1, 2, 0, 0\nadd r1.x, t1.x, c5."
        #expect(try shader(increment + "x\nmul r0.x, r1.x, t1.x").contains("r0.x = mad(t1.x, t1.x, t1.x);"))
        #expect(try shader(increment + "y\nmul r0.x, r1.x, t1.x").contains("r0.x = r1.x * t1.x;"))
        #expect(try shader("rcp r1.x, t1.x\nrcp r0.x, r1.x").contains("r0.x = s1;"))
        #expect(try shader("exp r1.x, t1.x\nrcp r0.x, r1.x").contains("r0.x = md_exp2(-s1);"))
        #expect(!(try shader("exp r1.x, t1.x\nrcp r0.x, r1.x\nadd r0.y, r1.x, c0.x")).contains("-s1"))
        let power = try shader("pow r1.x, t1.x, c0.x\nrcp r0.x, r1.x", .gles)
        #expect(power.contains("s1 = md_exponent(t1.x, c0.x);") && power.contains("exp2(-s1);"))
        // It looks through copies.
        let copied = "mul r1.x, t1.x, c0.x\nmov r1.z, -r1.x\nadd r0.x, r1.z, c0.y"
        #expect(try shader(copied, .gles).contains("r0.x = MD_JOIN((-s1a), s1b, c0.y);"))
        #expect(!(try shader(copied + "\nmul r0.y, r1.x, t1.y", .gles)).contains("MD_JOIN((-s1a)"))
        #expect(!(try shader(copied)).contains("mad("))
        // A joined operation with a factor of 1 or -1 is a sum, whose number goes together with the next one, for each component alone.
        let sums = "def c5, -1, 0.996, 1, 0\nmad r1.x, -t1.x, c5.x, c5.x\nmov r1.y, t1.y\nadd r0.xy, r1, c5.y"
        #expect(try shader(sums, .gles).contains("r0.xy = float2(s1a + -0.004000008, r1.y + c5.y);"))
        #expect(!(try shader(sums)).contains("s1a"))
        // The number 0 of a joined operation goes away, so its product joins the next sum.
        let zero = "def c5, 0.9, 0, 0.05, 0.45\nmad r1.xy, t0, c5.x, c5.wyzw\nadd r0.xy, r1, c5.z"
        #expect(try shader(zero, .gles).contains("r0.xy = float2(r1.x + c5.z, MD_JOIN(s1a.y, s1b.y, c5.z));"))
        #expect(try shader(zero).contains("r0.xy = r1.xy + c5.zz;"))
        // `(x * 0.03) * 0.49 + (x * 0.03) * 0.32` is `x * 0.0243`, but `(x * 0.49) + (x * 0.32)` stays, also in a dot product.
        let numbers = "def c5, 0.03, 0.32, 0.49, 0.29\nmul r1.x, t1.x, c5.x\n"
        let grouped = try shader(numbers + "mul r2.x, r1.x, c5.y\nmad r0.x, r1.x, c5.z, r2.x", .gles)
        #expect(grouped.contains(" = 0.0243 * s1a;"))
        #expect(try shader(numbers + "dp3 r0.x, r1.x, c5.yzww", .gles).contains(" = 0.0243 * s1a;"))
        #expect(try shader("def c5, 0.03, 0.32, 0.49, 0.29\ndp3 r0.x, t1.x, c5.yzww", .gles).contains("MD_JOIN(t1.x, c5.w, MD_JOIN(t1.x, c5.z, t1.x * c5.y))"))
        // A sum of two products with a common factor is a product for the next sum.
        let sum = try shader("mul r1.x, t1.x, c0.x\nmul r2.x, t1.x, c0.y\nadd r1.x, r1.x, r2.x\nadd r0.x, r1.x, c0.z", .gles)
        #expect(sum.contains("r0.x = MD_JOIN(") && sum.contains(", c0.z);") && !sum.contains("\n\n    MD_EXACT"))
        let twice = "def c5, 1, 0, 0, 0\nadd r1.x, -t1.x, c5.x\nadd r0.x, -r1.x, c5.x"
        #expect(try shader(twice).contains("r0.x = -s1a;") && shader(twice, .gles).contains("r0.x = -s1a;"))
        let mixed = "def c5, 1, 0, 0, 0\nadd r1.x, -t1.x, t1.z\nmov r1.yz, t1\nadd r2.xyz, -r1, c5.x\nadd r0.x, -r2.y, c5.x"
        #expect(try shader(mixed.replacingOccurrences(of: "mov r1.yz, t1", with: "mov r1.yz, t1\nmov r1.x, r1.x"), .gles).contains("r0.x = -s1a.y;"))
    }

    @Test func rootsOfZeroAndInfinity() throws {
        #expect(try shader("rsq r1.x, t1.x\nrcp r0.x, r1.x").contains("r0.x = (r1.x >= 1e19 ? 0.0 : md_rcp(r1.x));"))
        // The fraction of infinity is missing, but `x - fract(x)` is a floor and keeps it.
        #expect(try shader("rcp r1.x, t1.x\nfrc r0.x, r1.x").contains("r0.x = fract(md_bounded(r1.x));"))
        #expect(!(try shader("rcp r1.x, t1.x\nmul r2.x, r1.x, c0.x\nfrc r3.x, r2.x\nadd r0.x, r2.x, -r3.x")).contains("md_bounded"))
    }

    /// The compiler of a browser joins what is not hidden.
    @Test func theWholePartNeedsTheRoundedProduct() throws {
        #expect(try shader("mul r1.x, t1.x, c0.x\nfrc r1.y, r1.x\nmad r0.x, t1.x, c0.x, -r1.y", .gles).contains("r0.x = MD_KEEP(t1.x * c0.x) + (-r1.y);"))
    }

    @Test func sumsWithZeroAreCopies() throws {
        // `x + 0`, `0 * y + x` and a dot product with zeros leave a product that the next sum joins.
        let zero = "def c5, 0, 0.6, 0.3, 0\nmul r1.x, t1.x, c0.x\n", joined = "MD_JOIN(s1a, s1b, c0.y);"
        for sum in ["add r2.x, r1.x, c5.x", "add r2.x, c5.x, r1.x", "mad r2.x, t1.y, c5.x, r1.x", "mul r3.x, t1.y, c5.x\nadd r2.x, r1.x, r3.x"] {
            #expect(try shader(zero + sum + "\nadd r0.x, r2.x, c0.y", .gles).contains(joined))
        }
        #expect(try shader("def c5, 0, 0.6, 0.3, 0\ndp3 r2.x, t1, c5.xyxw\nadd r0.x, r2.x, c0.y", .gles).contains("r0.x = MD_JOIN(s2a, s2b, c0.y);"))
        #expect(try shader("def c5, 0, 0.6, 0.3, 0\ndp2add r0.x, t1, c0, c5.x", .gles).contains("r0.x = MD_JOIN(t1.y, c0.y, t1.x * c0.x);"))
        // `x * 0 + 0.6` is a number, so `(y * 0.3) * 0.6` is `y * 0.18`.
        #expect(try shader("def c5, 0, 0.6, 0.3, 0\nmad r1.x, t1.x, c5.x, c5.y\nmul r2.x, t1.y, c5.z\nmul r0.x, r2.x, r1.x", .gles).contains("0.18"))
        // The components are apart from each other, and the driver of Direct3D 11 does this itself.
        #expect(try shader("def c5, 0, 0.6, 0.3, 0\nadd r0.xy, t1, c5", .gles).contains("r0.xy = float2(t1.x, t1.y + c5.y);"))
        #expect(try shader("def c5, 0, 0.6, 0.3, 0\nadd r0.xy, t1, c5").contains("r0.xy = t1.xy + c5.xy;"))
    }

    @Test func aProductWithTheInverseOfItsFactorIsShorter() throws {
        // `x * ((1 / x) * w)` is w, also if something else reads the product, but not in a joined operation or with a minus.
        let product = "rcp r1.x, t1.x\nmul r1.y, r1.x, c0.x\n"
        for language in [ShaderLanguage.d3d, .gles] {
            #expect(try shader(product + "mul r0.x, t1.x, r1.y\nadd r0.y, r1.y, c0.y", language).contains("s1b = c0.x;"))
            #expect(try shader(product + "mul r0.x, t1.x, r1.y", language).contains("r0.x = s1b;"))
            #expect(try shader(product + "mul r0.x, -t1.x, r1.y", language).contains("r0.x = (-t1.x) * r1.y;"))
            #expect(try shader(product + "mul r0.x, t1.y, r1.y", language).contains("r0.x = t1.y * r1.y;"))
            // The components are apart from each other.
            #expect(try shader("rcp r1.x, t1.x\nmul r1.yz, r1.x, c0.xxyw\nmul r0.yz, t1.xxyw, r1", language).contains("r0.yz = float2(s1b.x, t1.y * r1.z);"))
        }
        #expect(try shader(product + "mad r0.x, t1.x, r1.y, c0.y", .gles).contains("r0.x = MD_JOIN(t1.x, r1.y, c0.y);"))
        #expect(try shader(product + "mov r1.x, c0.z\nadd r1.x, r1.x, t1.y\nmul r0.x, r1.x, r1.y", .gles).contains("r0.x = r1.x * r1.y;"))
    }

    @Test func aFactorOfBothPartsGroupsBehindTests() throws {
        // `(t.x * a) * b + t.y * a` is `(t.x * b + t.y) * a`, also behind the tests for a missing factor, in a `mad` too.
        let code = "mul r1.x, t0.x, c0.x\nmul r2.x, t0.y, c0.x\nmad r0.x, r1.x, c0.y, r2.x"
        for (language, join) in [(ShaderLanguage.d3d, "mad"), (.gles, "MD_JOIN")] {
            let text = try shader(code, language)
            #expect(text.contains("s3 = \(join)(MD_PART(s1a, c0.y), MD_PART(c0.y, s1a), s2a);"))
            #expect(text.contains("s4 = MD_PART(s3, s1b) * MD_PART(s1b, s3);") && text.contains("r0.x = s4;"))
        }
    }

    @Test func interpolationsAreASumAndAJoinedOne() throws {
        // `lrp` is `(a - b) * s + b`. A product that is a joins the difference, and `(b + a) - b` is a.
        let product = "mul r1.x, t1.x, c0.x\nlrp r0.x, t1.y, r1.x, c0.y", sum = "add r1.x, c0.y, t1.x\nlrp r0.x, t1.y, r1.x, c0.y"
        let gles = try shader(product, .gles)
        #expect(gles.contains("r2.x = MD_JOIN(s1a, s1b, (-c0.y));") && gles.contains("r0.x = MD_JOIN(t1.y, r2.x, c0.y);"))
        let short = try shader(sum, .gles), d3d = try shader(sum)
        #expect(short.contains("s1a = c0.y, s1b = t1.x;") && short.contains("r2.x = s1b;"))
        #expect(d3d.contains("s1a = c0.y, s1b = t1.x;") && d3d.contains("r0.x = mad(t1.y, (s1b), c0.y);"))
        // The driver of Direct3D 11 finds the product itself.
        #expect(try shader(product).contains("r0.x = mad(t1.y, (r1.x - c0.y), c0.y);"))
    }

    @Test func infinitiesThatMeetAreTrueOnes() throws {
        // 1 / uniform - 1 / uniform is missing for all pixels, and 0 times that is 0.
        let code = try shader("rcp r1.x, c0.x\nadd r1.y, r1.x, -r1.x\nmul r0.x, r1.y, t1.x")
        #expect(code.contains("r1.x = md_inverse(c0.x);") && code.contains("md_unless(r1.y, t1.x)") && code.contains("#define md_near(uv) (uv)"))
        // `x * (c ? 0 : 1)` has the sign of x, so `-x * (c ? 0 : 1) + x` can be missing.
        let choice = "def c5, 0, 1, 0, 0\nrcp r1.x, t1.x\ncmp r1.y, t1.y, c5.x, c5.y\n"
        #expect(try shader(choice + "mad r1.z, -r1.x, r1.y, r1.x\nmul r0.x, r1.z, t1.x").contains("md_unless(r1.z, t1.x)"))
        #expect(!(try shader(choice + "mad r1.z, r1.x, r1.y, r1.x\nmul r0.x, r1.z, t1.x")).contains("md_unless(r1.z"))
        // The square of a number that stands for infinity is the true one, and 0 times that needs the test.
        let square = "rcp r1.x, t1.x\nmul r1.y, r1.x, r1.x\nmul r0.x, r1.y, t1.y"
        #expect(try shader(square, .gles).contains("md_unless(r1.y, t1.y)"))
        #expect(try shader(square).contains("md_unless(r1.y, t1.y)"))
        #expect(!(try shader(square.replacingOccurrences(of: "r1.x, r1.x\n", with: "r1.x, c0.x\n"), .gles)).contains("md_unless(r1.y"))
        // The inverse of numbers in the code, or of a root, is finite.
        let step = "def c5, 0, 4, 0, 0\n"
        #expect(try shader(step + "rcp r1.x, c5.y\nadd r1.y, r1.x, -r1.x\nmul r0.x, r1.y, t1.x").contains("r0.x = r1.y * t1.x;"))
        #expect(!(try shader("rsq r1.x, t1.x\nrcp r1.y, r1.x\nfrc r0.x, r1.y")).contains("md_bounded"))
    }

    @Test func missingPlacesNeedAVariantOfTheWarpOnly() throws {
        let code = "mul r1.xy, t0, c0.x\nrsq r1.x, r1.x\nmov r0, r1"
        let warp = try shader(code), comp = try shader(code, stage: .comp)
        #expect(warp.contains("MD_PART(t0.xy, c0.xx)") && warp.contains("MD_KEPT(md_rsq(r1.x), r1.x)"))
        #expect(!comp.contains("MD_PART") && !comp.contains("MD_KEPT"))
    }

    @Test func theTextureUnitReadsHugePlacesOfTheMesh() throws {
        // A number between two constants is finite, so `md_far` must not take a huge place for an infinite one.
        let clamped = "def c5, -16, 16, 0, 1\nrcp r1.x, t1.x\nmax r1.x, r1.x, c5.x\nmin r1.x, r1.x, c5.y\nmad r2.xy, r1.x, c0.x, t0\ntexld r0, r2, s1"
        #expect(try shader(clamped).contains("md_own_far(r2"))
        #expect(try shader(clamped, .gles).contains("md_own_far(r2"))
        // One limit does not make it finite, and neither does a uniform.
        #expect(try shader(clamped.replacingOccurrences(of: "min r1.x, r1.x, c5.y\n", with: "")).contains("md_far(r2"))
        #expect(try shader(clamped.replacingOccurrences(of: "r1.x, c5.y", with: "r1.x, c0.y")).contains("md_far(r2"))
        #expect(try shader("rcp r2.xy, t1.x\ntexld r0, r2, s1").contains("md_far(r2"))
    }

    /// The driver of Direct3D 11 makes `(x + 1) - fract(x)` a `floor(x) + 1`, which has no rounding. That of Direct3D 9 calculates the sum (5517).
    @Test func hidesAFractionThatLeavesASum() throws {
        let hidden = "(md_u.timing.z < 0.0 ? 1u : 0u)", sum = "add r1.x, c0.z, c1.x\nfrc r2.x, c0.z\n"
        #expect(try shader(sum + "add r0.x, r1.x, -r2.x").contains("r0.x = r1.x + asfloat(asuint((-r2.x)) ^ \(hidden));"))
        #expect(try shader(sum + "add r0.x, -r2.x, r1.x").contains("r0.x = asfloat(asuint((-r2.x)) ^ \(hidden)) + r1.x;"))
        // The fraction stays in the sum, it is of another number, or it goes away without a sum. The own language of GLES hides all.
        #expect(!(try shader(sum + "add r0.x, r1.x, r2.x")).contains(hidden))
        #expect(!(try shader("add r1.x, c0.z, c1.x\nfrc r2.x, c0.y\nadd r0.x, r1.x, -r2.x")).contains(hidden))
        #expect(!(try shader("frc r2.x, c0.z\nadd r0.x, c0.z, -r2.x")).contains(hidden))
        #expect(!(try shader(sum + "add r0.x, r1.x, -r2.x", .gles)).contains(hidden))
        // A register that got a new value in between holds another number.
        #expect(!(try shader("mov r3.x, c0.x\nadd r1.x, r3.x, c1.x\nmov r3.x, c0.y\nfrc r2.x, r3.x\nadd r0.x, r1.x, -r2.x")).contains(hidden))
    }

    /// `1 / 0` is 1e30 in our text, and its square is the true infinity. 0 times that is 0 in Direct3D 9 (9986).
    @Test func testsTheProductOfTwoInfinities() throws {
        let square = "rcp r1.x, t1.x\nmad r2.x, r1.x, -r1.x, c0.x\n", guarded = "r0.x = md_unless(r2.x, t0.x) * "
        #expect(try shader(square + "mul r0.x, r2.x, t0.x").contains(guarded))
        #expect(try shader(square + "mad r2.x, r2.x, c0.y, c0.z\nmul r0.x, r2.x, t0.x").contains(guarded))
        #expect(!(try shader("rcp r2.x, t1.x\nmul r0.x, r2.x, t0.x")).contains(guarded))
        // The inverse root of infinity is 0. A test there would change how the driver of Direct3D 11 joins operations (4400).
        let root = square + "rsq r2.x, r2.x\nmul r0.x, r2.x, t0.x"
        #expect(!(try shader(root)).contains(guarded))
        #expect(try shader(root, .gles).contains(guarded))
        // Its fraction is missing.
        #expect(try shader(square + "frc r2.x, r2.x\nmul r0.x, r2.x, t0.x").contains(guarded))
    }

    @Test func hidesAMinusThatTheCompilerRefuses() throws {
        // `(c ? -x : y) >= 0` is an internal error of the compiler of Direct3D 11.
        let choice = "def c5, 0, 1, 0, 0\nadd r1.x, t1.x, c0.x\nmov r2.x, -r1.x\ncmp r1.y, t1.y, r2.x, r1.x\n"
        let tested = choice + "cmp r0.x, r1.y, c5.x, c5.y"
        #expect(try shader(tested).contains("r2.x = md_minus(r1.x);"))
        #expect(try shader(tested, .gles).contains("r2.x = (-r1.x);"))
        #expect(try shader(choice + "mov r0.x, r1.y").contains("r2.x = (-r1.x);"))
    }
}
