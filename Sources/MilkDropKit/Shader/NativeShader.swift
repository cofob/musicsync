#if !os(Android)
import Foundation
#endif

/// All targets use the same preset parser, type checker, conversions, and
/// uniform layout. Only the shading language and resource bindings differ.
enum ShaderLanguage { case metal, d3d, gles }

extension HLSLTranslator {
    // A horizontal reflection in the feedback loop alternates the image
    // every frame. Average the two orientations before decay, without
    // another framebuffer, presentation delay or extra render pass.
    private static let mobileWarp = """
    shader_body {
        if (mirror_feedback > 0.5) {
            float2 other = float2(1.0 - uv.x, uv.y);
            ret = (tex2Dlod(sampler_main, float4(uv, 0.0, 0.0)).rgb
                 + tex2Dlod(sampler_main, float4(other, 0.0, 0.0)).rgb) * (0.5 * decay);
        } else {
            ret = tex2D(sampler_main, uv).rgb * decay;
        }
    }
    """

    static func native(_ hlsl: String, stage: ShaderStage, language: ShaderLanguage) throws -> TranslatedShader {
        let warp = language == .gles ? mobileWarp : defaultWarp
        let source = hlsl.isEmpty ? (stage == .warp ? warp : defaultComp) : hlsl
        let generator = MSLGenerator(allowInternal: hlsl.isEmpty, language: language)
        let code = try generator.generate(try HLSLParser.parse(source))
        return TranslatedShader(source: code, userTextures: generator.userTextures, blurLevel: generator.blurLevel)
    }
}

extension MSLGenerator {
    func condition(_ v: Value) throws -> String {
        language == .gles ? try convert(v, to: .scalar(.bool)).code : v.code
    }

    /// The sampler and texture are separate bindings in D3D. In GLES each
    /// used (texture, sampler) pair gets one texture unit, even if a shader
    /// samples the same image with multiple different filter/address modes.
    func nativeSample(_ texture: String, _ sampler: String, _ dims: Int,
                      _ suffix: String, _ v: [Value]) throws -> Value {
        let tex = String(texture.dropFirst(3))
        let mode = sampler.hasPrefix("_c.") ? String(sampler.dropFirst(3)) : sampler
        let slot: Int
        if let n = MSLPreamble.textures.firstIndex(where: { tex == "md_" + $0.name }) {
            slot = n
        } else if let i = Int(tex.dropFirst(7)) {
            slot = MSLPreamble.textures.count + i
        } else {
            throw HLSLError("missing texture binding")
        }
        let binding = "md_tex\(slot)_\(mode.dropFirst(3))"
        nativeSamplers[binding] = dims == 3
        let f4 = HType.vector(.float, 4), t = HType.vector(.float, dims)
        var direct = "Sample", gl = "texture"
        var args: String
        switch suffix {
        case "lod", "bias", "proj":
            let coord = try convert(v[1], to: f4).code
            let pos = "\(coord).\("xyz".prefix(dims))"
            if suffix == "proj" { args = "\(pos) / \(coord).w" }
            else {
                if suffix == "lod" { direct = "SampleLevel"; gl = "textureLod" }
                else { direct = "SampleBias" }
                args = "\(pos), \(coord).w"
            }
        case "grad":
            guard v.count == 4 else { throw HLSLError("expects 4 arguments") }
            direct = "SampleGrad"; gl = "textureGrad"
            args = try v.dropFirst().map { try convert($0, to: t).code }.joined(separator: ", ")
        default: args = try convert(v[1], to: t).code
        }
        return Value(code: language == .d3d ? "\(tex).\(direct)(\(mode), \(args))" : "\(gl)(\(binding), \(args))", type: f4)
    }

    private static let uniformBlock: String = {
        let text = MSLPreamble.source
        let start = text.range(of: "struct ShaderUniforms {")!.lowerBound
        let end = text[start...].range(of: "};")!.upperBound
        return String(text[start..<end])
    }()

    func nativeProgram(members: [String], functions: [String], initializers: [String], body: String) -> String {
        let d3d = language == .d3d
        var header: String
        var entry: String
        if d3d {
            header = """
            #pragma pack_matrix(row_major)
            #define fract frac
            #define mix lerp
            #define dfdx ddx
            #define dfdy ddy
            #define md_mul_cw(a,b) ((a)*(b))
            #define md_div_cw(a,b) ((a)/(b))
            \(Self.uniformBlock)
            cbuffer Frame : register(b0) { ShaderUniforms md_u; };
            SamplerState md_smain : register(s0);
            SamplerState md_fw : register(s1);
            SamplerState md_fc : register(s2);
            SamplerState md_pw : register(s3);
            SamplerState md_pc : register(s4);
            struct MDVaryings { float4 position : SV_Position; float2 uv : TEXCOORD0; float2 uv_orig : TEXCOORD1; float4 color : COLOR0; };

            """
            for (i, t) in MSLPreamble.textures.enumerated() {
                header += "Texture\(t.is3D ? 3 : 2)D<float4> md_\(t.name) : register(t\(i));\n"
            }
            for i in userTextures.indices {
                header += "Texture2D<float4> md_user\(i) : register(t\(MSLPreamble.textures.count + i));\n"
            }
            entry = "float4 main(MDVaryings md_in) : SV_Target {"
        } else {
            header = """
            #version 300 es
            precision highp float;
            precision highp int;
            #define float2 vec2
            #define float3 vec3
            #define float4 vec4
            #define int2 ivec2
            #define int3 ivec3
            #define int4 ivec4
            #define uint2 uvec2
            #define uint3 uvec3
            #define uint4 uvec4
            #define bool2 bvec2
            #define bool3 bvec3
            #define bool4 bvec4
            #define float2x2 mat2
            #define float2x3 mat2x3
            #define float2x4 mat2x4
            #define float3x2 mat3x2
            #define float3x3 mat3
            #define float3x4 mat3x4
            #define float4x2 mat4x2
            #define float4x3 mat4x3
            #define float4x4 mat4
            #define atan2 atan
            #define rsqrt inversesqrt
            #define log10(a) (log(a)/log(10.0))
            #define saturate(a) clamp(a,0.0,1.0)
            #define dfdx dFdx
            #define dfdy dFdy
            #define md_mul_cw matrixCompMult
            #define md_div_cw(a,b) ((a)/(b))
            \(Self.uniformBlock)
            layout(std140) uniform Frame { ShaderUniforms md_u; };
            struct MDVaryings { vec2 uv; vec2 uv_orig; vec4 color; };
            in vec2 vUV;
            in vec2 vOriginal;
            in vec4 vColor;
            layout(location = 0) out vec4 resultColor;

            """
            for (name, volume) in nativeSamplers.sorted(by: { $0.key < $1.key }) {
                header += "uniform highp sampler\(volume ? 3 : 2)D \(name);\n"
            }
            for n in 1...4 {
                let t = n == 1 ? "float" : "vec\(n)", b = n == 1 ? "bool" : "bvec\(n)"
                header += "\(t) fmod(\(t) x, \(t) y) { return x - y * trunc(x / y); }\n"
                header += "\(b) isfinite(\(t) x) { return "
                if n == 1 { header += "!isnan(x) && !isinf(x); }\n" }
                else {
                    let values = Self.xyzw.prefix(n).map { "isfinite(x.\($0))" }
                    header += "\(b)(\(values.joined(separator: ", "))); }\n"
                }
            }
            entry = "vec4 md_fragment(MDVaryings md_in) {"
        }
        let main = """
        #define md_pow(x,y) pow(abs(x),y)
        float4x3 md_rot(float4x4 m) { return float4x3(m[0].xyz,m[1].xyz,m[2].xyz,m[3].xyz); }
        struct MDContext { int padding; \(members.joined(separator: "\n")) };
        \(functions.joined(separator: "\n"))
        \(entry)
            MDContext _c\(d3d ? " = (MDContext)0" : "");
            _c.padding = 0;
            \(initializers.joined(separator: "\n"))
            float2 uv = md_in.uv;
            float2 uv_orig = md_in.uv_orig;
            float rad = length(uv_orig - 0.5);
            float ang = atan2(uv_orig.x - 0.5, uv_orig.y - 0.5);
            float3 hue_shader = md_in.color.rgb;
            float3 ret = float3(0.0, 0.0, 0.0);
            \(body)
            return float4(ret, md_in.color.a);
        }
        """
        return header + main + (d3d ? "\n" : "\nvoid main() { resultColor = md_fragment(MDVaryings(vUV, vOriginal, vColor)); }\n")
    }
}
