#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// MilkDrop's GenWarpPShaderText and GenCompPShaderText.
enum DefaultShaders {
    /// What the original draws when Direct3D rejects a preset's own shader: its files `warp_ps.fx` and `comp_ps.fx`.
    /// This is not the shader of a preset that has none, which uses decay, gamma and echo.
    static func fallback(_ stage: ShaderStage) -> String {
        "shader_body {\nret = tex2D(sampler_main, uv).xyz;\n\(stage == .warp ? "ret -= 0.004;\n" : "")}"
    }

    /// Whether the original's compiler accepts a shader for the version that the preset asks for (`PSVERSION_WARP`,
    /// `PSVERSION_COMP`). Versions 2 and 3 are Direct3D's shader models 2.0 and 2.x, which have limits of their own.
    static func isAccepted(_ code: String, version: Double) -> Bool {
        guard version < 4 else { return true }
        if code.contains("tex2Dlod") || code.contains("tex3Dlod") { return false }
        guard version < 3 else { return true }
        var hash: UInt64 = 0xcbf2_9ce4_8422_2325
        for byte in code.utf8 { hash = (hash ^ UInt64(byte)) &* 0x100_0000_01b3 }
        return !tooLong.contains(hash)
    }

    /// FNV-1a of the shaders with 65 instructions after compilation; shader model 2.0 takes 64. These are all such
    /// shaders of Cream of the Crop. Only Direct3D 9's own compiler can count them.
    private static let tooLong: Set<UInt64> = [
        0xaeb7210546855130,
        0x5bd2e7d679b08293,
        0x7b687e3250c9b52b,
    ]

    static func warp(_ v: [String: Double]) -> String {
        """
        shader_body {
            ret = tex2D(sampler\(v["wrap"] == 0 ? "_fc" : "")_main, uv).xyz;
            ret *= \(number(v["decay"], 100));
        }
        """
    }

    static func comp(_ v: [String: Double]) -> String {
        var lines = ["ret = tex2D(sampler_main, uv).xyz;"]
        if let alpha = v["echo_alpha"], alpha > 0.001 {
            let orientation = Int(v["echo_orient"] ?? 0), zoom = 1 / (v["echo_zoom"] ?? 1)
            lines = ["float2 uv_echo = (uv - 0.5)*\(number(zoom, 1000))*float2(\(orientation % 2 != 0 ? -1 : 1),\(orientation >= 2 ? -1 : 1)) + 0.5;",
                     "ret = lerp(tex2D(sampler_main, uv).xyz, tex2D(sampler_main, uv_echo).xyz, \(number(alpha, 100)));"]
        }
        lines.append("ret *= \(number(v["gamma"], 100));")
        if let hue = v["fshader"], hue > 0.001 {
            lines.append(hue >= 1 ? "ret *= hue_shader;" : "ret *= \(number(1 - hue, 100)) + \(number(hue, 100))*hue_shader;")
        }
        for (key, line) in [("brighten", "ret = sqrt(ret);"), ("darken", "ret *= ret;"), ("solarize", "ret = ret*(1-ret)*4;"), ("invert", "ret = 1 - ret;")]
        where v[key, default: 0] != 0 { lines.append(line) }
        return "shader_body {\n" + lines.joined(separator: "\n") + "\n}"
    }

    /// The number rounded as `%.2f` (`scale` 100) or `%.3f` (1000) prints it.
    private static func number(_ x: Double?, _ scale: Double) -> Double { ((x ?? 0) * scale).rounded(.toNearestOrEven) / scale }
}
