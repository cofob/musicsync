#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// How a new preset replaces the old one across the screen while they blend, as the original's `RandomizeBlendPattern`: per
/// mesh vertex, the new preset's share is `clamp(a * progress + c, 0, 1)`. A sweep, plasma, or a circle in or out.
/// 32-bit numbers in the original's order, because a share decides where the last frame is sampled.
struct BlendPattern {
    private(set) var a: [Float], c: [Float]
    private let width: Int, height: Int

    /// `width`×`height` mesh cells, so (width + 1)×(height + 1) vertices.
    init(width: Int, height: Int, aspect: SIMD2<Float>, random: CRandom) {
        var random = random
        (self.width, self.height) = (width, height)
        let count = (width + 1) * (height + 1)
        a = Array(repeating: 1, count: count)
        c = Array(repeating: 0, count: count)
        let band: Float
        /// 0…1 for each vertex: which part changes first.
        var order: [Float] = []
        func fill(_ value: (Float, Float) -> Float) {
            for row in 0...height {
                for col in 0...width { order.append(value(Float(col) / Float(width), Float(row) / Float(height))) }
            }
        }
        switch random.next() % 3 {
        case 0:
            let angle = random.unit() * 6.28, x = roundedCos(angle), y = roundedSin(angle)
            band = 0.1 + 0.2 * random.unit()
            fill { ($0 * aspect.x - 0.5) * x + ($1 * aspect.y - 0.5) * y + 0.5 }
            order = order.map { ($0 - 0.5) / Float(2).squareRoot() + 0.5 }
        case 1:
            band = 0.12 + 0.13 * random.unit()
            order = Array(repeating: 0, count: count)
            for corner in [0, width, height * (width + 1), height * (width + 1) + width] { order[corner] = random.unit() }
            Self.plasma(&order, 0, width, 0, height, 0.25, stride: width + 1, aspect: aspect, random: &random)
            let low = order.min() ?? 0, scale = 1 / ((order.max() ?? 1) - low)
            order = order.map { ($0 - low) * scale }
        default:
            let first = 0.14 * random.unit(), second = 0.34 * random.unit()
            band = 0.02 + first + second
            let inward = random.next() % 2 == 1
            fill { x, y in
                let dx = (x - 0.5) * aspect.x, dy = (y - 0.5) * aspect.y, d = (dx * dx + dy * dy).squareRoot() * 1.41421
                return inward ? d : 1 - d
            }
        }
        let steep = 1 / band
        for i in 0..<count { (a[i], c[i]) = (steep * (1 + band), -steep + steep * order[i]) }
    }

    func newShare(_ vertex: Int, progress: Float) -> Float { min(max(a[vertex] * progress + c[vertex], 0), 1) }

    /// Diamond-square noise between the four corners of the cell range, as the original's `GenPlasma`.
    private static func plasma(_ v: inout [Float], _ x0: Int, _ x1: Int, _ y0: Int, _ y1: Int, _ amount: Float,
                               stride w: Int, aspect: SIMD2<Float>, random: inout CRandom) {
        let mx = (x0 + x1) / 2, my = (y0 + y1) / 2
        var a = v[y0 * w + x0], b = v[y0 * w + x1], c = v[y1 * w + x0], d = v[y1 * w + x1]
        func jitter(_ random: inout CRandom) -> Float { (random.unit() * 2 - 1) * amount }
        if y1 - y0 >= 2 {
            if x0 == 0 { v[my * w + x0] = 0.5 * (a + c) + jitter(&random) * aspect.y }
            v[my * w + x1] = 0.5 * (b + d) + jitter(&random) * aspect.y
        }
        if x1 - x0 >= 2 {
            if y0 == 0 { v[y0 * w + mx] = 0.5 * (a + b) + jitter(&random) * aspect.x }
            v[y1 * w + mx] = 0.5 * (c + d) + jitter(&random) * aspect.x
        }
        guard y1 - y0 >= 2, x1 - x0 >= 2 else { return }
        a = v[my * w + x0]; b = v[my * w + x1]; c = v[y0 * w + mx]; d = v[y1 * w + mx]
        v[my * w + mx] = 0.25 * (c + d + a + b) + jitter(&random)
        for (x, y) in [((x0, mx), (y0, my)), ((mx, x1), (y0, my)), ((x0, mx), (my, y1)), ((mx, x1), (my, y1))] {
            plasma(&v, x.0, x.1, y.0, y.1, 0.5 * amount, stride: w, aspect: aspect, random: &random)
        }
    }
}
