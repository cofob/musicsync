#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// What presets get from the music each frame. The waveform keeps the
/// 1024-sample input contract. FFT and loudness use MilkDrop 2's 576-sample
/// analysis window and the three bands of its left-channel spectrum.
public final class AudioLevels {
    public static let sampleCount = 1024
    /// Waveforms of 512 points, smoothed pairs of samples, in the −128…127 scale of 8-bit audio.
    public private(set) var waveLeft = [Float](repeating: 0, count: 512), waveRight = [Float](repeating: 0, count: 512)
    /// Full original aligned waveform, including the 96-sample lookahead.
    static let alignedWaveCount = 480
    private(set) var alignedWaveLeft = [Float](repeating: 0, count: 576)
    private(set) var alignedWaveRight = [Float](repeating: 0, count: 576)
    /// 512 equalized frequency magnitudes of each channel. The loudness needs only the left one.
    public private(set) var spectrumLeft = [Float](repeating: 0, count: 512)
    public var spectrumRight: [Float] { Self.fft.magnitudes(alignedWaveRight) }
    /// MilkDrop zeroes the analysis state on startup.
    public private(set) var bass: Float = 0, mid: Float = 0, treb: Float = 0
    public private(set) var bassAtt: Float = 0, midAtt: Float = 0, trebAtt: Float = 0
    /// The treble band before it is divided by its long average. Wave mode 3 takes its brightness from this sum.
    private(set) var trebleSum: Float = 0

    private static let fft = AudioFFT(), analysisSamples = AudioFFT.samples
    private var avg: [Float] = [0, 0, 0], longAvg: [Float] = [0, 0, 0]
    private var alignLeft = WaveAlignment(), alignRight = WaveAlignment()
    private var inputLeft = [Float](repeating: 0, count: analysisSamples)
    private var inputRight = [Float](repeating: 0, count: analysisSamples)
    /// MilkDrop's `fSpectrum`, for custom waves: the spectra before alignment, with a two-sample low pass.
    private(set) var waveSpectrum = (left: [Float](repeating: 0, count: 512), right: [Float](repeating: 0, count: 512))
    /// What MilkDrop's memory has just before the left wave: five loudness averages with three bands for each channel.
    /// Custom waves of more than 480 samples start there.
    private(set) var beforeWave = [Float](repeating: 0, count: 6) + [Float](repeating: 1, count: 24)

    public init() {}

    /// `left` and `right` are float samples (−1…1) of the frames that play now; fewer than 1024 are padded with silence.
    public func update(left: [Float], right: [Float], sampleRate: Double, fps: Double, frame: Int) {
        let l = Self.bytes(left), r = Self.bytes(right)
        var previous = 0
        for i in stride(from: 0, to: Self.sampleCount, by: 2) {
            waveLeft[i / 2] = (0.5 * (l[i] + l[previous])).rounded(.towardZero)
            waveRight[i / 2] = (0.5 * (r[i] + r[previous])).rounded(.towardZero)
            previous = i + 1
        }
        inputLeft = analysisWindow(l, available: left.count)
        inputRight = analysisWindow(r, available: right.count)
        alignedWaveLeft = alignLeft.align(inputLeft)
        alignedWaveRight = alignRight.align(inputRight)
        spectrumLeft = Self.fft.magnitudes(alignedWaveLeft)
        levels(fps: fps, frame: frame)
        waveSpectrum = (Self.lowPassed(inputLeft), Self.lowPassed(inputRight))
        averages(fps: fps)
    }

    private static func lowPassed(_ samples: [Float]) -> [Float] {
        var filtered = samples
        for i in 1..<samples.count { filtered[i] = (samples[i - 1] + samples[i]) * 0.5 }
        return fft.magnitudes(filtered)
    }

    /// The plug-in shell's own bands, equally wide in octaves from 200 to 11025 Hz, and what they are on average.
    private static let shellBands = [9, 35, 134, 512], usual: [Float] = [0.326781557, 0.380873770, 0.199888934]

    private func averages(fps: Double) {
        func rate(_ value: Float) -> Float { Self.adjusted(value, base: 14, fps: fps) }
        let rise = rate(0.2), fall = rate(0.5), medium = rate(0.91), long = rate(0.96)
        for (channel, spectrum) in [waveSpectrum.left, waveSpectrum.right].enumerated() {
            for band in 0..<3 {
                let range = Self.shellBands[band]..<Self.shellBands[band + 1], i = channel * 3 + band
                let now = spectrum[range].reduce(0, +) / Float(range.count) / Self.usual[band]
                beforeWave[i] = now
                for (k, mix) in [now > beforeWave[i + 6] ? rise : fall, medium, long].enumerated() {
                    beforeWave[i + 6 + 6 * k] = beforeWave[i + 6 + 6 * k] * mix + now * (1 - mix)
                }
            }
        }
    }

    /// MilkDrop's `AdjustRateToFPS`: a share per frame at `base` frames per second, for the actual rate.
    private static func adjusted(_ rate: Float, base: Double, fps: Double) -> Float {
        let fps = fps.isFinite ? min(max(fps, 15), 144) : 15
        return Float(pow(Double(Float(pow(Double(rate), base))), Double(1 / Float(fps))))
    }

    /// Samples as butterchurn's signed bytes: `getByteTimeDomainData` − 128.
    private static func bytes(_ samples: [Float]) -> [Float] {
        let skipped = max(samples.count - sampleCount, 0)
        return (0..<sampleCount).map { i in
            let sample = i + skipped < samples.count ? samples[i + skipped] : 0
            return (min(max(1 + sample, 0), 2) * 128).rounded(.down).clamped(0, 255) - 128
        }
    }

    private func analysisWindow(_ samples: [Float], available: Int) -> [Float] {
        let count = min(available, Self.sampleCount)
        let take = min(count, Self.analysisSamples)
        return [Float](repeating: 0, count: Self.analysisSamples - take) + samples[(count - take)..<count]
    }

    private func levels(fps: Double, frame: Int) {
        let adjust = { (rate: Float) in Self.adjusted(rate, base: 30, fps: fps) }
        var val: [Float] = [1, 1, 1], att: [Float] = [1, 1, 1]
        for band in 0..<3 {
            // MilkDrop and projectM split only the bottom half of the 512
            // frequency bins, with edges 0, 85, 170 and 256.
            let start = spectrumLeft.count * band / 6
            let end = spectrumLeft.count * (band + 1) / 6
            let imm = spectrumLeft[start..<end].reduce(0, +)
            if band == 2 { trebleSum = imm }
            var rate = adjust(imm > avg[band] ? 0.2 : 0.5)
            avg[band] = avg[band] * rate + imm * (1 - rate)
            rate = adjust(frame < 50 ? 0.9 : 0.992)
            longAvg[band] = longAvg[band] * rate + imm * (1 - rate)
            if longAvg[band] >= 0.001 {
                val[band] = imm / longAvg[band]
                att[band] = avg[band] / longAvg[band]
            }
        }
        (bass, mid, treb) = (val[0], val[1], val[2])
        (bassAtt, midAtt, trebAtt) = (att[0], att[1], att[2])
    }
}

/// MilkDrop aligns a 480-sample region within each 576-sample waveform
/// before its custom FFT. A coarse-to-fine weighted error search preserves
/// the phase of a stationary tone with only a few candidates per level.
struct WaveAlignment {
    private static let sampleCount = 576
    private static let alignedCount = AudioLevels.alignedWaveCount
    private static let offsets = [96, 48, 24, 12, 6, 3]
    private static let weights: [[Float]] = offsets.indices.map { octave in
        let count = alignedCount >> octave
        return (0..<count).map { index in
            let triangle = Float(min(index, count - 1 - index) * 2) / Float(count)
            return ((triangle - 0.8) * 5 + 0.8).clamped(0, 1)
        }
    }
    /// Where the weights are not 0.
    private static let used = weights.map { weights in weights.firstIndex { $0 != 0 }! ..< weights.lastIndex { $0 != 0 }! + 1 }
    private var previous = [Float](repeating: 0, count: alignedCount)

    private func pyramid(_ samples: [Float]) -> [[Float]] {
        var result = [samples]
        for _ in 1..<Self.offsets.count {
            let finer = result[result.count - 1]
            result.append((0..<(finer.count / 2)).map { (finer[$0 * 2] + finer[$0 * 2 + 1]) * 0.5 })
        }
        return result
    }

    mutating func align(_ samples: [Float]) -> [Float] {
        let current = pyramid(samples), old = pyramid(previous)
        var lower = 0, upper = Self.offsets.last!, best = 0
        for octave in Self.offsets.indices.reversed() {
            let used = Self.used[octave]
            var minimum = Float.infinity
            for offset in lower..<upper {
                var error: Float = 0
                Self.weights[octave].withUnsafeBufferPointer { weights in
                    current[octave].withUnsafeBufferPointer { current in
                        old[octave].withUnsafeBufferPointer { old in
                            precondition(offset + used.upperBound <= current.count)
                            for i in used { error += abs(current[offset + i] - old[i]) * weights[i] }
                        }
                    }
                }
                if error < minimum {
                    minimum = error
                    best = offset
                }
            }
            if octave > 0 {
                lower = max(0, best * 2 - 1)
                upper = min(Self.offsets[octave - 1], best * 2 + 3)
            }
        }
        previous = Array(samples[best..<(best + Self.alignedCount)])
        if best == 0 { return samples }
        return previous + [Float](repeating: 0, count: Self.sampleCount - Self.alignedCount)
    }
}

extension Float {
    func clamped(_ lo: Float, _ hi: Float) -> Float { Swift.min(Swift.max(self, lo), hi) }
}
