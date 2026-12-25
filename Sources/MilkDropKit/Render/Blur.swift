
/// The three blur levels shaders sample with `GetBlur1…3`, as MilkDrop makes them from the last frame: each level a
/// horizontal and a vertical pass at a smaller size, values stretched to 0…1 between the preset's blur min and max.
final class Blur {

    /// Width and height ratios of the horizontal and the vertical texture of each level.
    private static let ratios: [(Double, Double)] = [(0.5, 0.25), (0.125, 0.125), (0.0625, 0.0625)]

    static func horizontalSize(_ frame: SIMD2<Int>, level: Int) -> SIMD2<Int> { size(frame, ratios[level].0) }

    /// Butterchurn's `getScaleAndBias`: each level stretches its range within the range of the level before.
    static func scaleAndBias(mins t: SIMD3<Float>, maxs e: SIMD3<Float>) -> (scale: [Float], bias: [Float]) {
        var r: [Float] = [0, 0, 0], a: [Float] = [0, 0, 0]
        r[0] = 1 / (e[0] - t[0]); a[0] = -t[0] * r[0]
        var i = (t[1] - t[0]) / (e[0] - t[0]), s = (e[1] - t[0]) / (e[0] - t[0])
        r[1] = 1 / (s - i); a[1] = -i * r[1]
        i = (t[2] - t[1]) / (e[1] - t[1]); s = (e[2] - t[1]) / (e[1] - t[1])
        r[2] = 1 / (s - i); a[2] = -i * r[2]
        return (r, a)
    }

    /// MilkDrop's `GetSafeBlurMinMax`: ranges at least 0.1 wide, each level inside the one before. A range that is too narrow gets the
    /// same number for both ends, as in the original. Every step rounds to `Float`, and a shader shows the last bit.
    static func ranges(_ v: [String: Double]) -> (mins: SIMD3<Float>, maxs: SIMD3<Float>) {
        var low = SIMD3(Float(v["blur1_min"] ?? 0), Float(v["blur2_min"] ?? 0), Float(v["blur3_min"] ?? 0))
        var high = SIMD3(Float(v["blur1_max"] ?? 1), Float(v["blur2_max"] ?? 1), Float(v["blur3_max"] ?? 1))
        let distance: Float = 0.1
        for i in 0..<3 {
            if i > 0 {
                high[i] = high[i - 1] < high[i] ? high[i - 1] : high[i]
                low[i] = low[i - 1] > low[i] ? low[i - 1] : low[i]
            }
            guard high[i] - low[i] < distance else { continue }
            let middle = (low[i] + high[i]) * 0.5
            (low[i], high[i]) = (middle - distance * 0.5, middle - distance * 0.5)
        }
        return (low, high)
    }

    /// Butterchurn's `getTextureSize`: at least 16 px, width a multiple of 16, height of 4.
    private static func size(_ size: SIMD2<Int>, _ ratio: Double) -> SIMD2<Int> {
        let w = max(Double(size.x) * ratio, 16), h = max(Double(size.y) * ratio, 16)
        return SIMD2(16 * Int((w + 3) / 16), 4 * Int((h + 3) / 4))
    }

}
