import Foundation

/// A 20 ms packet of stereo signed 16-bit samples at 48 kHz, little endian.
public enum ProjectorPCM {
    public static let frames = 960

    public static func encode(frames count: Int, sample: (Int) -> (Float, Float)) -> Data {
        guard count > 0 else { return Data(repeating: 0, count: frames * 4) }
        func quantize(_ value: Float) -> Int16 {
            guard value.isFinite else { return 0 }
            return Int16((max(-1, min(1, value)) * 32767).rounded()).littleEndian
        }
        var packet = Data(count: frames * 4)
        packet.withUnsafeMutableBytes { raw in
            let output = raw.bindMemory(to: Int16.self)
            for i in 0..<frames {
                let position = i * count
                let index = position / frames
                let a = sample(index), b = sample(min(index + 1, count - 1))
                let mix = Float(position % frames) / Float(frames)
                output[2*i] = quantize(a.0 + mix * (b.0 - a.0))
                output[2*i+1] = quantize(a.1 + mix * (b.1 - a.1))
            }
        }
        return packet
    }
}
