#if canImport(Accelerate)
import Accelerate

typealias SignalMath = vDSP
#else
import Foundation

/// Elementwise operations needed by the shared analysis on non-Apple hosts.
enum SignalMath {
    static func hann(_ count: Int) -> [Float] {
        (0..<count).map { Float(0.5 - 0.5 * cos(2 * Double.pi * Double($0) / Double(count))) }
    }

    static func mean(_ samples: [Float]) -> Float { samples.reduce(0, +) / Float(samples.count) }
    static func add(_ offset: Float, _ values: [Float]) -> [Float] { values.map { $0 + offset } }
    static func dot(_ a: [Float], _ b: [Float]) -> Float {
        a.withUnsafeBufferPointer { lhs in b.withUnsafeBufferPointer { rhs in dot(lhs, rhs) } }
    }

    static func dot(_ a: UnsafeBufferPointer<Float>, _ b: UnsafeBufferPointer<Float>) -> Float {
        var sum: Float = 0
        for i in a.indices { sum += a[i] * b[i] }
        return sum
    }

    static func meanSquare(_ data: UnsafeBufferPointer<Float>) -> Float {
        dot(data, data) / Float(data.count)
    }

    static func meanSquare(_ data: [Float]) -> Float { data.withUnsafeBufferPointer(meanSquare) }
}
#endif
