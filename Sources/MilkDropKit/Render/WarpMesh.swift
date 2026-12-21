#if os(Android)
import Android
#else
import Foundation
#endif
import Dispatch

/// The warp mesh: per vertex, where the last frame is sampled from (zoom, rotation, stretch, warp waves, per-pixel
/// code), as butterchurn's `runPixelEquations`. Vertices go out as `MDVertex` (12 floats) for the warp shader.
struct WarpMesh {
    static let floatsPerVertex = 12
    let size: SIMD2<Int>
    /// Warped uv per vertex; while blending, already mixed with the old preset's.
    private(set) var uvs: [SIMD2<Float>]
    /// Per vertex: 1, or while blending the new preset's share (vertex alpha of its warp pass).
    private(set) var alphas: [Float]

    init(size: SIMD2<Int>) {
        self.size = size
        let count = (size.x + 1) * (size.y + 1)
        uvs = Array(repeating: .zero, count: count)
        alphas = Array(repeating: 1, count: count)
    }

    // Only stabilize a near-unit, full-screen reflection. Check the
    // interior too so kaleidoscopes and folded meshes keep their motion.
    var reflectsHorizontally: Bool {
        for row in 0...size.y {
            let y = 1 - Float(row) / Float(size.y)
            for col in 0...size.x {
                let uv = uvs[row * (size.x + 1) + col]
                let x = 1 - Float(col) / Float(size.x)
                guard abs(uv.x - x) < 0.005, abs(uv.y - y) < 0.005 else { return false }
            }
        }
        return true
    }

    /// Variables set before each vertex's per-pixel code: the position, then the per-frame motion values.
    static let pixelInputs = ["x", "y", "rad", "ang", "zoom", "zoomexp", "rot", "warp", "cx", "cy", "dx", "dy", "sx", "sy"]
    /// Bands of rows computed at once. Per-pixel code is most of the CPU time of a frame on weak devices.
    static let threads = 4

    /// Computes the uvs of `eq` (its per-frame `values`); runs its per-pixel code when it has any.
    /// `blend`: this is the old preset; mix its uvs into those there (the new preset's) by the new one's share.
    /// Rows run in bands on several threads unless per-pixel code must see the vertices one after another; the
    /// results are the same either way.
    mutating func update(_ eq: PresetEquations, time: Double, aspect: SIMD2<Double>, blend: (BlendPattern, Float)? = nil, parallel: Bool = true) {
        let v = eq.values
        let (w, h) = (size.x, size.y), (ax, ay) = (aspect.x, aspect.y)
        let t = time * (v["warpanimspeed"] ?? 1), scale = 1 / (v["warpscale"] ?? 1)
        let f0 = 11.68 + 4 * cos(1.413 * t + 10), f1 = 8.77 + 3 * cos(1.113 * t + 7)
        let f2 = 10.54 + 3 * cos(1.233 * t + 3), f3 = 11.49 + 4 * cos(0.933 * t + 5)
        let slots = Self.pixelInputs.map(eq.scope.slot), frame = Self.pixelInputs.dropFirst(4).map { v[$0] ?? 0 }
        let runs = !eq.preset.pixelCode.isEmpty
        let pixel = eq.pixel
        // Skip worker scheduling for simple transforms. Shared state stays on the render thread.
        let workers = parallel && runs && pixel.code.count >= 16 ? eq.pixelScopes(Self.threads) : nil
        uvs.withUnsafeMutableBufferPointer { uvBuffer in
            alphas.withUnsafeMutableBufferPointer { alphaBuffer in
                // Each band owns disjoint rows. concurrentPerform joins all workers before
                // these buffers expire. Never make EELScope generally Sendable.
                nonisolated(unsafe) let uvs = uvBuffer.baseAddress!
                nonisolated(unsafe) let alphas = alphaBuffer.baseAddress!
                @Sendable func rows(_ band: Range<Int>, _ scope: EELScope) {
                    var p = frame
                    for row in band {
                        for col in 0...w {
                            let i = row * (w + 1) + col
                            let px = Double(col) / Double(w) * 2 - 1, py = Double(row) / Double(h) * 2 - 1
                            let rad = (px * px * ax * ax + py * py * ay * ay).squareRoot()
                            if runs {
                                var ang = atan2(py * ay, px * ax)
                                if ang < 0 { ang += 2 * .pi }
                                if row * 2 == h && col * 2 == w { ang = 0 }
                                scope[slots[0]] = 0.5 * px * ax + 0.5
                                scope[slots[1]] = -0.5 * py * ay + 0.5
                                scope[slots[2]] = rad
                                scope[slots[3]] = ang
                                for (slot, value) in zip(slots.dropFirst(4), frame) { scope[slot] = value }
                                scope.run(pixel)
                                for index in p.indices { p[index] = scope[slots[index + 4]] }
                            }
                            let (zoom, zoomexp, rot, warp, cx, cy, dx, dy, sx, sy) = (p[0], p[1], p[2], p[3], p[4], p[5], p[6], p[7], p[8], p[9])
                            let z = 1 / pow(zoom, pow(zoomexp, 2 * rad - 1))
                            var u = 0.5 * px * ax * z + 0.5, vv = -0.5 * py * ay * z + 0.5
                            u = (u - cx) / sx + cx
                            vv = (vv - cy) / sy + cy
                            if warp != 0 {
                                u += 0.0035 * warp * sin(0.333 * t + scale * (px * f0 - py * f3))
                                vv += 0.0035 * warp * cos(0.375 * t - scale * (px * f2 + py * f1))
                                u += 0.0035 * warp * cos(0.753 * t - scale * (px * f1 - py * f2))
                                vv += 0.0035 * warp * sin(0.825 * t + scale * (px * f0 + py * f3))
                            }
                            let du = u - cx, dv = vv - cy, c = cos(rot), s = sin(rot)
                            u = du * c - dv * s + cx
                            vv = du * s + dv * c + cy
                            u = (u - dx - 0.5) / ax + 0.5
                            vv = (vv - dy - 0.5) / ay + 0.5
                            let uv = SIMD2(Float(u), Float(vv))
                            if let (pattern, progress) = blend {
                                let share = pattern.newShare(i, progress: progress)
                                uvs[i] = uvs[i] * share + uv * (1 - share)
                                alphas[i] = share
                            } else {
                                uvs[i] = uv
                                alphas[i] = 1
                            }
                        }
                    }
                }
                guard let workers else { return rows(0..<h + 1, eq.scope) }
                // Independent bytecode reads shared memory only. Each worker owns a scope.
                nonisolated(unsafe) let scopes = workers
                DispatchQueue.concurrentPerform(iterations: scopes.count) { k in
                    rows((h + 1) * k / scopes.count ..< (h + 1) * (k + 1) / scopes.count, scopes[k])
                }
            }
        }
        if runs { eq.endPixels() }
    }

    /// One `MDVertex` per mesh vertex, rows first, for drawing with `Self.indices`; clip y flipped for the offscreen
    /// target. `alpha`: the blend share per vertex, or 1 everywhere.
    func vertices(alpha: Bool) -> [Float] {
        let stride = size.x + 1
        return [Float](unsafeUninitializedCapacity: uvs.count * Self.floatsPerVertex) { out, count in
            for row in 0...size.y {
                for col in 0...size.x {
                    let i = row * stride + col, o = i * Self.floatsPerVertex
                    let px = Float(col) / Float(size.x) * 2 - 1, py = 1 - Float(row) / Float(size.y) * 2
                    // As butterchurn's warp shader: from uv_orig, without aspect, GLSL atan(x, y).
                    let x = px * 0.5, y = py * 0.5
                    (out[o], out[o + 1], out[o + 2], out[o + 3]) = (px, -py, uvs[i].x, uvs[i].y)
                    (out[o + 4], out[o + 5], out[o + 6], out[o + 7]) = (x + 0.5, y + 0.5, (x * x + y * y).squareRoot(), atan2f(x, y))
                    (out[o + 8], out[o + 9], out[o + 10], out[o + 11]) = (1, 1, 1, alpha ? alphas[i] : 1)
                }
            }
            count = uvs.count * Self.floatsPerVertex
        }
    }

    /// Two triangles per cell of a `size` grid of (size.x + 1) × (size.y + 1) vertices, rows first.
    static func indices(_ size: SIMD2<Int>) -> [UInt32] {
        let stride = size.x + 1
        var out: [UInt32] = []
        out.reserveCapacity(size.x * size.y * 6)
        for row in 0..<size.y {
            for col in 0..<size.x {
                let a = UInt32(row * stride + col), b = a + UInt32(stride)
                out += [a, b, a + 1, b, b + 1, a + 1]
            }
        }
        return out
    }
}
