#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// The same title wave and last-frame feedback geometry on all three GPUs.
enum TitleMesh {
    static let indices: [UInt16] = {
        var index: [UInt16] = []
        for row in 0..<7 {
            for col in 0..<15 {
                let a = UInt16(col + 16 * row), b = UInt16(col + 16 * (row + 1))
                index += [a, b, a + 1, b, b + 1, a + 1]
            }
        }
        return index
    }()

    static let positions: [SIMD2<Float>] = {
        var grid: [SIMD2<Float>] = []
        for row in 0..<8 {
            for col in 0..<16 { grid.append(SIMD2<Float>(Float(col) * 2 / 15 - 1, 1 - Float(row) * 2 / 7)) }
        }
        return grid
    }()

    static func vertices(progress t: Double, intoTarget: Bool, time: Double, size: SIMD2<Int>, invAspectY: Float) -> [SIMD4<Float>] {
        var uvs = [SIMD2<Float>]()
        uvs.reserveCapacity(128)
        for row in 0..<8 {
            for col in 0..<16 {
                var o = 2 * (0.75 * (Double(row) / 7 - 0.5) + 0.5) - 1
                if t >= 1 { o += 1 / Double(size.y) }
                uvs.append(SIMD2(Float(2 * (Double(col) / 15) - 1), Float(intoTarget ? o : -o)))
            }
        }
        let n = max(0, 1 - 1.5 * t), l = 1.3 * pow(n, 1.8)
        for i in uvs.indices {
            var x = Double(uvs[i].x), y = Double(uvs[i].y)
            x += 0.07 * l * sin(0.31 * time + 0.39 * x - 1.94 * y)
            x += 0.044 * l * sin(0.81 * time - 1.91 * x + 0.27 * y)
            x += 0.061 * l * sin(1.31 * time + 0.61 * x + 0.74 * y)
            y += 0.061 * l * sin(0.37 * time + 1.83 * x + 0.69 * y)
            y += 0.07 * l * sin(0.67 * time + 0.42 * x - 1.39 * y)
            y += 0.087 * l * sin(1.07 * time + 3.55 * x + 0.89 * y)
            let c = 1.01 / (pow(max(t, 0), 0.21) + 0.01)
            uvs[i] = SIMD2(Float((x * c + 1) / 2), Float((y * c * Double(invAspectY) + 1) / 2))
        }
        return zip(positions, uvs).map { SIMD4($0.x, intoTarget ? -$0.y : $0.y, $1.x, $1.y) }
    }
}
