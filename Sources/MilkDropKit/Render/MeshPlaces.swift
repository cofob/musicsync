#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
import Synchronization
#endif

/// The last few values that were made for a key. Meshes change only with the size of the picture.
struct Recent<Key: Equatable & Sendable, Value: Sendable>: Sendable {
    private var items: [(key: Key, value: Value)] = []

    mutating func value(_ key: Key, _ make: () -> Value) -> Value {
        if let item = items.first(where: { $0.key == key }) { return item.value }
        if items.count == 4 { items.removeFirst() }
        items.append((key, make()))
        return items[items.count - 1].value
    }
}

/// What the vertices of a warp mesh have in every frame.
struct MeshPlaces: Sendable {
    private struct Key: Equatable { var size: SIMD2<Int>, aspect: SIMD2<Float>, pixels = SIMD2<Int>.zero }
    private static let known = Mutex(Recent<Key, MeshPlaces>()), knownVertices = Mutex(Recent<Key, [Float]>())

    let size: SIMD2<Int>
    /// From -1 to 1 for each column and each row.
    let x: [Float], y: [Float]
    /// The polar coordinates of each vertex.
    let rad: [Float], ang: [Float]

    static func of(_ size: SIMD2<Int>, aspect: SIMD2<Float>) -> MeshPlaces {
        known.withLock { $0.value(Key(size: size, aspect: aspect)) { MeshPlaces(size, aspect) } }
    }

    private init(_ size: SIMD2<Int>, _ aspect: SIMD2<Float>) {
        let (w, h) = (size.x, size.y), (ax, ay) = (aspect.x, aspect.y)
        let x = (0...w).map { Float($0) / Float(w) * 2 - 1 }, y = (0...h).map { Float($0) / Float(h) * 2 - 1 }
        (self.size, self.x, self.y) = (size, x, y)
        rad = y.flatMap { y in x.map { ($0 * $0 * ax * ax + y * y * ay * ay).squareRoot() } }
        ang = (0...h).flatMap { row in
            (0...w).map { col in row * 2 == h && col * 2 == w ? 0 : roundedAtan2(y[row] * ay, x[col] * ax) }
        }
    }

    static func half(_ pixels: SIMD2<Int>) -> SIMD2<Float> { 0.5 / SIMD2(Float(max(1, pixels.x)), Float(max(1, pixels.y))) }

    /// The left and top edges lie on pixel centers. Direct3D fills those pixels; not every GPU does. So a strip
    /// of 1/8 pixel lies outside of these edges (see `WarpMesh.indices`). The cells themselves must keep their vertices: other
    /// vertices give the pixels inside other last bits.
    static func outside(_ size: SIMD2<Int>, _ pixels: SIMD2<Int>) -> SIMD2<Float> { 0.25 * half(pixels) * SIMD2(Float(size.x), Float(size.y)) }

    /// `WarpMesh.vertices` without the coordinates in the last frame.
    static func vertices(_ size: SIMD2<Int>, aspect: SIMD2<Float>, pixels: SIMD2<Int>) -> [Float] {
        knownVertices.withLock { $0.value(Key(size: size, aspect: aspect, pixels: pixels)) { of(size, aspect: aspect).vertices(pixels) } }
    }

    private func vertices(_ pixels: SIMD2<Int>) -> [Float] {
        let stride = size.x + 1, half = Self.half(pixels), out8 = Self.outside(size, pixels), lines = size.y + 2
        func polar(_ col: Int, _ row: Int) -> SIMD2<Float> { SIMD2(rad[row * stride + col], ang[row * stride + col]) }
        var out: [Float] = []
        func add(_ line: Int, _ col: Int, left: Bool = false, top: Bool = false) {
            let below = line > size.y, row = below ? size.y / 2 : line
            var polarHere = polar(col, row)
            let seam = below && col * 2 < size.x
            if seam { polarHere.y = -3.14159265 }  // `-Float.pi` is rounded toward 0.
            // In the original's order: shaders subtract the two coordinates and can enlarge the last bit.
            var original = SIMD2(x[col] * 0.5 + 0.5, -y[row] * 0.5 + 0.5)
            if left {
                original.x -= out8.x / Float(size.x)
                if !seam { polarHere -= (polar(1, row) - polar(0, row)) * out8.x }
            }
            if top {
                original.y -= out8.y / Float(size.y)
                polarHere -= (polar(col, row - 1) - polar(col, row)) * out8.y
            }
            original += half
            #if !canImport(Metal)
            // The renderer adds the half pixel. Added here, it gives triangles with other rounding in all they interpolate.
            var place = SIMD2(x[col], y[row])
            if left { place.x -= 2 * out8.x / Float(size.x) }
            if top { place.y += 2 * out8.y / Float(size.y) }
            #else
            let place = SIMD2(original.x * 2 - 1, 1 - original.y * 2)
            #endif
            out += [place.x, place.y, 0, 0, original.x, original.y, polarHere.x, polarHere.y, 1, 1, 1, 1]
        }
        for line in 0..<lines {
            for col in 0...size.x { add(line, col) }
        }
        if WarpMesh.hasStrip {
            for line in 0..<lines { add(line, 0, left: true) }
            for col in 0...size.x { add(size.y, col, top: true) }
            add(size.y, 0, left: true, top: true)
        }
        return out
    }
}
