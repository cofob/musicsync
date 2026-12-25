import Foundation
import Metal
@testable import MilkDropKit
import Testing

/// CLI adapter for scripts/compare-renderers.py. Each invocation starts a
/// fresh renderer, bypasses cached shader binaries and checks the GPU status.
@Suite(.enabled(if: ProcessInfo.processInfo.environment["MILKDROP_CAPTURE_PRESET"] != nil))
struct CorpusMetalCaptureTests {
    @Test func capture() async throws {
        let env = ProcessInfo.processInfo.environment
        let file = URL(fileURLWithPath: try #require(env["MILKDROP_CAPTURE_PRESET"]))
        let out = URL(fileURLWithPath: try #require(env["MILKDROP_CAPTURE_OUT"]))
        let frames = try #require(env["MILKDROP_CAPTURE_FRAMES"]).split(separator: ",").compactMap { Int($0) }
        try #require(!frames.isEmpty && frames.allSatisfy { (1...1024).contains($0) })
        let textures = try JSONDecoder().decode([String].self, from: Data((env["MILKDROP_CAPTURE_TEXTURES"] ?? "[]").utf8))
            .map { URL(fileURLWithPath: $0) }
        let pcm = try env["MILKDROP_AUDIO_U8"].map { try Data(contentsOf: URL(fileURLWithPath: $0)) }
        let device = try #require(MTLCreateSystemDefaultDevice())
        let mode = env["MILKDROP_COMPAT"].flatMap { Int($0) }.flatMap(Compatibility.init) ?? .original
        let profile = env["MILKDROP_PROFILE"].flatMap { Int($0) }.flatMap(RenderProfile.init) ?? .exact
        let seed = env["MILKDROP_SEED"].flatMap { UInt32($0) } ?? 1, number = { (key: String) in env[key].flatMap(Double.init) }
        // MILKDROP_SHADERS: a folder with compiled shaders of the preset cache.
        CompiledPreset.useShaders(from: env["MILKDROP_SHADERS"].map { URL(fileURLWithPath: $0) })
        func compile(_ file: URL) async throws -> CompiledPreset {
            let compiled = try await CompiledPreset.compile(PresetFile.load(file, compatibility: mode), device: device, profile: profile, textureFolders: textures, reference: seed)
            if let folder = env["MILKDROP_SHADERS"] {
                print("ready shaders: \(compiled.shaders.filter { FileManager.default.fileExists(atPath: "\(folder)/\($0).metallib") }.count) of \(compiled.shaders.filter { !$0.isEmpty }.count)")
            }
            try #require(compiled.fallbacks.isEmpty || env["MILKDROP_ALLOW_FALLBACK"] == "1", "\(compiled.fallbacks)")
            return compiled
        }
        // The names are those of the other capture hosts (Renderer/Tests/CorpusCapture.hpp): MILKDROP_PREVIOUS draws until frame
        // MILKDROP_LEAD, then the preset comes with a blend, and MILKDROP_NEXT MILKDROP_GAP frames later.
        var shows = [(frame: 0, preset: try await compile(file), blend: 0.0)]
        if let previous = env["MILKDROP_PREVIOUS"] {
            let lead = Int(number("MILKDROP_LEAD") ?? 30), blend = number("MILKDROP_BLEND") ?? 0
            shows = [(0, try await compile(URL(fileURLWithPath: previous)), 0), (lead, shows[0].preset, blend)]
            if let next = env["MILKDROP_NEXT"] { shows.append((lead + Int(number("MILKDROP_GAP") ?? 0), try await compile(URL(fileURLWithPath: next)), blend)) }
        }
        let captured = try ParityTests.renderFrames(shows, device: device, keep: frames, pcm: pcm, seed: seed)
        try FileManager.default.createDirectory(at: out, withIntermediateDirectories: true)
        for (frame, bytes) in captured.frames {
            try Data(bytes).write(to: out.appendingPathComponent("\(frame).rgba"), options: .atomic)
        }
        print("\(device.name) mean frame ms: \(captured.ms)")
    }
}
