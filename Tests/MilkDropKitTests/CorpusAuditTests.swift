import Foundation
@testable import MilkDropKit
import Testing

/// Portable first pass over the exact preset files, including unbundled packs.
/// JSON lines are written as each preset finishes so interrupted runs retain diagnostics.
@Suite(.enabled(if: ProcessInfo.processInfo.environment["MILKDROP_AUDIT_OUT"] != nil))
struct CorpusAuditTests {
    private struct Result: Codable {
        var path: String
        var equations: Int = 0
        var shaders: Int = 0
        /// The highest blur level the shaders read, to compare with what the original's compiler keeps.
        var blur: [String: Int] = [:]
        var issues: [String] = []
        /// Images the shaders read that do not come with the app.
        var images: [String] = []
        var defects: Set<PresetDefect> = []
    }

    /// `rand05`, `rand05_smalltiled`: any image of the app.
    private static func isRandom(_ name: String) -> Bool { name.prefixMatch(of: /rand[0-9][0-9]/) != nil }

    @Test func audit() throws {
        let env = ProcessInfo.processInfo.environment
        let report = URL(fileURLWithPath: try #require(env["MILKDROP_AUDIT_OUT"]))
        let bundled = try #require(MilkDropResources.presets)
        var roots = [("bundled", bundled)]
        if let pack = env["MILKDROP_PACK_DIR"] { roots.append(("pack", URL(fileURLWithPath: pack))) }
        var files: [(String, URL)] = []
        for (name, root) in roots {
            let enumerator = try #require(FileManager.default.enumerator(at: root, includingPropertiesForKeys: [.isRegularFileKey]))
            for case let file as URL in enumerator where file.pathExtension.lowercased() == "milk" {
                files.append((name + "/" + String(file.path.dropFirst(root.path.count + 1)), file))
            }
        }
        files.sort { $0.0 < $1.0 }
        #expect(!files.isEmpty)
        // MILKDROP_AUDIT_SHARD=i/n audits one of n contiguous ranges in its own process.
        // The reports concatenated in shard order equal the report of a single run.
        if let shard = env["MILKDROP_AUDIT_SHARD"] {
            let parts = shard.split(separator: "/").compactMap { Int($0) }
            try #require(parts.count == 2 && parts[1] > 0 && (0..<parts[1]).contains(parts[0]), "Expected MILKDROP_AUDIT_SHARD=i/n")
            files = Array(files[(files.count * parts[0] / parts[1])..<(files.count * (parts[0] + 1) / parts[1])])
        }
        try FileManager.default.createDirectory(at: report.deletingLastPathComponent(), withIntermediateDirectories: true)
        try Data().write(to: report)
        let output = try FileHandle(forWritingTo: report)
        defer { try? output.close() }
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.sortedKeys, .withoutEscapingSlashes]
        let images = Set(try FileManager.default.contentsOfDirectory(at: #require(MilkDropResources.textures), includingPropertiesForKeys: nil)
            .map { $0.deletingPathExtension().lastPathComponent.lowercased() })
        var translated: [String: (issues: [String], blur: Int?, images: [String])] = [:]
        var failed = 0
        for (index, item) in files.enumerated() {
            var result = Result(path: item.0)
            do {
                let preset = try PresetFile.load(item.1)
                let scope = EELScope(memory: EELMemory(), globals: EELGlobals())
                var blocks = [("init", preset.initCode), ("frame", preset.frameCode), ("pixel", preset.pixelCode)]
                for (i, wave) in preset.waves.enumerated() where wave.isEnabled {
                    blocks += [("wave\(i).init", wave.initCode), ("wave\(i).frame", wave.frameCode), ("wave\(i).point", wave.pointCode)]
                }
                for (i, shape) in preset.shapes.enumerated() where shape.isEnabled {
                    blocks += [("shape\(i).init", shape.initCode), ("shape\(i).frame", shape.frameCode)]
                }
                for (block, code) in blocks where !code.isEmpty {
                    result.equations += 1
                    do { _ = try scope.compile(code) }
                    catch { result.issues.append("EEL \(block): \(error)") }
                }
                for (name, stage, code) in [("warp", ShaderStage.warp, preset.warp), ("comp", .comp, preset.comp)] where !code.isEmpty {
                    result.shaders += 1
                    let key = name + "\n" + code
                    if let cached = translated[key] {
                        result.issues += cached.issues
                        result.blur[name] = cached.blur
                        result.images += cached.images
                        continue
                    }
                    var issues: [String] = []
                    var blur: Int?
                    var missing: [String] = []
                    for (label, language) in [("Metal", ShaderLanguage.metal), ("Direct3D", .d3d), ("GLES", .gles)] {
                        do {
                            let shader = try HLSLTranslator.native(code, stage: stage, language: language)
                            blur = shader.blurLevel
                            missing = shader.userTextures.map { $0.name.lowercased() }.filter { !images.contains($0) && !Self.isRandom($0) }
                        }
                        catch { issues.append("\(label) \(name): \(error)") }
                    }
                    translated[key] = (issues, blur, missing)
                    result.images += missing
                    result.blur[name] = blur
                    result.issues += issues
                }
            } catch { result.issues.append("load: \(error)") }
            if result.issues.contains(where: { $0.hasPrefix("EEL") }) { result.defects.insert(.code) }
            if result.issues.contains(where: { !$0.hasPrefix("EEL") }) { result.defects.insert(.shader) }
            if !result.images.isEmpty { result.defects.insert(.image) }
            if !result.issues.isEmpty { failed += 1 }
            try output.write(contentsOf: encoder.encode(result) + Data([10]))
            if (index + 1) % 500 == 0 { print("CORPUS \(index + 1)/\(files.count), \(failed) with diagnostics") }
        }
        print("CORPUS \(files.count) files, \(failed) with diagnostics, \(translated.count) unique shader stages; report: \(report.path)")
        if env["MILKDROP_AUDIT_STRICT"] == "1" { #expect(failed == 0) }
    }
}
