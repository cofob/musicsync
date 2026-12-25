#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// The noise images of butterchurn.
enum BCNoise {
    /// The size, the pixels between two random ones, and the layers, in the order in which butterchurn makes them: noise_lq, noise_lq_lite, noise_mq,
    /// noise_hq, noisevol_lq and noisevol_hq.
    static let kinds = [(256, 1, 1), (32, 1, 1), (256, 4, 1), (256, 8, 1), (32, 1, 32), (32, 4, 32)]

    /// RGBA in the order of the bytes.
    static func image(_ index: Int, random: () -> Double) -> [UInt8] {
        let (size, zoom, depth) = kinds[index]
        let range = zoom > 1 ? 216.0 : 256
        // A byte keeps the low bits.
        var out = (0..<(4 * size * size * depth)).map { _ in UInt8(truncatingIfNeeded: Int(random() * range + 0.5 * range)) }
        guard zoom > 1 else { return out }
        /// Fills the pixels between those at the multiples of `zoom`. `share`: the place between them.
        func smooth(_ i: Int, _ share: Double, _ pixel: (Int) -> Int) {
            let base = i / zoom * zoom + size
            let near = [-1, 0, 1, 2].map { 4 * pixel((base + $0 * zoom) % size) }
            for channel in 0..<4 {
                let v = near.map { Double(out[$0 + channel]) / 255 }, t = share, t2 = t * t
                let a = v[3] - v[2] - v[0] + v[1]
                let value = a * (t * t2) + (v[0] - v[1] - a) * t2 + (v[2] - v[0]) * t + v[1]
                out[4 * pixel(i) + channel] = UInt8(255 * min(max(value, 0), 1))
            }
        }
        func share(_ i: Int) -> Double { Double(i % zoom) / Double(zoom) }
        let steps = Array(stride(from: 0, to: size, by: zoom)), between = (0..<size).filter { $0 % zoom != 0 }
        if depth == 1 {
            for y in steps { for x in between { smooth(x, share(x)) { y * size + $0 } } }
            for x in 0..<size { for y in between { smooth(y, share(y)) { $0 * size + x } } }
            return out
        }
        for z in steps { for y in steps { for x in between { smooth(x, share(x)) { (z * size + y) * size + $0 } } } }
        for z in steps { for x in 0..<size { for y in between { smooth(y, share(y)) { (z * size + $0) * size + x } } } }
        // butterchurn takes the place between two layers from the row.
        for x in 0..<size { for y in 0..<size { for z in between { smooth(z, share(y)) { ($0 * size + y) * size + x } } } }
        return out
    }
}

/// The random numbers of a comparison: `Web/test/butterchurn.html` starts the same ones.
struct BCReference {
    private var state: UInt64 = 1
    private static let factor: UInt64 = 6_364_136_223_846_793_005, step: UInt64 = 1_442_695_040_888_963_407

    mutating func next() -> Double {
        state = state &* Self.factor &+ Self.step
        return Double(state >> 11) * 0x1p-53
    }

    mutating func skip(_ count: Int) {
        var (count, factor, step) = (count, Self.factor, Self.step)
        while count > 0 {
            if count & 1 == 1 { state = state &* factor &+ step }
            step = (factor &+ 1) &* step
            factor = factor &* factor
            count >>= 1
        }
    }

    /// At the numbers for a noise image.
    init(noise index: Int) { skip(BCNoise.kinds[..<index].reduce(0) { $0 + 4 * $1.0 * $1.0 * $1.2 }) }

    /// At the pattern for the change to the first preset: before it come the images, another pattern, and two empty presets.
    init() {
        var numbers = Self(noise: BCNoise.kinds.count)
        _ = BCPattern(aspect: SIMD2(1, 1)) { numbers.next() }
        numbers.skip(16)
        self = numbers
    }
}
