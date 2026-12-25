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
        let preset = try PresetFile.load(file)
        let compiled = try await CompiledPreset.compile(preset, device: device, screenFormat: .rgba8Unorm, shaders: nil)
        try #require(compiled.fallbacks.isEmpty, "\(compiled.fallbacks)")
        let captured = try ParityTests.renderFrames(compiled, device: device, keep: frames, textures: textures, pcm: pcm, seed: 1)
        try FileManager.default.createDirectory(at: out, withIntermediateDirectories: true)
        for (frame, bytes) in captured.frames {
            try Data(bytes).write(to: out.appendingPathComponent("\(frame).rgba"), options: .atomic)
        }
        print("\(device.name) mean frame ms: \(captured.ms)")
    }
}
