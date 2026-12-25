#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// The noise textures shaders sample (`sampler_noise_lq` …): random RGBA bytes,
/// smoothed with cubic interpolation between points `zoom` apart.
public enum Noise {
    /// RGBA bytes of a `size`×`size` texture.
    static func plane(size: Int, zoom: Int, random: CRandom) -> [UInt8] {
        var r = randomBytes(size * size, row: size, zoom: zoom, random: random)
        guard zoom > 1 else { return r }
        let e = size, i = zoom
        for n in stride(from: 0, to: e, by: i) {
            for l in 0..<e where l % i != 0 {
                let m = l / i * i + e, u = n * e
                smooth(&r, at: n * e * 4 + 4 * l, t: Float(l % i) / Float(i)) { k in 4 * u + (m + k * i) % e * 4 }
            }
        }
        for x in 0..<e {
            for b in 0..<e where b % i != 0 {
                let t = b / i * i + e
                smooth(&r, at: b * e * 4 + 4 * x, t: Float(b % i) / Float(i)) { k in (t + k * i) % e * e * 4 + 4 * x }
            }
        }
        return r
    }

    /// RGBA bytes of a `size`³ volume texture.
    static func volume(size: Int, zoom: Int, random: CRandom) -> [UInt8] {
        var r = randomBytes(size * size * size, row: size, zoom: zoom, random: random)
        guard zoom > 1 else { return r }
        let e = size, i = zoom, n = e * e, l = e
        for m in stride(from: 0, to: e, by: i) {
            for u in stride(from: 0, to: e, by: i) {
                for g in 0..<e where g % i != 0 {
                    let c = g / i * i + e, a = m * n + u * l
                    smooth(&r, at: m * n * 4 + u * l * 4 + 4 * g, t: Float(g % i) / Float(i)) { k in 4 * a + (c + k * i) % e * 4 }
                }
            }
        }
        for z in stride(from: 0, to: e, by: i) {
            for p in 0..<e {
                for y in 0..<e where y % i != 0 {
                    let c = y / i * i + e, s = z * n
                    smooth(&r, at: y * l * 4 + 4 * p + 4 * s, t: Float(y % i) / Float(i)) { k in (c + k * i) % e * l * 4 + 4 * p + 4 * s }
                }
            }
        }
        for z in 0..<size where z % zoom != 0 {
            let base = z / zoom * zoom + size
            let fraction = Float(z % zoom) / Float(zoom)
            for pixel in 0..<n {
                smooth(&r, at: (z * n + pixel) * 4, t: fraction) { k in
                    ((base + k * zoom) % size * n + pixel) * 4
                }
            }
        }
        return r
    }

    /// MilkDrop's random pixels: four bytes of 216 (or 256) values put into one ARGB word, where a value above 255
    /// spills into the byte above it (red is drawn after green, the order the original's compiler chose), then in each row as many swaps as it has pixels.
    private static func randomBytes(_ count: Int, row: Int, zoom: Int, random: CRandom) -> [UInt8] {
        var random = random
        let range = zoom > 1 ? 216 : 256
        var bytes = [UInt8](repeating: 0, count: count * 4), pixels = [UInt32](repeating: 0, count: row)
        for start in stride(from: 0, to: count, by: row) {
            for x in 0..<row {
                var pixel: UInt32 = 0
                for shift in [24, 8, 16, 0] { pixel |= UInt32(random.next() % range + range / 2) << UInt32(shift) }
                pixels[x] = pixel
            }
            for _ in 0..<row {
                let a = (random.next() ^ 1) % row, b = random.next() % row
                pixels.swapAt(a, b)
            }
            for (x, pixel) in pixels.enumerated() {
                for (channel, shift) in [16, 8, 0, 24].enumerated() { bytes[(start + x) * 4 + channel] = UInt8(truncatingIfNeeded: pixel >> UInt32(shift)) }
            }
        }
        return bytes
    }

    /// Writes the cubic interpolation at `t` of the four pixels at `offset(-1 … 2)` into the pixel at `index`.
    private static func smooth(_ bytes: inout [UInt8], at index: Int, t: Float, _ offset: (Int) -> Int) {
        // Avoid allocating an array of offsets and four arrays of samples for
        // every interpolated texel during renderer initialization.
        let a = offset(-1), b = offset(0), c = offset(1), d = offset(2)
        let t2 = t * t
        for channel in 0..<4 {
            let p0 = Float(bytes[a + channel]) / 255, p1 = Float(bytes[b + channel]) / 255
            let p2 = Float(bytes[c + channel]) / 255, p3 = Float(bytes[d + channel]) / 255
            let h = p3 - p2 - p0 + p1
            let value = h * t * t2 + (p0 - p1 - h) * t2 + (p2 - p0) * t + p1
            bytes[index + channel] = UInt8(min(max(value, 0), 1) * 255)
        }
    }

    /// The next mipmap level of a square RGBA image, as `eachMipLevel` in Scene.hpp makes it for the noise: the mean of
    /// four pixels, with a half rounded as the drivers do for MilkDrop.
    static func halved(_ bytes: [UInt8], size: Int) -> [UInt8] {
        let half = size / 2, row = size * 4
        return [UInt8](unsafeUninitializedCapacity: half * half * 4) { out, count in
            for y in 0..<half {
                for x in 0..<half {
                    for c in 0..<4 {
                        let p = y * 2 * row + x * 8 + c
                        let sum = Int(bytes[p]) + Int(bytes[p + 4]) + Int(bytes[p + row]) + Int(bytes[p + row + 4])
                        out[(y * half + x) * 4 + c] = UInt8((sum + (sum < 508 && sum % 64 == 62 ? 2 : 1)) / 4)
                    }
                }
            }
            count = half * half * 4
        }
    }

}
