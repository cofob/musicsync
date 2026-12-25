#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// MilkDrop's built-in waveform (`wave_mode` 0…7). While blending into a preset
/// of another mode, the old mode's points are made too and mixed into the new ones.
///
/// 32-bit numbers in the original's order: the last bit of a point decides which pixels a line covers.
final class BasicWave {
    private struct Params {
        var waveA: Float = 0, mystery: Float = 0, x: Float = 0, y: Float = 0, time: Float = 0, volume: Float = 0, trebleSum: Float = 0
        var modByVolume: Float = 0, modStart: Float = 0, modEnd: Float = 0, texsizeX: Float = 0
        var aspect = SIMD2<Float>(1, 1)
    }

    private var left = [Float](repeating: 0, count: 576), right = [Float](repeating: 0, count: 576)
    private var positions = [SIMD2<Float>](repeating: .zero, count: 512), positions2 = [SIMD2<Float>](repeating: .zero, count: 512)
    private var old = [SIMD2<Float>](repeating: .zero, count: 512), old2 = [SIMD2<Float>](repeating: .zero, count: 512)

    /// `values`: the (mixed) per-frame values; `blendProgress`: the new preset's linear share while blending, else nil.
    func add(to batch: GeometryBatch, values: [String: Double], blendProgress: Double?, frame: FrameGlobals, audio: AudioLevels) {
        func v(_ name: String) -> Float { Float(values[name] ?? 0) }
        let volume = (Float(frame.bass) + Float(frame.mid) + Float(frame.treb)) * 0.333
        Self.process(audio.alignedWaveLeft, values, into: &left)
        Self.process(audio.alignedWaveRight, values, into: &right)
        let p = Params(waveA: v("wave_a"), mystery: v("wave_mystery"), x: v("wave_x") * 2 - 1, y: v("wave_y") * 2 - 1,
                       time: Float(frame.time), volume: volume, trebleSum: Float(frame.trebleSum), modByVolume: v("modwavealphabyvolume"),
                       modStart: v("modwavealphastart"), modEnd: v("modwavealphaend"), texsizeX: Float(frame.pixels.x),
                       aspect: SIMD2(frame.aspect))
        let blending = blendProgress != nil
        let mode = (values["wave_mode"]?.truncatedInt ?? 0) % 8
        let (count, newAlpha) = Self.generate(mode, p, left, right, &positions, &positions2, closed: !blending)
        // The old mode comes from the preset file, and only the new one goes through the `% 8`.
        let oldMode = values["old_wave_mode"]?.truncatedInt ?? mode
        var alpha = newAlpha
        // The second line starts here.
        var lines = mode == 7 ? [positions[..<count], positions2[..<count]] : [positions[..<count]]
        if let blendProgress, oldMode != mode, case let (oldCount, oldAlpha) = Self.generate(oldMode, p, left, right, &old, &old2, closed: false),
           oldCount > 0 {
            let mix = Float(0.5 - 0.5 * cos(blendProgress * .pi)), keep = 1 - mix
            alpha = mix * newAlpha + keep * oldAlpha
            let from = oldMode == 7 ? old[..<oldCount] + old2[..<oldCount] : old[..<oldCount]
            var to = Array(lines.joined()), end = lines.count == 2 ? count : to.count
            let step = Float(from.count - 1) / Float(to.count)
            for i in to.indices {
                let t = Float(i) * step, k = Int(t), f = t - Float(k)
                // No point between the two old lines. The new line breaks there too.
                let atEnd = oldMode == 7 && k == oldCount - 1
                if atEnd { end = i + 1 }
                to[i] = to[i] * mix + (atEnd ? from[k] : from[k] * (1 - f) + from[k + 1] * f) * keep
            }
            lines = end < to.count ? [to[..<end], to[end...]] : [to[...]]
        }
        var r = v("wave_r").clamped(0, 1), g = v("wave_g").clamped(0, 1), b = v("wave_b").clamped(0, 1)
        if v("wave_brighten") != 0 {
            let m = max(r, g, b)
            if m > 0.01 { (r, g, b) = (r / m, g / m, b / m) }
        }
        guard alpha >= 0.004 else { return }
        let color = milkDropColor(r, g, b, alpha)
        let dots = v("wave_usedots") != 0, additive = v("wave_additive") != 0
        // MilkDrop keeps lines and dots a pixel wide on a canvas under 512 pixels.
        let thick = frame.pixels.x >= 512 && (dots || v("wave_thick") != 0) ? SIMD2(2 / Float(frame.pixels.x), 2 / Float(frame.pixels.y)) : nil
        for line in lines {
            let start = batch.vertices.count
            Self.smooth(line, color: color, into: batch)
            batch.draw(dots ? .point : .lineStrip, from: start, additive: additive, thick: thick)
        }
    }

    /// Original waveform scaled by `wave_scale` / 128, smoothed one way by `wave_smoothing`.
    private static func process(_ wave: [Float], _ values: [String: Double], into out: inout [Float]) {
        let scale = Float(values["wave_scale"] ?? 1) / 128, smoothing = Float(values["wave_smoothing"] ?? 0), k = scale * (1 - smoothing)
        out[0] = wave[0] * scale
        for i in 1..<wave.count { out[i] = wave[i] * k + out[i - 1] * smoothing }
    }

    /// Butterchurn's `smoothWave`, y flipped as butterchurn does before it.
    private static func smooth(_ line: ArraySlice<SIMD2<Float>>, color: SIMD4<Float>, into batch: GeometryBatch) {
        let p = Array(line), n = p.count
        guard n > 0 else { return }
        func add(_ q: SIMD2<Float>) { batch.append(GeometryVertex(position: SIMD2(q.x, -q.y), color: color)) }
        let near: Float = 1.15, far: Float = -0.15, scale = 1 / (far + near + near + far)
        var before = 0, next = 1
        for i in 0..<n - 1 {
            let after = next
            next = min(n - 1, i + 2)
            add(p[i])
            add((far * p[before] + near * p[i] + near * p[after] + far * p[next]) * scale)
            before = i
        }
        add(p[n - 1])
    }

    /// Points of one mode into `out` (and `out2` for mode 7's second line); returns their count and the alpha.
    /// `closed`: MilkDrop closes the circle of mode 0 only while it does not blend.
    private static func generate(_ mode: Int, _ p: Params, _ n: [Float], _ l: [Float],
                                 _ out: inout [SIMD2<Float>], _ out2: inout [SIMD2<Float>], closed: Bool) -> (Int, Float) {
        var v = p.mystery
        if mode == 0 || mode == 1 || mode == 4, v < -1 || v > 1 {
            v = v * 0.5 + 0.5
            v -= v.rounded(.down)
            v = abs(v) * 2 - 1
        }
        let (g, c, ax, ay) = (p.x, p.y, p.aspect.x, p.aspect.y)
        var a = p.waveA
        func volume() {
            if p.modByVolume > 0 { a *= (p.volume - p.modStart) / (p.modEnd - p.modStart) }
            a = a.clamped(0, 1)
        }
        // MilkDrop lists four sizes and leaves any other undimmed.
        func bySize(_ alphas: [Float]) -> Float? { [256, 512, 1024, 2048].firstIndex(of: p.texsizeX).map { alphas[$0] } }
        let nebula: [Float] = [0.07, 0.09, 0.11, 0.13]
        var count = 0
        let alignedCount = AudioLevels.alignedWaveCount
        switch mode {
        case 0:
            volume()
            count = alignedCount / 2 + 1
            let step = 1 / Float(count - 2), offset = (alignedCount - count + 1) / 2
            for i in 0..<count - 1 {
                var r = 0.5 + 0.4 * l[i + offset] + v
                let ang = Float(i) * step * 6.28 + p.time * 0.2
                if i < (count - 1) / 10 {
                    let t = 0.5 - 0.5 * roundedCos(Float(i) / (Float(count - 1) * 0.1) * 3.1416)
                    r = (0.5 + 0.4 * l[i + count - 1 + offset] + v) * (1 - t) + r * t
                }
                out[i] = SIMD2(r * roundedCos(ang) * ay + g, r * roundedSin(ang) * ax + c)
            }
            out[count - 1] = out[0]
            if !closed { count -= 1 }
        case 1:
            a *= 1.25
            volume()
            count = alignedCount / 2
            for i in 0..<count {
                let r = 0.53 + 0.43 * l[i] + v, ang = n[i + 32] * 1.57 + p.time * 2.3
                out[i] = SIMD2(r * roundedCos(ang) * ay + g, r * roundedSin(ang) * ax + c)
            }
        case 2, 3:
            if mode == 2 {
                a *= bySize(nebula) ?? 1
            } else {
                // The preset's own alpha does not count in this mode.
                a = (bySize([0.075, 0.15, 0.22, 0.33]) ?? a) * 1.3 * roundedPow(p.trebleSum, 2)
            }
            volume()
            count = alignedCount
            for i in 0..<count { out[i] = SIMD2(l[i] * ay + g, n[i + 32] * ax + c) }
        case 4:
            volume()
            count = min(alignedCount, Int(p.texsizeX / 3))
            let step = 1 / Float(count), offset = (alignedCount - count) / 2
            let k = 0.45 + 0.5 * (v * 0.5 + 0.5), keep = 1 - k
            for i in 0..<count {
                var x = -1 + 2 * (Float(i) * step) + g + l[i + 25 + offset] * 0.44, y = n[i + offset] * 0.47 + c
                if i > 1 {
                    x = x * keep + k * (out[i - 1].x * 2 - out[i - 2].x)
                    y = y * keep + k * (out[i - 1].y * 2 - out[i - 2].y)
                }
                out[i] = SIMD2(x, y)
            }
        case 5:
            a *= bySize(nebula) ?? 1
            volume()
            let cs = roundedCos(p.time * 0.3), sn = roundedSin(p.time * 0.3)
            count = alignedCount
            for i in 0..<count {
                let j = i + 32, x = l[i] * n[j] + n[i] * l[j], y = l[i] * l[i] - n[j] * n[j]
                out[i] = SIMD2((x * cs - y * sn) * ay + g, (x * sn + y * cs) * ax + c)
            }
        case 6, 7:
            volume()
            count = min(alignedCount / 2, Int(p.texsizeX / 3))
            let offset = (alignedCount - count) / 2, t = 1.57 * v
            var (ex, ey) = (roundedCos(t), roundedSin(t))
            var xs = [g * roundedCos(t + 1.57) - ex * 3, g * roundedCos(t + 1.57) + ex * 3]
            var ys = [g * roundedSin(t + 1.57) - ey * 3, g * roundedSin(t + 1.57) + ey * 3]
            for e in 0..<2 {
                for edge in 0..<4 {
                    let o = 1 - e
                    var f: Float?
                    switch edge {
                    case 0: if xs[e] > 1.1 { f = (1.1 - xs[o]) / (xs[e] - xs[o]) }
                    case 1: if xs[e] < -1.1 { f = (-1.1 - xs[o]) / (xs[e] - xs[o]) }
                    case 2: if ys[e] > 1.1 { f = (1.1 - ys[o]) / (ys[e] - ys[o]) }
                    default: if ys[e] < -1.1 { f = (-1.1 - ys[o]) / (ys[e] - ys[o]) }
                    }
                    if let f {
                        let dx = xs[e] - xs[o], dy = ys[e] - ys[o]
                        xs[e] = xs[o] + dx * f
                        ys[e] = ys[o] + dy * f
                    }
                }
            }
            ex = (xs[1] - xs[0]) / Float(count)
            ey = (ys[1] - ys[0]) / Float(count)
            let ang = roundedAtan2(ey, ex), nx = roundedCos(ang + 1.57), ny = roundedSin(ang + 1.57)
            if mode == 6 {
                for i in 0..<count {
                    let s = n[i + offset]
                    out[i] = SIMD2(xs[0] + ex * Float(i) + nx * 0.25 * s, ys[0] + ey * Float(i) + ny * 0.25 * s)
                }
            } else {
                let sep = roundedPow(c * 0.5 + 0.5, 2)
                for i in 0..<count {
                    let s = n[i + offset], s2 = l[i + offset]
                    out[i] = SIMD2(xs[0] + ex * Float(i) + nx * (0.25 * s + sep), ys[0] + ey * Float(i) + ny * (0.25 * s + sep))
                    out2[i] = SIMD2(xs[0] + ex * Float(i) + nx * (0.25 * s2 - sep), ys[0] + ey * Float(i) + ny * (0.25 * s2 - sep))
                }
            }
        default:
            // A negative number, or a large one in the file. MilkDrop then draws all points in the center.
            count = alignedCount
            for i in 0..<count { out[i] = .zero }
        }
        return (count, a)
    }
}
