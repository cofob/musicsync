import Foundation

/// A short synthetic song for preset pictures: kick, bass, hi-hat and a little tune at 120 bpm, the same every time.
enum DemoTrack {
    static let rate = 44100.0

    /// The 1024 samples of frame `frame` at 60 fps.
    static func samples(frame: Int) -> [Float] {
        (0..<AudioLevels.sampleCount).map { i in
            let n = frame * 735 + i, t = Double(n) / rate
            let beat = t.truncatingRemainder(dividingBy: 0.5), half = (t + 0.25).truncatingRemainder(dividingBy: 0.5)
            let kick = sin(2 * .pi * (45 * beat + 25 * (1 - exp(-beat * 30)))) * exp(-beat * 9)
            let bass = 0.3 * sin(2 * .pi * [55.0, 55, 65.4, 49][Int(t / 2) % 4] * t) * min(beat * 40, 1)
            let noise = Double((n &* 1_103_515_245 &+ 12345) >> 8 & 0xFFFF) / 32768 - 1
            let hat = 0.25 * noise * exp(-half * 70)
            let tune = 0.15 * sin(2 * .pi * [440.0, 523.3, 659.3, 587.3][Int(t * 4) % 4] * t)
            return Float(max(min(0.6 * kick + bass + hat + tune, 1), -1))
        }
    }
}
