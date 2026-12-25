import MilkDropABI
import Foundation
import Testing
@testable import MilkDropKit

@Suite struct SceneCodecTests {
    static let text = """
    [preset00]
    fDecay=0.97
    zoom=1.01
    nMotionVectorsX=12
    nMotionVectorsY=9
    mv_a=0.6
    shapecode_0_enabled=1
    shapecode_0_sides=5
    shapecode_0_num_inst=40
    shapecode_0_textured=1
    shape_0_per_frame1=x = 0.5 + 0.3*sin(time + instance); a = 0.4;
    wavecode_0_enabled=1
    wavecode_0_samples=200
    wave_0_per_point1=x = sample; y = 0.5 + value1; r = sample;
    per_frame_1=rot = 0.02*sin(time); q1 = bass;
    per_pixel_1=zoom = zoom + 0.02*sin(rad*8 + time);
    """

    static func engine(_ text: String = text, seed: UInt32 = 3) throws -> SceneSimulation {
        let engine = SceneSimulation(random: RandomStreams(seed: seed), grid: .projector)
        engine.frameSize = SIMD2(426, 240)
        try engine.show(Shaders(text), blend: 0)
        return engine
    }

    final class Shaders: PresetShaders {
        let preset: Preset, warp: TranslatedShader, comp: TranslatedShader
        var sizes: [[SIMD2<Float>]] { [[], []] }
        init(_ text: String) throws {
            preset = PresetFile.parse(text, name: "")
            warp = try HLSLTranslator.native(preset.warp, stage: .warp, language: .gles)
            comp = try HLSLTranslator.native(preset.comp, stage: .comp, language: .gles)
        }
    }

    static func frame(_ engine: SceneSimulation, _ i: Int) -> SceneFrame? {
        let wave = (0..<1024).map { 0.4 * sinf(Float($0 + i * 800) * 0.05) }
        return SceneFrame(engine, left: wave, right: wave.map { $0 * 0.6 }, sampleRate: 48000, now: 1 + Double(i) / 30, desktop: false)
    }

    /// Every bit of a frame that the passes use.
    static func words(_ f: SceneFrame) -> [UInt32] {
        func raw<T>(_ values: [T]) -> [UInt32] { values.withUnsafeBytes { Array($0.bindMemory(to: UInt32.self)) } }
        func batch(_ b: SceneFrame.Batch) -> [UInt32] {
            raw(b.vertices) + b.indices + b.draws.flatMap { d -> [UInt32] in
                [UInt32(d.primitive.rawValue), UInt32(d.start), UInt32(d.count), d.additive ? 1 : 0, d.sampling == .none ? 0 : d.sampling == .clamp ? 1 : 2,
                 d.offset.x.bitPattern, d.offset.y.bitPattern, d.pointSize.bitPattern]
            }
        }
        // Without a second pass nobody needs the shares.
        return raw(f.mesh.uvs) + (f.blends ? raw(f.mesh.alphas) : []) + (f.warps + f.comps).flatMap { p in
            raw([p.uniforms]) + [p.old ? 1 : 0, UInt32(p.cover.rawValue), p.wrap ? 1 : 0, p.last ? 1 : 0, p.corners?.fixed == true ? 1 : 0] + raw(p.corners?.colors ?? [])
        } + f.blurs.flatMap { [$0.scale.bitPattern, $0.bias.bitPattern, $0.edge.bitPattern] } + batch(f.vectors) + batch(SceneFrame.Batch(f.pieces + [f.geometry]))
            + f.titles.flatMap { raw($0.points) + [$0.opacity.bitPattern, $0.feedback ? 1 : 0] }
    }

    static func encode(_ frame: SceneFrame, _ header: SceneHeader = SceneHeader(), compress: Bool = true) throws -> [UInt8] {
        try #require(SceneCodec.encode([frame], header, compress: compress))
    }

    static func first() throws -> SceneFrame {
        let engine = try engine()
        return try #require(frame(engine, 0))
    }

    static func decode(_ packet: [UInt8]) -> SceneFrame? { packet.withUnsafeBytes { SceneCodec.decode($0)?.last } }

    @Test func carriesTheStepsOfAFrame() throws {
        let engine = try Self.engine(), stereo = (0..<4096).map { 0.4 * sinf(Float($0 / 2) * 0.05) }
        var sent: [SceneFrame] = []
        for i in 0..<3 {
            sent = []
            _ = engine.run(engine.clock.advance(to: 1 + Double(i) / 30, rate: 60, mixes: false), stereo: stereo, sampleRate: 48000, rate: 60, drawn: 4) { sent.append($0) }
        }
        #expect(sent.count == 2 && sent[0].comps.isEmpty && !sent[1].comps.isEmpty)
        let packet = try #require(SceneCodec.encode(sent, SceneHeader()))
        let got = try #require(packet.withUnsafeBytes { SceneCodec.decode($0) })
        #expect(got.map(Self.words) == sent.map(Self.words))
        #expect(SceneCodec.encode([], SceneHeader()) == nil)
        #expect(SceneCodec.encode(Array(repeating: sent[1], count: 5), SceneHeader()) == nil)
    }

    @Test func framesSurviveBitByBit() throws {
        let engine = try Self.engine()
        var blended = false, titled = false
        for i in 0..<40 {
            if i == 10 { try engine.show(Shaders(TransitionTests.preset("per_frame_1=zoom=0.98;wave_r=0/0;", comp: TransitionTests.shader)), blend: 0.4) }
            if i == 20 { engine.announcement = (engine.time, 0.3) }
            let frame = try #require(Self.frame(engine, i))
            for compress in [true, false] {
                let packet = try Self.encode(frame, compress: compress)
                let result = try #require(Self.decode(packet))
                #expect(Self.words(result) == Self.words(frame))
            }
            blended = blended || frame.blends
            titled = titled || frame.titles.count == 2
        }
        #expect(blended && titled)
    }

    /// Fails when the layout changes. Raise `SceneCodec.version` then, so that an older projector refuses the mode.
    @Test func layoutBelongsToTheVersion() throws {
        let packet = try Self.encode(Self.first(), compress: false)
        #expect(SceneCodec.version == 5)
        #expect(packet.count == 44305)
    }

    @Test func headerNamesPresetsAndCaption() throws {
        let header = SceneHeader(current: 0x0102_0304_0506_0708, old: 9, title: SceneSender.name("Song"), width: 426, height: 240)
        let packet = try Self.encode(Self.first(), header)
        #expect(packet.withUnsafeBytes { SceneCodec.header($0) } == header)
        #expect(SceneSender.name("a") == 0xE40C_292C)
    }

    @Test func infiniteAndUncommonColorsStay() throws {
        var frame = try Self.first()
        frame.geometry.vertices[0].color = SIMD4(1.7, -0.2, 0.1, .nan)
        let result = try #require(Self.decode(try Self.encode(frame)))
        #expect(Self.words(result) == Self.words(frame))
        frame.geometry.vertices[0].position.x = .infinity
        #expect(try Self.decode(Self.encode(frame)) == nil)
    }

    @Test func refusesBadRangesAndMeshes() throws {
        let frame = try Self.first()
        var bad = frame
        bad.geometry.draws[0].count = frame.geometry.vertices.count + 1
        #expect(try Self.decode(Self.encode(bad)) == nil)
        if !frame.geometry.indices.isEmpty {
            bad = frame
            bad.geometry.indices[0] = UInt32(frame.geometry.vertices.count)
            #expect(try Self.decode(Self.encode(bad)) == nil)
            bad = frame
            let fan = try #require(frame.geometry.draws.firstIndex { $0.primitive == .fan })
            bad.geometry.draws[fan].count = frame.geometry.indices.count + 1
            #expect(try Self.decode(Self.encode(bad)) == nil)
        }
        bad = frame
        bad.compSize = SIMD2(32, 24)
        #expect(try Self.decode(Self.encode(bad)) == nil)
    }

    @Test func survivesDamagedPackets() throws {
        let frame = try Self.first()
        var random = SystemRandomNumberGenerator()
        for compress in [true, false] {
            let packet = try Self.encode(frame, compress: compress)
            for n in stride(from: 0, to: packet.count, by: 97) { #expect(Self.decode(Array(packet[..<n])) == nil) }
            #expect(Self.decode(packet + [0]) == nil)
            for _ in 0..<1500 {
                var copy = packet
                for _ in 0..<Int.random(in: 1...4, using: &random) { copy[Int.random(in: 4..<copy.count, using: &random)] = .random(in: 0...255, using: &random) }
                // A changed color or position is still a valid picture. It must only stay within the arrays.
                if let result = Self.decode(copy) {
                    let batch = result.geometry
                    #expect(batch.draws.allSatisfy { $0.start + $0.count <= ($0.primitive.isIndexed ? batch.indices.count : batch.vertices.count) })
                    #expect(batch.indices.allSatisfy { $0 < batch.vertices.count })
                }
            }
        }
    }

    @Test func refusesHugeFrames() throws {
        var frame = try Self.first()
        frame.geometry.vertices = (0..<100_000).map { _ in GeometryVertex(position: SIMD2(.random(in: -1...1), .random(in: -1...1)), color: SIMD4(repeating: 1)) }
        #expect(SceneCodec.encode([frame], SceneHeader()) == nil)
    }

    @Test func lz4RoundTrip() {
        for n in [65, 100, 1000, 70_000, 300_000] {
            for kinds in [1, 3, 40] {
                let data = (0..<n).map { UInt8(($0 / 7) % kinds) &+ UInt8($0 % 5 == 0 ? 1 : 0) }
                guard let packed = LZ4.compress(data) else { continue }
                #expect(packed.count <= n - n / 10)
                #expect(packed.withUnsafeBytes { LZ4.decompress($0, size: n) } == data)
                #expect(packed.withUnsafeBytes { LZ4.decompress($0, size: n - 1) } == nil)
                #expect(packed.withUnsafeBytes { LZ4.decompress($0, size: n + 1) } == nil)
            }
        }
        #expect(LZ4.compress((0..<5000).map { _ in .random(in: 0...255) }) == nil)
    }

    @Test func lz4ReadsTheReferenceFormat() {
        // LZ4_compress_default of liblz4 1.10.0.
        let hex = Array("8f706f696e7420303b080003133118000c0800133218000c0800133318000c0800133418000c0800133518000c0800133618000c0800133718000c0800133818000c0800133918000c08001431f1000f09000005ec000e090004ef000c090050742031333b")
        let block = stride(from: 0, to: hex.count, by: 2).map { UInt8(String(hex[$0..<$0 + 2]), radix: 16)! }
        let expected = Array((0..<40).map { "point \($0 / 3);" }.joined().utf8)
        #expect(block.withUnsafeBytes { LZ4.decompress($0, size: expected.count) } == expected)
    }

    @Test func joinsNeighborsOnly() {
        var batch = SceneFrame.Batch()
        let draw = GeometryBatch.Draw(primitive: .triangle, start: 0, count: 3, additive: false, sampling: .none, offset: .zero, pointSize: 1)
        batch.draws = [draw, draw, draw, draw]
        batch.draws[1].start = 3
        (batch.draws[2].start, batch.draws[2].additive) = (6, true)
        (batch.draws[3].start, batch.draws[3].additive) = (9, true)
        batch.join()
        #expect(batch.draws.map(\.start) == [0, 6])
        #expect(batch.draws.map(\.count) == [6, 6])
    }

    @Test func senderSkipsTheOldPresetAfterABlend() throws {
        let pcm = [Float](repeating: 0.1, count: 4096), shader = TransitionTests.preset("", comp: TransitionTests.shader)
        // Without shaders the numbers do the whole blend, and one pass is enough.
        for (text, first) in [(shader, 5 as UInt64), (Self.text, 0)] {
            let sender = SceneSender()
            #expect(sender.show(Self.text, id: 5, blend: 0))
            #expect(sender.show(text, id: 6, blend: 0.2))
            var old: [UInt64] = []
            for i in 0..<20 {
                guard case .packet(let bytes) = sender.render(pcm, width: 426, height: 240, sampleRate: 48000, now: 1 + Double(i) / 30) else { Issue.record("no packet"); return }
                old.append(bytes.withUnsafeBytes { SceneCodec.header($0)!.old })
            }
            #expect(old.first == first && old.last == 0)
        }
    }
}
