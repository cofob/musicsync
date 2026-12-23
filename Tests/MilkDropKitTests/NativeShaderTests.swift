import Foundation
@testable import MilkDropKit
import Testing

@Suite struct NativeShaderTests {
    @Test func uniformAndVertexLayout() {
        #expect(MemoryLayout<ShaderUniforms>.stride == 144 * 16)
        #expect(MemoryLayout<GeometryVertex>.stride == 32)
        #expect(WarpMesh.floatsPerVertex == 12)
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
}
