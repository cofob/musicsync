#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// What a preset hears in projectM. Its samples keep their fractions, the spectra come from the wave before it is
/// aligned, and the averages follow the time between two frames without limits.
struct PMAudio {
    static let waveCount = 480, spectrumCount = 512
    private static let inputCount = 576

    private(set) var waveLeft = [Float](repeating: 0, count: waveCount), waveRight = [Float](repeating: 0, count: waveCount)
    private(set) var spectrumLeft = [Float](repeating: 0, count: spectrumCount), spectrumRight = [Float](repeating: 0, count: spectrumCount)
    private(set) var bass: Float = 0, mid: Float = 0, treb: Float = 0
    private(set) var bassAtt: Float = 0, midAtt: Float = 0, trebAtt: Float = 0
    private(set) var volume: Float = 0, volumeAtt: Float = 0

    private var alignLeft = WaveAlignment(), alignRight = WaveAlignment()
    private var average: [Float] = [0, 0, 0], longAverage: [Float] = [0, 0, 0]
    private static let transform = PMTransform()

    /// `left` and `right`: samples of -1…1, the newest last. `seconds`: since the last frame, whose number is `frame` - 1.
    mutating func update(left: [Float], right: [Float], seconds: Double, frame: Int) {
        func input(_ samples: [Float]) -> [Float] {
            let newest = samples.suffix(Self.inputCount).map { 128 * $0 }
            return [Float](repeating: 0, count: Self.inputCount - newest.count) + newest
        }
        let l = input(left), r = input(right)
        spectrumLeft = Self.transform.magnitudes(l)
        spectrumRight = Self.transform.magnitudes(r)
        waveLeft = Array(alignLeft.align(l).prefix(Self.waveCount))
        waveRight = Array(alignRight.align(r).prefix(Self.waveCount))

        func rate(_ value: Float) -> Float { powf(powf(value, 30), Float(seconds)) }
        var now: [Float] = [1, 1, 1], slow = now
        for band in 0..<3 {
            var sum: Float = 0
            for value in spectrumLeft[Self.spectrumCount * band / 6..<Self.spectrumCount * (band + 1) / 6] { sum += value }
            var keep = rate(sum > average[band] ? 0.2 : 0.5)
            average[band] = average[band] * keep + sum * (1 - keep)
            keep = rate(frame < 50 ? 0.9 : 0.992)
            longAverage[band] = longAverage[band] * keep + sum * (1 - keep)
            if !(fabsf(longAverage[band]) < 0.001) {
                now[band] = sum / longAverage[band]
                slow[band] = average[band] / longAverage[band]
            }
        }
        (bass, mid, treb) = (now[0], now[1], now[2])
        (bassAtt, midAtt, trebAtt) = (slow[0], slow[1], slow[2])
        volume = (bass + mid + treb) * 0.333
        volumeAtt = (bassAtt + midAtt + trebAtt) * 0.333
    }
}

/// 512 equalized frequencies of the first 480 samples, with 32-bit numbers in the order of projectM.
private struct PMTransform {
    private static let samples = 480, size = 1024
    private let window: [Float], loudness: [Float], order: [Int], turns: [SIMD2<Float>]

    init() {
        let pi: Float = 3.141592653589793, step = 1 / Float(Self.samples) * 2 * pi
        window = (0..<Self.samples).map { 0.5 + 0.5 * sinf(Float($0) * step - pi * 0.5) }
        let half = Self.size / 2, part = 1 / Float(half)
        loudness = (0..<half).map { -0.02 * logf(Float(half - $0) * part) }
        order = (0..<Self.size).map { i in (0..<10).reduce(0) { $0 << 1 | i >> $1 & 1 } }
        turns = (1...10).map { octave in
            let angle = -2 * pi / Float(1 << octave)
            return SIMD2(cosf(angle), sinf(angle))
        }
    }

    private static func product(_ a: SIMD2<Float>, _ b: SIMD2<Float>) -> SIMD2<Float> {
        SIMD2(a.x * b.x - a.y * b.y, a.x * b.y + a.y * b.x)
    }

    func magnitudes(_ input: [Float]) -> [Float] {
        var values = [SIMD2<Float>](repeating: .zero, count: Self.size)
        for i in values.indices where order[i] < Self.samples {
            let at = order[i]
            values[i].x = 0.5 * (input[at] + input[max(0, at - 1)]) * window[at]
        }
        values.withUnsafeMutableBufferPointer { values in
            for octave in 0..<10 {
                let half = 1 << octave
                var turn = SIMD2<Float>(1, 0)
                for first in 0..<half {
                    for i in stride(from: first, to: Self.size, by: 2 * half) {
                        let far = Self.product(values[i + half], turn)
                        values[i + half] = values[i] - far
                        values[i] = values[i] + far
                    }
                    turn = Self.product(turn, turns[octave])
                }
            }
        }
        return (0..<Self.size / 2).map { loudness[$0] * hypotf(values[$0].x, values[$0].y) }
    }
}
