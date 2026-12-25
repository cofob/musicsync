#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// The sound as butterchurn hears it: bytes of a browser's analyser, with 32-bit arrays between the steps.
struct BCAudio {
    static let samples = 512
    /// Whole numbers from -128 to 127.
    private(set) var waveLeft = [Float](repeating: 0, count: samples), waveRight = [Float](repeating: 0, count: samples)
    private(set) var spectrumLeft = [Float](repeating: 0, count: samples), spectrumRight = [Float](repeating: 0, count: samples)
    /// Bass, middle and treble now, and slower.
    private(set) var now = [Float](repeating: 0, count: 3), slow = [Float](repeating: 1, count: 3)
    private var average = [Float](repeating: 1, count: 3), longAverage = [Float](repeating: 1, count: 3)
    private let transform = Transform()

    mutating func update(left: [Float], right: [Float], sampleRate: Double, fps: Double, frame: Int) {
        func bytes(_ value: (Int) -> Double) -> [Double] { (0..<1024).map { min(max((128 * (1 + value($0))).rounded(.down), 0), 255) - 128 } }
        let left = left.map(Double.init), right = right.map(Double.init)
        let signals = [bytes { left[$0] }, bytes { right[$0] }, bytes { 0.5 * (left[$0] + right[$0]) }]
        func halved(_ wave: [Double]) -> [Float] { (0..<Self.samples).map { Float((0.5 * (wave[2 * $0] + wave[max(2 * $0 - 1, 0)])).rounded(.towardZero)) } }
        (waveLeft, waveRight) = (halved(signals[0]), halved(signals[1]))
        spectrumLeft = transform.spectrum(signals[0])
        spectrumRight = signals[1] == signals[0] ? spectrumLeft : transform.spectrum(signals[1])
        let both = signals[2] == signals[0] ? spectrumLeft : transform.spectrum(signals[2])

        let edges = [20.0, 320, 2800, 11025].map { Int(min(max((($0 / (sampleRate / 1024)) + 0.5).rounded(.down) - 1, 0), 511)) }
        let fps = min(max(fps.isFinite ? fps : 15, 15), 144)
        func share(_ rate: Double) -> Double { ExactMath.power(rate, 30 / fps) }
        for band in 0..<3 {
            var sum: Float = 0
            for i in edges[band]..<max(edges[band], edges[band + 1]) { sum += both[i] }
            let quick = share(sum > average[band] ? 0.2 : 0.5), long = share(frame < 50 ? 0.9 : 0.992)
            average[band] = Float(Double(average[band]) * quick + Double(sum) * (1 - quick))
            longAverage[band] = Float(Double(longAverage[band]) * long + Double(sum) * (1 - long))
            let isSilent = Double(longAverage[band]) < 0.001
            now[band] = isSilent ? 1 : Float(Double(sum) / Double(longAverage[band]))
            slow[band] = isSilent ? 1 : Float(Double(average[band]) / Double(longAverage[band]))
        }
    }

    /// 1024 samples to 512 frequencies.
    private final class Transform {
        private static let size = 1024
        private let weights: [Double], order: [Int], turns: [(Double, Double)]

        init() {
            weights = (0..<BCAudio.samples).map { Double(Float(-0.02 * ExactMath.logarithm(Double(BCAudio.samples - $0) * (1 / Double(BCAudio.samples))))) }
            order = (0..<Self.size).map { i in (0..<10).reduce(0) { $0 << 1 | (i >> $1) & 1 } }
            turns = (1...10).map { step in
                let angle = -2 * Double.pi / Double(1 << step)
                return (Double(Float(ExactMath.cosine(angle))), Double(Float(ExactMath.sine(angle))))
            }
        }

        func spectrum(_ wave: [Double]) -> [Float] {
            var real = order.map { Float(wave[$0]) }, imaginary = [Float](repeating: 0, count: Self.size)
            real.withUnsafeMutableBufferPointer { real in
                imaginary.withUnsafeMutableBufferPointer { imaginary in
                    for (step, turn) in turns.enumerated() {
                        let half = 1 << step
                        var (c, s) = (1.0, 0.0)
                        for start in 0..<half {
                            for i in stride(from: start, to: Self.size, by: 2 * half) {
                                let j = i + half
                                let x = c * Double(real[j]) - s * Double(imaginary[j]), y = c * Double(imaginary[j]) + s * Double(real[j])
                                real[j] = Float(Double(real[i]) - x)
                                imaginary[j] = Float(Double(imaginary[i]) - y)
                                real[i] = Float(Double(real[i]) + x)
                                imaginary[i] = Float(Double(imaginary[i]) + y)
                            }
                            (c, s) = (c * turn.0 - s * turn.1, s * turn.0 + c * turn.1)
                        }
                    }
                }
            }
            return (0..<BCAudio.samples).map { i in
                let x = Double(real[i]), y = Double(imaginary[i])
                return Float(weights[i] * (x * x + y * y).squareRoot())
            }
        }
    }
}
