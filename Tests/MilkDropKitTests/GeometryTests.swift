import Foundation
#if canImport(Metal)
import Metal
#endif
@testable import MilkDropKit
import Testing

@Suite struct GeometryTests {
    private let frame = FrameGlobals(time: 1, frame: 2, aspect: SIMD2(0.625, 1), pixels: SIMD2(320, 200))

    private func setup(_ text: String) throws -> (PresetEquations, PresetGeometry) {
        let preset = PresetFile.parse("[preset00]\n" + text, name: "T")
        let globals = EELGlobals()
        let eq = try PresetEquations(preset, globals: globals, frame: frame)
        eq.runFrame(frame)
        return (eq, try PresetGeometry(preset, globals: globals, frame: frame))
    }

    private func audio() -> AudioLevels {
        let audio = AudioLevels()
        let samples = (0..<1024).map { Float(sin(Double($0) * 0.05) * 0.5) }
        audio.update(left: samples, right: samples.map { -$0 }, sampleRate: 44100, fps: 60, frame: 1)
        return audio
    }

    @Test func shapeLifetimes() throws {
        let (eq, geometry) = try setup("""
        per_frame_1=q2 = 3;
        shapecode_0_enabled=1
        shapecode_0_sides=4
        shapecode_0_num_inst=3
        shapecode_0_x=0.5
        shape_0_init1=t1 = 2; mine = 10;
        shape_0_per_frame1=x = x + instance * 0.1; t1 = t1 + 1; mine = mine + 1; seen = q2;
        """)
        let shape = try #require(geometry.shapes.first)
        let batch = GeometryBatch()
        for round in 1...2 {
            batch.reset()
            shape.add(to: batch, q: eq.q, wrap: true, frame: frame, alpha: 1)
            #expect(shape.eq.scope["t1"] == 3)  // back to 2 for each instance
            #expect(shape.eq.scope["mine"] == Double(10 + 3 * round))
            #expect(shape.eq.scope["seen"] == 3)
            #expect(abs(shape.eq.scope["x"] - 0.7) < 1e-7)  // file value again each instance
        }
        // Instance n is centered at 2 × (0.5 + 0.1 n) − 1; fans of 4 triangles, 12 corners.
        let fans = batch.draws.filter { $0.primitive != .lineStrip }
        let centers = fans.map { Self.corners(batch.rest, $0)[0].position.x }
        #expect(centers.count == 3)
        for (n, x) in centers.enumerated() { #expect(abs(x - 0.2 * Float(n)) < 1e-5) }
        #expect(fans.allSatisfy { $0.count == 12 })
        #expect(batch.draws.count == 6)  // and a border line each (border_a 0.1)
    }

    /// The vertices of a draw in their order, with those that its indices repeat.
    private static func corners(_ batch: SceneFrame.Batch, _ draw: GeometryBatch.Draw) -> [GeometryVertex] {
        let range = draw.start ..< draw.start + draw.count
        return draw.primitive.isIndexed ? batch.indices[range].map { batch.vertices[Int($0)] } : Array(batch.vertices[range])
    }

    private static func bits(_ parts: [SceneFrame.Batch]) -> [[UInt32]] {
        parts.flatMap { part in
            part.draws.map { draw in
                [UInt32(draw.primitive.rawValue), draw.additive ? 1 : 0] + corners(part, draw).flatMap { v in
                    [v.position.x, v.position.y, v.uv.x, v.uv.y, v.color.x, v.color.y, v.color.z, v.color.w].map(\.bitPattern)
                }
            }
        }
    }

    private static let crowd = """
    shapecode_0_enabled=1
    shapecode_0_sides=12
    shapecode_0_num_inst=600
    shapecode_0_thickOutline=1
    shape_0_per_frame1=x = 0.5 + 0.4*sin(instance*7 + time); y = 0.5 + 0.4*cos(instance*3); rad = 0.02 + 0.01*sin(instance);
    shape_0_per_frame2=r = sin(instance)*0.5 + 0.5; g = cos(instance)*0.5 + 0.5; border_a = 0.5; ang = instance*0.3 + sin(time)*cos(instance);
    shapecode_1_enabled=1
    shapecode_1_sides=5
    shapecode_1_num_inst=300
    shapecode_1_textured=1
    shape_1_per_frame1=n = n + 1; x = 0.5 + 0.3*sin(n); y = 0.5 + 0.3*cos(n*0.7); rad = 0.05;
    wavecode_0_enabled=1
    wavecode_0_samples=512
    wave_0_per_point1=t = sin(sample*40 + time); x = sample; y = 0.5 + value1*0.2 + t*0.1; r = t; g = cos(sample*9); b = sample;
    """

    /// What several threads compute, in parts, is what one thread computes, in the same order.
    @Test func threadsDrawTheSame() throws {
        let (eq, geometry) = try setup(Self.crowd), (_, serial) = try setup(Self.crowd)
        let levels = audio()
        for round in 0..<4 {
            let threads = GeometryBatch(), one = GeometryBatch()
            geometry.add(to: threads, eq: eq, frame: frame, audio: levels, alpha: 1)
            for shape in serial.shapes { shape.add(to: one, q: eq.q, wrap: true, frame: frame, alpha: 1) }
            for wave in serial.waves { wave.add(to: one, q: eq.q, waveScale: 1, frame: frame, audio: levels, alpha: 1) }
            #if !canImport(Metal)
            #expect(threads.pieces.isEmpty == (round == 0))  // the first frame does not know the counts
            #endif
            #expect(Self.bits(threads.pieces + [threads.rest]) == Self.bits([one.rest]))
            let whole = SceneFrame.Batch(threads.pieces + [threads.rest])
            #expect(Self.bits([whole]) == Self.bits([one.rest]))
        }
    }

    #if !canImport(Metal)
    /// `GeometryBatch.joins`: few draws, the same triangles of the shapes, and outlines as triangles.
    @Test func weakProcessorsGetFewDraws() throws {
        let (eq, geometry) = try setup(Self.crowd), (_, plain) = try setup(Self.crowd)
        let levels = audio(), joined = GeometryBatch(), other = GeometryBatch()
        let half = SIMD2<Float>(1 / 320, 1 / 200)
        for _ in 0..<2 {
            joined.reset(pixels: SIMD2(320, 200))
            other.reset(pixels: SIMD2(320, 200))
            geometry.add(to: joined, eq: eq, frame: frame, audio: levels, alpha: 1, joins: true)
            plain.add(to: other, eq: eq, frame: frame, audio: levels, alpha: 1)
        }
        let all = joined.pieces + [joined.rest], before = other.pieces + [other.rest]
        #expect(before.reduce(0) { $0 + $1.draws.count } > 3000)
        #expect(all.reduce(0) { $0 + $1.draws.count } < 20)
        for part in all { #expect(part.indices.allSatisfy { $0 < part.vertices.count }) }
        // 600 shapes of 12 sides with four outlines each, then 300 of 5 sides, without counting the waves.
        let count = all.reduce(0) { $0 + $1.draws.filter { $0.primitive == .fan }.reduce(0) { $0 + $1.count } } / 3
        #expect(count == 600 * (12 + 4 * 12 * 2) + 300 * (5 + 5 * 2))
        // The first outline has half a pixel on both sides of the ring, across its lines.
        let first = Self.corners(all[0], all[0].draws[0]), old = before[0].draws.first { $0.primitive == .lineStrip }!
        let ring = Self.corners(before[0], old)
        for k in 0..<12 {
            let corner = first[36 + k * 6 ..< 42 + k * 6].map(\.position), middle = (corner[0] + corner[1]) / 2, side = (corner[1] - corner[0]) / 2
            #expect(abs(middle.x - ring[k].position.x) < 1e-6 && abs(middle.y - ring[k].position.y) < 1e-6)
            #expect(side == SIMD2(half.x, 0) || side == SIMD2(0, half.y) || abs(side.x + side.y - (side.x > side.y ? half.x : half.y)) < 1e-6)
        }
        #expect(first[..<36].allSatisfy { $0.uv.x == -1e10 })
    }

    /// Direct3D 9 leaves out a triangle with an infinite corner, but not its neighbors.
    @Test func fansLeaveOutBrokenTriangles() {
        let batch = GeometryBatch(), color = SIMD4<Float>(repeating: 1)
        var ring = (0...6).map { GeometryVertex(position: SIMD2(cosf(Float($0)), sinf(Float($0))), color: color) }
        ring[2].position.x = .infinity
        let center = GeometryVertex(position: .zero, color: color)
        batch.drawFan(center, ring[...], additive: false, sampling: .none)
        #expect(batch.draws.map(\.count) == [12])
        #expect(Self.corners(batch.rest, batch.draws[0]).allSatisfy { $0.isFinite })
        batch.reset()
        batch.drawFan(GeometryVertex(position: SIMD2(.nan, 0), color: color), ring[...], additive: false, sampling: .none)
        for i in ring.indices { ring[i].color.w = 0 }
        batch.drawFan(GeometryVertex(position: .zero, color: .zero), ring[...], additive: false, sampling: .none)
        #expect(batch.draws.isEmpty)
    }
    #endif

    @Test func waveLifetimes() throws {
        let (eq, geometry) = try setup("""
        wavecode_0_enabled=1
        wavecode_0_samples=4
        wavecode_0_sep=2
        wavecode_0_r=0.25
        wave_0_init1=t3 = 7; acc = 100;
        wave_0_per_frame1=t3 = t3 + 1; r = r + 0.5; frames = frames + 1; q2 = 9; megabuf(0)=70;
        wave_0_per_point1=acc = acc + 1; x = sample; seen = t3 + q2 + megabuf(0); megabuf(0) += 1;
        """)
        let wave = try #require(geometry.waves.first)
        let batch = GeometryBatch(), levels = audio()
        for round in 1...2 {
            batch.reset()
            wave.add(to: batch, q: eq.q, waveScale: 1, frame: frame, audio: levels, alpha: 0.5)
            #expect(wave.eq.scope["t3"] == 8)
            #expect(wave.eq.scope["r"] == 0.75)
            #expect(wave.eq.scope["frames"] == Double(round))
            #expect(wave.eq.scope["acc"] == 100)
            #expect(wave.pointScope["acc"] == Double(4 * round))
            #expect(wave.pointScope["seen"] == Double(17 + 4 * round - 1))
        }
        #expect(batch.draws.count == 1 && batch.draws[0].primitive == .lineStrip && batch.draws[0].count == 7)
        let first = batch.vertices[0], last = batch.vertices[6]
        #expect(abs(first.position.x + 1 / 0.625) < 1e-5 && abs(last.position.x - 1 / 0.625) < 1e-5)
        #expect(first.color.w == 127.0 / 255 && first.color.x == 191.0 / 255)
    }

    @Test func borderUsesPackedVertexColor() {
        let batch = GeometryBatch()
        Borders.add(to: batch, values: ["ob_size": 0.1, "ob_r": -0.5, "ob_g": 1.5, "ob_b": 1, "ob_a": 0.5], frame: frame)
        #expect(batch.vertices.first?.color == SIMD4<Float>(129, 126, 255, 127) / 255)
        #expect(milkDropColor(Double.nan, .infinity, -.infinity, 1e80) == .zero && milkDropColor(Float.nan, .infinity, -.infinity, 1e30) == .zero)
        #expect(milkDropChannel(8.0 as Double) == 248.0 / 255 && milkDropChannel(8.0 as Float) == 248.0 / 255)
        // 7.1999998 * 255, from 72 * 0.1 of EEL, is just below 1836: only 32 bits round it up.
        let almost = 0x1.ccccccp2
        #expect(milkDropChannel(almost) == 43.0 / 255 && milkDropChannel(Float(almost)) == 44.0 / 255)
    }

    @Test func compositeWithoutShaderKeepsItsPasses() {
        let hue = [Float](repeating: 1, count: 12), gray = { (c: [SIMD4<Float>], i: Int) in c[i * 4].x * 255 }
        let plain = SceneSimulation.fixedPasses(hue, ["gamma": 2.5, "echo_alpha": 0])
        #expect(plain.repeats == 2 && plain.colors.count == 8 && gray(plain.colors, 0) == 255 && gray(plain.colors, 1) == 127)
        // With echo each layer has one pass of its own and then those of gamma.
        let echo = SceneSimulation.fixedPasses(hue, ["gamma": 2.5, "echo_alpha": 0.5])
        #expect(echo.repeats == 2 && echo.colors.count == 16)
        #expect((0..<4).map { gray(echo.colors, $0) } == [127, 63, 127, 63])
        #expect(SceneSimulation.fixedPasses(hue, ["gamma": 0, "echo_alpha": 0.5]).repeats == 1)
        // The alpha tells the shader to skip a black pass.
        #expect(plain.colors.allSatisfy { $0.w == 1 })
        #expect(SceneSimulation.fixedPasses(hue, ["gamma": 1, "echo_alpha": 0.5]).colors.map(\.w) == [1, 0, 1, 0].flatMap { [Float](repeating: $0, count: 4) })
        for gamma in [Double.nan, .infinity, -.infinity, -5, 1e300] {
            for alpha in [0, 0.5, .nan, .infinity] { _ = SceneSimulation.fixedPasses(hue, ["gamma": gamma, "echo_alpha": alpha]) }
        }
    }

    @Test func bordersPastTheCenterOverlap() {
        let batch = GeometryBatch()
        Borders.add(to: batch, values: ["ob_size": 1.5, "ob_a": 0.5, "ib_size": 0, "ib_a": 0.5], frame: frame)
        // One draw of four trapezoids: from the edge (1) to 0.5 beyond the center.
        #expect(batch.draws.count == 1 && batch.vertices.count == 24)
        #expect(batch.vertices[0].position == SIMD2(-0.5, -0.5) && batch.vertices[1].position == SIMD2(1, 1))
    }

    /// After its own warp shader MilkDrop always repeats textures, even if the shader reads the frame clamped.
    @Test func texturedShapesRepeatAfterAShader() throws {
        func wraps(_ text: String, blurs: Bool = false) throws -> Bool {
            let preset = PresetFile.parse(text, name: "T")
            return try PresetGeometry(preset, blurs: blurs, globals: EELGlobals(), frame: frame).wraps(preset, preset.values)
        }
        let shader = "MILKDROP_PRESET_VERSION=201\nPSVERSION=2\nPSVERSION_WARP=2\n[preset00]\nbTexWrap=0\nwarp_1=`shader_body { ret = tex2D(sampler_fc_main, uv); }\n"
        #expect(try wraps(shader))
        #expect(try !wraps(shader, blurs: true))
        #expect(try !wraps("[preset00]\nbTexWrap=0\n"))
        #expect(try wraps("[preset00]\nbTexWrap=1\n"))
    }

    /// Shaders subtract the two coordinates, so both have the original's last bit.
    @Test func stillMeshKeepsItsCoordinates() throws {
        var mesh = WarpMesh(size: SIMD2(48, 36))
        let eq = try PresetEquations(PresetFile.parse("[preset00]\nzoom=1\nwarp=0", name: "T"), globals: EELGlobals(), frame: frame)
        mesh.update(eq, time: 0, aspect: SIMD2(1, 0.75))
        let v = mesh.vertices(alpha: false, pixels: SIMD2(256, 192), aspect: SIMD2(1, 0.75)), n = WarpMesh.floatsPerVertex
        for i in stride(from: 0, to: v.count, by: n) { #expect(abs(v[i + 2] - v[i + 4]) < 2e-7 && abs(v[i + 3] - v[i + 5]) < 2e-7) }
    }

    /// A zoom of 0 gives no coordinates. They are NaN, also on the edges of the mesh, and motion vectors get their
    /// shortest length there.
    @Test func meshWithoutCoordinatesIsNaN() throws {
        var mesh = WarpMesh(size: SIMD2(8, 6))
        let eq = try PresetEquations(PresetFile.parse("[preset00]\nzoom=0\nwarp=0", name: "T"), globals: EELGlobals(), frame: frame)
        mesh.update(eq, time: 0, aspect: frame.aspect)
        #expect(mesh.uvs.allSatisfy { $0.x.isNaN && $0.y.isNaN })
        let v = mesh.vertices(alpha: false, pixels: SIMD2(320, 200), aspect: SIMD2(1, 1)), n = WarpMesh.floatsPerVertex
        for i in stride(from: 0, to: v.count, by: n) { #expect(v[i].isFinite && v[i + 1].isFinite && v[i + 2].isNaN && v[i + 3].isNaN) }
        let batch = GeometryBatch()
        var values = PresetKeys.preset
        values["mv_a"] = 1
        MotionVectors.add(to: batch, values: values, mesh: mesh, frame: frame)
        #expect(batch.vertices.count == 2 * 11 * 8)
        for i in stride(from: 0, to: batch.vertices.count, by: 2) {
            let line = batch.vertices[i + 1].position - batch.vertices[i].position
            #expect(abs(abs(line.x) - 2.0 / 320) < 1e-5 && abs(abs(line.y) - 2.0 / 320) < 1e-5)
        }
    }

    @Test func motionVectorsKnowInfinityFromAMissingPlace() throws {
        // The original keeps a length above a pixel, also an infinite one, and the GPU draws no line to infinity. A missing
        // one is a pixel right and up.
        func ends(_ preset: String) throws -> [SIMD2<Float>] {
            var mesh = WarpMesh(size: SIMD2(8, 6))
            let eq = try PresetEquations(PresetFile.parse("[preset00]\nwarp=0\n" + preset, name: "T"), globals: EELGlobals(), frame: frame)
            mesh.update(eq, time: 0, aspect: frame.aspect)
            // The triangles get no place for both.
            #expect(mesh.vertices(alpha: false, pixels: SIMD2(320, 200), aspect: SIMD2(1, 1))[2].isNaN)
            let batch = GeometryBatch()
            var values = PresetKeys.preset
            values["mv_a"] = 1
            MotionVectors.add(to: batch, values: values, mesh: mesh, frame: frame)
            return stride(from: 0, to: batch.vertices.count, by: 2).map { batch.vertices[$0 + 1].position - batch.vertices[$0].position }
        }
        // Without a rotation infinity meets a sine of 0 and is lost.
        let missing = try ends("sx=0\nrot=0"), infinite = try ends("sx=0\nrot=0.1")
        #expect(missing.count == 11 * 8 && infinite.count < missing.count)
        #expect(missing.allSatisfy { abs(abs($0.x) - 2.0 / 320) < 1e-5 && abs(abs($0.y) - 2.0 / 320) < 1e-5 })
    }

    /// The channels shifted by 256 samples: the right one goes on into the left spectrum, as in the original's memory.
    @Test func shiftedWaveReadsTheSpectrum() throws {
        let (eq, geometry) = try setup("""
        wavecode_0_enabled=1
        wavecode_0_samples=512
        wavecode_0_sep=256
        wavecode_0_smoothing=0
        wave_0_per_point1=first = if(equal(n, 0), value2, first); last = value2; n = n + 1;
        """)
        let wave = try #require(geometry.waves.first), levels = audio()
        wave.add(to: GeometryBatch(), q: eq.q, waveScale: 1, frame: frame, audio: levels, alpha: 1)
        let start = (AudioLevels.alignedWaveCount - 512) / 2 + 128, past = start + 511 - levels.alignedWaveRight.count
        #expect(past > 0)
        #expect(abs(wave.pointScope["last"] - Double(levels.waveSpectrum.left[past] * 0.004)) < 1e-6)
        #expect(abs(wave.pointScope["first"] - Double(levels.alignedWaveRight[start] * 0.004)) < 1e-6)
    }

    /// The angle jumps from π to -π left of the center: each half of the picture has its own end of it.
    @Test func halvesOfTheMeshHaveTheirOwnAngle() {
        let mesh = WarpMesh(size: SIMD2(4, 4)), n = WarpMesh.floatsPerVertex
        let v = mesh.vertices(alpha: false, pixels: SIMD2(64, 64), aspect: SIMD2(1, 1)), indices = WarpMesh.indices(mesh.size)
        // Then, where a GPU may leave the edge empty, a strip along the left and the top edge.
        let cells = 4 * 4 * 6, strip = WarpMesh.hasStrip ? 4 + 4 + 1 : 0
        #expect(indices.count == cells + strip * 6 && indices[..<cells].max() == 6 * 5 - 1)
        #expect(v.count == (6 * 5 + (WarpMesh.hasStrip ? 6 + 5 + 1 : 0)) * n && indices.allSatisfy { Int($0) < v.count / n })
        for t in stride(from: 0, to: cells, by: 3) {
            let corners = indices[t..<t + 3].map { Int($0) * n }
            let below = corners.contains { v[$0 + 5] > 0.6 }
            for o in corners where v[o] < -0.1 && abs(v[o + 5] - 0.5) < 0.1 { #expect(v[o + 7] == (below ? -3.14159265 : 3.14159265)) }
        }
    }

    /// The cells keep the vertices of Direct3D, half a pixel right and down, which GLES and Direct3D add when they draw.
    /// Only the strip reaches 1/8 pixel over the edge.
    @Test func cellsAtTheEdgeKeepTheirVertices() {
        let mesh = WarpMesh(size: SIMD2(4, 4)), n = WarpMesh.floatsPerVertex
        let v = mesh.vertices(alpha: false, pixels: SIMD2(64, 64), aspect: SIMD2(1, 1))
        guard WarpMesh.hasStrip else { return }
        #if canImport(Metal)
        let half: Float = 1 / 64
        #else
        let half: Float = 0
        #endif
        #expect((0..<6 * 5).map { v[$0 * n] }.min() == -1 + half && (0..<6 * 5).map { v[$0 * n + 1] }.max() == 1 - half)
        let strip = 6 * 5..<v.count / n
        #expect(strip.map { v[$0 * n] }.min() == -1 + half - 0.25 / 64 && strip.map { v[$0 * n + 1] }.max() == 1 - half + 0.25 / 64)
    }

    /// The levels of the noise as the driver made them for the original: 4 pixels with these sums.
    @Test func noiseLevelsRoundLikeTheDriver() {
        for (sum, mean) in [(61, 15), (62, 16), (63, 16), (66, 16), (126, 32), (446, 112), (450, 112), (510, 127), (574, 143), (1020, 255)] {
            let parts = (0..<4).map { UInt8((sum + $0) / 4) }
            #expect(Noise.halved(parts.flatMap { [UInt8](repeating: $0, count: 4) }, size: 2) == [UInt8](repeating: UInt8(mean), count: 4))
        }
    }

    @Test func thickLinesDrawTheirCopiesInMilkDropsOrder() {
        let batch = GeometryBatch(), color = SIMD4<Float>(1, 1, 1, 1)
        batch.append(GeometryVertex(position: .zero, color: color))
        batch.append(GeometryVertex(position: SIMD2(0.5, 0.5), color: color))
        batch.draw(.lineStrip, from: 0, additive: false, thick: SIMD2(0.25, 0.125))
        #expect(batch.draws.map(\.offset) == [.zero, SIMD2(0.25, 0), SIMD2(0.25, 0.125), SIMD2(0, 0.125)])
    }

    @Test func pointsWithoutAPositionAreLeftOut() {
        func batch(_ primitive: GeometryPrimitive, _ xs: [Float]) -> GeometryBatch {
            let batch = GeometryBatch()
            for x in xs { batch.append(GeometryVertex(position: SIMD2(x, 0), color: .one)) }
            batch.draw(primitive, from: 0, additive: false)
            return batch
        }
        let xs: [Float] = [1, 2, .nan, 4, .infinity, 6, 7, 8]
        #expect(batch(.point, xs).vertices.map(\.position.x) == [1, 2, 4, 6, 7, 8])
        #expect(batch(.lineStrip, xs).draws.map(\.count) == [2, 3])
        #expect(batch(.line, xs).vertices.map(\.position.x) == [1, 2, 7, 8])
        #expect(batch(.triangle, xs + [9]).vertices.map(\.position.x) == [7, 8, 9])
        #expect(batch(.point, [.nan]).draws.isEmpty)
    }

    @Test func thickShapeOutlineUsesFourPixelOffsets() throws {
        let (eq, geometry) = try setup("""
        shapecode_0_enabled=1
        shapecode_0_thickOutline=1
        shapecode_0_border_a=1
        """)
        let batch = GeometryBatch()
        let shape = try #require(geometry.shapes.first)
        shape.add(to: batch, q: eq.q, wrap: true, frame: frame, alpha: 1)
        let outlines = batch.draws.filter { $0.primitive == .lineStrip }
        #expect(Set(outlines.map(\.offset)).count == 4)
    }

    @Test func basicWaveModesAndBlends() {
        let wave = BasicWave(), batch = GeometryBatch(), levels = audio()
        for mode in 0..<8 {
            for old in 0..<8 {
                batch.reset()
                var values = PresetKeys.preset
                values["wave_mode"] = Double(mode)
                values["old_wave_mode"] = Double(old)
                wave.add(to: batch, values: values, blendProgress: 0.5, frame: frame, audio: levels)
                // The break between the two lines of mode 7 stays while its shape changes to another.
                #expect(batch.draws.count == (mode == 7 || old == 7 ? 2 : 1))
                #expect(batch.vertices.allSatisfy { $0.position.x.isFinite && $0.position.y.isFinite })
            }
        }
    }

    @Test func basicWaveCutsTheModeLikeC() {
        let wave = BasicWave(), levels = audio()
        func batch(_ mode: Double, progress: Double? = nil) -> [GeometryVertex] {
            let batch = GeometryBatch(), values = PresetKeys.preset.merging(["wave_mode": mode, "old_wave_mode": 0]) { $1 }
            wave.add(to: batch, values: values, blendProgress: progress, frame: frame, audio: levels)
            return batch.vertices
        }
        func same(_ a: [GeometryVertex], _ b: [GeometryVertex]) -> Bool { a.count == b.count && zip(a, b).allSatisfy { $0.position == $1.position } }
        #expect(same(batch(-0.36), batch(0)) && same(batch(8.9), batch(0)) && !same(batch(1), batch(0)))
        // No mode is negative: all points are in the center.
        #expect(batch(-1).count == 959 && batch(-1).allSatisfy { $0.position == .zero })
        // The circle is closed only without a blend.
        let circle = batch(0), open = batch(0, progress: 0.5)
        #expect(circle.count == 481 && circle.first?.position == circle.last?.position && open.count == 479)
    }

    /// MilkDrop draws fat lines and dots from 512 pixels on, and dims modes 2, 3 and 5 for four widths only.
    @Test func basicWaveFollowsTheCanvasSize() {
        let wave = BasicWave(), levels = audio()
        func batch(_ width: Int, _ changes: [String: Double]) -> GeometryBatch {
            let batch = GeometryBatch(), values = PresetKeys.preset.merging(changes) { $1 }
            var frame = frame
            frame.pixels = SIMD2(width, width * 3 / 4)
            wave.add(to: batch, values: values, blendProgress: nil, frame: frame, audio: levels)
            return batch
        }
        for key in ["wave_thick", "wave_usedots"] {
            #expect(batch(511, [key: 1]).draws.count == 1 && batch(512, [key: 1]).draws.count == 4)
        }
        for (width, alpha) in [(256, 0.07), (300, 1), (512, 0.09), (1024, 0.11), (1920, 1), (2048, 0.13), (3840, 1)] {
            #expect(batch(width, ["wave_mode": 5, "wave_a": 1]).vertices.first?.color.w == milkDropChannel(alpha))
        }
        // Mode 3 ignores the preset's alpha at these widths.
        let faint = batch(256, ["wave_mode": 3, "wave_a": 0]).vertices.first?.color.w
        #expect(faint == milkDropChannel(0.075 * 1.3))
        #expect(faint == batch(256, ["wave_mode": 3, "wave_a": 4]).vertices.first?.color.w)
        #expect(batch(1920, ["wave_mode": 3, "wave_a": 0.5]).vertices.first?.color.w == milkDropChannel(0.65))
    }

    @Test func bordersAndMotionVectors() {
        let batch = GeometryBatch()
        var values = PresetKeys.preset
        values["ob_a"] = 1
        values["ib_a"] = 1
        values["darken_center"] = 1
        Borders.add(to: batch, values: values, frame: frame)
        #expect(batch.draws.map(\.count) == [12, 24, 24])
        #expect(batch.vertices[0].color.w == 23.0 / 255)  // 3/32, cut to 8 bits
        batch.reset()
        var mesh = WarpMesh(size: SIMD2(8, 6))
        let eq = try? PresetEquations(PresetFile.parse("[preset00]\nzoom=1.1", name: "T"), globals: EELGlobals(), frame: frame)
        if let eq { mesh.update(eq, time: 0, aspect: frame.aspect) }
        MotionVectors.add(to: batch, values: values, mesh: mesh, frame: frame)
        #expect(batch.vertices.count == 2 * 11 * 8)  // the last row and column fall on the edge
    }

    #if canImport(Metal)
    @Test func pipelinesCompile() throws {
        guard let device = MTLCreateSystemDefaultDevice() else { return }
        let library = try FixedShaders.library(device: device, extra: [])
        #expect(FrameGeometry(device: device, library: library) != nil)
    }

    @Test func bundledPresetsDrawAFrame() throws {
        guard let device = MTLCreateSystemDefaultDevice(), let queue = device.makeCommandQueue() else { return }
        let library = try FixedShaders.library(device: device, extra: [])
        let geometry = try #require(FrameGeometry(device: device, library: library))
        let targets = try #require(Targets(device: device, size: SIMD2(320, 200)))
        let folder = try #require(MilkDropResources.presets)
        let files = try FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil).filter { $0.pathExtension == "milk" }
        let globals = EELGlobals(), levels = audio()
        var mesh = WarpMesh(size: SIMD2(48, 36))
        var previous: FrameGeometry.Part?
        let arenas = FrameArenas(device: device)
        var cpu = 0.0, slowest = (0.0, "")
        for file in files.sorted(by: { $0.path < $1.path }) {
            var preset = try PresetFile.load(file)
            preset.values["old_wave_mode"] = previous?.equations.preset.values["wave_mode"] ?? 0
            let eq = try PresetEquations(preset, globals: globals, frame: frame)
            let part = (try PresetGeometry(preset, globals: globals, frame: frame), eq)
            eq.runFrame(frame)
            previous?.equations.runFrame(frame)
            mesh.update(eq, time: frame.time, aspect: frame.aspect)
            let buffer = try #require(queue.makeCommandBuffer())
            let pass = MTLRenderPassDescriptor()
            pass.colorAttachments[0].texture = targets.target
            pass.colorAttachments[0].loadAction = .clear
            pass.colorAttachments[0].storeAction = .store
            let encoder = try #require(buffer.makeRenderCommandEncoder(descriptor: pass))
            arenas.begin(buffer)
            let start = Date()
            geometry.encode(encoder, arena: arenas, prev: targets.prev, current: part, previous: previous, blendProgress: 0.4,
                            mixed: eq.values, frame: frame, audio: levels)
            let took = Date().timeIntervalSince(start)
            cpu += took
            if took > slowest.0 { slowest = (took, file.lastPathComponent) }
            encoder.endEncoding()
            buffer.commit()
            buffer.waitUntilCompleted()
            #expect(buffer.status == .completed, "\(file.lastPathComponent): \(String(describing: buffer.error))")
            previous = part
        }
        print("geometry CPU for \(files.count) blended frames: \(cpu) s, slowest \(slowest)")
    }
    #endif

    /// `cosf` and `sinf` of a 32-bit program of Microsoft's compiler. A preset rotates by `pow(1 + rad, 194)` after a silence.
    @Test func sinesOfLargeAnglesAreThoseOfThe32BitLibrary() {
        let known: [(Float, UInt32, UInt32)] = [
            (1_742_008_192, 0xbf5b0224, 0xbf048e92), (2_095_329_725_906_944, 0x3f64951d, 0xbee687c1), (5.8269355e18, 0xbf7dc37a, 0xbe070edc),
            (9.6672955e18, 0x3ec92a2b, 0x3f6b69ae), (1.9691308e21, 0x3f361b34, 0x3f33ed04), (2.46223100e30, 0x3f7cc7b0, 0x3e21e6c1),
        ]
        for (angle, sine, cosine) in known {
            #expect(roundedSin(angle).bitPattern == sine && roundedCos(angle).bitPattern == cosine)
            #expect(roundedSin(-angle).bitPattern == sine ^ 0x8000_0000 && roundedCos(-angle).bitPattern == cosine)
        }
        #expect(roundedSin(.infinity).isNaN)
        // EEL uses the instruction itself, which gives an angle of 2^63 back.
        #expect(EELMath.sine(0x1p63) == 0x1p63)
        // Powers round to 24 bits up to the largest Double.
        let power = EELMath.pow(1.7, 193.70823669433594)
        #expect(power > 1e40 && EELMath.single(power) == power)
    }
}
