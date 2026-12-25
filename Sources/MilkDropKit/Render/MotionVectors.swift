#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// MilkDrop's motion vectors (`mv_x` × `mv_y` short lines): each starts on a grid point and points along where the
/// warp mesh moves that spot.
enum MotionVectors {
    static let maxX = 64, maxY = 48

    /// `values`: the (mixed) per-frame values; `mesh`: this frame's warp mesh. 32-bit numbers in the original's order:
    /// most lines are a pixel long, and rounding decides which pixel they cover.
    static func add(to batch: GeometryBatch, values: [String: Double], mesh: WarpMesh, frame: FrameGlobals) {
        func v(_ name: String) -> Float { Float(values[name] ?? 0) }
        guard v("mv_a") >= 0.001, var nx = values["mv_x"]?.truncatedInt, var ny = values["mv_y"]?.truncatedInt, nx > 0, ny > 0 else { return }
        var fx = v("mv_x") - Float(nx), fy = v("mv_y") - Float(ny)
        if nx > maxX { (nx, fx) = (maxX, 0) }
        if ny > maxY { (ny, fy) = (maxY, 0) }
        let dx = v("mv_dx"), dy = v("mv_dy"), length = v("mv_l")
        let size = SIMD2(Float(max(1, frame.pixels.x)), Float(max(1, frame.pixels.y)))
        let shortest = 1 / size.x
        let color = milkDropColor(v("mv_r"), v("mv_g"), v("mv_b"), v("mv_a"))
        let start = batch.vertices.count
        for row in 0..<ny {
            let y = (Float(row) + 0.25) / (Float(ny) + fy + 0.25 - 1) - dy
            guard y > 0.0001, y < 0.9999 else { continue }
            for col in 0..<nx {
                let x = (Float(col) + 0.25) / (Float(nx) + fx + 0.25 - 1) + dx
                guard x > 0.0001, x < 0.9999 else { continue }
                let to = source(mesh, x, y, half: 0.5 / size)
                var mx = (to.x - x) * length, my = (to.y - y) * length
                let distance = (mx * mx + my * my).squareRoot()
                // At least a pixel long, in the direction of the motion when there is any. Where the mesh has no
                // coordinates the original compares with NaN and gets there too.
                if distance > shortest {
                } else if distance > 0.00000001 {
                    mx *= shortest / distance
                    my *= shortest / distance
                } else {
                    (mx, my) = (shortest, shortest)
                }
                batch.append(GeometryVertex(position: SIMD2(x * 2 - 1, y * 2 - 1), color: color))
                batch.append(GeometryVertex(position: SIMD2((x + mx) * 2 - 1, (y + my) * 2 - 1), color: color))
            }
        }
        batch.draw(.line, from: start, additive: false)
    }

    /// MilkDrop's `ReversePropagatePoint`: the mesh's warped uv at (x, y), bilinear, v turned to y. `half`: a texel's
    /// half, which the original's mesh includes.
    private static func source(_ mesh: WarpMesh, _ x: Float, _ y: Float, half: SIMD2<Float>) -> SIMD2<Float> {
        let (w, h) = (mesh.size.x, mesh.size.y)
        let row = Int(y * Float(h)), fy = y * Float(h) - Float(row)
        let col = Int(x * Float(w)), fx = x * Float(w) - Float(col)
        let stride = w + 1
        func uv(_ r: Int, _ c: Int) -> SIMD2<Float> { mesh.uvs[min(r * stride + c, mesh.uvs.count - 1)] + half }
        var s = uv(row, col) * (1 - fx) * (1 - fy)
        s += uv(row, col + 1) * fx * (1 - fy)
        s += uv(row + 1, col) * (1 - fx) * fy
        s += uv(row + 1, col + 1) * fx * fy
        return SIMD2(s.x, 1 - s.y)
    }
}
