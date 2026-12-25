import Foundation
import Metal
@testable import MilkDropKit
import Testing

@Suite struct RendererTests {
    static func screen(_ device: MTLDevice, _ w: Int = 320, _ h: Int = 200) -> MTLTexture? {
        let d = MTLTextureDescriptor.texture2DDescriptor(pixelFormat: .bgra8Unorm, width: w, height: h, mipmapped: false)
        d.usage = [.renderTarget, .shaderRead]
        d.storageMode = .shared
        return device.makeTexture(descriptor: d)
    }

    /// Mean brightness 0…255 of the screen texture.
    static func brightness(_ t: MTLTexture) -> Double {
        var bytes = [UInt8](repeating: 0, count: t.width * t.height * 4)
        t.getBytes(&bytes, bytesPerRow: t.width * 4, from: MTLRegionMake2D(0, 0, t.width, t.height), mipmapLevel: 0)
        return Double(bytes.enumerated().filter { $0.offset % 4 != 3 }.map { Int($0.element) }.reduce(0, +)) / Double(t.width * t.height * 3)
    }

    /// Renders `frames` frames of a loud sine with `preset`; returns the mean brightness of the last one.
    static func render(_ preset: Preset, frames: Int, renderer: Renderer, screen: MTLTexture) async throws -> Double {
        let compiled = try await CompiledPreset.compile(preset, device: renderer.device)
        try renderer.show(compiled, blend: 0)
        for i in 0..<frames {
            let tone = (0..<1024).map { Float(0.6 * sin(Double(i * 1024 + $0) * 0.05)) }
            let buffer = try #require(renderer.queue.makeCommandBuffer())
            renderer.render(into: screen, buffer: buffer, size: SIMD2(screen.width, screen.height), left: tone, right: tone,
                            sampleRate: 44100, now: Double(i) / 60)
            buffer.commit()
            await buffer.completed()
            #expect(buffer.status == .completed, "\(preset.name)")
        }
        return brightness(screen)
    }

    @Test func rendersBundledPresets() async throws {
        guard let device = MTLCreateSystemDefaultDevice(), let screen = Self.screen(device) else { return }
        let renderer = try #require(Renderer(device: device))
        let folder = try #require(MilkDropResources.presets)
        let files = try FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil)
            .filter { $0.pathExtension == "milk" }.sorted { $0.path < $1.path }
        let sample = stride(from: 0, to: files.count, by: 20).map { files[$0] }
        var dark: [String] = []
        let start = Date()
        for file in sample {
            let preset = try PresetFile.load(file)
            if try await Self.render(preset, frames: 30, renderer: renderer, screen: screen) < 1 { dark.append(preset.name) }
        }
        print("rendered \(sample.count) presets × 30 frames in \(Date().timeIntervalSince(start)) s; dark: \(dark)")
        #expect(dark.count <= sample.count / 4)
    }

    /// A far-zoomed video echo reads small mip levels of the frame; on the first frame they must be black too.
    @Test func firstFrameEchoIsBlack() async throws {
        guard let device = MTLCreateSystemDefaultDevice(), let screen = Self.screen(device) else { return }
        let renderer = try #require(Renderer(device: device))
        let preset = PresetFile.parse("[preset00]\nfWaveAlpha=0\nfVideoEchoAlpha=1\nfVideoEchoZoom=0.25\nfGammaAdj=1\nmv_a=0\nob_a=0\nib_a=0", name: "T")
        #expect(try await Self.render(preset, frames: 1, renderer: renderer, screen: screen) < 0.5)
    }

    /// A comp shader that tiles the frame reads its smaller mip levels. In the original (checked with it) they are of the
    /// frame before, and still black in the first one.
    @Test func compReadsMipsOfTheFrameBefore() async throws {
        guard let device = MTLCreateSystemDefaultDevice(), let screen = Self.screen(device) else { return }
        let renderer = try #require(Renderer(device: device))
        let preset = PresetFile.parse("""
            [preset00]
            MILKDROP_PRESET_VERSION=201
            fWaveAlpha=0
            mv_a=0
            warp_1=`shader_body { ret = 0.5; }
            comp_1=`shader_body { ret = tex2D(sampler_main, uv*4).xyz; }
            """, name: "T")
        #expect(try await Self.render(preset, frames: 1, renderer: renderer, screen: screen) == 0)
        #expect(abs(try await Self.render(preset, frames: 2, renderer: renderer, screen: screen) - 127) < 2)
    }

    /// Without a comp shader MilkDrop 2 uses fixed-function passes (`ShowToUser_NoShaders`): with echo, gamma adds
    /// each layer at least once; brighten is 1 - (1 - x)² and solarize 2x(1 - x), on the clamped picture.
    @Test func fixedFunctionComp() async throws {
        guard let device = MTLCreateSystemDefaultDevice(), let screen = Self.screen(device) else { return }
        let renderer = try #require(Renderer(device: device))
        func level(_ lines: String, warp: Double) async throws -> Double {
            let preset = PresetFile.parse("[preset00]\nMILKDROP_PRESET_VERSION=201\nPSVERSION_COMP=0\nfWaveAlpha=0\nmv_a=0\n\(lines)\nwarp_1=`shader_body { ret = \(warp); }", name: "T")
            return try await Self.render(preset, frames: 1, renderer: renderer, screen: screen)
        }
        #expect(abs(try await level("fGammaAdj=1\nbSolarize=1", warp: 0.5) - 128) < 3)
        #expect(abs(try await level("fGammaAdj=1\nbBrighten=1", warp: 0.25) - 112) < 3)
        #expect(abs(try await level("fGammaAdj=2\nbBrighten=1", warp: 0.75) - 255) < 3)
        #expect(abs(try await level("fGammaAdj=0.5\nfVideoEchoAlpha=0.5\nfVideoEchoZoom=1", warp: 0.5) - 128) < 3)
    }

    /// With the limit, a black-to-white cut shows one step brighter at first; the same picture then stays.
    @Test func limitsBrightness() async throws {
        guard let device = MTLCreateSystemDefaultDevice(), let screen = Self.screen(device) else { return }
        let renderer = try #require(Renderer(device: device))
        renderer.limitsBrightness = true
        func preset(_ value: Double) -> Preset { PresetFile.parse("[preset00]\nMILKDROP_PRESET_VERSION=201\nPSVERSION_WARP=0\nfWaveAlpha=0\nmv_a=0\ncomp_1=`shader_body { ret = \(value); }", name: "T") }
        #expect(try await Self.render(preset(0), frames: 1, renderer: renderer, screen: screen) < 1)
        #expect(try await Self.render(preset(1), frames: 1, renderer: renderer, screen: screen) < 20)
        #expect(try await Self.render(preset(1), frames: 120, renderer: renderer, screen: screen) > 250)
    }

    /// With the limit, a flash of one frame becomes one step, and a lasting change arrives after more of them.
    @Test func flashBecomesFade() async throws {
        guard let device = MTLCreateSystemDefaultDevice(), let screen = Self.screen(device) else { return }
        let renderer = try #require(Renderer(device: device))
        renderer.limitsBrightness = true
        let preset = PresetFile.parse("""
            [preset00]
            MILKDROP_PRESET_VERSION=201
            PSVERSION_WARP=0
            fWaveAlpha=0
            mv_a=0
            per_frame_1=n = n + 1; q1 = equal(n, 2) + above(n, 3);
            comp_1=`shader_body { ret = q1; }
            """, name: "T")
        try renderer.show(try await CompiledPreset.compile(preset, device: device), blend: 0)
        var levels: [Double] = []
        for i in 0..<90 {
            let buffer = try #require(renderer.queue.makeCommandBuffer())
            renderer.render(into: screen, buffer: buffer, size: SIMD2(320, 200), left: [], right: [], sampleRate: 44100, now: Double(i) / 60)
            buffer.commit()
            await buffer.completed()
            levels.append(Self.brightness(screen) / 255)
        }
        #expect(levels[0] < 0.01 && abs(levels[1] - 0.8 / 60) < 0.005 && levels[2] < 0.01)
        #expect(zip(levels[3...], levels[4...]).allSatisfy { $1 >= $0 - 0.01 && $1 - $0 < 0.03 } && levels[89] > 0.99)
    }

    /// The composite has the size of the screen, and only the frames inside have another one.
    @Test func compositeHasTheSizeOfTheScreen() async throws {
        guard let device = MTLCreateSystemDefaultDevice(), let screen = Self.screen(device, 640, 400) else { return }
        // Stripes of one pixel of the screen. At half the size they would be one gray.
        let preset = PresetFile.parse("[preset00]\nMILKDROP_PRESET_VERSION=201\nPSVERSION_WARP=0\nfWaveAlpha=0\ncomp_1=`shader_body { ret = frac(uv.x * 320) < 0.6; }", name: "T")
        for profile in RenderProfile.allCases {
            let renderer = try #require(Renderer(device: device, profile: profile, seed: 1))
            try renderer.show(try await CompiledPreset.compile(preset, device: device, profile: profile), blend: 0)
            let buffer = try #require(renderer.queue.makeCommandBuffer())
            renderer.render(into: screen, buffer: buffer, size: SIMD2(320, 200), left: [], right: [], sampleRate: 44100, now: 0)
            buffer.commit()
            await buffer.completed()
            var row = [UInt8](repeating: 0, count: 640 * 4)
            screen.getBytes(&row, bytesPerRow: 640 * 4, from: MTLRegionMake2D(0, 200, 640, 1), mipmapLevel: 0)
            let values = Set((10..<630).map { row[$0 * 4] })
            #expect(profile == .exact ? values.count == 1 : values == [0, 255], "\(profile): \(values)")
        }
    }

    /// Every mode of `Compatibility` draws, and a preset can show a second time.
    @Test(arguments: Compatibility.allCases) func modesDraw(_ mode: Compatibility) async throws {
        guard let device = MTLCreateSystemDefaultDevice(), let screen = Self.screen(device) else { return }
        let file = try #require(MilkDropResources.presets?.appendingPathComponent("Aderrasi - Airhandler (Principle of Sharing).milk"))
        let renderer = try #require(Renderer(device: device, seed: 1))
        let compiled = try await CompiledPreset.compile(PresetFile.load(file, compatibility: mode), device: device, reference: 1)
        #expect(compiled.fallbacks.isEmpty)
        for _ in 0..<2 {
            try renderer.show(compiled, blend: 0)
            for i in 0..<20 {
                let buffer = try #require(renderer.queue.makeCommandBuffer())
                renderer.render(into: screen, buffer: buffer, size: SIMD2(320, 200), left: DemoTrack.samples(frame: i), right: DemoTrack.samples(frame: i),
                                sampleRate: 44100, now: Double(i) / 60)
                buffer.commit()
                await buffer.completed()
                #expect(buffer.status == .completed)
            }
            #expect(Self.brightness(screen) > 2)
        }
    }

    /// A global without initializer is a uniform nothing sets, 0 as in D3D9 ("martin - organic light" reads `uv3` so).
    @Test func globalWithoutInitializerIsZero() async throws {
        guard let device = MTLCreateSystemDefaultDevice(), let screen = Self.screen(device) else { return }
        let renderer = try #require(Renderer(device: device))
        let preset = PresetFile.parse("[preset00]\nMILKDROP_PRESET_VERSION=201\nPSVERSION_WARP=0\nfWaveAlpha=0\ncomp_1=`float2 g;\ncomp_2=`shader_body { ret = 0.5 + abs(g.x) + abs(g.y); }", name: "T")
        #expect(abs(try await Self.render(preset, frames: 1, renderer: renderer, screen: screen) - 128) < 3)
    }

    @Test func blendsTwoPresets() async throws {
        guard let device = MTLCreateSystemDefaultDevice(), let screen = Self.screen(device) else { return }
        let renderer = try #require(Renderer(device: device))
        let folder = try #require(MilkDropResources.presets)
        let files = try FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil).filter { $0.pathExtension == "milk" }
        _ = try await Self.render(PresetFile.load(files[0]), frames: 5, renderer: renderer, screen: screen)
        let next = try await CompiledPreset.compile(PresetFile.load(files[1]), device: device)
        try renderer.show(next, blend: 0.5)
        renderer.showTitle("Artist - Title", seconds: 0.3)
        for i in 0..<40 {
            let buffer = try #require(renderer.queue.makeCommandBuffer())
            renderer.render(into: screen, buffer: buffer, size: SIMD2(320, 200), left: [], right: [], sampleRate: 48000, now: 1 + Double(i) / 60)
            buffer.commit()
            await buffer.completed()
            #expect(buffer.status == .completed)
        }
    }
}

@Suite struct AngleSeamTests {
    /// `ang` jumps from π to −π on the line from the center up; from the vertices it smeared there into a streak.
    @Test func angleIsPerPixel() async throws {
        guard let device = MTLCreateSystemDefaultDevice(), let screen = RendererTests.screen(device, 320, 200) else { return }
        let renderer = try #require(Renderer(device: device, seed: 1))
        let preset = PresetFile.parse("[preset00]\nMILKDROP_PRESET_VERSION=201\nPSVERSION_COMP=2\ncomp_1=`shader_body { ret = abs(ang) / 3.1416; }\n", name: "seam")
        try renderer.show(try await CompiledPreset.compile(preset, device: device), blend: 0)
        let buffer = try #require(renderer.queue.makeCommandBuffer())
        renderer.render(into: screen, buffer: buffer, size: SIMD2(320, 200), left: [], right: [], sampleRate: 44100, now: 0)
        buffer.commit()
        await buffer.completed()
        var px = [UInt8](repeating: 0, count: 4)
        screen.getBytes(&px, bytesPerRow: 320 * 4, from: MTLRegionMake2D(155, 50, 1, 1), mipmapLevel: 0)  // just left of the seam
        #expect(px[1] > 230, "\(px)")
    }
}
