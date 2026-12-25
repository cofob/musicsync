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

    /// CAT Scan sends whole columns of vectors across the picture. MilkDrop puts them on the last frame, where the
    /// preset's warp shader drops them. Drawn after the warp they showed as vertical lines.
    @Test func vectorsStayOutOfTheNewFrame() throws {
        let preset = try PresetLibrary(folders: []).load("Eo.S. + Phat - CAT Scan (Nirvana flux)")
        let frame = FrameGlobals(time: 12, bass: 0, mid: 0, treb: 0, aspect: SIMD2(1,782.0/1224), pixels: SIMD2(1224,782))
        let globals = EELGlobals()
        let eq = try PresetEquations(preset, globals: globals, frame: frame)
        eq.runFrame(frame)
        var mesh = WarpMesh(size: frame.meshSize)
        mesh.update(eq, time: frame.time, aspect: frame.aspect)
        let geometry = FrameGeometry()
        geometry.buildVectors(mixed: eq.values, frame: frame, mesh: mesh)
        geometry.build(current: (try PresetGeometry(preset, globals: globals, frame: frame), eq), previous: nil,
                       blendProgress: 1, mixed: eq.values, wraps: true, frame: frame, audio: AudioLevels())
        #expect(geometry.vectors.draws.count == 1 && geometry.vectors.vertices.count > 100)
        #expect(geometry.batch.draws.allSatisfy { $0.primitive != .line })
    }

    /// MilkDrop's lengths: from the mesh with its half-texel offset, times `mv_l`, whatever `wrap` is.
    @Test func motionVectorsFollowTheMesh() throws {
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
            #expect(!lines.isEmpty)
            #expect(lines.allSatisfy { abs($0.x - 0.0625 - 0.25 / 640) < 0.00001 && abs($0.y - 0.53125 + 0.25 / 480) < 0.00001 })
        }
        // A still picture gets marks a pixel long.
        let still = try vectors(PresetFile.parse("[preset00]\nwarp=0\nzoom=1\nmv_a=1", name: "Still"), frame: frame)
        #expect(!still.isEmpty)
        #expect(still.allSatisfy { abs(($0 * $0).sum().squareRoot() - 1 / 640) < 0.00001 })
    }

    /// The per-frame code reaches these settings by MilkDrop's names, and the others not at all.
    @Test func codeReachesTheSettings() throws {
        let preset = PresetFile.parse("""
        [preset00]
        fGammaAdj=1
        fWaveScale=3
        b1x=0.5
        per_frame_1=gamma = gamma + 1; blur1_max = blur1_max + 0.25; blur1_edge_darken = 0.5;
        per_frame_2=wave_usedots = 1; wave_additive = 1; seen = wave_scale; wave_scale = 9;
        shapecode_0_enabled=1
        shapecode_0_thickOutline=1
        """, name: "Names")
        let eq = try PresetEquations(preset, globals: EELGlobals(), frame: FrameGlobals())
        for _ in 1...2 {
            eq.runFrame(FrameGlobals())
            #expect(eq.values["gamma"] == 2 && eq.values["blur1_max"] == 0.75 && eq.values["blur1_edge_darken"] == 0.5)
            #expect(eq.values["wave_usedots"] == 1 && eq.values["wave_additive"] == 1)
            #expect(eq.values["wave_scale"] == 3)
        }
        #expect(preset.shapes[0].values["thick"] == 1)
    }

    @Test func frameAndVertexLifetimesFollowMilkDrop() throws {
        let p = preset("""
        per_frame_init_1=q1 = 7; mine = 10;
        per_frame_1=zoom = zoom + 1; q1 = q1 + 1; mine = mine + 1; reg05 = reg05 + 1;
        per_pixel_1=zoom = 9; mine = 100;
        """)
        let globals = EELGlobals()
        let eq = try PresetEquations(p, globals: globals, frame: FrameGlobals())
        #expect(eq.scope["mine"] == 10 && eq.scope["reg05"] == 0)
        var mesh = WarpMesh(size: SIMD2(4, 3))
        eq.runFrame(FrameGlobals())
        #expect(eq.values["zoom"] == 2.5)  // file value again, then + 1
        #expect(eq.q[0] == 8)  // init value again, then + 1
        #expect(eq.scope["mine"] == 11)  // first per-frame execution
        mesh.update(eq, time: 0, aspect: SIMD2(1, 1))
        #expect(eq.scope["mine"] == 11)  // vertex VM is separate
        eq.runFrame(FrameGlobals())
        #expect(eq.scope["mine"] == 12)
        #expect(eq.scope["reg05"] == 2)
    }

    @Test func vertexVMVariablesAndMemoryPersistIndependently() throws {
        let p = preset("""
        per_frame_init_1=local=10; q1=3; megabuf(0)=7;
        per_frame_1=local=local+1; q1=q1+1;
        per_pixel_1=local=local+1; megabuf(0)=megabuf(0)+1; dx=local*0.01+q1*0.1;
        """)
        let eq = try PresetEquations(p, globals: EELGlobals(), frame: FrameGlobals())
        var mesh = WarpMesh(size: SIMD2(2,2))
        eq.runFrame(FrameGlobals())
        mesh.update(eq, time: 0, aspect: SIMD2(1,1))
        #expect(eq.scope["local"] == 11)
        #expect(eq.pixelScope["local"] == 9)
        #expect(eq.memory[0] == 7)
        eq.runFrame(FrameGlobals())
        mesh.update(eq, time: 0, aspect: SIMD2(1,1))
        #expect(eq.scope["local"] == 12)
        #expect(eq.pixelScope["local"] == 18)
        #expect(eq.pixelScope["q1"] == 4)
        #expect(eq.memory[0] == 7)
    }

    @Test func centerOfPlainZoomSamplesItself() throws {
        let eq = try PresetEquations(preset("warp=0"), globals: EELGlobals(), frame: FrameGlobals())
        var mesh = WarpMesh(size: SIMD2(4, 4))
        mesh.update(eq, time: 0, aspect: SIMD2(1, 1))
        let center = mesh.uvs[2 * 5 + 2], corner = mesh.uvs[0]
        #expect(abs(center.x - 0.5) < 1e-6 && abs(center.y - 0.5) < 1e-6)
        #expect(corner.x > 0 && corner.x < 0.5)  // zoom 1.5 samples inward
        #expect(mesh.vertices(alpha: false, pixels: SIMD2(64, 48), aspect: SIMD2(1, 1)).count >= 6 * 5 * WarpMesh.floatsPerVertex && WarpMesh.indices(SIMD2(4, 4)).count >= 4 * 4 * 6)
    }

    @Test func perVertexAnglesUseOriginalSignedRange() throws {
        let p = preset("per_pixel_1=zoom=1;warp=0;dx=ang/6.283185307179586;")
        let eq = try PresetEquations(p, globals: EELGlobals(), frame: FrameGlobals())
        eq.runFrame(FrameGlobals())
        var mesh = WarpMesh(size: SIMD2(2, 2))
        mesh.update(eq, time: 0, aspect: SIMD2(1, 1))
        // The middle vertex of the bottom row sees -π/2 in MilkDrop 2.
        #expect(abs(mesh.uvs[1].x - 0.75) < 1e-5)
        #expect(abs(mesh.uvs[7].x - 0.25) < 1e-5)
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
            if eq.pixel.code.count >= 8, eq.pixelScopes(WarpMesh.threads) != nil {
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

    /// MilkDrop limits gamma and echo zoom after the per-frame code, also when there is no code.
    @Test func gammaAndEchoZoomAreLimited() throws {
        let frame = FrameGlobals(time: 1, aspect: SIMD2(1, 1), pixels: SIMD2(256, 192))
        for (text, gamma, zoom) in [("per_frame_1=gamma=12;echo_zoom=0;", 8.0, 0.001), ("per_frame_1=gamma=-1;echo_zoom=2000;", 0, 1000),
                                    ("fGammaAdj=9\nfVideoEchoZoom=1.5", 8, 1.5)] {
            let eq = try PresetEquations(preset(text), globals: EELGlobals(), frame: frame)
            eq.runFrame(frame)
            #expect(eq.values["gamma"] == gamma)
            #expect(eq.values["echo_zoom"] == zoom)
        }
    }

    /// As MilkDrop: a block that does not compile is left out, and the preset runs without it.
    @Test func brokenBlockIsSkipped() throws {
        let eq = try PresetEquations(preset("per_frame_init_1=q1 = (1 +;\nper_frame_1=zoom = 2;\n"), globals: EELGlobals(), frame: FrameGlobals())
        eq.runFrame(FrameGlobals())
        #expect(eq.values["zoom"] == 2 && eq.q[0] == 0)
        #expect(eq.scope.skipped.count == 1)
    }

    /// Code may run on copies of its variables only when no run needs what another one left.
    @Test func independenceFollowsAllPaths() throws {
        func independent(_ code: String, results: [String] = []) throws -> Bool {
            let scope = EELScope(memory: EELMemory(), globals: EELGlobals()), program = try scope.compile(code)
            return program.isIndependent(fresh: [scope.slot("x")], results: results.map(scope.slot))
        }
        #expect(try independent("t = x*2; y = t + 1;", results: ["y"]))
        #expect(try independent("y = never + x;"))
        #expect(try independent("sum = sum + x;") == false)
        #expect(try independent("y = t; t = x;") == false)
        // Set on both paths, on one path, and left from the last run as a result.
        #expect(try independent("if(x > 0, t = 1, t = 2); y = t;"))
        #expect(try independent("if(x > 0, t = 1, 0); y = t;") == false)
        #expect(try independent("if(x > 0, t = 1, 0);", results: ["t"]) == false)
        // A loop may not run at all.
        #expect(try independent("t = 0; loop(3, t = t + x); y = t;"))
        #expect(try independent("loop(x, t = 1); y = t;") == false)
        #expect(try independent("megabuf(0) = x;") == false)
        #expect(try independent("reg00 = x;") == false)
        #expect(try independent("y = rand(10);") == false)
    }

    @Test func parallelBandsMatchSerialAcrossFrames() throws {
        let p = preset("per_pixel_1=t=sin(4*x+time)+cos(7*y);dx=t*0.02;zoom=zoom+0.01*t;rot=ang*0.1;")
        let eq = try PresetEquations(p, globals: EELGlobals(), frame: FrameGlobals())
        #expect(eq.pixel.code.count >= 8)  // the least for threads in WarpMesh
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
