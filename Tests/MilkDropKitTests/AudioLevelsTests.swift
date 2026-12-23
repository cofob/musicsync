import Foundation
@testable import MilkDropKit
import Testing

@Suite struct AudioLevelsTests {
    #if !canImport(Metal)
    @Test func desktopAnalyzesAt60WhileRenderingAt120() throws {
        let engine = Renderer()
        let preset = PresetFile.parse("[preset00]\nper_frame_1=ticks=ticks+1;", name: "Clock")
        let shader = TranslatedShader(source: "", userTextures: [], blurLevel: 0)
        try engine.show(CompiledPreset(preset, shader, shader, sizes: [[], []], hasFallback: false), blend: 0)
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
    func projectorMatchesTwoDesktopTicks(rate: Double) throws {
        let preset = PresetFile.parse("[preset00]\nper_frame_1=energy=energy+bass;", name: "Pulse")
        let shader = TranslatedShader(source: "", userTextures: [], blurLevel: 0)
        let compiled = CompiledPreset(preset, shader, shader, sizes: [[], []], hasFallback: false)
        let desktop = Renderer(), projector = Renderer()
        let silence = [Float](repeating: 0, count: 1024)
        func draw(_ engine: Renderer, _ samples: [Float], _ now: Double) throws {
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
        func project(_ now: Double) throws {
            projector.projectorStep(active, pcm: pcm, sampleRate: rate, now: now)
            try draw(projector, silence, now)
        }
        try project(2.0 / 60)
        #expect(projector.frame == 3)
        #expect(projector.audio.bassAtt > 0)
        #expect(projector.audio.bassAtt == desktop.audio.bassAtt)
        let energy = active.equations.scope["energy"]
        #expect(energy > 0)
        #expect(energy == desktop.current?.equations.scope["energy"])
        try project(3.0 / 60)
        #expect(projector.frame == 4)
        try project(1)
        #expect(projector.frame == 5)
    }
    #endif

    private func sine(_ hz: Double, rate: Double = 44100, amplitude: Float = 0.5) -> [Float] {
        (0..<AudioLevels.sampleCount).map { amplitude * Float(sin(2 * .pi * hz * Double($0) / rate)) }
    }

    @Test func startsAtZeroWithAttenuatedOne() {
        let audio = AudioLevels()
        #expect(audio.bass == 0 && audio.mid == 0 && audio.treb == 0)
        #expect(audio.bassAtt == 1 && audio.midAtt == 1 && audio.trebAtt == 1)
    }

    /// As in butterchurn: 0 while the long average fades, 1 once it is gone.
    @Test func silenceIsZeroThenOne() {
        let audio = AudioLevels()
        let silence = [Float](repeating: 0, count: 1024)
        audio.update(left: silence, right: silence, sampleRate: 44100, fps: 60, frame: 0)
        #expect(audio.bass == 0)
        for frame in 1..<1500 { audio.update(left: silence, right: silence, sampleRate: 44100, fps: 60, frame: frame) }
        #expect(audio.bass == 1 && audio.treb == 1)
        #expect(audio.waveLeft.allSatisfy { $0 == 0 })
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
