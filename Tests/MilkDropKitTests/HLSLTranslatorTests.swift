@testable import MilkDropKit
import Testing

private func translated(_ body: String, globals: String = "", stage: ShaderStage = .warp, language: ShaderLanguage = .gles) throws -> TranslatedShader {
    try HLSLTranslator.native(globals + "\nshader_body {\n" + body + "\n}", stage: stage, language: language)
}

private func glsl(_ body: String, globals: String = "") throws -> String { try translated(body, globals: globals).source }

@Suite struct HLSLTranslatorTests {
    @Test func implicitTruncationAndSplat() throws {
        let code = try glsl("float3 v = 0; float2 a = tex2D(sampler_main, uv); float3 c = tex2D(sampler_main, a) - 0.5; ret = v + a.x + c;")
        #expect(code.contains("float3 p_v = float3(0.0);"))
        #expect(code.contains("float2 p_a = texture(md_tex0_smain, uv).xy;"))
        #expect(code.contains("float3 p_c = (texture(md_tex0_smain, md_near(p_a)) - 0.5).xyz;"))
    }

    @Test func mixedVectorSizesTruncateToTheSmaller() throws {
        let code = try glsl("float4 a = 1; float2 b = 2; ret.xy = a * b; ret = ret + a;")
        #expect(code.contains("ret.xy = (p_a.xy * p_b);"))
        #expect(code.contains("ret = (ret + p_a.xyz);"))
    }

    @Test func scalarSwizzle() throws {
        let code = try glsl("float x = 0.5; ret = x.xxx; ret.x = x.x;")
        #expect(code.contains("ret = float3(p_x);"))
        #expect(code.contains("ret.x = p_x;"))
    }

    @Test func mulSwapsOperandsAndKeepsConstructors() throws {
        let code = try glsl("float2 p = mul(uv, float2x2(1, 2, 3, 4)); float2 q = mul(float2x2(_qa), p); ret = float3(p + q, 0);")
        #expect(code.contains("float2 p_p = (float2x2(1.0, 2.0, 3.0, 4.0) * uv);"))
        #expect(code.contains("(p_p * float2x2(md_u._qa.x, md_u._qa.y, md_u._qa.z, md_u._qa.w))"))
    }

    @Test func matrixInitializerListAndComponentwiseOperators() throws {
        let code = try glsl("float2x2 r = { cos(time), sin(time), -sin(time), cos(time) }; r = r - rad * 0.01; ret.xy = mul(uv - 0.5, -r);")
        #expect(code.contains("float2x2 p_r = float2x2(md_cos("))
        #expect(code.contains("(p_r * -1.0)"))
    }

    @Test func floatModuloIsMdFmod() throws {
        let code = try glsl("int i = 7; int j = i % 2; float f = time % 2; int2 k = (texsize.xy * uv) % 2; ret = f + j + k.x;")
        #expect(code.contains("int p_j = (p_i % 2);"))
        #expect(code.contains("float p_f = md_fmod(md_u.timing.x, 2.0);"))
        #expect(code.contains("int2 p_k = int2(md_fmod((md_u.texsize.xy * uv), float2(2.0)));"))
    }

    @Test func intrinsicNames() throws {
        let code = try glsl("ret = lerp(frac(uv.x), saturate(rad), 0.5) + atan2(uv.y, uv.x) + rsqrt(2) + ddx(uv.x) + ddy(uv.y) + pow(rad, 2);")
        for name in ["mix(", "md_fraction(", "saturate(", "md_atan2(", "md_inverseRoot(2.0)", "dfdx(", "dfdy(", "md_pow2(rad)"] { #expect(code.contains(name)) }
    }

    @Test func lerpSplatsScalarArguments() throws {
        let code = try glsl("ret = lerp(ret, 2, GetPixel(uv).x * 0.4);")
        #expect(code.contains("mix(ret, float3(2.0), float3("))
    }

    @Test func textureLookupsAndHelpers() throws {
        let shader = try translated("""
        float3 a = GetMain(uv) + GetPixel(uv) + GetBlur1(uv) + GetBlur2(uv);
        float n = tex2D(sampler_noise_lq, uv).x + tex2D(sampler_pw_noise_lq, uv).x + tex3D(sampler_noisevol_hq, float3(uv, time)).x;
        float b = tex2d(sampler_fc_main, uv).x + tex2D(sampler_pw_main, uv).y + lum(a);
        ret = a * n * b * M_PI * M_PI_2 * M_INV_PI_2;
        """)
        #expect(shader.blurLevel == 2)
        #expect(shader.source.contains("texture(md_tex2_fc, uv).xyz * md_u.blur_scale.y) + md_u.blur_bias.y"))
        #expect(shader.source.contains("texture(md_tex4_pw, md_far(uv, _c.md_pixel))"))
        #expect(shader.source.contains("texture(md_tex8_fw, float3(uv, md_u.timing.x))"))
        #expect(shader.source.contains("texture(md_tex0_fc, uv)"))
        #expect(shader.source.contains("dot(p_a, float3(0.32, 0.49, 0.29))"))
        #expect(shader.source.contains("3.14159265359"))
    }

    @Test func userTexturesAndTheirSizes() throws {
        let shader = try translated(
            "ret = tex2D(sampler_fc_clouds, uv).xyz * texsize_clouds.x + tex2D(sampler_worms, uv).xyz + tex2D(sampler_pc_rand00_smalltiled, uv).xyz;",
            globals: "sampler sampler_fc_clouds; sampler sampler_worms; sampler2D sampler_pc_rand00_smalltiled; sampler sampler_unused; float4 texsize_clouds;")
        #expect(shader.userTextures == [
            UserTexture(name: "clouds", wrap: false, filter: true), UserTexture(name: "worms", wrap: true, filter: true),
            UserTexture(name: "rand00_smalltiled", wrap: false, filter: false),
        ])
        #expect(shader.source.contains("texture(md_tex9_fc, md_far(uv, _c.md_pixel))"))
        #expect(shader.source.contains("md_u.texsize_user[0].x"))
        #expect(shader.source.contains("uniform highp sampler2D md_tex11_pc;"))
    }

    @Test func userFunctionsSeeUniformsTexturesAndGlobals() throws {
        let code = try glsl("ret = f(uv); ret += g();", globals: """
        sampler sampler_lichen;
        float3 shared_value;
        static const float width = 5;
        static float3 sxy = float3(q4, q5, q6);
        float3 f(float2 uv) { shared_value = sxy * width; return tex2D(sampler_lichen, uv).xyz * time + GetBlur1(uv); }
        float3 g() { return shared_value; }
        """)
        #expect(code.contains("float3 fn_f(inout MDContext _c, float2 p_uv)"))
        #expect(code.contains("_c.p_shared_value = (_c.p_sxy * _c.p_width);"))
        #expect(code.contains("_c.p_sxy = float3(md_u._qa.w, md_u._qb.x, md_u._qb.y);"))
        #expect(code.contains("ret = fn_f(_c, uv);"))
    }

    @Test func outParameters() throws {
        let code = try glsl("float a; float b; split(rad, a, b); ret = a + b;", globals: "void split(float x, out float s, inout float c) { s = sin(x); c = cos(x); }")
        #expect(code.contains("void fn_split(inout MDContext _c, float p_x, inout float p_s, inout float p_c)"))
    }

    @Test func typesAndControlFlow() throws {
        let code = try glsl("""
        half3 h = 1; bool on = rad > 0.5; int n = 0; int mask = (uv.y > 0);
        float1 one = 1; float4 c = (float4)0.5; float2 cast = (float2)c;
        for (int i = 0; i < 4; i++) { n += 1; if (n > 2) break; }
        while (n <= 5) { n++; }
        do { n--; } while (n > 0);
        ret = on ? h : float3(0, 0, 1);
        ret *= mask * one + cast.x;
        ret = uv.x > 0.5 ? 1 : 0;
        """)
        #expect(code.contains("float3 p_h = float3(1.0);"))
        #expect(code.contains("int p_mask = int(md_greater(uv.y, 0.0));"))
        #expect(code.contains("for (int p_i = 0; (p_i < 4); p_i++)"))
        #expect(code.contains("ret = float3(float((md_greater(uv.x, 0.5) ? 1 : 0)));"))
    }

    @Test func intCompoundAssignmentWithFloat() throws {
        #expect(try glsl("int n = 3; n *= 0.5; ret = n;").contains("p_n = int((float(p_n) * 0.5));"))
    }

    @Test func preprocessor() throws {
        let code = try glsl("ret = MyGet(uv) * SCALE;", globals: """
        #define MyGet GetPixel //GetBlur1
        #if 0
        #define SCALE 3
        #else
        #define SCALE 2
        #endif
        /* block
           comment */
        """)
        #expect(code.contains("texture(md_tex0_smain, uv).xyz * 2.0"))
    }

    @Test func writableUniforms() throws {
        let code = try glsl("q25 = 2; rand_preset.x += 1; ret = q25 * rand_preset.xyz;")
        #expect(code.contains("_c.p_q25 = md_u._qg.x;"))
        #expect(code.contains("_c.p_q25 = 2.0;"))
    }

    @Test func rotationMatrices() throws {
        #expect(try glsl("ret = mul(float4(uv, 0, 1), rot_s1) + mul(float4(ret, 1), rot_rand4);").contains("(md_rot(md_u.rot[0]) * float4(uv, 0.0, 1.0))"))
    }

    @Test func arrayInitializers() throws {
        let code = try glsl("float2 o[2] = { float2(1, 0), float2(0, 1) }; ret.xy = samples[1].xy + o[1];", globals: "static const float4 samples[2] = { -1.0, 0.0, 0, 0.25, 1.0, 0.0, 0, 0.25 };")
        #expect(code.contains("_c.p_samples[1] = float4(1.0, 0.0, 0.0, 0.25);"))
        #expect(code.contains("float2 p_o[2] = float2[2](float2(1.0, 0.0), float2(0.0, 1.0));"))
    }

    @Test func compInputsAndAlpha() throws {
        let code = try translated("ret = hue_shader * rad * ang + float3(uv_orig, 0);", stage: .comp).source
        #expect(code.contains("float3 hue_shader = md_in.color.rgb;"))
        #expect(code.contains("return float4(ret, md_in.color.a);"))
    }

    @Test func matrixTimesIntLiteral() throws {
        #expect(try glsl("float2x2 m = float2x2(texsize.z, 0, 0, texsize.w) * 4; ret.xy = mul(uv, m);").contains(" * 4.0)"))
    }

    /// Every name of a preset gets a prefix: it can be a function or a keyword of the other language.
    @Test func namesOfPresetsGetAPrefix() throws {
        let code = try glsl("float3 max = max(ret, max(ret, 1)); float dot = dot(uv, uv); float2 pow = pow(uv, 2); float texture = 1; ret = max * dot + pow.x * texture;")
        for name in ["p_max", "p_dot", "p_pow", "p_texture"] { #expect(code.contains("\(name) = ")) }
    }

    @Test func samplerStateIsSkipped() throws {
        let shader = try translated("ret = tex2D(sampler_grad, uv).xyz;", globals: "sampler sampler_grad = sampler_state { AddressU = WRAP; AddressV = WRAP; };")
        #expect(shader.userTextures == [UserTexture(name: "grad", wrap: true, filter: true)])
    }

    @Test func modfSplitsTowardZero() throws {
        #expect(try glsl("float i; float f = modf(rad * 3, i); ret = f + i;").contains("(p_i = trunc((rad * 3.0)), (rad * 3.0) - p_i)"))
    }

    @Test func errorsHaveLines() {
        #expect(throws: HLSLError.self) { try HLSLTranslator.native("shader_body {\n ret = nothing;\n}", stage: .warp, language: .gles) }
        do {
            _ = try HLSLTranslator.native("shader_body {\n ret = nothing;\n}", stage: .warp, language: .gles)
        } catch let error as HLSLError {
            #expect(error.line == 2)
        } catch {
            Issue.record("unexpected \(error)")
        }
        #expect(throws: HLSLError.self) { try HLSLTranslator.native("float x;", stage: .warp, language: .gles) }
    }

    @Test func defaultShaders() throws {
        for language in [ShaderLanguage.d3d, .gles] {
            let warp = try HLSLTranslator.native("", stage: .warp, language: language)
            let comp = try HLSLTranslator.native("", stage: .comp, language: language)
            #expect(warp.source.contains("md_u.comp_a.x") && comp.source.contains("md_u.comp_flags"))
            #expect(warp.userTextures.isEmpty && comp.userTextures.isEmpty && comp.blurLevel == 0)
            // Users cannot reach the default comp's own values.
            #expect(throws: HLSLError.self) { try HLSLTranslator.native("shader_body { ret = echo_zoom; }", stage: .comp, language: language) }
        }
    }

    /// As D3D9: pow of a negative base uses its absolute value, so pictures do not go black on NaN.
    @Test func powTakesTheAbsoluteBase() throws {
        let shader = try HLSLTranslator.native("shader_body { ret = pow(float3(-0.5, 2, 1), 2.5); }", stage: .comp, language: .gles)
        #expect(shader.source.contains("md_pow("))
    }
}
