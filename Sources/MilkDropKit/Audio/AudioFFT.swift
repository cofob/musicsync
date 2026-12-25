#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// MilkDrop's transform of 576 samples into 512 frequency magnitudes, in the same order of 32-bit steps. `bass` and
/// the others come out equal to the last bit: presets can enlarge even that difference until it shows. The factors,
/// which the original computes again each time, are tables here.
struct AudioFFT {
    static let samples = 576, bins = 512
    private static let size = 1024
    private let reversed: [Int], envelope: [Float], equalize: [Float]
    /// The factors of the stage with 4 points, and of the stages with 8, 16… points, one after another.
    private let first: (real: SIMD2<Float>, imaginary: SIMD2<Float>)
    private let factors: [(real: SIMD4<Float>, imaginary: SIMD4<Float>)]

    init() {
        let bits = Self.size.trailingZeroBitCount
        reversed = (0..<Self.size).map { i in (0..<bits).reduce(0) { $0 << 1 | (i >> $1 & 1) } }
        let step: Float = 1 / Float(Self.samples) * 6.2831853
        envelope = (0..<Self.samples).map { 0.5 + 0.5 * Float(sin(Double(Float($0) * step - 1.5707963268))) }
        equalize = (0..<Self.bins).map { -0.02 * Float(log(Double(Float(Self.bins - $0) / Float(Self.bins)))) }
        var first = (SIMD2<Float>(), SIMD2<Float>()), factors: [(real: SIMD4<Float>, imaginary: SIMD4<Float>)] = []
        for stage in 2...bits {
            let angle = Double(-2 * (3.14159265358979 as Float) / Float(1 << stage))
            let c = Float(cos(angle)), s = Float(sin(angle))
            var wr: Float = 1, wi: Float = 0
            var real: [Float] = [], imaginary: [Float] = []
            for _ in 0..<(1 << (stage - 1)) {
                real.append(wr); imaginary.append(wi)
                (wr, wi) = (wr * c - wi * s, wi * c + wr * s)
            }
            if stage == 2 { first = (SIMD2(real), SIMD2(imaginary)) }
            for k in stride(from: 0, to: real.count - 3, by: 4) { factors.append((SIMD4(real[k..<k + 4]), SIMD4(imaginary[k..<k + 4]))) }
        }
        (self.first, self.factors) = (first, factors)
    }

    func magnitudes(_ wave: [Float]) -> [Float] {
        typealias Four = SIMD4<Float>
        precondition(wave.count >= Self.samples)
        return withUnsafeTemporaryAllocation(of: Four.self, capacity: Self.size / 2) { memory in
            let re = memory.baseAddress!, im = re + Self.size / 4
            return re.withMemoryRebound(to: Float.self, capacity: 2 * Self.size) { numbers in
                // The first stage: its factor is 1 and the imaginary parts are 0. Then the one with 4 points.
                for i in stride(from: 0, to: Self.size, by: 4) {
                    let at = { (k: Int) -> Float in
                        let from = reversed[i + k]
                        return from < Self.samples ? wave[from] * envelope[from] : 0
                    }
                    let (a, b, c, d) = (at(0), at(1), at(2), at(3))
                    let even = SIMD2(a + b, a - b), odd = SIMD2(c + d, c - d), x = first.real * odd, y = first.imaginary * odd
                    re[i / 4] = Four(lowHalf: even + x, highHalf: even - x)
                    im[i / 4] = Four(lowHalf: y, highHalf: 0 - y)
                }
                var half = 1, table = 0
                while half < Self.size / 4 {
                    for base in stride(from: 0, to: Self.size / 4, by: 2 * half) {
                        for m in 0..<half {
                            let i = base + m, j = i + half, w = factors[table + m]
                            let x = w.real * re[j] - w.imaginary * im[j], y = w.real * im[j] + w.imaginary * re[j]
                            re[j] = re[i] - x; im[j] = im[i] - y
                            re[i] += x; im[i] += y
                        }
                    }
                    table += half
                    half *= 2
                }
                for i in 0..<Self.bins / 4 { re[i] = re[i] * re[i] + im[i] * im[i] }
                return [Float](unsafeUninitializedCapacity: Self.bins) { out, count in
                    for i in 0..<Self.bins { out[i] = equalize[i] * numbers[i].squareRoot() }
                    count = Self.bins
                }
            }
        }
    }
}
