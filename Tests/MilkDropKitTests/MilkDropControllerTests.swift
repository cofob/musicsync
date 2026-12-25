import Foundation
import MetalKit
@testable import MilkDropKit
import Testing

@MainActor @Suite struct MilkDropControllerTests {
    /// The settings change while a preset plays: it stays, and the next frames come from the new engine and profile.
    @Test func settingsChangeWhileAPresetPlays() async throws {
        guard let device = MTLCreateSystemDefaultDevice() else { return }
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: dir) }
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        for name in ["A", "B"] {
            try Data("[preset00]\nMILKDROP_PRESET_VERSION=201\nPSVERSION_WARP=2\nPSVERSION_COMP=2\nwarp_1=`shader_body { ret = 0.5; }\ncomp_1=`shader_body { ret = 0.6; }\n".utf8)
                .write(to: dir.appendingPathComponent(name + ".milk"))
        }
        let controller = MilkDropController(folders: [dir])
        let view = MTKView(frame: CGRect(x: 0, y: 0, width: 64, height: 48), device: device)
        view.colorPixelFormat = MilkDropController.screenFormat
        view.isPaused = true

        var options = PresetCycler.Options()
        options.builtIn = false
        options.cycle = false
        options.blend = 0.1
        controller.configure(options)
        await controller.listed()
        controller.select("A")
        /// The profile that draws once `isDone`, or nil after ten seconds.
        func profile(_ isDone: (RenderProfile?) -> Bool) async throws -> RenderProfile? {
            for _ in 0..<500 {
                controller.draw(in: view)
                try await Task.sleep(for: .milliseconds(20))
                let loop = controller.loop
                let profile = await withCheckedContinuation { done in loop.queue.async { done.resume(returning: loop.renderer?.profile) } }
                if controller.current != nil, isDone(profile) { return profile }
            }
            return nil
        }
        #expect(try await profile { $0 == .performance } == .performance && controller.current == "A")
        for wanted in [RenderProfile.original, .exact] {
            controller.configure(options, profile: wanted)
            #expect(try await profile { $0 == wanted } == wanted && controller.current == "A")
        }
        // The other engines have one profile.
        for mode in [Compatibility.projectM, .butterchurn] {
            options.compatibility = mode
            controller.configure(options, profile: .exact)
            #expect(try await profile { $0 == .performance } == .performance)
        }
        controller.select("B")
        #expect(try await profile { _ in controller.current == "B" } == .performance)
        #expect(controller.failed.isEmpty)
    }
}
