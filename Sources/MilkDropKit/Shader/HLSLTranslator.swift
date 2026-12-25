/// Translates MilkDrop 2 preset shaders (HLSL ps_2_0/ps_3_0) to Metal Shading Language.
public enum HLSLTranslator {
    /// `hlsl` is the text of the `warp_N` or `comp_N` lines joined with "\n": global code, then `shader_body { ... }`.
    public static func translate(_ hlsl: String, stage: ShaderStage) throws -> TranslatedShader {
        try translate(hlsl, stage: stage, allowInternal: false)
    }

    /// For presets without a shader (and as a fallback): butterchurn's default warp; as comp, MilkDrop 2's
    /// `ShowToUser_NoShaders`, which draws presets without a comp shader by fixed-function passes into the 8-bit
    /// back buffer: echo layers added `gammaAdj` times (at least once each with echo), then brighten, darken,
    /// solarize and invert as D3D blends of the clamped picture.
    public static func defaultShader(_ stage: ShaderStage) -> TranslatedShader { stage == .warp ? defaultWarpShader : defaultCompShader }

    // The default sources are fixed and tested, so they always translate.
    private static let defaultWarpShader = try! translate(defaultWarp, stage: .warp, allowInternal: true)
    private static let defaultCompShader = try! translate(defaultComp(.metal), stage: .comp, allowInternal: true)

    private static func translate(_ hlsl: String, stage: ShaderStage, allowInternal: Bool) throws -> TranslatedShader {
        let generator = MSLGenerator(allowInternal: allowInternal, stage: stage)
        let source = try generator.generate(try HLSLParser.parse(hlsl))
        return TranslatedShader(source: source, userTextures: generator.userTextures, blurLevel: generator.blurLevel, readsRegisters: generator.readsRegisters)
    }

    static let defaultWarp = "shader_body { ret = tex2D(sampler_main, uv).rgb * decay; }"

    /// The hue has a color in each corner of the picture. `hue_a`...`hue_d`: these colors of the four passes here. As in the
    /// original, the GPU interpolates them between the vertices (`hueVS` in D3DShaders.hpp, `meshVS` in GLES.hpp): a
    /// formula in the shader has other last bits, and some pixels get another step. Metal still has the formula.
    static func defaultComp(_ language: ShaderLanguage) -> String {
        let corners = language != .metal ? "" : """
            float3 hue_a = 1.0, hue_b = 1.0, hue_c = 1.0, hue_d = 1.0;
            if (has_hue) {
                float low = min(uv.x, uv.y);
                float4 share = float4(uv.y - low, low, 1.0 - max(uv.x, uv.y), uv.x - low);
        \("abcd".map { "        hue_\($0) = (share.x*pass_\($0)1 + share.y*pass_\($0)2 + share.z*pass_\($0)3 + share.w*pass_\($0)4).rgb;" }.joined(separator: "\n"))
            }

        """
        return defaultComp.replacingOccurrences(of: "// corners\n", with: corners)
    }

    private static let defaultComp = """
    // What a frame buffer of 8 bits keeps of a pass. GPUs cut to 1/4096 first.
    float3 written(float3 c) { return floor(floor(c * 4096.0) * (255.0 / 4096.0) + 0.4999); }
    shader_body {
        // The colors of the passes, see SceneSimulation.fixedPasses. Each pass and each blend rounds to 8 bits. Most
        // presets need one or two passes of one color. See FixedPart for the conditions.
    // corners
        float3 first = pass_a1.rgb, last = pass_b1.rgb;
        if (has_hue) {
            first = hue_a;
            last = hue_b;
        }
        float3 image = tex2D(sampler_main, uv).rgb;
        if (has_first) ret = written(image * first) * pass_repeats;
        if (has_last) ret += written(image * last);
        if (has_echo) {
            first = pass_c1.rgb;
            last = pass_d1.rgb;
            if (has_hue) {
                first = hue_c;
                last = hue_d;
            }
            // The place of the echo comes with the vertices, see CompCorners.
            image = tex2D(sampler_main, uv_orig).rgb;
            ret += written(image * first) * pass_repeats;
            if (has_last) ret += written(image * last);
        }
        ret = saturate(ret / 255.0);
        if (has_filter) {
            if (brighten != 0) ret = 1.0 - floor((1.0 - ret) * (1.0 - ret) * 255.0 + 0.5) / 255.0;
            if (darken != 0) ret = floor(ret * ret * 255.0 + 0.5) / 255.0;
            if (solarize != 0) ret = saturate(floor(ret * (1.0 - ret) * 255.0 + 0.5) / 255.0 * 2.0);
            if (invert != 0) ret = 1.0 - ret;
        }
    }
    """
}

/// The parts of the default composite that a preset may not need. Compilers of mobile GPUs calculate both sides of a
/// branch, so the GLES backend compiles the shader without the unneeded parts (`Program` in GLES.hpp).
enum FixedPart: Int, CaseIterable {
    case echo = 1, hue = 2, first = 4, last = 8, filter = 16

    var name: String { "has_\(self)" }
    /// `md_u`: how the shader reaches the uniforms.
    func test(_ u: String) -> String {
        switch self {
        case .echo: "(\(u).comp_a.w > 0.001)"
        case .hue: "(\(u).comp_b.y > 0.001)"
        case .first: "(\(u).comp_b.w > 0.0)"
        case .last: "(\(u).texsize_user[4].w + \(u).texsize_user[12].w > 0.0)"
        case .filter: "(dot(\(u).comp_flags, \(u).comp_flags) > 0.0)"
        }
    }

    static var definitions: String {
        "#define MD_PARTS \(allCases.reduce(0) { $0 | $1.rawValue })\n" + allCases.map {
            "#if (MD_PARTS & \($0.rawValue)) != 0\n#define md_\($0.name) \($0.test("md_u"))\n#else\n#define md_\($0.name) false\n#endif\n"
        }.joined()
    }

    /// The colors of the corners in GLSL. The vertex shader has the same conditions.
    static var hueInputs: String {
        [("a", "b", hue.rawValue), ("c", "d", hue.rawValue | echo.rawValue)].map { a, b, parts in
            "#if (MD_PARTS & \(parts)) == \(parts)\nin vec3 v_hue_\(a);\nin vec3 v_hue_\(b);\n#else\n#define v_hue_\(a) vec3(1.0)\n#define v_hue_\(b) vec3(1.0)\n#endif\n"
        }.joined()
    }

    /// The parts a preset can need. When a blend mixes in values of another preset, the backend compiles one more shader.
    static func parts(_ preset: Preset) -> Int {
        let v = preset.values, code = (preset.initCode + "\n" + preset.frameCode).lowercased()
        let changes = { (names: [String]) in names.contains { code.contains($0) } }
        let passes = SceneSimulation.fixedPasses([Float](repeating: 1, count: 12), v), brightness = changes(["gamma", "echo_alpha"])
        var parts = 0
        if (v["echo_alpha"] ?? 0) > 0.001 || changes(["echo_alpha"]) { parts |= echo.rawValue }
        if (v["fshader"] ?? 0) > 0.001 { parts |= hue.rawValue }
        if passes.repeats > 0 || brightness { parts |= first.rawValue }
        if passes.colors.enumerated().contains(where: { $0.offset / 4 % 2 == 1 && $0.element.w > 0 }) || brightness { parts |= last.rawValue }
        let filters = ["invert", "brighten", "darken", "solarize"]
        if filters.contains(where: { (v[$0] ?? 0) != 0 }) || changes(filters) { parts |= filter.rawValue }
        return parts
    }
}
