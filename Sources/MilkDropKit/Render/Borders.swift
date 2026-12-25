#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// MilkDrop's darken center (a faint dark diamond in the middle) and the outer and inner borders, as butterchurn's
/// `drawDarkenCenter` and `drawBorder`.
enum Borders {
    /// `values`: the (mixed) per-frame values.
    static func add(to batch: GeometryBatch, values: [String: Double], frame: FrameGlobals) {
        func v(_ name: String) -> Float { Float(values[name] ?? 0) }
        if v("darken_center") != 0 { darkenCenter(batch, aspectY: Float(frame.aspect.y)) }
        let edge = 1 - v("ob_size")
        border(batch, color: [v("ob_r"), v("ob_g"), v("ob_b"), v("ob_a")], inner: edge, outer: 1)
        border(batch, color: [v("ib_r"), v("ib_g"), v("ib_b"), v("ib_a")], inner: edge - v("ib_size"), outer: edge)
    }

    /// A fan from the center (alpha 3/32) to four points 0.05 away (alpha 0).
    private static func darkenCenter(_ batch: GeometryBatch, aspectY: Float) {
        let rim: [SIMD2<Float>] = [[-0.05 * aspectY, 0], [0, -0.05], [0.05 * aspectY, 0], [0, 0.05], [-0.05 * aspectY, 0]]
        let start = batch.vertices.count
        for i in 0..<rim.count - 1 {
            batch.append(GeometryVertex(position: .zero, color: milkDropColor(0, 0, 0, 3 / 32 as Float)))
            batch.append(GeometryVertex(position: rim[i], color: .zero))
            batch.append(GeometryVertex(position: rim[i + 1], color: .zero))
        }
        batch.draw(.triangle, from: start, additive: false)
    }

    /// Four trapezoids from `outer` to `inner`, distances from the center. Beyond the center they overlap.
    private static func border(_ batch: GeometryBatch, color: SIMD4<Float>, inner: Float, outer: Float) {
        guard inner != outer, color.w > 0.001 else { return }
        let c = milkDropColor(color.x, color.y, color.z, color.w), (cosine, sine) = (roundedCos(1.570796327), roundedSin(1.570796327))
        var corners: [SIMD2<Float>] = [[inner, inner], [outer, outer], [outer, -outer], [inner, -inner]]
        let start = batch.vertices.count
        for _ in 0..<4 {
            for i in [0, 1, 2, 0, 2, 3] { batch.append(GeometryVertex(position: corners[i], color: c)) }
            corners = corners.map { SIMD2($0.x * cosine - $0.y * sine, $0.x * sine + $0.y * cosine) }
        }
        batch.draw(.triangle, from: start, additive: false)
    }
}
