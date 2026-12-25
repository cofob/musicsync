@testable import MilkDropKit
import Testing

/// What presets do in projectM and butterchurn and not in MilkDrop. The numbers are those that these programs gave (`Renderer/COMPATIBILITY.md`).
@Suite struct CompatibilityTests {
    private func projectM(_ code: String, _ name: String) throws -> Double {
        let budget = EELBudget(), scope = PMScope(PMGlobals(budget: budget) { 0.5 }, budget: budget)
        try PMCode.compile(code, in: scope)?.run()
        return scope.variable(name).pointee
    }

    private func butterchurn(_ code: String, _ name: String, isOld: Bool = true, _ values: [String: Double] = [:]) throws -> Double {
        let budget = EELBudget(), names = BCNames(), program = try BCCode(code, isOld: isOld, names: names), slot = names.slot(name)
        for name in values.keys { _ = names.slot(name) }
        var state = BCState(names.count, memory: BCMemory(budget: budget), globals: BCMemory(budget: budget))
        for (name, value) in values { state.values[names.slot(name)] = value }
        program.run(&state) { 0.55 }
        return state.values[slot]
    }

    @Test(arguments: [
        ("x=1; y=x+(x=3);", "y", 6), ("if(1,x,y)=2;", "x", 2), ("a=3; b=2; c=7; a*b=c;", "a", 3), ("x=1/0;", "x", 0), ("x=sqrt(-4);", "x", 2),
        ("x=7%0;", "x", 0),
    ] as [(String, String, Double)]) func codeOfProjectM(code: String, name: String, wanted: Double) throws {
        #expect(try projectM(code, name) == wanted)
    }

    @Test func projectMRefusesWrongCode() {
        #expect(throws: (any Error).self) { try projectM("a=sin;", "a") }
        #expect(throws: (any Error).self) { try projectM("x=0.99l;", "x") }
    }

    @Test(arguments: [
        ("x=1/0;", 0), ("x=sqrt(-4);", 2), ("x=pow(0,-1);", 0), ("x=6.9|1.2;", 7), ("x=above(2,1);", 1), ("x=if(0.000001,3,4);", 4),
        ("x=megabuf(5)=8; x=megabuf(5.5);", 8), ("x=0; loop(4,x=x+2);", 8),
    ] as [(String, Double)]) func codeOfButterchurn(code: String, wanted: Double) throws {
        #expect(try butterchurn(code, "x") == wanted)
    }

    /// The converter's grammar lets a condition stand on both sides of a condition, and its parser takes one tree of many. The numbers are those of
    /// the converter, with a = 1, b = 2, c = 0, d = -3, e = 0.5, f = 5.
    @Test(arguments: [
        ("x=b==a>=d-e;", 1), ("x=1==b%c<d!=a+a-2>e;", 1), ("x=d/d/a&0||b>0&2.5%1;", 0), ("x=e<f!=d*f==b+b&&a-b+b;", 1), ("x=b+a/b>f<a+3-a<a*2/d|c;", 1),
        ("x=a%a<=2.5|2.5/b+f>=d+2.5==b+a;", 1), ("x=f+(b>a)&&(c>a);", 5), ("x=if(b>a&&b==c,3,4);", 3),
    ] as [(String, Double)]) func chainsOfConditions(code: String, wanted: Double) throws {
        #expect(try butterchurn(code, "x", ["a": 1, "b": 2, "c": 0, "d": -3, "e": 0.5, "f": 5]) == wanted)
    }

    /// MilkDrop stops at 2^31, JavaScript has no whole numbers.
    @Test func longNumbersOfButterchurn() throws {
        #expect(try butterchurn("x=321572340875%10000000;", "x") == 2_340_875)
        #expect(try projectM("x=321572340875;", "x") != 2_340_875)
    }

    /// 20,000 values of each function, compared by their FNV hash with those of Chrome 159. The C libraries differ from it in up to one of 15 values.
    @Test func exactFunctions() {
        let functions: [(String, UInt32, (Double) -> Double)] = [
            ("sine", 0x1616_4b15, { ExactMath.sine($0) }), ("cosine", 0xde86_600e, { ExactMath.cosine($0) }), ("exponent", 0x17c7_407f, { ExactMath.exponent($0 / 200) }),
            ("logarithm", 0x6928_1b30, { ExactMath.logarithm(abs($0)) }), ("tangent", 0x3f65_7b77, { ExactMath.tangent($0) }),
            ("arc tangent of two", 0x9cfd_f018, { ExactMath.arcTangent($0, 1.7) }), ("arc sine", 0xeb45_b320, { ExactMath.arcSine($0 / 1000) }),
            ("arc cosine", 0x213d_19d0, { ExactMath.arcCosine($0 / 1000) }), ("arc tangent", 0xfa04_935a, { ExactMath.arcTangent($0) }),
        ]
        for (name, wanted, function) in functions {
            var seed = 1, hash: UInt32 = 2_166_136_261
            for i in 0..<20000 {
                seed = seed * 48271 % 2_147_483_647
                let bits = function((Double(seed) / 2_147_483_647 - 0.5) * (i % 2 == 1 ? 20 : 2000)).bitPattern
                for byte in 0..<8 { hash = (hash ^ UInt32(truncatingIfNeeded: bits >> (8 * byte)) & 255) &* 16_777_619 }
            }
            #expect(hash == wanted, "\(name)")
        }
    }

    /// The count of the parts of a circle does not fit into 32 bits here, which the web module and old projectors have.
    @Test func sineOfLongNumbers() {
        #expect(ExactMath.sine(1e12) == -0.6112387023768895)
        #expect(ExactMath.cosine(1e12) == 0.7914463018528902)
    }

    @Test(arguments: [(2, 10, 1024), (-3, 3, -27), (4, -1, 0.25), (2, 0.5, 1.4142135623730951), (0, 0, 1), (-8, 1 / 3.0, .nan), (10, 22, 1e22)] as [(Double, Double, Double)])
    func exactPowers(x: Double, y: Double, wanted: Double) {
        let result = ExactMath.power(x, y)
        #expect(result == wanted || result.isNaN && wanted.isNaN)
    }

    /// `rand` is a whole number only for a file without the version after `[preset00]`.
    @Test func randomNumbersOfButterchurn() throws {
        #expect(try butterchurn("x=rand(10);", "x") == 5)
        #expect(try butterchurn("x=rand(10);", "x", isOld: false) == 5.5)
        #expect(BCFile("MILKDROP_PRESET_VERSION=201\n[preset00]\nzoom=1\n").isOld)
        #expect(!BCFile("[preset00]\r\nMILKDROP_PRESET_VERSION=201\r\nzoom=1\r\n").isOld)
    }

    /// projectM stops at the first missing line, butterchurn takes all.
    @Test func missingLines() throws {
        let text = "[preset00]\nzoom=1\nper_frame_1=a=1;\nper_frame_3=b=2;\n"
        #expect(try #require(PMFile(text)).code("per_frame_") == "a=1;\n")
        #expect(BCFile(text).main.frame == "a=1;\nb=2;")
    }

    /// The presets that butterchurn publishes have GLSL, which the renderer gets as it is.
    @Test func shadersOfButterchurn() {
        func texts(_ mark: String, _ compiles: @escaping (String) -> Bool) -> [String] {
            var asked: [String] = []
            _ = BCPrepared("[preset00]\n\(mark)zoom=1\ncomp_1=`shader_body {\ncomp_2=`ret = vec3(uv, 1);\ncomp_3=`}\n") { text, stage in
                if stage == .comp { asked.append(text) }
                return compiles(text)
            }
            return asked
        }
        let own = "shader_body {\nret = vec3(uv, 1);\n}"
        #expect(texts("shader_language=glsl\n") { _ in true } == [own])
        #expect(texts("shader_language=glsl\n") { $0.isEmpty } == [own, ""])
        #expect(texts("") { _ in true }.first?.contains("float4 \(BCShader.entry)") == true)
    }
}
