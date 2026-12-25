#if !canImport(Accelerate)
#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// Unscaled forward DFT with the same contract as the complex vDSP transform.
public struct Radix2 {
    private let reversed: [Int]
    private let cosines: [Float], sines: [Float]

    public init(size n: Int) {
        precondition(n > 0 && n.nonzeroBitCount == 1)
        reversed = (0..<n).map { i in
            var k = i, r = 0
            for _ in 0..<n.trailingZeroBitCount { r = (r << 1) | (k & 1); k >>= 1 }
            return r
        }
        let angles = (0..<n/2).map { -2 * Double.pi * Double($0) / Double(n) }
        cosines = angles.map { Float(cos($0)) }
        sines = angles.map { Float(sin($0)) }
    }

    public func transform(real: [Float], imaginary: [Float]) -> ([Float], [Float]) {
        let n = reversed.count
        var re = reversed.map { real[$0] }, im = reversed.map { imaginary[$0] }
        re.withUnsafeMutableBufferPointer { re in
            im.withUnsafeMutableBufferPointer { im in
                cosines.withUnsafeBufferPointer { cosines in
                    sines.withUnsafeBufferPointer { sines in
                        var span = 1
                        while span < n {
                            let step = n / (2 * span)
                            for base in stride(from: 0, to: n, by: 2 * span) {
                                for j in 0..<span {
                                    let a = base + j, b = a + span, k = j * step
                                    let x = re[b] * cosines[k] - im[b] * sines[k]
                                    let y = im[b] * cosines[k] + re[b] * sines[k]
                                    re[b] = re[a] - x; im[b] = im[a] - y
                                    re[a] += x; im[a] += y
                                }
                            }
                            span *= 2
                        }
                    }
                }
            }
        }
        return (re, im)
    }
}
#endif
