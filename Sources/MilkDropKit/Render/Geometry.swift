#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif
#if !os(WASI)
import Dispatch
#endif
#if canImport(Metal)
import Metal
typealias GeometryPrimitive = MTLPrimitiveType
#else
/// `fan`: triangles whose corners are indices.
enum GeometryPrimitive: Int32 { case point, line, lineStrip, triangle, fan }
#endif

extension GeometryPrimitive {
    var isIndexed: Bool {
        #if canImport(Metal)
        false
        #else
        self == .fan
        #endif
    }
}

/// The 32-bit functions of the original, which is a 32-bit Windows program: there they are the 64-bit ones, rounded.
/// The platforms' own (`powf`…) differ from these and from each other in the last bit, which a large zoom shows.
@inline(__always) func roundedPow(_ x: Float, _ y: Float) -> Float { Float(pow(Double(x), Double(y))) }
@inline(__always) func roundedSin(_ x: Float) -> Float { Float(abs(x) < 1e5 ? sin(Double(x)) : LargeAngle(Double(x)).sine) }
@inline(__always) func roundedCos(_ x: Float) -> Float { Float(abs(x) < 1e5 ? cos(Double(x)) : LargeAngle(Double(x)).cosine) }
@inline(__always) func roundedAtan2(_ y: Float, _ x: Float) -> Float { Float(atan2(Double(y), Double(x))) }

/// MilkDrop packs vertex colors into D3DCOLOR before interpolation. Each
/// channel keeps the low byte, including negative values from EEL. Shapes and custom waves multiply in 64 bits, all
/// other draws in 32, where 7.2 * 255 rounds up to 1836.
func milkDropChannel(_ value: Double) -> Float {
    let scaled = value * 255
    guard scaled >= Double(Int32.min), scaled <= Double(Int32.max) else { return 0 }
    return Float(Int32(scaled) & 255) / 255
}

func milkDropChannel(_ value: Float) -> Float {
    let scaled = value * 255
    guard scaled >= -0x1p31, scaled < 0x1p31 else { return 0 }
    return Float(Int32(scaled) & 255) / 255
}

func milkDropColor(_ r: Float, _ g: Float, _ b: Float, _ a: Float) -> SIMD4<Float> {
    SIMD4(milkDropChannel(r), milkDropChannel(g), milkDropChannel(b), milkDropChannel(a))
}

func milkDropColor(_ r: Double, _ g: Double, _ b: Double, _ a: Double) -> SIMD4<Float> {
    SIMD4(milkDropChannel(r), milkDropChannel(g), milkDropChannel(b), milkDropChannel(a))
}

/// One vertex of the geometry passes: position in GL clip space (y up), uv for textured shapes, color.
struct GeometryVertex {
    var position: SIMD2<Float>
    var uv: SIMD2<Float> = .zero
    var color: SIMD4<Float>

    var isFinite: Bool { position.x.isFinite && position.y.isFinite }
}

/// The vertices and draws of the geometry passes of one frame, in drawing order. Filled on the CPU, then encoded
/// with one vertex buffer.
final class GeometryBatch {
    /// How a draw samples the previous frame: not at all, or as a textured shape with the preset's `wrap`.
    enum Sampling { case none, clamp, wrap }

    struct Draw {
        var primitive: GeometryPrimitive
        /// Vertices, but indices for `fan`.
        var start: Int, count: Int
        var additive: Bool
        var sampling: Sampling
        /// Added to every position, in GL clip units (butterchurn's `thickOffset`).
        var offset: SIMD2<Float>
        var pointSize: Float
    }

    private(set) var vertices: [GeometryVertex] = []
    private(set) var indices: [UInt32] = []
    private(set) var draws: [Draw] = []
    /// Added to every draw. Direct3D 9 puts pixel centers on whole coordinates, half a pixel up and left of the
    /// centers of Metal, GLES and Direct3D 11. MilkDrop corrects its warp mesh for this and leaves its geometry
    /// half a pixel right and down. The feedback accumulates the shift. Its projection has a negative height, so
    /// positive y points down the picture here too.
    private var origin: SIMD2<Float> = .zero
    /// Joins the shapes of a frame with hundreds of them to a few draws, for weak processors: a draw takes the driver longer than its
    /// triangles take the GPU. Outlines become triangles, one pixel high, or wide where the line is steep. They cover the pixels of a line.
    private(set) var joins = false
    /// The uv of vertices without a texture in a joined draw, which can also have others.
    private static let plain = SIMD2<Float>(-1e10, 0)

    /// `pixels`: the frame's size when it needs Direct3D 9's pixel centers.
    func reset(pixels: SIMD2<Float>? = nil) {
        origin = pixels.map { 1 / $0 } ?? .zero
        vertices.removeAll(keepingCapacity: true)
        indices.removeAll(keepingCapacity: true)
        pieces.removeAll()
        draws.removeAll(keepingCapacity: true)
    }

    func append(_ vertex: GeometryVertex) { vertices.append(vertex) }
    func append(contentsOf more: some Collection<GeometryVertex>) { vertices.append(contentsOf: more) }

    /// Triangles from `center` to each pair of neighbors in `ring`.
    func drawFan(_ center: GeometryVertex, _ ring: ArraySlice<GeometryVertex>, additive: Bool, sampling: Sampling) {
        #if canImport(Metal)
        let start = vertices.count
        for k in ring.indices.dropLast() { vertices += [center, ring[k], ring[k + 1]] }
        draw(.triangle, from: start, additive: additive, sampling: sampling)
        #else
        guard center.isFinite, center.color.w > 0 || ring.contains(where: { $0.color.w > 0 }) else { return }
        let first = UInt32(vertices.count), start = indices.count
        vertices.append(center)
        vertices.append(contentsOf: ring)
        if joins, sampling == .none { for i in Int(first)..<vertices.count { vertices[i].uv = Self.plain } }
        for k in 0..<UInt32(ring.count - 1) where vertices[Int(first + k) + 1].isFinite && vertices[Int(first + k) + 2].isFinite {
            indices.append(first)
            indices.append(first + k + 1)
            indices.append(first + k + 2)
        }
        addFans(from: start, additive: additive, sampling: sampling)
        #endif
    }

    #if !canImport(Metal)
    private func addFans(from start: Int, additive: Bool, sampling: Sampling) {
        let count = indices.count - start
        guard count > 0 else { return }
        if joins, let last = draws.last, last.additive == additive, sampling == last.sampling || sampling == .none || last.sampling == .none {
            draws[draws.count - 1].count += count
            if sampling != .none { draws[draws.count - 1].sampling = sampling }
            return
        }
        draws.append(Draw(primitive: .fan, start: start, count: count, additive: additive, sampling: sampling, offset: origin, pointSize: 1))
    }

    /// The outline through `ring`, `thick` as in `draw`, for a batch that joins.
    func drawOutline(_ ring: ArraySlice<GeometryVertex>, color: SIMD4<Float>, additive: Bool, thick: SIMD2<Float>?) {
        let start = indices.count
        for pass in 0..<(thick == nil ? 1 : 4) {
            let offset = thick.map { SIMD2(pass == 1 || pass == 2 ? $0.x : 0, pass > 1 ? $0.y : 0) } ?? .zero
            var before: Bool?
            func add(_ end: SIMD2<Float>, _ side: SIMD2<Float>) {
                vertices.append(GeometryVertex(position: end - side, uv: Self.plain, color: color))
                vertices.append(GeometryVertex(position: end + side, uv: Self.plain, color: color))
            }
            for k in ring.indices.dropLast() {
                let from = ring[k].position + offset, to = ring[k + 1].position + offset, d = to - from
                guard d.x.isFinite, d.y.isFinite else { before = nil; continue }
                let steep = abs(d.y) * origin.x > abs(d.x) * origin.y, side = steep ? SIMD2(origin.x, 0) : SIMD2(0, origin.y)
                // The next line shares the two vertices of its start when it is as steep.
                if before != steep { add(from, side) }
                add(to, side)
                before = steep
                let corner = UInt32(vertices.count) - 4
                indices.append(corner); indices.append(corner + 1); indices.append(corner + 2)
                indices.append(corner + 2); indices.append(corner + 1); indices.append(corner + 3)
            }
        }
        addFans(from: start, additive: additive, sampling: .none)
    }
    #endif

    /// Large parts that come before the vertices here. None with Metal.
    private(set) var pieces: [SceneFrame.Batch] = []
    /// The vertices and draws here.
    var rest: SceneFrame.Batch { SceneFrame.Batch(vertices: vertices, indices: indices, draws: draws) }

    /// Makes it an empty part of `whole`. It keeps its memory: to get megabytes in each frame takes longer than to fill them.
    func reset(partOf whole: GeometryBatch, joins: Bool) {
        reset()
        (origin, self.joins) = (whole.origin, joins)
    }

    func append(_ part: GeometryBatch) {
        #if !canImport(Metal)
        // A copy of many vertices takes longer than one more call of the renderer.
        if part.vertices.count > 1024 {
            if !draws.isEmpty { pieces.append(rest) }
            (vertices, indices, draws) = ([], [], [])
            return pieces.append(part.rest)
        }
        #endif
        let first = vertices.count, firstIndex = indices.count
        vertices.append(contentsOf: part.vertices)
        for index in part.indices { indices.append(index + UInt32(first)) }
        for draw in part.draws {
            draws.append(draw)
            draws[draws.count - 1].start += draw.primitive.isIndexed ? firstIndex : first
        }
    }

    /// Draws the vertices from `start` to the end. `thick`: four passes shifted by 0, (x, 0), (x, y) and (0, y).
    /// The order shows where the color changes along the line.
    func draw(_ primitive: GeometryPrimitive, from start: Int, additive: Bool, sampling: Sampling = .none,
              thick: SIMD2<Float>? = nil, pointSize: Float = 1) {
        // A sum with an infinity or a NaN is not finite, and numbers of the picture do not reach the end of the range.
        let (sum, visible) = vertices.withUnsafeBufferPointer { all in
            var sum = SIMD2<Float>.zero, visible = false
            for i in start..<all.count {
                sum += all[i].position * 0
                visible = visible || all[i].color.w > 0
            }
            return (sum, visible)
        }
        guard sum == .zero else {
            // Presets drop points this way: MilkDrop's Direct3D 9 skips a primitive with an infinite or NaN corner.
            let all = Array(vertices[start...])
            vertices.removeLast(all.count)
            func part(_ kept: some Sequence<GeometryVertex>) {
                let first = vertices.count
                vertices.append(contentsOf: kept)
                draw(primitive, from: first, additive: additive, sampling: sampling, thick: thick, pointSize: pointSize)
            }
            if primitive == .lineStrip {
                for run in all.split(whereSeparator: { !$0.isFinite }) where run.count > 1 { part(run) }
            } else {
                let size = primitive == .triangle ? 3 : primitive == .line ? 2 : 1
                part(stride(from: 0, to: all.count - size + 1, by: size).map { all[$0..<$0 + size] }.filter { $0.allSatisfy(\.isFinite) }.joined())
            }
            return
        }
        let count = vertices.count - start
        guard count > 0 else { return }
        // Both blend modes scale the color by alpha. Quiet audio often leaves the waves invisible, and a software GLES
        // gives the zero-length lines of such a wave a random color.
        guard visible else { return vertices.removeLast(count) }
        func add(_ offset: SIMD2<Float>) {
            draws.append(Draw(primitive: primitive, start: start, count: count, additive: additive, sampling: sampling,
                              offset: origin + offset, pointSize: pointSize))
        }
        add(.zero)
        if let t = thick {
            add(SIMD2(t.x, 0)); add(t); add(SIMD2(0, t.y))
        }
    }
}

#if canImport(Metal)
/// Pipelines of the geometry passes: alpha or additive blending, plain or textured.
final class GeometryPipelines {
    private let device: MTLDevice
    /// Index: additive + 2 × textured.
    private let states: [MTLRenderPipelineState]
    private let clamp: MTLSamplerState, wrap: MTLSamplerState

    init?(device: MTLDevice, library: MTLLibrary) {
        var states: [MTLRenderPipelineState] = []
        for textured in [false, true] {
            for additive in [false, true] {
                let d = MTLRenderPipelineDescriptor()
                d.vertexFunction = library.makeFunction(name: "md_geo_vertex")
                d.fragmentFunction = library.makeFunction(name: textured ? "md_geo_textured" : "md_geo_color")
                let c = d.colorAttachments[0]!
                c.pixelFormat = Targets.format
                c.isBlendingEnabled = true
                c.sourceRGBBlendFactor = .sourceAlpha
                c.sourceAlphaBlendFactor = .zero  // a frame's alpha stays 1, as in MilkDrop
                c.destinationRGBBlendFactor = additive ? .one : .oneMinusSourceAlpha
                c.destinationAlphaBlendFactor = .one
                guard let state = try? device.makeRenderPipelineState(descriptor: d) else { return nil }
                states.append(state)
            }
        }
        func sampler(_ mode: MTLSamplerAddressMode) -> MTLSamplerState? {
            let d = MTLSamplerDescriptor()
            d.minFilter = .linear
            d.magFilter = .linear
            d.mipFilter = .linear
            d.sAddressMode = mode
            d.tAddressMode = mode
            return device.makeSamplerState(descriptor: d)
        }
        guard let clamp = sampler(.clampToEdge), let wrap = sampler(.repeat) else { return nil }
        self.device = device
        self.states = states
        self.clamp = clamp
        self.wrap = wrap
    }

    private struct Params { var offset: SIMD2<Float>; var pointSize: Float }

    /// Encodes the batch into an encoder whose attachment is the frame target; textured shapes sample `prev`.
    func encode(_ batch: GeometryBatch, into encoder: MTLRenderCommandEncoder, arena: FrameArenas, prev: MTLTexture) {
        let vertices = batch.vertices
        guard !batch.draws.isEmpty, let (buffer, offset) = vertices.withUnsafeBytes({ arena.append($0) }) else { return }
        encoder.setVertexBuffer(buffer, offset: offset, index: 0)
        var current = -1
        for d in batch.draws {
            let index = (d.additive ? 1 : 0) + (d.sampling == .none ? 0 : 2)
            if index != current {
                encoder.setRenderPipelineState(states[index])
                current = index
            }
            if d.sampling != .none {
                encoder.setFragmentTexture(prev, index: 0)
                encoder.setFragmentSamplerState(d.sampling == .wrap ? wrap : clamp, index: 0)
            }
            var params = Params(offset: d.offset, pointSize: d.pointSize)
            encoder.setVertexBytes(&params, length: MemoryLayout<Params>.stride, index: 1)
            encoder.drawPrimitives(type: d.primitive, vertexStart: d.start, vertexCount: d.count)
        }
    }

    /// MSL of the passes. Positions come in GL clip space; y is flipped for the GL-row-order target. Colors are
    /// clamped as GL does for an 8-bit target before it blends.
    static let source = """
    struct GeoVertex { float2 position; float2 uv; float4 color; };
    struct GeoParams { float2 offset; float pointSize; };
    struct GeoOut { float4 position [[position]]; float4 color; float2 uv; float size [[point_size]]; };
    struct GeoIn { float4 position [[position]]; float4 color; float2 uv; };

    vertex GeoOut md_geo_vertex(uint id [[vertex_id]], const device GeoVertex* v [[buffer(0)]], constant GeoParams& p [[buffer(1)]]) {
        float2 q = v[id].position + p.offset;
        GeoOut out;
        out.position = float4(q.x, -q.y, 0, 1);
        out.color = v[id].color;
        out.uv = v[id].uv;
        out.size = p.pointSize;
        return out;
    }

    fragment float4 md_geo_color(GeoIn in [[stage_in]]) { return saturate(in.color); }

    fragment float4 md_geo_textured(GeoIn in [[stage_in]], texture2d<float> t [[texture(0)]], sampler s [[sampler(0)]]) {
        return saturate(t.sample(s, in.uv) * in.color);
    }
    """
}

#endif

/// Variables of one custom shape or wave, with MilkDrop's lifetimes: the file values come back every frame,
/// q1…q32 come from the main preset's per-frame code, t1…t8 come back to their values after init, and the element's
/// own variables carry over. Init sees q and t as 0: butterchurn's converter sets every used variable to 0 first.
/// Each element has its own megabuf, as in butterchurn.
final class ElementEquations {
    let scope: EELScope
    private let base: [(slot: Int, value: Double)]
    private let qSlots: [Int], tSlots: [Int], globalSlots: [Int]
    private var tInit: [Double] = [], start: [(slot: Int, value: Double)] = [], again: [(slot: Int, value: Double)] = []
    /// The variables that the code of the frame sets.
    var changed: Set<Int> = []
    /// The variables that `reset` sets.
    var fresh: Set<Int> { Set(base.map(\.slot) + qSlots + tSlots + globalSlots) }

    /// `q`: the main preset's after its init code.
    init(values: [String: Double], initCode: String, globals: EELGlobals, q: [Double] = [], frame: FrameGlobals,
         random: @escaping () -> Double = { .random(in: 0..<1) }) throws {
        let scope = EELScope(memory: EELMemory(budget: globals.budget), globals: globals, random: random)
        self.scope = scope
        base = values.map { (scope.slot($0.key), $0.value) }
        qSlots = PresetEquations.qNames.map(scope.slot)
        tSlots = (1...8).map { scope.slot("t\($0)") }
        globalSlots = frame.elementNamed.map { scope.slot($0.0) }
        let program = scope.compileOrSkip(initCode)
        setBase(frame)
        for (slot, value) in zip(qSlots, q) { scope[slot] = value }
        scope.run(program)
        for (slot, value) in base { scope[slot] = value }
        tInit = tSlots.map { scope[$0] }
    }

    /// Sets the variables a frame starts with; `q`: the main preset's after its per-frame code.
    func beginFrame(q: [Double], frame: FrameGlobals) {
        start.removeAll(keepingCapacity: true)
        start += base
        for (slot, named) in zip(globalSlots, frame.elementNamed) { start.append((slot, named.1)) }
        for (slot, value) in zip(qSlots, q) { start.append((slot, value)) }
        for (slot, value) in zip(tSlots, tInit) { start.append((slot, value)) }
        for (slot, value) in start { scope[slot] = value }
        again = start.filter { changed.contains($0.slot) }
    }

    /// Sets them again in `scope`, this one or a copy, for the next instance of a shape.
    func reset(_ scope: EELScope) {
        for (slot, value) in again { scope[slot] = value }
    }

    private func setBase(_ frame: FrameGlobals) {
        for (slot, value) in base { scope[slot] = value }
        for (slot, value) in zip(globalSlots, frame.elementNamed) { scope[slot] = value.1 }
    }
}

/// The custom shapes and waves of one preset.
final class PresetGeometry {
    let shapes: [CustomShape]
    let waves: [CustomWave]
    private let blurs: Bool
    /// Shapes and waves in drawing order. `chained`: those that must run one after another.
    private let elements: [any GeometryElement], chained: [Bool]
    private var copies: [[EELScope]], items: [Int], batches: [GeometryBatch] = []

    /// `blurs`: a shader of the preset reads a blur texture.
    init(_ preset: Preset, blurs: Bool = false, globals: EELGlobals, q: [Double] = [], frame: FrameGlobals, random: @escaping () -> Double = { .random(in: 0..<1) }) throws {
        // MilkDrop runs the init code of the waves first, and also that of disabled ones, which can use `rand` or
        // write the registers all code shares.
        self.blurs = blurs
        waves = try preset.waves.compactMap { wave in
            guard wave.isEnabled || !wave.initCode.isEmpty else { return nil }
            let made = try CustomWave(wave, globals: globals, q: q, frame: frame, random: random)
            return wave.isEnabled ? made : nil
        }
        shapes = try preset.shapes.compactMap { shape in
            guard shape.isEnabled || !shape.initCode.isEmpty else { return nil }
            let made = try CustomShape(shape, globals: globals, q: q, frame: frame, random: random)
            return shape.isEnabled ? made : nil
        }
        let elements: [any GeometryElement] = shapes + waves
        self.elements = elements
        let writes = elements.map { $0.programs.contains(where: \.writesShared) }, someWrite = writes.contains(true)
        chained = zip(elements, writes).map { element, writes in writes || someWrite && element.programs.contains(where: \.readsShared) }
        copies = elements.map { _ in [] }
        items = elements.map { _ in 0 }
    }

    /// MilkDrop sets no address mode for textured shapes and for the composite without a shader. They get that of the
    /// pass before: blur, else warp.
    func wraps(_ preset: Preset, _ values: [String: Double]) -> Bool { !blurs && preset.wrapsWarp(values) }

    /// Adds this frame's shapes, then waves. `eq`: this preset's equations after per-frame code.
    /// `alpha`: the preset's share, 1 when not blending.
    /// `joins`: see `GeometryBatch`.
    func add(to batch: GeometryBatch, eq: PresetEquations, frame: FrameGlobals, audio: AudioLevels, alpha: Double, joins: Bool = false) {
        let now = ElementFrame(q: eq.q, wrap: wraps(eq.preset, eq.values), waveScale: eq.preset.values["wave_scale"] ?? 1, frame: frame,
                               audio: audio, alpha: alpha)
        // By the counts of the last frame. Small work takes less time than to wake the threads.
        let work = zip(elements, items).map { $0.cost * $1 }, total = work.reduce(0, +)
        let joins = joins && items[..<shapes.count].reduce(0, +) > 64
        guard total >= 4000 else {
            for (e, element) in elements.enumerated() { items[e] = element.add(to: batch, now) }
            return
        }
        /// `band`: a part of the items of one element. Without it all of these elements, one after another.
        struct Job { var elements: [Int], band: Range<Int>?, scope: EELScope }
        var jobs: [Job] = []
        for (e, element) in elements.enumerated() where !chained[e] {
            let parts = min(8, work[e] * 8 / total)
            guard element.isIndependent, parts > 1 else {
                jobs.append(Job(elements: [e], band: nil, scope: element.scope))
                continue
            }
            let count = element.begin(now)
            items[e] = count
            while copies[e].count < parts { copies[e].append(element.scope.copy()) }
            let snapshot = element.scope.snapshot()
            for part in 0..<parts {
                copies[e][part].restore(snapshot)
                jobs.append(Job(elements: [e], band: count * part / parts ..< count * (part + 1) / parts, scope: copies[e][part]))
            }
        }
        let chain = elements.indices.filter { chained[$0] }
        if let first = chain.first { jobs.append(Job(elements: chain, band: nil, scope: elements[first].scope)) }
        // Each job has its own elements or its own copy of their variables, and its own batches.
        nonisolated(unsafe) let list = jobs, all = elements, given = now
        var used = 0
        nonisolated(unsafe) let out = jobs.map { job in
            job.elements.map { _ in
                if used == batches.count { batches.append(GeometryBatch()) }
                used += 1
                batches[used - 1].reset(partOf: batch, joins: joins && job.elements.allSatisfy { $0 < shapes.count })
                return batches[used - 1]
            }
        }
        nonisolated(unsafe) let counts = UnsafeMutableBufferPointer<Int>.allocate(capacity: elements.count)
        counts.initialize(repeating: -1)
        defer { counts.deallocate() }
        DispatchQueue.concurrentPerform(iterations: list.count) { j in
            let job = list[j]
            if let band = job.band { return all[job.elements[0]].run(band, job.scope, given, to: out[j][0]) }
            for (k, e) in job.elements.enumerated() { counts[e] = all[e].add(to: out[j][k], given) }
        }
        for (e, element) in elements.enumerated() {
            for (j, job) in jobs.enumerated() {
                if let k = job.elements.firstIndex(of: e) { batch.append(out[j][k]) }
            }
            if counts[e] < 0 { element.end(now, to: batch) } else { items[e] = counts[e] }
        }
    }
}

/// What a custom shape or wave needs of the frame. `wrap`: for textured shapes; `alpha`: the preset's share.
struct ElementFrame {
    var q: [Double], wrap = false, waveScale = 1.0, frame: FrameGlobals, audio: AudioLevels? = nil, alpha: Double
}

/// A custom shape or wave, in steps that several threads can share: `begin` gives the count of its instances or points, `run`
/// computes some of them, with the variables in `scope`, and `end` draws what needs all of them.
protocol GeometryElement: AnyObject {
    /// All code that it runs in a frame.
    var programs: [EELProgram] { get }
    var scope: EELScope { get }
    /// Its items may run on copies of `scope` (`EELProgram.isIndependent`).
    var isIndependent: Bool { get }
    /// About how many instructions an item needs.
    var cost: Int { get }
    func begin(_ now: ElementFrame) -> Int
    func run(_ items: Range<Int>, _ scope: EELScope, _ now: ElementFrame, to batch: GeometryBatch)
    func end(_ now: ElementFrame, to batch: GeometryBatch)
}

extension GeometryElement {
    /// All of it. Gives the count.
    @discardableResult func add(to batch: GeometryBatch, _ now: ElementFrame) -> Int {
        let count = begin(now)
        run(0..<count, scope, now, to: batch)
        end(now, to: batch)
        return count
    }
}

/// The geometry of a frame, in MilkDrop's order. Motion vectors go on the last frame, so the warp pass moves (or
/// drops) them. Drawn on the new frame after the warp pass: the new preset's shapes and waves, the old preset's, the
/// basic wave, darken center, outer and inner border.
final class FrameGeometry {
    typealias Part = (geometry: PresetGeometry, equations: PresetEquations)
    let batch = GeometryBatch()
    let vectors = GeometryBatch()
    /// For weak processors, see `GeometryBatch`.
    var joins = false
    private let basicWave = BasicWave()

    /// `current`: the new preset; `previous`: the old one while blending, with `blendProgress` (0…1) the new one's
    /// linear share. `mixed`: butterchurn's `mixFrameEquations` of the two (or `current.equations.values`).
    func build(current: Part, previous: Part?, blendProgress: Double, mixed: [String: Double],
               frame: FrameGlobals, audio: AudioLevels) {
        batch.reset(pixels: SIMD2(Float(frame.pixels.x), Float(frame.pixels.y)))
        current.geometry.add(to: batch, eq: current.equations, frame: frame, audio: audio, alpha: previous == nil ? 1 : blendProgress, joins: joins)
        if let previous {
            previous.geometry.add(to: batch, eq: previous.equations, frame: frame, audio: audio, alpha: 1 - blendProgress, joins: joins)
        }
        basicWave.add(to: batch, values: mixed, blendProgress: previous == nil ? nil : blendProgress, frame: frame, audio: audio)
        Borders.add(to: batch, values: mixed, frame: frame)
    }

    /// `mesh`: still the last frame's, as in MilkDrop, which draws the vectors before it moves the mesh.
    func buildVectors(mixed: [String: Double], frame: FrameGlobals, mesh: WarpMesh) {
        vectors.reset(pixels: SIMD2(Float(frame.pixels.x), Float(frame.pixels.y)))
        MotionVectors.add(to: vectors, values: mixed, mesh: mesh, frame: frame)
    }
}

extension Double {
    /// MilkDrop's `(int)`, which cuts the fraction, or nil when not finite.
    var truncatedInt: Int? { isFinite ? Int(Swift.min(Swift.max(self, -1e9), 1e9)) : nil }

    /// Butterchurn's `Math.clamp`.
    func clamped(_ lo: Double, _ hi: Double) -> Double { Swift.min(hi, Swift.max(lo, self)) }
}
