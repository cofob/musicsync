#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// What a projector must know of a packet before it draws it.
struct SceneHeader: Equatable {
    /// Presets of the new and, while blending, the old passes: the first 8 bytes of the asset's digest. `old` is 0 without one.
    var current: UInt64 = 0, old: UInt64 = 0
    /// Names the caption of the title passes.
    var title: UInt32 = 0
    /// The size the frame was computed for.
    var width: UInt16 = 0, height: UInt16 = 0
}

/// The steps of one display frame as bytes. Every packet stands alone, so a projector can drop late ones.
///
/// 36 bytes of header: "MSC" and the version's digit, size of the unpacked body, 1 if the body is LZ4 and 3 zeros, then `SceneHeader`. All numbers
/// are little-endian. In the body each 32-bit column of an array is stored as zigzag differences of its values, first all
/// their lowest bytes, then the next ones. Neighboring vertices differ little, so most high bytes are 0. The body starts
/// with the number of steps. Only the last one has composite passes.
enum SceneCodec {
    static let headerSize = 36
    static let packetLimit = 384 * 1024, bodyLimit = 2 * 1024 * 1024
    /// Raise it with every change of the layout or of the meaning of a field, such as the size of a mesh. The desktop
    /// and the projector are updated separately, and only equal versions understand each other.
    static let version: UInt32 = 5
    private static let mostSteps = 4
    private static let magic: UInt32 = 0x3043_534D + version << 24

    // MARK: Writing

    private struct Writer {
        var bytes: [UInt8] = []
        mutating func put<T: BitwiseCopyable>(_ value: T) { withUnsafeBytes(of: value) { bytes.append(contentsOf: $0) } }

        mutating func column(_ base: UnsafeRawPointer, _ count: Int, stride: Int, offset: Int) {
            guard count > 0 else { return }
            let start = bytes.count
            bytes.append(contentsOf: repeatElement(0, count: count * 4))
            bytes.withUnsafeMutableBufferPointer { out in
                let p = out.baseAddress! + start
                var last: UInt32 = 0
                for i in 0..<count {
                    let value = base.loadUnaligned(fromByteOffset: i * stride + offset, as: UInt32.self)
                    let delta = Int32(bitPattern: value &- last), z = UInt32(bitPattern: delta << 1 ^ delta >> 31)
                    last = value
                    p[i] = UInt8(truncatingIfNeeded: z)
                    p[i + count] = UInt8(truncatingIfNeeded: z >> 8)
                    p[i + 2 * count] = UInt8(truncatingIfNeeded: z >> 16)
                    p[i + 3 * count] = UInt8(truncatingIfNeeded: z >> 24)
                }
            }
        }

        /// Every 32-bit field of the elements as a column.
        mutating func columns<T: BitwiseCopyable>(_ values: [T]) {
            let stride = MemoryLayout<T>.stride
            values.withUnsafeBytes { raw in
                guard let base = raw.baseAddress else { return }
                for offset in Swift.stride(from: 0, to: stride, by: 4) { column(base, values.count, stride: stride, offset: offset) }
            }
        }

        mutating func batch(_ batch: SceneFrame.Batch) {
            let vertices = batch.vertices, n = vertices.count
            put(UInt32(n))
            put(UInt32(batch.draws.count))
            let colors = SceneCodec.bytes(vertices), textured = vertices.contains { $0.uv != .zero }
            put(UInt8((colors == nil ? 0 : 1) | (textured ? 2 : 0)))
            vertices.withUnsafeBytes { raw in
                guard let base = raw.baseAddress else { return }
                for field in 0..<(textured ? 4 : 2) { column(base, n, stride: 32, offset: field * 4) }
                if colors == nil { for field in 4..<8 { column(base, n, stride: 32, offset: field * 4) } }
            }
            if let colors { columns(colors) }
            put(UInt32(batch.indices.count))
            columns(batch.indices)
            columns(batch.draws.map { d -> SIMD8<UInt32> in
                let sampling: UInt32 = switch d.sampling { case .none: 0; case .clamp: 1; case .wrap: 2 }
                let primitive = d.primitive.isIndexed ? 32 | 3 : UInt32(d.primitive.rawValue)
                return SIMD8(primitive | (d.additive ? 4 : 0) | sampling << 3, UInt32(d.start), UInt32(d.count),
                             d.offset.x.bitPattern, d.offset.y.bitPattern, d.pointSize.bitPattern, 0, 0)
            })
        }
    }

    /// The colors as RGBA bytes, when that loses nothing.
    private static func bytes(_ vertices: [GeometryVertex]) -> [UInt32]? {
        var out: [UInt32] = []
        out.reserveCapacity(vertices.count)
        for v in vertices {
            var packed: UInt32 = 0
            for k in 0..<4 {
                let scaled = (v.color[k] * 255).rounded()
                guard scaled >= 0, scaled <= 255, (scaled / 255).bitPattern == v.color[k].bitPattern else { return nil }
                packed |= UInt32(scaled) << UInt32(8 * k)
            }
            out.append(packed)
        }
        return out
    }

    /// nil when the frame is too large to send.
    static func encode(_ steps: [SceneFrame], _ header: SceneHeader, compress: Bool = true) -> [UInt8]? {
        let vertices = steps.reduce(0) { $0 + $1.vectors.vertices.count + $1.pieces.reduce($1.geometry.vertices.count) { $0 + $1.vertices.count } }
        guard (1...mostSteps).contains(steps.count), vertices * 12 < bodyLimit else { return nil }
        var body = Writer()
        body.bytes.reserveCapacity(32768 * steps.count + vertices * 24)
        body.put(UInt8(steps.count))
        for step in steps { write(step, to: &body) }
        guard body.bytes.count <= bodyLimit else { return nil }
        let packed = compress ? LZ4.compress(body.bytes) : nil, content = packed ?? body.bytes
        guard content.count + headerSize <= packetLimit else { return nil }
        var out = Writer()
        out.bytes.reserveCapacity(content.count + headerSize)
        out.put(magic)
        out.put(UInt32(body.bytes.count))
        out.put(UInt32(packed == nil ? 0 : 1))
        out.put(header.current)
        out.put(header.old)
        out.put(header.title)
        out.put(header.width)
        out.put(header.height)
        out.bytes += content
        return out.bytes
    }

    private static func write(_ frame: SceneFrame, to body: inout Writer) {
        for value in [frame.mesh.size.x, frame.mesh.size.y, frame.compSize.x, frame.compSize.y,
                      frame.warps.count, frame.comps.count, frame.blurs.count, frame.titles.count] { body.put(UInt8(clamping: value)) }
        body.columns(frame.mesh.uvs)
        if frame.blends { body.columns(frame.mesh.alphas) }
        let passes = frame.warps + frame.comps
        for pass in passes {
            body.put(UInt8((pass.old ? 1 : 0) | (pass.wrap ? 2 : 0) | (pass.last ? 4 : 0) | (pass.corners?.fixed == true ? 8 : 0)) | pass.cover.rawValue << 4)
            pass.corners?.colors.forEach { body.put($0) }
        }
        // The passes of a frame share most values.
        var first: InlineWords?
        for pass in passes {
            var words = InlineWords(pass.uniforms)
            if let first { words.exclusiveOr(first) } else { first = words }
            body.columns(words.values)
        }
        for blur in frame.blurs { body.put(blur.scale); body.put(blur.bias); body.put(blur.edge) }
        body.batch(frame.vectors)
        body.batch(SceneFrame.Batch(frame.pieces + [frame.geometry]))
        for title in frame.titles {
            body.put(UInt8(title.feedback ? 1 : 0))
            body.put(title.opacity)
            body.columns(title.points)
        }
    }

    /// The uniforms as words, for comparing passes.
    private struct InlineWords {
        var values: [UInt32]
        init(_ uniforms: ShaderUniforms) { values = Swift.withUnsafeBytes(of: uniforms) { Array($0.bindMemory(to: UInt32.self)) } }
        mutating func exclusiveOr(_ other: InlineWords) { for i in values.indices { values[i] ^= other.values[i] } }
    }

    // MARK: Reading

    private struct Invalid: Error {}

    private struct Reader {
        let base: UnsafeRawPointer
        let count: Int
        var at = 0

        mutating func take(_ n: Int) throws -> UnsafeRawPointer {
            guard n >= 0, n <= count - at else { throw Invalid() }
            defer { at += n }
            return base + at
        }

        mutating func get<T: BitwiseCopyable>(_: T.Type = T.self) throws -> T {
            try take(MemoryLayout<T>.size).loadUnaligned(as: T.self)
        }

        mutating func column(_ out: UnsafeMutableRawPointer, _ n: Int, stride: Int, offset: Int) throws {
            guard n > 0 else { return }
            let p = try take(n * 4).assumingMemoryBound(to: UInt8.self)
            var last: UInt32 = 0
            for i in 0..<n {
                let z = UInt32(p[i]) | UInt32(p[i + n]) << 8 | UInt32(p[i + 2 * n]) << 16 | UInt32(p[i + 3 * n]) << 24
                last &+= z >> 1 ^ (0 &- (z & 1))
                out.storeBytes(of: last, toByteOffset: i * stride + offset, as: UInt32.self)
            }
        }

        mutating func columns<T: BitwiseCopyable>(_ n: Int, _ zero: T) throws -> [T] {
            let stride = MemoryLayout<T>.stride
            guard n >= 0, n <= (count - at) / stride else { throw Invalid() }
            var values = [T](repeating: zero, count: n)
            try values.withUnsafeMutableBytes { raw in
                guard let base = raw.baseAddress else { return }
                for offset in Swift.stride(from: 0, to: stride, by: 4) { try column(base, n, stride: stride, offset: offset) }
            }
            return values
        }

        mutating func batch() throws -> SceneFrame.Batch {
            let n = Int(try get(UInt32.self)), draws = Int(try get(UInt32.self)), format = try get(UInt8.self)
            let bytes = format & 1 != 0, textured = format & 2 != 0
            guard format < 4, n <= (count - at) / ((textured ? 16 : 8) + (bytes ? 4 : 16)) else { throw Invalid() }
            var vertices = [GeometryVertex](repeating: GeometryVertex(position: .zero, color: .zero), count: n)
            try vertices.withUnsafeMutableBytes { raw in
                guard let base = raw.baseAddress else { return }
                for field in 0..<(textured ? 4 : 2) { try column(base, n, stride: 32, offset: field * 4) }
                if !bytes { for field in 4..<8 { try column(base, n, stride: 32, offset: field * 4) } }
            }
            if bytes {
                let colors = try columns(n, UInt32(0))
                for i in 0..<n {
                    let c = colors[i]
                    vertices[i].color = SIMD4(Float(c & 255), Float(c >> 8 & 255), Float(c >> 16 & 255), Float(c >> 24)) / 255
                }
            }
            guard vertices.allSatisfy(\.isFinite) else { throw Invalid() }
            let indices = try columns(Int(try get(UInt32.self)), UInt32(0))
            guard indices.allSatisfy({ $0 < n }) else { throw Invalid() }
            let commands = try columns(draws, SIMD8<UInt32>(repeating: 0))
            return SceneFrame.Batch(vertices: vertices, indices: indices, draws: try commands.map { c in
                let indexed = c[0] & 32 != 0, kind = c[0] & 31, all = indexed ? indices.count : n
                guard c[0] < 64, kind < 24, !indexed || kind & 3 == 3, c[1] <= all, c[2] <= all - Int(c[1]),
                      let primitive = GeometryPrimitive(rawValue: .init(indexed ? 4 : kind & 3)) else { throw Invalid() }
                let offset = SIMD2(Float(bitPattern: c[3]), Float(bitPattern: c[4])), size = Float(bitPattern: c[5])
                guard offset.x.isFinite, offset.y.isFinite, size.isFinite else { throw Invalid() }
                return GeometryBatch.Draw(primitive: primitive, start: Int(c[1]), count: Int(c[2]), additive: c[0] & 4 != 0,
                                          sampling: kind >> 3 == 0 ? .none : kind >> 3 == 1 ? .clamp : .wrap, offset: offset, pointSize: size)
            })
        }
    }

    static func header(_ packet: UnsafeRawBufferPointer) -> SceneHeader? {
        guard packet.count > headerSize, packet.count <= packetLimit, packet.loadUnaligned(as: UInt32.self) == magic else { return nil }
        return SceneHeader(current: packet.loadUnaligned(fromByteOffset: 12, as: UInt64.self), old: packet.loadUnaligned(fromByteOffset: 20, as: UInt64.self),
                           title: packet.loadUnaligned(fromByteOffset: 28, as: UInt32.self),
                           width: packet.loadUnaligned(fromByteOffset: 32, as: UInt16.self), height: packet.loadUnaligned(fromByteOffset: 34, as: UInt16.self))
    }

    /// nil for anything but a complete, valid packet. `grid`: the meshes whose indices the projector has.
    static func decode(_ packet: UnsafeRawBufferPointer, grid: SceneSimulation.Grid = .projector) -> [SceneFrame]? {
        guard header(packet) != nil else { return nil }
        let size = Int(packet.loadUnaligned(fromByteOffset: 4, as: UInt32.self)), packed = packet.loadUnaligned(fromByteOffset: 8, as: UInt32.self)
        let content = UnsafeRawBufferPointer(rebasing: packet[headerSize...])
        guard size > 0, size <= bodyLimit, packed <= 1 else { return nil }
        if packed == 0 { return size == content.count ? try? steps(content, grid) : nil }
        return LZ4.decompress(content, size: size)?.withUnsafeBytes { try? steps($0, grid) }
    }

    private static func steps(_ body: UnsafeRawBufferPointer, _ grid: SceneSimulation.Grid) throws -> [SceneFrame] {
        var r = Reader(base: body.baseAddress!, count: body.count)
        let count = Int(try r.get(UInt8.self))
        guard (1...mostSteps).contains(count) else { throw Invalid() }
        let steps = try (1...count).map { try frame(&r, grid, composes: $0 == count) }
        guard r.at == r.count else { throw Invalid() }
        return steps
    }

    private static func frame(_ r: inout Reader, _ grid: SceneSimulation.Grid, composes: Bool) throws -> SceneFrame {
        let size = try SIMD2(Int(r.get(UInt8.self)), Int(r.get(UInt8.self))), comp = try SIMD2(Int(r.get(UInt8.self)), Int(r.get(UInt8.self)))
        let warps = Int(try r.get(UInt8.self)), comps = Int(try r.get(UInt8.self)), blurs = Int(try r.get(UInt8.self)), titles = Int(try r.get(UInt8.self))
        guard size == grid.warp, comp == grid.comp, (1...2).contains(warps), (composes ? 1...2 : 0...0).contains(comps), blurs <= 3, titles <= 2 else { throw Invalid() }
        let points = (size.x + 1) * (size.y + 1)
        let uvs = try r.columns(points, SIMD2<Float>.zero)
        let alphas = warps == 2 || comps == 2 ? try r.columns(points, Float(0)) : [Float](repeating: 1, count: points)
        var result = SceneFrame(mesh: WarpMesh(size: size, uvs: uvs, alphas: alphas), compSize: comp)
        let flags = try (0..<warps + comps).map { i -> (UInt8, CompCorners?) in
            let flags = try r.get(UInt8.self), isSecond = i == 1 && warps == 2 || i == warps + 1
            guard flags < 48, (flags >> 4 != 0) == isSecond else { throw Invalid() }
            return (flags, i < warps ? nil : CompCorners(fixed: flags & 8 != 0, colors: try (0..<CompCorners.count(fixed: flags & 8 != 0)).map { _ in try r.get(Float.self) }))
        }
        var first: [UInt32] = []
        for (i, (flags, corners)) in flags.enumerated() {
            var words = try r.columns(MemoryLayout<ShaderUniforms>.size / 4, UInt32(0))
            if i == 0 { first = words } else { for k in words.indices { words[k] ^= first[k] } }
            let pass = SceneFrame.Pass(old: flags & 1 != 0, cover: PassCover(rawValue: flags >> 4) ?? .all, wrap: flags & 2 != 0, last: flags & 4 != 0,
                                       uniforms: words.withUnsafeBytes { $0.loadUnaligned(as: ShaderUniforms.self) }, corners: corners)
            if i < warps { result.warps.append(pass) } else { result.comps.append(pass) }
        }
        for _ in 0..<blurs { result.blurs.append(try .init(scale: r.get(), bias: r.get(), edge: r.get())) }
        result.vectors = try r.batch()
        result.geometry = try r.batch()
        for _ in 0..<titles {
            let feedback = try r.get(UInt8.self) == 1, opacity = try r.get(Float.self)
            result.titles.append(.init(points: try r.columns(TitleMesh.positions.count, .zero), opacity: opacity, feedback: feedback))
        }
        return result
    }
}
