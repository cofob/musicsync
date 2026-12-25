#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif
#if !os(WASI)
import Dispatch
#endif

/// The warp mesh: per vertex, where the last frame is sampled from (zoom, rotation, stretch, warp waves, per-pixel
/// code). Vertices go out as `MDVertex` (12 floats) for the warp shader.
struct WarpMesh {
    /// The waves of `warp`.
    struct Waves { var speed: Float = 1, scale: Float = 1 }

    static let floatsPerVertex = 12
    let size: SIMD2<Int>
    /// Warped uv per vertex; while blending, already mixed with the old preset's.
    private(set) var uvs: [SIMD2<Float>]
    /// Per vertex: 1, or while blending the new preset's share (vertex alpha of its warp pass), a multiple of 1/255.
    private(set) var alphas: [Float]
    /// While blending: the uvs with the half pixel of `pixels`. The original adds it before it mixes, which gives other last bits.
    private var placed: (pixels: SIMD2<Int>, uvs: [SIMD2<Float>])?

    init(size: SIMD2<Int>) {
        self.size = size
        let count = (size.x + 1) * (size.y + 1)
        uvs = Array(repeating: .zero, count: count)
        alphas = Array(repeating: 1, count: count)
    }

    /// A mesh computed elsewhere, with one uv and share per vertex.
    init(size: SIMD2<Int>, uvs: [SIMD2<Float>], alphas: [Float]) {
        (self.size, self.uvs, self.alphas) = (size, uvs, alphas)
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
    /// `waves`: also of the old preset those of the new one. nil: those in the values of `eq`.
    /// `blend`: this is the old preset; mix its uvs into those there (the new preset's) by the new one's share.
    /// Rows run in bands on several threads unless per-pixel code must see the vertices one after another; the
    /// results are the same either way.
    mutating func update(_ eq: PresetEquations, time: Double, aspect: SIMD2<Double>, waves: Waves? = nil,
                         blend: (pattern: BlendPattern, progress: Float, pixels: SIMD2<Int>)? = nil, parallel: Bool = true) {
        // 32-bit numbers as in MilkDrop: code can enlarge a rounding difference until it shows.
        let v = eq.values
        let (w, h) = (size.x, size.y), (ax, ay) = (Float(aspect.x), Float(aspect.y))
        let (inverseX, inverseY) = (1 / ax, 1 / ay)
        let waves = waves ?? Waves(speed: Float(v["warpanimspeed"] ?? 1), scale: Float(v["warpscale"] ?? 1))
        let t = Float(time) * waves.speed, scale = 1 / waves.scale
        let f0 = 11.68 + 4 * roundedCos(1.413 * t + 10), f1 = 8.77 + 3 * roundedCos(1.113 * t + 7)
        let f2 = 10.54 + 3 * roundedCos(1.233 * t + 3), f3 = 11.49 + 4 * roundedCos(0.933 * t + 5)
        let slots = Self.pixelInputs.map(eq.pixelScope.slot), frame = Self.pixelInputs.dropFirst(4).map { v[$0] ?? 0 }
        let runs = !eq.preset.pixelCode.isEmpty
        let pixel = eq.pixel, places = MeshPlaces.of(size, aspect: SIMD2(ax, ay))
        // Skip worker scheduling for simple transforms. Shared state stays on the render thread.
        let workers = parallel && runs && pixel.code.count >= 8 ? eq.pixelScopes(Self.threads) : nil
        let half = blend.map { MeshPlaces.half($0.pixels) } ?? .zero
        var shifted = blend == nil ? [] : uvs
        defer { placed = blend.map { ($0.pixels, shifted) } }
        shifted.withUnsafeMutableBufferPointer { shiftedBuffer in uvs.withUnsafeMutableBufferPointer { uvBuffer in
            alphas.withUnsafeMutableBufferPointer { alphaBuffer in
                // Each band owns disjoint rows. concurrentPerform joins all workers before
                // these buffers expire. Never make EELScope generally Sendable.
                nonisolated(unsafe) let shifted = shiftedBuffer
                nonisolated(unsafe) let uvs = uvBuffer.baseAddress!
                nonisolated(unsafe) let alphas = alphaBuffer.baseAddress!
                @Sendable func rows(_ band: Range<Int>, _ scope: EELScope) {
                    var p = frame.map { Float($0) }
                    // Of the last vertex: most code gives all of them the same rotation.
                    var turned = p[2], c = roundedCos(turned), s = roundedSin(turned)
                    for row in band {
                        for col in 0...w {
                            let i = row * (w + 1) + col
                            let px = places.x[col], py = places.y[row], rad = places.rad[i]
                            if runs {
                                scope[slots[0]] = Double(px * 0.5 * ax + 0.5)
                                scope[slots[1]] = Double(py * -0.5 * ay + 0.5)
                                scope[slots[2]] = Double(rad)
                                scope[slots[3]] = Double(places.ang[i])
                                for k in frame.indices { scope[slots[k + 4]] = frame[k] }
                                scope.run(pixel)
                                for k in p.indices { p[k] = Float(scope[slots[k + 4]]) }
                            }
                            let (zoom, zoomexp, rot, warp, cx, cy, dx, dy, sx, sy) = (p[0], p[1], p[2], p[3], p[4], p[5], p[6], p[7], p[8], p[9])
                            // Powers of 1 are 1, and powers with 1 are the number itself, also for NaN.
                            let z = zoom == 1 ? 1 : 1 / (zoomexp == 1 ? zoom : roundedPow(zoom, roundedPow(zoomexp, 2 * rad - 1)))
                            var u = px * ax * 0.5 * z + 0.5, vv = -py * ay * 0.5 * z + 0.5
                            u = (u - cx) / sx + cx
                            vv = (vv - cy) / sy + cy
                            if warp != 0 || !scale.isFinite {
                                u += warp * 0.0035 * roundedSin(0.333 * t + scale * (px * f0 - py * f3))
                                vv += warp * 0.0035 * roundedCos(0.375 * t - scale * (px * f2 + py * f1))
                                u += warp * 0.0035 * roundedCos(0.753 * t - scale * (px * f1 - py * f2))
                                vv += warp * 0.0035 * roundedSin(0.825 * t + scale * (px * f0 + py * f3))
                            }
                            if rot.bitPattern != turned.bitPattern { (turned, c, s) = (rot, roundedCos(rot), roundedSin(rot)) }
                            let du = u - cx, dv = vv - cy
                            u = du * c - dv * s + cx
                            vv = du * s + dv * c + cy
                            u = (u - dx - 0.5) * inverseX + 0.5
                            vv = (vv - dy - 0.5) * inverseY + 0.5
                            // A zoom near 0 gives infinities and NaN: no coordinates (`vertices`). Motion vectors need
                            // to know which.
                            let uv = SIMD2(u, vv)
                            if let blend {
                                let share = blend.pattern.newShare(i, progress: blend.progress)
                                shifted[i] = (uvs[i] + half) * share + (uv + half) * (1 - share)
                                uvs[i] = uvs[i] * share + uv * (1 - share)
                                alphas[i] = Float(Int(share * 255)) / 255
                            } else {
                                uvs[i] = uv
                                alphas[i] = 1
                            }
                        }
                    }
                }
                guard let workers else { return rows(0..<h + 1, eq.pixelScope) }
                // Independent bytecode reads shared memory only. Each worker owns a scope.
                nonisolated(unsafe) let scopes = workers
                DispatchQueue.concurrentPerform(iterations: scopes.count) { k in
                    rows((h + 1) * k / scopes.count ..< (h + 1) * (k + 1) / scopes.count, scopes[k])
                }
            }
        } }
    }

    /// Where vertex `i` samples a last frame of `pixels`, with half a pixel added.
    func place(_ i: Int, _ pixels: SIMD2<Int>) -> SIMD2<Float> {
        if let placed, placed.pixels == pixels { return placed.uvs[i] }
        return uvs[i] + MeshPlaces.half(pixels)
    }

    /// One `MDVertex` per mesh vertex, rows first, for drawing with `Self.indices`; clip y flipped for the offscreen
    /// target of `pixels`. `alpha`: the blend share per vertex, or 1 everywhere.
    ///
    /// Direct3D 9 has pixel centers on whole coordinates, so MilkDrop moves the last frame by the warp of a pixel's top
    /// left corner and adds half a texel. The same here: the mesh lies half a pixel right and down.
    /// `aspect`: for the polar coordinates, as in the shaders' uniform.
    /// Left of the center the angle jumps from π to -π. There the upper half of the picture needs the one and the lower
    /// half the other, so the middle row comes once more at the end, for the lower half.
    func vertices(alpha: Bool, pixels: SIMD2<Int>, aspect: SIMD2<Float>) -> [Float] {
        let stride = size.x + 1, half = MeshPlaces.half(pixels), out8 = MeshPlaces.outside(size, pixels)
        let mixed = placed.flatMap { $0.pixels == pixels ? $0.uvs : nil }
        // Next to a corner without coordinates all pixels have none. See `MSLGenerator.placeFunction`.
        func known(_ x: Float) -> Float { x.isFinite ? x : .nan }
        /// To the next vertex; 0 when that one has no coordinates.
        func step(_ from: Int, _ to: Int) -> SIMD2<Float> {
            let d = uvs[to] - uvs[from]
            return SIMD2(d.x.isFinite ? d.x : 0, d.y.isFinite ? d.y : 0)
        }
        var out = MeshPlaces.vertices(size, aspect: aspect, pixels: pixels)
        out.withUnsafeMutableBufferPointer { out in
            var o = 0
            func add(_ i: Int, _ moved: SIMD2<Float> = .zero) {
                let uv = mixed.map { $0[i] - moved } ?? uvs[i] - moved + half
                (out[o + 2], out[o + 3]) = (known(uv.x), known(uv.y))
                if alpha { out[o + 11] = alphas[i] }
                o += Self.floatsPerVertex
            }
            func row(_ line: Int) -> Int { (line > size.y ? size.y / 2 : line) * stride }
            for line in 0..<size.y + 2 {
                for i in row(line)..<row(line) + stride { add(i) }
            }
            guard Self.hasStrip else { return }
            for line in 0..<size.y + 2 { add(row(line), step(row(line), row(line) + 1) * out8.x) }
            let last = size.y * stride
            for i in last..<last + stride { add(i, step(i, i - stride) * out8.y) }
            var uv = uvs[last]
            uv -= step(last, last + 1) * out8.x
            uv -= step(last, last - stride) * out8.y
            uv += half
            (out[o + 2], out[o + 3]) = (known(uv.x), known(uv.y))
            if alpha { out[o + 11] = alphas[last] }
        }
        return out
    }

    #if os(Windows)
    static let hasStrip = false
    #else
    static let hasStrip = true
    #endif

    /// Two triangles per cell of a `size` grid of (size.x + 1) × (size.y + 1) vertices, rows first, then the middle row
    /// again for the cells below it. Then the strip along the left and the top edge.
    static func indices(_ size: SIMD2<Int>) -> [UInt32] {
        let stride = size.x + 1
        var out: [UInt32] = []
        out.reserveCapacity(size.x * size.y * 6)
        for row in 0..<size.y {
            for col in 0..<size.x {
                let a = UInt32(row * stride + col), b = UInt32((row + 1 == size.y / 2 ? size.y + 1 : row + 1) * stride + col)
                out += [a, b, a + 1, b, b + 1, a + 1]
            }
        }
        guard hasStrip else { return out }
        let left = stride * (size.y + 2), top = left + size.y + 2, corner = top + stride
        func quad(_ a: Int, _ b: Int, _ c: Int, _ d: Int) { out += [a, b, c, b, d, c].map(UInt32.init) }
        for row in 0..<size.y {
            let next = row + 1 == size.y / 2 ? size.y + 1 : row + 1
            quad(left + row, left + next, row * stride, next * stride)
        }
        for col in 0..<size.x { quad(size.y * stride + col, top + col, size.y * stride + col + 1, top + col + 1) }
        quad(left + size.y, corner, size.y * stride, top)
        return out
    }
}
