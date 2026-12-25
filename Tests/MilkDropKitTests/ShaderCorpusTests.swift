import Foundation
import Metal
@testable import MilkDropKit
import Testing

/// Compiles all presets as the app does, four at a time, and gives the shaders that Metal refused with the start of its answer.
private func refusedShaders(_ files: [URL], _ device: MTLDevice, _ profile: RenderProfile = .performance) async -> [String] {
    await withTaskGroup(of: [String].self) { group in
        var refused: [String] = [], next = files.makeIterator()
        func add() {
            guard let file = next.next() else { return }
            group.addTask {
                do {
                    let compiled = try await CompiledPreset.compile(PresetFile.load(file), device: device, profile: profile)
                    return compiled.fallbacks.map { "\(file.lastPathComponent) \($0.prefix(600))" }
                } catch { return ["\(file.lastPathComponent) \(error)"] }
            }
        }
        for _ in 0..<4 { add() }
        for await result in group { refused += result; add() }
        return refused
    }
}

@Suite struct ShaderCorpusTests {
    @Test func bundledPresetsCompile() async throws {
        guard let device = MTLCreateSystemDefaultDevice() else { return }
        let presets = try FileManager.default.contentsOfDirectory(at: #require(MilkDropResources.presets), includingPropertiesForKeys: nil)
            .filter { $0.pathExtension == "milk" }.sorted { $0.lastPathComponent < $1.lastPathComponent }
        let refused = await refusedShaders(presets, device)
        for text in refused { print("REFUSED", text) }
        #expect(presets.count > 200 && refused.count <= 3)
    }
}

/// Compiles every preset under `MILKDROP_PACK_DIR` and lists the refused shaders.
@Suite(.enabled(if: ProcessInfo.processInfo.environment["MILKDROP_PACK_DIR"] != nil))
struct PackShaderCorpusTests {
    @Test func packPresetsCompile() async throws {
        guard let device = MTLCreateSystemDefaultDevice(), let dir = ProcessInfo.processInfo.environment["MILKDROP_PACK_DIR"] else { return }
        let files = (FileManager.default.enumerator(at: URL(fileURLWithPath: dir), includingPropertiesForKeys: nil)?.allObjects as? [URL] ?? [])
            .filter { $0.pathExtension == "milk" }.sorted { $0.path < $1.path }
        let refused = await refusedShaders(files, device)
        for text in refused { print("REFUSED", text) }
        print("REFUSED \(refused.count) shaders of \(files.count) presets")
        #expect(refused.count * 100 <= files.count)
    }
}
