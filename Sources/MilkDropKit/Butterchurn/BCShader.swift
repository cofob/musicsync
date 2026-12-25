/// The HLSL that butterchurn's converter makes from a shader of a preset and gives to its translator (milkdrop-preset-converter by Jordan Berg,
/// MIT license).
enum BCShader {
    /// Empty for a preset without this shader, which then has the fixed one.
    static func text(_ code: String) -> String {
        guard !code.isEmpty else { return "" }
        var code = code
        // The header has the sampler already.
        for name in ["sampler sampler_pw_noise_lq;\n", "sampler2D sampler_pw_noise_lq;\n", "sampler sampler_pw_noise_hq;\n", "sampler2D sampler_pw_noise_hq;\n"] {
            code = replacing(name, "", in: code)
        }
        let (head, body) = parts(code)
        return header + replacing("sampler sampler_", "sampler2D sampler_", in: head)
            + "\n\nfloat4 \(entry) (float2 uv : TEXCOORD0) : COLOR0\n{\nfloat3 ret;\n\n" + body + "\n\nreturn float4(ret, 1.0);\n}"
    }

    static let entry = "main_shader_sentinel"

    /// What is before `shader_body`, and what is between the braces after it.
    private static func parts(_ code: String) -> (String, String) {
        let bytes = Array(code.utf8), word = Array("shader_body".utf8)
        func text(_ part: ArraySlice<UInt8>) -> String { String(decoding: part, as: UTF8.self) }
        guard bytes.count > word.count, let start = (0...(bytes.count - word.count)).first(where: { bytes[$0...].starts(with: word) }) else { return ("", code) }
        let open = bytes[start...].firstIndex(of: UInt8(ascii: "{")).map { $0 + 1 } ?? start
        let close = bytes[start...].lastIndex(of: UInt8(ascii: "}")) ?? start
        return (text(bytes[..<start]), text(bytes[min(open, close)..<max(open, close)]))
    }

    /// Only the first one.
    private static func replacing(_ old: String, _ new: String, in text: String) -> String {
        let bytes = Array(text.utf8), word = Array(old.utf8)
        guard bytes.count >= word.count, let at = (0...(bytes.count - word.count)).first(where: { bytes[$0] == word[0] && bytes[$0...].starts(with: word) }) else { return text }
        return String(decoding: bytes[..<at] + Array(new.utf8) + bytes[(at + word.count)...], as: UTF8.self)
    }

    private static let header: String = {
        func each(_ type: String, _ names: [String]) -> String { names.map { "\(type) \($0);\n" }.joined() }
        return """
        #define  M_PI   3.14159265359
        #define  M_PI_2 6.28318530718
        #define  M_INV_PI_2  0.159154943091895

        """ + each("uniform sampler2D", ["main", "fw_main", "pw_main", "fc_main", "pc_main", "noise_lq", "noise_lq_lite", "noise_mq", "noise_hq"].map { "sampler_" + $0 })
            + each("uniform sampler3D", ["sampler_noisevol_lq", "sampler_noisevol_hq"])
            + each("uniform sampler2D", ["sampler_pw_noise_lq", "sampler_blur1", "sampler_blur2", "sampler_blur3"])
            + each("float4", ["noise_lq", "noise_mq", "noise_hq", "noise_lq_lite", "noisevol_lq", "noisevol_hq"].map { "texsize_" + $0 })
            + each("float4", ["_qa", "_qb", "_qc", "_qd", "_qe", "_qf", "_qg", "_qh"]) + each("float", (1...32).map { "q\($0)" })
            + each("float", ["blur1_min", "blur1_max", "blur2_min", "blur2_max", "blur3_min", "blur3_max", "scale1", "scale2", "scale3", "bias1", "bias2", "bias3"])
            + each("float4", ["slow_roam_cos", "roam_cos", "slow_roam_sin", "roam_sin"]) + each("float3", ["hue_shader"]) + each("float", ["time"])
            + each("float4", ["rand_preset", "rand_frame"])
            + each("float", ["progress", "frame", "fps", "decay", "bass", "mid", "treb", "vol", "bass_att", "mid_att", "treb_att", "vol_att"])
            + each("float4", ["texsize", "aspect"]) + each("float", ["rad", "ang"]) + each("float2", ["uv_orig"]) + """
        #define GetMain(uv) (tex2D(sampler_main,uv).xyz)
        #define GetPixel(uv) (tex2D(sampler_main,uv).xyz)
        #define GetBlur1(uv) (tex2D(sampler_blur1,uv).xyz*scale1 + bias1)
        #define GetBlur2(uv) (tex2D(sampler_blur2,uv).xyz*scale2 + bias2)
        #define GetBlur3(uv) (tex2D(sampler_blur3,uv).xyz*scale3 + bias3)
        #define lum(x) (dot(x,float3(0.32,0.49,0.29)))
        #define tex2d tex2D
        #define tex3d tex3D

        """
    }()
}

/// A preset that is ready to show in butterchurn's mode.
final class BCPrepared: Sendable {
    let file: BCFile

    /// Asks `compile` for the shaders of the preset. An empty text is the fixed shader, and also replaces one that does not compile.
    /// butterchurn itself draws nothing then.
    /// The translator puts some operations without parentheses in the wrong order and does not know the settings of samplers, so it gets the
    /// shader as our parser understands it, and the text of the file when that does not compile.
    init(_ text: String, compile: (String, ShaderStage) -> Bool) {
        file = BCFile(text)
        for (code, stage) in [(file.warp, ShaderStage.warp), (file.comp, .comp)] {
            let texts = code.isEmpty ? [] : file.isGLSL ? [code] : [HLSLPrinter.parenthesized(code), code].compactMap { $0 }.map(BCShader.text)
            if !texts.contains(where: { compile($0, stage) }) { _ = compile("", stage) }
        }
    }
}
