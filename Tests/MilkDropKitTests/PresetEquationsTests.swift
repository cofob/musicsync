import Foundation
@testable import MilkDropKit
import Testing

@Suite struct PresetEquationsTests {
    private func preset(_ text: String) -> Preset { PresetFile.parse("[preset00]\nzoom=1.5\n" + text, name: "T") }

    private func vectors(_ preset: Preset, frame: FrameGlobals, phase: Double? = nil) throws -> [SIMD2<Float>] {
        let eq = try PresetEquations(preset, globals: EELGlobals(), frame: frame)
        if let phase {
            eq.scope["mtime"] = phase
            eq.runFrame(frame)
        }
        var mesh = WarpMesh(size: frame.meshSize)
        mesh.update(eq, time: frame.time, aspect: frame.aspect)
        let batch = GeometryBatch()
        MotionVectors.add(to: batch, values: eq.values, mesh: mesh, frame: frame)
        return stride(from: 0, to: batch.vertices.count, by: 2).map {
            (batch.vertices[$0+1].position - batch.vertices[$0].position) * 0.5
        }
    }

    @Test func hallwayReflectsTheWholeFrame() throws {
        let frame = FrameGlobals(time: 21, aspect: SIMD2(1, 0.5625), pixels: SIMD2(1280,720))
        let hallway = try PresetLibrary(folders: []).load("Eo.S. + Phat - chasers 18 hallway")
        var mesh = WarpMesh(size: frame.meshSize)
        for p in [hallway, preset("zoom=1\nwarp=0"), preset("zoom=1\nwarp=0\nsx=-1\nper_pixel_1=dx=0.1*sin(x*3.14159);")] {
            let eq = try PresetEquations(p, globals: EELGlobals(), frame: frame)
            eq.runFrame(frame)
            mesh.update(eq, time: frame.time, aspect: frame.aspect)
            #expect(mesh.reflectsHorizontally == (p.name == hallway.name))
        }
    }

    @Test func catScanDoesNotDrawVerticalColumns() throws {
        let preset = try PresetLibrary(folders: []).load("Eo.S. + Phat - CAT Scan (Nirvana flux)")
        let frame = FrameGlobals(time: 12, bass: 0, mid: 0, treb: 0, aspect: SIMD2(1,782.0/1224), pixels: SIMD2(1224,782))
        // At this phase the preset places a column about every 98 pixels.
        let lines = try vectors(preset, frame: frame, phase: 4 * asin(4.25 / 6))
        let streaks = lines.filter { abs($0.x) < 0.002 && abs($0.y) > 0.5 }
        print("CAT Scan: \(lines.count) motion vectors, \(streaks.count) vertical streaks")
        #expect(lines.count == 169)
        #expect(streaks.isEmpty)
        #expect(lines.contains { abs($0.x) > 0.05 })
        #expect(lines.allSatisfy { abs($0.y) <= 0.50001 })
    }

    @Test func motionVectorsPreserveBothAxesAndWrapBeforeScaling() throws {
        let frame = FrameGlobals(pixels: SIMD2(640, 480))
        for wrap in [0,1] {
            let preset = PresetFile.parse("""
            [preset00]
            warp=0
            zoom=1
            dx=-0.125
            dy=1.0625
            bTexWrap=\(wrap)
            mv_a=1
            mv_l=0.5
            """, name: "Translation")
            let lines = try vectors(preset, frame: frame)
            let expected: Float = wrap == 1 ? 0.03125 : 0.53125
            #expect(!lines.isEmpty)
            #expect(lines.allSatisfy { abs($0.x - 0.0625) < 0.00001 && abs($0.y - expected) < 0.00001 })
        }
    }

    @Test func lifetimesFollowButterchurn() throws {
        let p = preset("""
        per_frame_init_1=q1 = 7; mine = 10;
        per_frame_1=zoom = zoom + 1; q1 = q1 + 1; mine = mine + 1; reg05 = reg05 + 1;
        per_pixel_1=zoom = 9; mine = 100;
        """)
        let globals = EELGlobals()
        let eq = try PresetEquations(p, globals: globals, frame: FrameGlobals())
        var mesh = WarpMesh(size: SIMD2(4, 3))
        eq.runFrame(FrameGlobals())
        #expect(eq.values["zoom"] == 2.5)  // file value again, then + 1
        #expect(eq.q[0] == 8)  // init value again, then + 1
        #expect(eq.scope["mine"] == 12)  // own variable carries over (init, first frame at load, this frame)
        mesh.update(eq, time: 0, aspect: SIMD2(1, 1))
        #expect(eq.scope["mine"] == 12)  // per-pixel changes undone
        eq.runFrame(FrameGlobals())
        #expect(eq.scope["mine"] == 13)
        #expect(eq.scope["reg05"] == 3)
    }

    @Test func centerOfPlainZoomSamplesItself() throws {
        let eq = try PresetEquations(preset("warp=0"), globals: EELGlobals(), frame: FrameGlobals())
        var mesh = WarpMesh(size: SIMD2(4, 4))
        mesh.update(eq, time: 0, aspect: SIMD2(1, 1))
        let center = mesh.uvs[2 * 5 + 2], corner = mesh.uvs[0]
        #expect(abs(center.x - 0.5) < 1e-6 && abs(center.y - 0.5) < 1e-6)
        #expect(corner.x > 0 && corner.x < 0.5)  // zoom 1.5 samples inward
        #expect(mesh.vertices(alpha: false).count == 5 * 5 * WarpMesh.floatsPerVertex && WarpMesh.indices(SIMD2(4, 4)).count == 4 * 4 * 6)
    }

    @Test func bundledPresetsRunAFrame() throws {
        let folder = try #require(MilkDropResources.presets)
        let files = try FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil).filter { $0.pathExtension == "milk" }
        let globals = EELGlobals()
        var mesh = WarpMesh(size: SIMD2(48, 36))
        var reference = WarpMesh(size: mesh.size)
        var parallelCount = 0
        let start = Date()
        for file in files {
            let eq = try PresetEquations(PresetFile.load(file), globals: globals, frame: FrameGlobals())
            eq.runFrame(FrameGlobals(time: 1, frame: 2))
            mesh.update(eq, time: 1, aspect: SIMD2(1, 0.75))
            if eq.pixel.code.count >= 16, eq.pixelScopes(WarpMesh.threads) != nil {
                parallelCount += 1
                reference.update(eq, time: 1, aspect: SIMD2(1, 0.75), parallel: false)
                // Compare bit patterns so a preset that generates NaNs can also be checked.
                let identical = zip(reference.uvs, mesh.uvs).allSatisfy {
                    $0.x.bitPattern == $1.x.bitPattern && $0.y.bitPattern == $1.y.bitPattern
                }
                #expect(identical, "Warp mismatch in \(file.lastPathComponent)")
            }
        }
        print("Compared \(parallelCount) parallel meshes to serial output")
        print("frame + mesh for \(files.count) presets: \(Date().timeIntervalSince(start)) s")
    }

    /// As MilkDrop: a block that does not compile is left out, and the preset runs without it.
    @Test func brokenBlockIsSkipped() throws {
        let eq = try PresetEquations(preset("per_frame_init_1=q1 = (1 +;\nper_frame_1=zoom = 2;\n"), globals: EELGlobals(), frame: FrameGlobals())
        eq.runFrame(FrameGlobals())
        #expect(eq.values["zoom"] == 2 && eq.q[0] == 0)
        #expect(eq.scope.skipped.count == 1)
    }

    @Test func parallelBandsMatchSerialAcrossFrames() throws {
        let p = preset("per_pixel_1=t=sin(4*x+time)+cos(7*y);dx=t*0.02;zoom=zoom+0.01*t;rot=ang*0.1;")
        let eq = try PresetEquations(p, globals: EELGlobals(), frame: FrameGlobals())
        #expect(eq.pixel.code.count >= 16)
        #expect(eq.pixelScopes(4) != nil)
        for size in [SIMD2(32,24), SIMD2(48,36)] {
            var serial = WarpMesh(size: size), bands = WarpMesh(size: size)
            for i in 0..<5 {
                let frame = FrameGlobals(time: Double(i), meshSize: size)
                eq.runFrame(frame)
                serial.update(eq, time: frame.time, aspect: frame.aspect, parallel: false)
                bands.update(eq, time: frame.time, aspect: frame.aspect)
                #expect(serial.uvs == bands.uvs)
                #expect(serial.alphas == bands.alphas)
            }
        }
    }

    @Test func perPixelCodeRunsOnThreadsOnlyWhenVerticesAreIndependent() throws {
        for (code, independent) in [("t=sin(x*4);zoom=zoom+0.05*t;", true), ("n=n+1;dx=0.001*n;", false), ("rot=rand(2)*0.01;", false),
                                   ("reg01=1;", false), ("megabuf(0)=x;", false),
                                   ("t=if(x,t+1,0);dx=t;", false), ("dx=x+dx;", true)] {
            let eq = try PresetEquations(preset("per_pixel_1=" + code), globals: EELGlobals(), frame: FrameGlobals())
            #expect((eq.pixelScopes(WarpMesh.threads) != nil) == independent)
        }
    }
}
