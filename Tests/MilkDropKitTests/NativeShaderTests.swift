import Foundation
@testable import MilkDropKit
import Testing

@Suite struct NativeShaderTests {
    @Test func volumeNoiseInterpolatesByDepth() {
        // Two anchor planes alternate, so halfway between them the cubic interpolation gives their mean.
        let volume = Noise.volume(size: 8, zoom: 4, random: CRandom(seed: 1)), plane = 8 * 8 * 4
        for i in 0..<plane {
            let mean = (Int(volume[i]) + Int(volume[4 * plane + i])) / 2
            #expect(abs(Int(volume[2 * plane + i]) - mean) <= 1)
        }
    }

    @Test func uniformAndVertexLayout() {
        #expect(MemoryLayout<ShaderUniforms>.stride == 144 * 16)
        #expect(MemoryLayout<GeometryVertex>.stride == 32)
        #expect(WarpMesh.floatsPerVertex == 12)
    }

    @Test func rotationsAreThoseOfD3DX() {
        // D3DXMatrixRotationX * Translation * RotationZ * RotationY of d3dx9_31.dll. The last bits depend on the order of the sums.
        let known: [(SIMD3<Float>, SIMD3<Float>, [UInt32])] = [
            (SIMD3(0.3, 1.2, 2.5), SIMD3(0.1, 0.2, 0.3), [0xbe94a246, 0x3f193578, 0x3f3f278b, 0, 0x3d8bcc86, 0xbf43eebf, 0x3f23d515, 0,
                                                          0x3f7459f7, 0x3e726fac, 0x3e39af3d, 0, 0x3e542eba, 0xbdcd94d1, 0x3e9701f8, 0x3f800000]),
            (SIMD3(-2.1, 0.7, 5.9), SIMD3(-0.4, 0.9, 0.05), [0x3f359995, 0xbebf6cc0, 0xbf18f5a2, 0, 0xbf335145, 0xbeefbc59, 0xbf09e330, 0,
                                                             0xbda08b1a, 0x3f4cf4a8, 0xbf1812e6, 0, 0x3bbec5b8, 0x3f7bf9db, 0x3d77ae97, 0x3f800000]),
            (SIMD3(100.25, -3.3, 0.01), SIMD3(1, -1, 0.5), [0xbf7cc83e, 0x3c23d657, 0xbe218602, 0, 0xbd0c4c98, 0x3f75f313, 0x3e8cf7a2, 0,
                                                            0x3e1e005c, 0x3e8df634, 0xbf72c536, 0, 0xbf6b1e60, 0xbf7d6d60, 0xbf272e9e, 0x3f800000]),
        ]
        for (angles, translation, bits) in known {
            let m = ShaderUniforms.rotation(angles: angles, translation: translation), c = [m.columns.0, m.columns.1, m.columns.2, m.columns.3]
            #expect(c.flatMap { [$0.x, $0.y, $0.z, $0.w] } == bits.map(Float.init(bitPattern:)))
        }
    }

    @Test func roamingNumbersAreRoundedDoubles() {
        var frame = ShaderFrame()
        for time in [Float(0), 1.7, 333.25, 9999] {
            frame.time = time
            let u = ShaderUniforms(frame)
            #expect(u.roamCos.w == Float(cos(Double(20.051 * time + 5.4))) * 0.5 + 0.5)
            #expect(u.slowRoamSin.x == Float(sin(Double(0.005 * time + 2.7))) * 0.5 + 0.5)
        }
    }

    /// The code of `ret = <expression>;` in the generated main function.
    private func result(_ expression: String, _ language: ShaderLanguage = .d3d) throws -> String {
        let code = "shader_body { float3 v = uv.xyy; float3 w = uv.yxx; float t = uv.x; float1 s = t; ret = \(expression); }"
        let source = try HLSLTranslator.native(code, stage: .warp, language: language).source
        let start = try #require(source.range(of: "ret = ", options: .backwards))
        return String(source[start.upperBound...].prefix { $0 != ";" })
    }

    @Test func boolsKeepTheirTypeInArithmetic() throws {
        // The Waltra and suksma presets use -(lum(ret)<0.5). The compiler of Direct3D 9 makes false of it.
        for language in [ShaderLanguage.metal, .d3d, .gles] {
            #expect(try result("-(t < 0.5)*v", language).contains("false"))
            #expect(try result("((t < 0.5) + (t > 0.7))*v", language).contains("||"))
            #expect(try result("((t < 0.5) * (t > 0.2))*v", language).contains("&&"))
        }
    }

    @Test func float1CutsVectorsWhereTheOriginalAcceptsIt() throws {
        // An intrinsic and a scalar on the left see the first component only.
        #expect(try result("lerp(v, w, s)").contains("v.x"))
        #expect(try result("abs(v + s)").contains("(p_v + p_s).x"))
        #expect(try result("1 - s*v").contains("(p_s * p_v).x"))
        #expect(try !result("1 - v*(1 - s)").contains(".x"))
        // The original refuses these, so the whole vector stays.
        #expect(try !result("v*s").contains(".x"))
        #expect(try !result("v + s*w").contains(".x"))
        // `s.x` and a cast are plain scalars.
        #expect(try !result("lerp(v, w, s.x)").contains("v.x"))
        #expect(try !result("lerp(v, w, (float)s)").contains("v.x"))
    }

    /// Where the warp mesh has no coordinates, Direct3D 9 finds them both greater and less than any number.
    @Test func warpShadersAllowForMissingCoordinates() throws {
        for language in [ShaderLanguage.d3d, .gles] {
            let less = try result("(uv.x < 0.5) + (uv.y >= 0.5)", language)
            #expect(less.contains("md_greater(0.5, uv.x)") && less.contains("!md_greater(0.5, uv.y)"))
            let all = try result("frac(uv.xyy) + GetBlur1(uv * 2)", language)
            #expect(all.contains("md_fraction(") && all.contains("md_near("))
            #expect(try HLSLTranslator.native("shader_body { ret = frac(log(uv.xyy)); }", stage: .comp, language: language).source.contains("#define md_fraction md_frac"))
            #expect(try HLSLTranslator.native("shader_body { ret = frac(uv.xyy); }", stage: .comp, language: language).source.contains("#define md_fraction fract"))
        }
    }

    @Test func localArraysStartAtZero() throws {
        let code = "shader_body { float3 m[3]; m[0] = uv.xyy; ret = m[0]; }"
        #expect(try HLSLTranslator.native(code, stage: .comp, language: .d3d).source.contains("(float3[3])0"))
    }

    @Test func compositeGridMatchesMilkDrop() {
        let size = SceneSimulation.Grid.desktop.comp, n = WarpMesh.floatsPerVertex
        let corners = CompCorners(fixed: false, colors: [Float](repeating: 1, count: CompCorners.count(fixed: false)))
        let grid = corners.vertices(size: size, pixels: SIMD2(256, 192), aspect: SIMD2(1, 0.75), blend: nil)
        #expect(size == SIMD2(31, 23) && grid.count == 32 * 24 * n)
        func vertex(_ col: Int, _ row: Int) -> [Float] { Array(grid[(row * 32 + col) * n..<(row * 32 + col + 1) * n]) }
        // The first and last lines are on the edges, two lines share the middle, and the angle jumps between two rows.
        #expect(vertex(0, 0)[2] == 0 && vertex(31, 23)[2] == 1 && vertex(15, 0)[2] == 0.5 && vertex(16, 0)[2] == 0.5)
        #expect(abs(vertex(31, 11)[7] - 2 * Float.pi) < 1e-5 && vertex(31, 12)[7] == 0)
        #expect(abs(vertex(0, 0)[6] - 1) < 1e-6)
        // Two triangles per cell, without the empty cells in the middle.
        #expect(CompCorners.indices(size).count == 30 * 22 * 6)
    }

    @Test func commaBeforeImplicitShaderOutput() throws {
        // Royal - Mashup (287) relies on MilkDrop appending _return_value.
        for language in [ShaderLanguage.metal, .d3d, .gles] {
            for stage in [ShaderStage.warp, .comp] {
                let prefix = "shader_body { ret = uv.x, ret += uv.y"
                let comma = try HLSLTranslator.native(prefix + ", // output\n}", stage: stage, language: language)
                let normal = try HLSLTranslator.native(prefix + "; }", stage: stage, language: language)
                #expect(comma.source == normal.source)
            }
        }
        #expect(throws: HLSLError.self) {
            try HLSLParser.parse("shader_body { if (uv.x) { ret = 1, } }")
        }
    }

    @Test func unusedIncompleteHelpersDoNotBreakShader() throws {
        let code = """
        float2 incomplete(float2 uv) { }
        float inner(float x) { return x * 2; }
        float outer(float x) { return inner(x); }
        shader_body { ret = outer(uv.x); }
        """
        for language in [ShaderLanguage.metal, .d3d, .gles] {
            let shader = try HLSLTranslator.native(code, stage: .comp, language: language)
            #expect(!shader.source.contains("fn_incomplete"))
            #expect(shader.source.contains("fn_inner"))
            #expect(shader.source.contains("fn_outer"))
        }
    }

    @Test func signedRootsInPresetShaders() throws {
        let root = try #require(MilkDropResources.presets)
        let beast = try PresetFile.load(root.appendingPathComponent("martin - the beast.milk"))
        let metal = try HLSLTranslator.translate(beast.comp, stage: .comp)
        #expect(metal.source.contains("sqrt(abs("))
        for target in [ShaderLanguage.d3d, .gles] {
            let code = try HLSLTranslator.native(beast.comp, stage: .comp, language: target).source
            #expect(code.contains("sqrt(abs("))
            #expect(!needsRootTranslation(code))
            #expect(needsRootTranslation(code.replacingOccurrences(of: "sqrt(abs(", with: "sqrt((")))
            let vector = try HLSLTranslator.native("shader_body { ret = rsqrt(float3(uv - .5, 1)); }", stage: .comp, language: target)
            #expect(vector.source.contains("rsqrt(abs("))
        }
    }

    @Test func parityWithMetalTranslation() throws {
        let root = try #require(MilkDropResources.presets)
        let files = try FileManager.default.contentsOfDirectory(at: root, includingPropertiesForKeys: nil)
            .filter { $0.pathExtension.lowercased() == "milk" }.sorted { $0.lastPathComponent < $1.lastPathComponent }
        #expect(!files.isEmpty)
        let dump = ProcessInfo.processInfo.environment["MUSICSYNC_SHADER_DUMP"].map { URL(fileURLWithPath: $0) }
        if let dump { try FileManager.default.createDirectory(at: dump, withIntermediateDirectories: true) }
        var unique = Set<String>(), translated = 0, unsupported = 0
        for file in files {
            let preset = try PresetFile.load(file)
            for stage in [ShaderStage.warp, .comp] {
                let text = stage == .warp ? preset.warp : preset.comp
                guard unique.insert("\(stage) " + text).inserted else { continue }
                let reference: TranslatedShader
                if text.isEmpty { reference = HLSLTranslator.defaultShader(stage) }
                else if let result = try? HLSLTranslator.translate(text, stage: stage) { reference = result }
                else { unsupported += 1; continue }
                for target in [ShaderLanguage.d3d, .gles] {
                    let result = try HLSLTranslator.native(text, stage: stage, language: target)
                    #expect(result.userTextures == reference.userTextures)
                    #expect(result.blurLevel == reference.blurLevel)
                    #expect(!result.source.contains("metal_stdlib"))
                    #expect(!result.source.contains(".sample("))
                    if let dump {
                        let name = String(translated) + (target == .gles ? ".frag" : ".hlsl")
                        try result.source.write(to: dump.appendingPathComponent(name), atomically: true, encoding: .utf8)
                        if target == .gles {
                            try (file.lastPathComponent + " \(stage)").write(to: dump.appendingPathComponent("\(translated).txt"), atomically: true, encoding: .utf8)
                        }
                    }
                }
                translated += 1
            }
        }
        print("Native shader pairs \(translated) from \(files.count) presets, Metal parser fallbacks \(unsupported)")
        #expect(translated > 10)
    }

    /// The compiler of D3D9 makes products of the exponents 1, 3 and 5, so the sign stays.
    @Test func constantOddPowersKeepTheSign() throws {
        func code(_ power: String) throws -> String {
            let source = try HLSLTranslator.translate("shader_body { float n = uv.x - 1; ret = \(power); }", stage: .comp).source
            return String(source.split(separator: "\n").last { $0.contains("ret = ") } ?? "")
        }
        #expect(try code("pow(n, 1)").contains("(n)") && !code("pow(n, 1)").contains("pow"))
        #expect(try code("pow(n, 3.0f)").contains("md_pow3((n))") || code("pow(n, 3.0f)").contains("md_pow3(n)"))
        #expect(try code("pow(n, -1)").contains("md_div("))
        #expect(try code("pow(ret, float3(.6, .95, 1))").contains("md_powSigned("))
        #expect(try !code("pow(ret, float3(3, 2, 5))").contains("Signed"))
        #expect(try code("pow(n, 1 + 2)").contains("md_pow3("))
        #expect(try code("pow(n, 7)").contains("md_pow("))
        #expect(try code("pow(n, q1)").contains("md_pow0("))
    }

    /// The compiler of D3D9 drops samples that change nothing, and MilkDrop blurs only what a shader still reads.
    @Test func deadBlurSamplesDoNotCount() throws {
        func level(_ body: String, _ globals: String = "") throws -> Int {
            try HLSLTranslator.translate("\(globals) shader_body { \(body) }", stage: .warp).blurLevel
        }
        #expect(try level("ret = GetBlur2(uv);") == 2)
        #expect(try level("uv += .0 * lum(GetBlur1(uv)); ret = GetPixel(uv);") == 0)
        #expect(try level("float3 b = GetBlur3(uv); ret = GetPixel(uv);") == 0)
        #expect(try level("float3 b = GetBlur3(uv); b = GetBlur1(uv); ret = b;") == 1)
        #expect(try level("float4 c = float4(1, 0.5, 0, 0); ret = GetBlur1(uv) * c.y + GetBlur3(uv) * c.w;") == 1)
        #expect(try level("ret = lerp(GetPixel(uv), GetBlur1(uv), 0);") == 0)
        #expect(try level("float3 b = 0; for (int i = 0; i < 3; i++) { ret += b; b = GetBlur2(uv * i); }") == 2)
        #expect(try level("float3 b; if (q1 > 0) b = GetBlur1(uv); else b = 1; ret = b;") == 1)
        #expect(try level("float2 d = uv; if (GetBlur1(uv).x > 0.5) d = 0; ret = GetPixel(d);") == 1)
        #expect(try level("f(ret);", "void f(inout float3 x) { x = GetBlur3(float2(0, 0)); }") == 3)
        #expect(try level("float s, c; sincos(GetBlur1(uv).x, s, c); ret = s;") == 1)
    }

    /// 0 times infinity is 0 in D3D9, so no power may give a real infinity.
    /// Two infinities are both greater and less than each other in the original's compiled shaders.
    @Test func comparisonsKnowInfinity() throws {
        for language in [ShaderLanguage.d3d, .gles] {
            let bounded = try HLSLTranslator.native("shader_body { float a = 1/uv.x, b = 1/uv.y; if (a < b) ret = 1; }", stage: .warp, language: language)
            #expect(bounded.source.contains("md_greater(") && bounded.source.contains("1e20"))
        }
    }

    /// The compilers of mobile GPUs calculate both sides of a branch, so the unneeded parts go before they see them.
    @Test func defaultCompositeHasOnlyTheNeededParts() throws {
        let parts = { (text: String) in FixedPart.parts(PresetFile.parse("[preset00]\n" + text, name: "")) }
        #expect(parts("fGammaAdj=1") == FixedPart.last.rawValue)
        #expect(parts("fGammaAdj=2") == FixedPart.first.rawValue | FixedPart.last.rawValue)
        #expect(parts("fGammaAdj=1\nfVideoEchoAlpha=0.5") == FixedPart.first.rawValue | FixedPart.echo.rawValue)
        #expect(parts("fGammaAdj=1\nfShader=0.5\nbInvert=1") == FixedPart.last.rawValue | FixedPart.hue.rawValue | FixedPart.filter.rawValue)
        // The code of a preset can turn a part on later.
        let all = FixedPart.allCases.reduce(0) { $0 | $1.rawValue }
        #expect(parts("fGammaAdj=1\nfShader=1\nper_frame_1=Echo_Alpha=0.5;\nper_frame_2=solarize=1;") == all)

        let gles = try HLSLTranslator.native("", stage: .comp, language: .gles).source
        #expect(gles.contains("#define MD_PARTS \(all)\n") && FixedPart.allCases.allSatisfy { gles.contains("if (md_\($0.name))") })
        #expect(try !HLSLTranslator.native("", stage: .comp, language: .d3d).source.contains("MD_PARTS"))
        #expect(try !HLSLTranslator.native("", stage: .warp, language: .gles).source.contains("MD_PARTS"))
        // A preset cannot use these names.
        #expect(throws: (any Error).self) { try HLSLTranslator.native("shader_body { if (has_echo) ret = 1; }", stage: .comp, language: .gles) }
    }

    /// A rejected shader is replaced by the original's own files, which use neither decay nor gamma nor echo.
    @Test func fallbackShadersAreTheOriginalFiles() throws {
        #expect(DefaultShaders.fallback(.warp).contains("ret -= 0.004;") && !DefaultShaders.fallback(.comp).contains("0.004"))
        for language in [ShaderLanguage.d3d, .gles] {
            for stage in [ShaderStage.warp, .comp] {
                let code = try HLSLTranslator.native(DefaultShaders.fallback(stage), stage: stage, language: language).source
                #expect(!code.contains("MD_PARTS") && !code.contains("pass_a1 *"))
            }
        }
    }

    @Test func shadersOutsideTheLimitsOfTheOriginalAreReplaced() throws {
        let file = { (version: Int, body: String) in
            PresetFile.parse("MILKDROP_PRESET_VERSION=201\nPSVERSION_WARP=\(version)\n[preset00]\nwarp_1=`shader_body {\nwarp_2=`\(body)\nwarp_3=`}\n", name: "").warp
        }
        let lod = "ret = tex2Dlod(sampler_main, float4(uv, 0, 0)).xyz;"
        #expect(file(3, lod) == DefaultShaders.fallback(.warp) && file(4, lod).contains(lod))
        #expect(file(2, "ret = 1;").contains("ret = 1;"))
        #expect(throws: (any Error).self) { try HLSLTranslator.native("shader_body { ret = 1; }\nret = 0; }", stage: .comp, language: .gles) }
        #expect(throws: Never.self) { try HLSLTranslator.native("shader_body { ret = 1; }\nanything here", stage: .comp, language: .gles) }
    }

    @Test func shadersHoldOnlyTheMathTheyUse() throws {
        for language in [ShaderLanguage.d3d, .gles] {
            func source(_ value: String) throws -> String { try HLSLTranslator.native("shader_body { ret = \(value); }", stage: .comp, language: language).source }
            #expect(try !source("uv.xyy").contains(" md_div("))
            let tangent = try source("tan(uv.xyy)")
            #expect(["md_tan", "md_div", "md_sin", "md_cosReduced"].allSatisfy { tangent.contains(" \($0)(") } && !tangent.contains(" md_acos("))
            #expect(try source("frac(log(uv.xyy))").contains(" md_frac("))
        }
    }

    @Test func powersAreBounded() {
        for language in [ShaderLanguage.metal, .d3d, .gles] {
            let lines = ShaderMath.source(language).split(separator: "\n").filter { $0.contains(" md_pow0(") || $0.contains(" md_powSigned(") }
            #expect(lines.count == 8 && lines.allSatisfy { $0.contains("md_exp2(") })
        }
    }

    @Test func variablesWithoutStaticReadRegisters() throws {
        let source = "const float4 samples[2] = { 1, 1, 1, 1, 2, 2, 2, 2 }; float unused = 3; static float s = 4; shader_body { ret = samples[0] + samples[1] * s * q1 + GetBlur1(uv); }"
        let layout = ConstantLayout(try HLSLParser.parse(source))
        // The largest first, and what nobody reads gets no register.
        #expect(layout.constants.first?.name == "samples" && layout.unset.map(\.name) == ["samples"] && layout.slot(of: "s") == nil && layout.blurLevel == 1)
        for language in [ShaderLanguage.metal, .d3d, .gles] {
            #expect(try HLSLTranslator.native(source, stage: .comp, language: language).source.contains(ConstantLayout.marker))
            #expect(try !HLSLTranslator.native("static float s = 4; shader_body { ret = s; }", stage: .comp, language: language).source.contains(ConstantLayout.marker))
        }
        var registers = ConstantRegisters(), uniforms = ShaderUniforms(ShaderFrame())
        registers.bind(layout, textures: [], &uniforms)
        registers.blur(size: SIMD2(256, 192), scale: [1, 1, 1], bias: [0, 0, 0], edge: 0.25)
        registers.bind(layout, textures: [], &uniforms)
        let first = withUnsafeBytes(of: uniforms.texsizeUser) { $0.loadUnaligned(fromByteOffset: ConstantLayout.slot(0) * 16, as: SIMD4<Float>.self) }
        #expect(first == SIMD4<Float>(128, 96, 1 / 128, 1 / 96))
    }

    @Test func quotientsByParametersCanHaveNoSine() throws {
        func source(_ divisor: String) throws -> String {
            try HLSLTranslator.native("static const float zoom = \(divisor); shader_body { float3 p = uv.xyy / zoom; ret = sin(p); }", stage: .comp, language: .d3d).source
        }
        #expect(try source("q7").contains("md_sinOrNone(p_p)"))
        #expect(try !source("2").contains("md_sinOrNone(p_p)"))
    }
}
