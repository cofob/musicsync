/// The uniforms and textures of every translated shader and their HLSL names.
enum MSLPreamble {
    static let maxUserTextures = 16

    static let rotationNames = ["s", "d", "f", "vf", "uf", "rand"].flatMap { group in (1...4).map { "rot_\(group)\($0)" } }

    static let uniformBlock = """
    struct ShaderUniforms {
        float4 texsize;      // width, height, 1/width, 1/height
        float4 aspect;       // aspectx, aspecty, 1/aspectx, 1/aspecty
        float4 timing;       // time, fps, frame, progress
        float4 audio;        // bass, mid, treb, vol
        float4 audio_att;    // bass_att, mid_att, treb_att, vol_att
        float4 _qa, _qb, _qc, _qd, _qe, _qf, _qg, _qh;
        float4 rand_preset, rand_frame;
        float4 roam_cos, roam_sin, slow_roam_cos, slow_roam_sin;
        float4 blur_min, blur_max, blur_scale, blur_bias; // blur1, blur2, blur3 in x, y, z
        float4 texsize_noise_lq, texsize_noise_mq, texsize_noise_hq, texsize_noise_lq_lite, texsize_noisevol_lq, texsize_noisevol_hq;
        float4 comp_a;       // decay, gamma_adj, echo_zoom, echo_alpha
        float4 comp_b;       // echo_orient, fshader, mirror feedback, 0
        float4 comp_flags;   // invert, brighten, darken, solarize
        float4x4 rot[24];    // rot_s1..4, rot_d1..4, rot_f1..4, rot_vf1..4, rot_uf1..4, rot_rand1..4
        float4 texsize_user[\(maxUserTextures)];
    };
    """

    /// Built-in textures in fragment binding order, with their default sampler.
    static let textures: [(name: String, is3D: Bool, sampler: String)] = [
        ("main", false, "_c.md_smain"), ("blur1", false, "md_fc"), ("blur2", false, "md_fc"), ("blur3", false, "md_fc"),
        ("noise_lq", false, "md_fw"), ("noise_mq", false, "md_fw"), ("noise_hq", false, "md_fw"),
        ("noisevol_lq", true, "md_fw"), ("noisevol_hq", true, "md_fw"),
    ]

    /// HLSL uniform name → type and member path in `ShaderUniforms`.
    static let uniforms: [String: (HType, String)] = {
        let f4 = HType.vector(.float, 4)
        var u: [String: (HType, String)] = [:]
        for name in ["texsize", "aspect", "rand_preset", "rand_frame", "roam_cos", "roam_sin", "slow_roam_cos", "slow_roam_sin",
                     "texsize_noise_lq", "texsize_noise_mq", "texsize_noise_hq", "texsize_noise_lq_lite", "texsize_noisevol_lq", "texsize_noisevol_hq"] {
            u[name] = (f4, name)
        }
        let groups = [
            ("timing", ["time", "fps", "frame", "progress"]), ("audio", ["bass", "mid", "treb", "vol"]),
            ("audio_att", ["bass_att", "mid_att", "treb_att", "vol_att"]), ("blur_min", ["blur1_min", "blur2_min", "blur3_min"]),
            ("blur_max", ["blur1_max", "blur2_max", "blur3_max"]), ("blur_scale", ["scale1", "scale2", "scale3"]),
            ("blur_bias", ["bias1", "bias2", "bias3"]), ("comp_a", ["decay"]),
        ]
        for (field, names) in groups { addScalars(&u, field, names) }
        for (i, letter) in "abcdefgh".enumerated() {
            u["_q\(letter)"] = (f4, "_q\(letter)")
            addScalars(&u, "_q\(letter)", (1...4).map { "q\(i * 4 + $0)" })
        }
        for (i, name) in rotationNames.enumerated() { u[name] = (.matrix(.float, rows: 4, cols: 3), "rot[\(i)]") }
        return u
    }()

    /// Values only the default comp shader sees.
    static let internalUniforms: [String: (HType, String)] = {
        var u: [String: (HType, String)] = [:]
        addScalars(&u, "comp_a", ["", "gammaAdj", "echo_zoom", "echo_alpha"])
        addScalars(&u, "comp_b", ["echo_orientation", "fShader", "mirror_feedback", "pass_repeats"])
        // Its composite reads no user textures, so their sizes hold the corner colors.
        for (i, pass) in "abcd".enumerated() {
            for corner in 0..<4 { u["pass_\(pass)\(corner + 1)"] = (.vector(.float, 4), "texsize_user[\(i * 4 + corner)]") }
        }
        addScalars(&u, "comp_flags", ["invert", "brighten", "darken", "solarize"])
        return u
    }()

    private static func addScalars(_ u: inout [String: (HType, String)], _ field: String, _ names: [String]) {
        for (name, c) in zip(names, "xyzw") where !name.isEmpty { u[name] = (.float, "\(field).\(c)") }
    }
}
