import Foundation
@testable import MilkDropKit
import Testing

@Suite struct AudioLevelsTests {
    @Test func desktopAnalyzesAt60WhileRenderingAt120() throws {
        let engine = SceneSimulation()
        let preset = PresetFile.parse("[preset00]\nper_frame_1=ticks=ticks+1;", name: "Clock")
        let shader = TranslatedShader(source: "", userTextures: [], blurLevel: 0)
        try engine.show(TranslatedPreset(preset, shader, shader, sizes: [[], []], hasFallback: false), blend: 0)
        let current = try #require(engine.current)
        let initialTicks = current.equations.scope["ticks"]
        let tone = sine(120), silence = [Float](repeating: 0, count: 1024)
        var reads = 0
        func read(_ i: Int) -> [Float] {
            reads += 1
            return i.isMultiple(of: 2) ? tone : silence
        }
        for i in 0..<120 {
            let before = engine.audio.bass
            _ = engine.beginFrame(current, left: read(i), right: read(i), sampleRate: 44100,
                                  now: 5000 + Double(i) / 120, desktop: true)
            if !i.isMultiple(of: 2) { #expect(engine.audio.bass == before) }
        }
        #expect(reads == 60 * 2)
        #expect(engine.frame == 120)
        #expect(current.equations.scope["ticks"] == initialTicks + 120)
    }

    @Test(arguments: [30, 60, 90, 120, 144, 165, 240])
    func desktopClockResumesWithoutCatchUp(fps: Int) {
        var clock = AnalysisClock()
        for i in 0..<fps { _ = clock.tick(Double(i) / Double(fps)) }
        #expect(clock.count == min(fps, 60))
        let resumed = clock.tick(10)
        #expect(resumed)
        let early = clock.tick(10.008)
        #expect(!early)
    }

    @Test(arguments: [44100.0, 48000.0])
    func undrawnStepsKeepTheBeat(rate: Double) throws {
        let preset = PresetFile.parse("[preset00]\nper_frame_1=energy=energy+bass;", name: "Pulse")
        let shader = TranslatedShader(source: "", userTextures: [], blurLevel: 0)
        let compiled = TranslatedPreset(preset, shader, shader, sizes: [[], []], hasFallback: false)
        let desktop = SceneSimulation(), projector = SceneSimulation()
        let silence = [Float](repeating: 0, count: 1024)
        func draw(_ engine: SceneSimulation, _ samples: [Float], _ now: Double) throws {
            let current = try #require(engine.current)
            _ = engine.beginFrame(current, left: samples, right: samples, sampleRate: rate, now: now)
        }
        for engine in [desktop, projector] {
            try engine.show(compiled, blend: 0)
            try draw(engine, silence, 0)
        }
        let offset = Int(rate / 60)
        var pulse = sine(120, rate: rate)
        for i in pulse.indices where i < 400 || i >= offset { pulse[i] = 0 }
        try draw(desktop, pulse, 1.0 / 60)
        try draw(desktop, silence, 2.0 / 60)
        let active = try #require(projector.current)
        let pcm = (0..<2048).flatMap { i -> [Float] in
            let j = i - (1024 - offset)
            let sample = pulse.indices.contains(j) ? pulse[j] : 0
            return [sample, sample]
        }
        let last = projector.run(.init(times: [1.0 / 60, 2.0 / 60]), stereo: pcm, sampleRate: rate, rate: 60, drawn: 1) { _ in }
        #expect(last != nil)
        #expect(projector.frame == 3)
        #expect(projector.audio.bassAtt > 0)
        #expect(projector.audio.bassAtt == desktop.audio.bassAtt)
        let energy = active.equations.scope["energy"]
        #expect(energy > 0)
        #expect(energy == desktop.current?.equations.scope["energy"])
    }

    /// A preset that zooms in by 2% per step reaches the same size on every display.
    @Test func effectsAreAsStrongOnEveryDisplay() throws {
        let shader = TranslatedShader(source: "", userTextures: [], blurLevel: 0)
        let preset = PresetFile.parse("[preset00]\nper_frame_1=zoom=1.02;", name: "Zoom")
        let compiled = TranslatedPreset(preset, shader, shader, sizes: [[], []], hasFallback: false)
        let silence = [Float](repeating: 0, count: 4096)
        func zoom(_ hz: Double, _ rate: Double) throws -> Double {
            let engine = SceneSimulation()
            try engine.show(compiled, blend: 0)
            var sum = 0.0
            for i in 0..<Int(4 * hz) {
                let steps = engine.clock.advance(to: 1 + Double(i) / hz, rate: rate, mixes: true)
                _ = engine.run(steps, stereo: silence, sampleRate: 44100, rate: rate, drawn: 4) { _ in
                    sum += log(engine.current?.equations.values["zoom"] ?? 1)
                }
            }
            return sum
        }
        let usual = 240 * log(1.02)
        for hz in [20.0, 30, 59.94, 60, 119, 120, 144] {
            let share = try zoom(hz, 60) / usual
            #expect(abs(share - 1) < 0.02, "\(hz) Hz")
        }
        #expect(abs(try zoom(60, 30) / usual - 0.5) < 0.01)
        #expect(abs(try zoom(120, 0) / usual - 2) < 0.01)
    }

    private func sine(_ hz: Double, rate: Double = 44100, amplitude: Float = 0.5) -> [Float] {
        (0..<AudioLevels.sampleCount).map { amplitude * Float(sin(2 * .pi * hz * Double($0) / rate)) }
    }

    @Test func startsAtZeroLikeMilkDrop() {
        let audio = AudioLevels()
        #expect(audio.bass == 0 && audio.mid == 0 && audio.treb == 0)
        #expect(audio.bassAtt == 0 && audio.midAtt == 0 && audio.trebAtt == 0)
    }

    /// Original MilkDrop reports one when its long-term average is zero.
    @Test func silenceUsesOriginalZeroAverageRule() {
        let audio = AudioLevels()
        let silence = [Float](repeating: 0, count: 1024)
        audio.update(left: silence, right: silence, sampleRate: 44100, fps: 60, frame: 0)
        #expect(audio.bass == 1)
        for frame in 1..<1500 { audio.update(left: silence, right: silence, sampleRate: 44100, fps: 60, frame: frame) }
        #expect(audio.bass == 1 && audio.treb == 1)
        #expect(audio.waveLeft.allSatisfy { $0 == 0 })
    }

    @Test func loudnessUsesLeftChannelAndOriginalBandEdges() {
        let audio = AudioLevels(), silence = [Float](repeating: 0, count: 1024)
        audio.update(left: silence, right: sine(5000), sampleRate: 44100, fps: 60, frame: 0)
        #expect(audio.bass == 1 && audio.mid == 1 && audio.treb == 1)
        #expect(audio.spectrumRight.max()! > 0)
        for frame in 1...60 {
            audio.update(left: sine(5000, amplitude: 0.2), right: silence, sampleRate: 44100, fps: 60, frame: frame)
        }
        let before = audio.mid
        audio.update(left: sine(5000, amplitude: 0.8), right: silence, sampleRate: 44100, fps: 60, frame: 61)
        #expect(audio.mid > 2 * before)
    }

    @Test func originalMilkDropAlignedAudioLevels() {
        // Captured from MilkDrop 2.25c at 60 Hz with this synthetic PCM.
        // The second and later buffers exercise waveform phase alignment.
        let expected: [[Float]] = [
            [19.4868183, 19.4868202, 19.4868202, 10.772048, 10.7720499, 10.772049],
            [9.65345573, 10.0280113, 9.89540005, 7.898736, 8.00818157, 7.96943235],
            [7.0178256, 7.11218834, 6.83454752, 6.2619071, 6.32880211, 6.21725273],
            [4.82126474, 4.79299593, 5.15593958, 4.92470932, 4.96079779, 5.0055151],
            [4.49228907, 4.59049034, 4.37973642, 4.26962519, 4.32521534, 4.25034714],
            [3.55867314, 3.63687849, 3.63180017, 3.64353514, 3.68737102, 3.64132094]
        ]
        let audio = AudioLevels()
        for frame in expected.indices {
            let end = (frame + 1) * 735
            let pcm = ((end - 1024)..<end).map { i -> Float in
                if i < 0 { return 0 }
                let phase = i * 17 + (i / 49) * 5
                let signedByte = phase % 97 - 48
                return Float(signedByte) / 128
            }
            audio.update(left: pcm, right: pcm, sampleRate: 44100, fps: 60, frame: frame)
            let actual = [audio.bass, audio.mid, audio.treb, audio.bassAtt, audio.midAtt, audio.trebAtt]
            for (value, reference) in zip(actual, expected[frame]) {
                #expect(abs(value - reference) < 0.001)
            }
        }
    }

    @Test func steadyToneSettlesNearOne() {
        let audio = AudioLevels(), tone = sine(100)
        for frame in 0..<600 { audio.update(left: tone, right: tone, sampleRate: 44100, fps: 60, frame: frame) }
        #expect(abs(audio.bass - 1) < 0.05)
        #expect(abs(audio.bassAtt - 1) < 0.05)
    }

    @Test func beatRaisesItsBand() {
        let audio = AudioLevels(), quiet = sine(100, amplitude: 0.05), loud = sine(100, amplitude: 0.8)
        for frame in 0..<300 { audio.update(left: quiet, right: quiet, sampleRate: 48000, fps: 60, frame: frame) }
        audio.update(left: loud, right: loud, sampleRate: 48000, fps: 60, frame: 300)
        #expect(audio.bass > 3)
    }

    @Test func waveformIsInByteScale() {
        let audio = AudioLevels(), full = [Float](repeating: 1, count: 1024)
        audio.update(left: full, right: full.map { -$0 }, sampleRate: 44100, fps: 60, frame: 0)
        #expect(audio.waveLeft[10] == 127)
        #expect(audio.waveRight[10] == -128)
    }
}
