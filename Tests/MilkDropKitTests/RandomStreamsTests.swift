@testable import MilkDropKit
import Testing

/// The numbers of the generators, and values read from frames of the original with the same seeds.
@Suite struct RandomStreamsTests {
    @Test func generators() {
        var c = CRandom(seed: 1)
        #expect((0..<3).map { _ in c.next() } == [41, 18467, 6334])
        let code = RandomStreams.mersenneTwister(1)
        #expect((0..<2).map { _ in (code() * 4_294_967_295).rounded() } == [1_791_095_845, 4_282_876_139])
    }

    @Test func presetValues() {
        let streams = RandomStreams(seed: 1), preset = PresetRandom(streams)
        #expect((preset.shader * 255).rounded(.toNearestOrEven) == SIMD4(35, 215, 226, 176))
        var frame = streams.stream(.frame(0))
        #expect((frame.unit4() * 255).rounded(.toNearestOrEven) == SIMD4(114, 29, 163, 230))
    }

    @Test func rotations() {
        let streams = RandomStreams(seed: 1), preset = PresetRandom(streams)
        let first = preset.matrices(time: 1, frame: 1, streams), later = preset.matrices(time: 50, frame: 2, streams)
        #expect(first.count == 24)
        #expect(first[0].angles == later[0].angles)  // rot_s1 never moves
        #expect(first[19].angles != later[19].angles && first[19].translation == later[19].translation)
        #expect(first[20].translation != later[20].translation)
        #expect(first[20].angles != first[21].angles)
    }

    @Test func noiseIsTheOriginals() {
        let bytes = Noise.plane(size: 256, zoom: 1, random: RandomStreams(seed: 1).stream(.noise(0)))
        #expect((0..<3).map { Array(bytes[$0 * 4..<$0 * 4 + 3]) } == [[233, 211, 76], [17, 13, 87], [161, 153, 14]])
    }

    @Test func liveStreamsDiffer() {
        let streams = RandomStreams { .random(in: 0..<1) }
        #expect(PresetRandom(streams).shader != PresetRandom(streams).shader)
    }
}
