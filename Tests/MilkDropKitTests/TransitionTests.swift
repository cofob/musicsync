import Foundation
import Testing
@testable import MilkDropKit

extension SceneSimulation {
    /// The plan of step `i`, 1/60 s after the one before.
    func plan(_ i: Int) -> FramePlan? {
        let wave = (0..<1024).map { 0.4 * sinf(Float($0 + i * 800) * 0.05) }
        return current.map { beginFrame($0, left: wave, right: wave, sampleRate: 48000, now: 1 + Double(i) / 60, desktop: false) }
    }
}

/// How one preset replaces another. The pictures are compared with the original by scripts; these are its rules.
@Suite struct TransitionTests {
    static func preset(_ body: String, warp: String = "", comp: String = "") -> String {
        let head = "MILKDROP_PRESET_VERSION=201\nPSVERSION=2\nPSVERSION_WARP=\(warp.isEmpty ? 0 : 2)\nPSVERSION_COMP=\(comp.isEmpty ? 0 : 2)\n[preset00]\n"
        return head + body + "\n" + (warp.isEmpty ? "" : "warp_1=`shader_body { \(warp) }\n") + (comp.isEmpty ? "" : "comp_1=`shader_body { \(comp) }\n")
    }
    static let shader = "ret = tex2D(sampler_main, uv).xyz;"

    /// The preset `old` after 10 steps, then `new` over `blend` seconds.
    static func change(_ old: String, _ new: String, blend: Double = 0.5) throws -> SceneSimulation {
        let engine = try SceneCodecTests.engine(old)
        for i in 0..<10 { _ = engine.plan(i) }
        try engine.show(SceneCodecTests.Shaders(new), blend: blend)
        return engine
    }

    @Test func passesFollowTheShadersOfBoth() throws {
        func passes(_ old: String, _ new: String) throws -> [String] {
            let plan = try #require(Self.change(old, new).plan(10))
            return [plan.warps, plan.comps].map { $0.map { "\($0.old ? "old" : "new") \($0.cover)" }.joined(separator: ", ") }
        }
        let none = Self.preset(""), both = Self.preset("", warp: Self.shader, comp: Self.shader), comp = Self.preset("", comp: Self.shader)
        #expect(try passes(none, none) == ["new all", "new all"])
        #expect(try passes(both, both) == ["old all, new new", "old all, new new"])
        #expect(try passes(none, both) == ["old all, new new", "old all, new new"])
        // The composite without a shader always comes first and covers everything.
        #expect(try passes(both, none) == ["old all, new new", "new all, old old"])
        #expect(try passes(comp, both) == ["old all, new new", "old all, new new"])
        #expect(try passes(none, comp) == ["new all", "old all, new new"])
    }

    @Test func numbersEaseAndSwitchesFlip() throws {
        let old = Self.preset("wave_r=0\nbInvert=1\nfGammaAdj=1"), new = Self.preset("wave_r=1\nbInvert=0\nfGammaAdj=3")
        var engine = try Self.change(old, new)
        var plans: [SceneSimulation.FramePlan] = []
        for i in 10..<45 { plans.append(try #require(engine.plan(i))) }
        let flips = plans.map { $0.mixed["invert"] == 1 }
        #expect(flips.first == true && flips.last == false && flips.firstIndex(of: false).map { plans[$0].progress >= 0.5 && plans[$0 - 1].progress < 0.5 } == true)
        // The file value goes straight from the old one, and the result is mixed once more with a cosine.
        let plan = plans[8], p = Double(plan.progress), eased = Double(SceneSimulation.eased(plan.progress))
        #expect(p > 0.2 && p < 0.4 && abs((plan.mixed["wave_r"] ?? 0) - p * eased) < 1e-6)
        #expect(abs((plan.mixed["gamma"] ?? 0) - (1 + 2 * p * eased)) < 1e-6)
        #expect(plans.last?.old == nil && plans.last?.mixed["wave_r"] == 1)
        // With one composite shader the switches are those of that preset.
        for (a, b, value) in [(Self.preset("bInvert=1", comp: Self.shader), new, 0.0), (old, Self.preset("bInvert=0", comp: Self.shader), 1)] {
            engine = try Self.change(a, b)
            for i in 10..<35 { #expect(try #require(engine.plan(i)).mixed["invert"] == value) }
        }
    }

    @Test func firstCodeStartsFromZeroInABlend() throws {
        let new = Self.preset("zoom=1.5\nper_frame_init_1=q1 = zoom + fps; q2 = 7;")
        for blend in [0, 0.5] {
            let engine = try Self.change(Self.preset(""), new, blend: blend)
            _ = engine.plan(10)
            let current = try #require(engine.current)
            #expect(current.equations.q[1] == 7 && (blend > 0 ? current.equations.q[0] == 0 : current.equations.q[0] > 1.5))
        }
    }

    @Test func fadingVectorsKeepTheirPlaces() throws {
        let engine = try Self.change(Self.preset("nMotionVectorsX=20\nmv_l=3\nmv_a=1"), Self.preset("nMotionVectorsX=5\nmv_l=1\nmv_a=0"))
        for i in 10..<60 {
            let plan = try #require(engine.plan(i))
            #expect(plan.mixed["mv_x"] == 20 && plan.mixed["mv_l"] == 3)
        }
        #expect(engine.previous == nil && engine.current?.equations.values["mv_a"] == 0)
    }

    /// MilkDrop learns from the shaders that it draws how much blur it needs, so the composite's is one frame late.
    @Test func blurFollowsTheLastComposite() throws {
        let blurs = Self.preset("", comp: "ret = GetBlur2(uv);")
        var engine = try SceneCodecTests.engine(blurs)
        #expect((0..<3).map { engine.plan($0)?.blurLevel } == [0, 2, 2])
        engine = try Self.change(blurs, Self.preset(""), blend: 0)
        #expect((10..<12).map { engine.plan($0)?.blurLevel } == [2, 0])
        engine = try SceneCodecTests.engine(Self.preset("", warp: "ret = GetBlur1(uv);"))
        #expect(engine.plan(0)?.blurLevel == 1)
    }

    /// Computed from the formulas of `RandomizeBlendPattern` in 64-bit numbers.
    @Test func patternIsThatOfTheOriginal() {
        let known: [(seed: UInt32, shares: [Float])] = [(400, [0, 0, 0.65882, 1]), (1_000_403, [0, 0.85253, 1, 0])]
        for (seed, shares) in known {
            let pattern = BlendPattern(width: 8, height: 6, aspect: SIMD2(1, 0.75), random: CRandom(seed: seed))
            for (vertex, share) in zip([0, 20, 31, 62], shares) { #expect(abs(pattern.newShare(vertex, progress: 0.5) - share) < 1e-4) }
        }
    }

    /// The shapes of both presets, then the waves of both.
    @Test func shapesComeBeforeWaves() throws {
        let parts = "shapecode_0_enabled=1\nshapecode_0_border_a=0\nwavecode_0_enabled=1\nwavecode_0_usedots=1\n"
        let engine = try Self.change(Self.preset(parts), Self.preset(parts + "shapecode_0_additive=1\nwavecode_0_additive=1"))
        let frame = try #require(SceneCodecTests.frame(engine, 10))
        var kinds: [String] = []
        for d in (frame.pieces + [frame.geometry]).flatMap(\.draws) {
            let kind = "\(d.additive ? "new" : "old") \(d.primitive == .point ? "wave" : "shape")"
            if kinds.last != kind { kinds.append(kind) }
        }
        #expect(Array(kinds.prefix(4)) == ["new shape", "old shape", "new wave", "old wave"])
    }

    /// A shader reads a constant that nobody sets from what the preset before left there.
    @Test func constantsStayFromThePresetBefore() throws {
        let reads = "MILKDROP_PRESET_VERSION=201\nPSVERSION=2\n[preset00]\nwarp_1=`const float4 left;\nwarp_2=`shader_body { ret = left.xyz; }\ncomp_1=`shader_body { ret = tex2D(sampler_main, uv).xyz; }\n"
        let writes = Self.preset("per_frame_1=q1 = 0.25; q2 = 0.5;", warp: "ret = tex2D(sampler_main, uv).xyz * q1 + q2;", comp: Self.shader)
        let slot = ConstantLayout.slot(0)
        func left(_ engine: SceneSimulation, _ i: Int) throws -> SIMD4<Float> {
            let uniforms = try #require(SceneCodecTests.frame(engine, i)?.warps.last).uniforms
            return withUnsafeBytes(of: uniforms.texsizeUser) { $0.load(fromByteOffset: slot * 16, as: SIMD4<Float>.self) }
        }
        let engine = try SceneCodecTests.engine(writes)
        for i in 0..<3 { _ = SceneCodecTests.frame(engine, i) }
        try engine.show(SceneCodecTests.Shaders(reads), blend: 0)
        #expect(try left(engine, 3) == SIMD4(0.25, 0.5, 0, 0))
        // Also when a preset without shaders was there for a while.
        try engine.show(SceneCodecTests.Shaders(writes), blend: 0)
        _ = SceneCodecTests.frame(engine, 4)
        try engine.show(SceneCodecTests.Shaders(Self.preset("")), blend: 0)
        _ = SceneCodecTests.frame(engine, 5)
        try engine.show(SceneCodecTests.Shaders(reads), blend: 0.5)
        #expect(try left(engine, 6) == SIMD4(0.25, 0.5, 0, 0))
    }

    /// Every pattern of butterchurn goes from the old preset to the new one at each corner of the mesh, and never back.
    @Test func patternsOfButterchurnCoverEverything() {
        for seed in 1...30 {
            var numbers = CRandom(seed: UInt32(seed))
            let pattern = BCPattern(aspect: SIMD2(1, 0.75)) { Double(numbers.next() % 1000) / 1000 }
            let steps = (0...10).map { pattern.parts(Double($0) / 10) }
            #expect(steps[0].count == (BCContext.mesh.x + 1) * (BCContext.mesh.y + 1))
            #expect(steps[0].allSatisfy { $0 == 0 } && steps[10].allSatisfy { $0 == 1 })
            #expect(zip(steps, steps.dropFirst()).allSatisfy { zip($0, $1).allSatisfy { $0 <= $1 } })
            #expect(Set(steps[5]).count > 2)
        }
    }

    @Test func numbersOfButterchurnMixAndSwitch() {
        func preset(_ text: String) -> BCPreset {
            BCPreset(BCPrepared("[preset00]\n" + text) { _, _ in true }, context: BCContext(size: SIMD2(64, 48), time: 0, fps: 60, frame: 0), audio: BCAudio(),
                     budget: EELBudget()) { 0.5 }
        }
        let old = preset("wave_r=0\nbInvert=1\nbBrighten=1\nbSolarize=0\nzoom=1\n"), new = preset("wave_r=1\nbInvert=0\nbBrighten=0\nbSolarize=1\nzoom=2\n")
        let pattern = BCPattern(aspect: SIMD2(1, 1)) { 0.5 }
        func numbers(_ progress: Double) -> [String: Double] { BCChange(old: old, pattern: pattern, progress: progress).numbers(new) }
        for (progress, wanted) in [(0.25, 0.5 - 0.5.squareRoot() / 2), (0.5, 0.5), (1, 1)] {
            #expect(abs((numbers(progress)["wave_r"] ?? 0) - wanted) < 1e-12)
        }
        #expect(numbers(0.4)["invert"] == 1 && numbers(0.6)["invert"] == 0)
        // butterchurn takes the old preset's `brighten` for its `solarize`.
        #expect(numbers(0.4)["solarize"] == 1 && numbers(0.6)["solarize"] == 1)
        // The mesh mixes the motion itself.
        #expect(numbers(0.5)["zoom"] == nil)
    }

    /// The numbers of projectM's effects. Its shaders calculate them for each pixel, here the CPU does it once.
    @Test func effectsOfProjectM() {
        #expect(PMEffect.Kind.allCases.map(\.rawValue) == [1, 2, 3, 4, 5, 6])
        #expect(PMEffect.progress(0) == 0 && PMEffect.progress(0.5) == 0.5 && PMEffect.progress(1) == 1)
        for random in [0, 12_345, 99, -1_234_567_890, 2_147_483_647] as [Int32] {
            // The circle covers nothing at the start and everything at the end. One that shrinks does the reverse.
            let circle = PMEffect(.circle, random, random), start = circle.numbers(0), end = circle.numbers(1)
            #expect((0.05...0.15).contains(start.y) && start.y == end.y)
            #expect(start.x == 1 ? start.z == -start.y && abs(end.z - 1) < 1e-6 : abs(start.z - 1) < 1e-6 && end.z == -end.y)
            #expect((0..<4).contains(PMEffect(.fold, random, 0).numbers(0.5).x))
            let line = PMEffect(.line, random, random).numbers(0.5)
            #expect(abs(line.x * line.x + line.y * line.y - 0.5) < 1e-6 && (0.1...0.4).contains(line.z))
            #expect((4...32).contains(PMEffect(.clouds, random, random).numbers(0).y))
        }
        let zoom = PMEffect(.zoom, 0, 0)
        #expect(zoom.numbers(0) == SIMD3() && zoom.numbers(1).x == 1 && zoom.numbers(0.5).x == 0.5 && abs(zoom.numbers(0.5).y - 0.3) < 1e-6)
    }
}
