@testable import MilkDropKit
import Testing

@Suite struct FixedShadersTests {
    @Test func blurRangesStayApart() {
        let (mins, maxs) = Blur.ranges(["blur1_min": 0.5, "blur1_max": 0.5])
        #expect(maxs.x == mins.x && mins.x == 0.45)  // as in the original, both ends get the lower one
        // The original rounds each step to 32 bits. With 64 bits the last one differs, and six presets of the corpus show it.
        #expect(Blur.ranges(["blur1_min": 0.01, "blur1_max": 0.03]).mins.x.bitPattern == 0xbcf5c290)
    }

    @Test func noiseSizes() {
        #expect(Noise.plane(size: 8, zoom: 4, random: CRandom(seed: 1)).count == 8 * 8 * 4)
        #expect(Noise.volume(size: 8, zoom: 4, random: CRandom(seed: 1)).count == 8 * 8 * 8 * 4)
    }

    @Test func blendPatternSharesAreInRange() {
        let pattern = BlendPattern(width: 8, height: 6, aspect: SIMD2(1, 0.75), random: CRandom(seed: 1))
        #expect((0..<63).allSatisfy { (0...1).contains(pattern.newShare($0, progress: 0.5)) })
    }
}
