import Testing
@testable import MilkDropKit

struct EffectClockTests {
    /// Steps and phases of `count` frames at `hz`, after the first second.
    func run(_ hz: Double, _ rate: Double, count: Int, mixes: Bool = true, jitter: Double = 0) -> [EffectClock.Steps] {
        var clock = EffectClock()
        var steps: [EffectClock.Steps] = []
        for i in 0..<Int(hz) + count {
            let late = [jitter, -jitter, 0][i % 3], frame = Double(i) + late
            steps.append(clock.advance(to: 5 + frame / hz, rate: rate, mixes: mixes))
        }
        return Array(steps.suffix(count))
    }

    @Test func fasterDisplaysMixPictures() {
        for hz in [119.0, 120] {
            let steps = run(hz, 60, count: 120, jitter: 0.2)
            #expect(Set(steps.map(\.times.count)) == [0, 1])
            #expect(steps.allSatisfy { $0.mixes && $0.phase == ($0.times.isEmpty ? 1 : 0.5) })
            #expect(steps.reduce(0) { $0 + $1.times.count } == 60)
        }
        let uneven = run(144, 60, count: 1440).reduce(0) { $0 + $1.times.count }
        #expect(abs(uneven - 600) <= 2)
    }

    @Test func motionIsEvenOnEveryDisplay() {
        for hz in [90.0, 100, 120, 144, 165, 240] {
            var shown: [Double] = [], steps = 0
            for frame in run(hz, 60, count: 600, jitter: 0.1) {
                steps += frame.times.count
                shown.append(Double(steps) + frame.phase)
            }
            let moves = zip(shown.dropFirst(), shown).map { $0 - $1 }
            #expect(moves.allSatisfy { abs($0 - 60 / hz) < 0.02 }, "\(hz) Hz")
        }
    }

    @Test func slowerDisplaysRunSeveralSteps() {
        #expect(run(30, 60, count: 90, jitter: 0.1).allSatisfy { $0.times.count == 2 && !$0.mixes && $0.phase == 1 })
        #expect(run(20, 60, count: 60).allSatisfy { $0.times.count == 3 })
        #expect(run(10, 60, count: 30).allSatisfy { $0.times.count == 4 })
    }

    @Test func equalRatesKeepOneStep() {
        for hz in [59.94, 60, 61] { #expect(run(hz, 60, count: 300, jitter: 0.25).allSatisfy { $0.times.count == 1 && $0.phase == 1 }) }
        #expect(run(120, 0, count: 50).allSatisfy { $0.times.count == 1 && !$0.mixes })
        // A device that cannot mix pictures.
        #expect(run(60, 30, count: 50, mixes: false).allSatisfy { $0.times.count == 1 && !$0.mixes })
    }

    @Test func skippedFramesAndPauses() {
        var clock = EffectClock(), now = 1.0
        for _ in 0..<60 { _ = clock.advance(to: now, rate: 60, mixes: true); now += 1.0 / 60 }
        #expect(clock.advance(to: now + 1.0 / 60, rate: 60, mixes: true).times.count == 2)
        #expect(clock.advance(to: now + 5, rate: 60, mixes: true) == .init(times: [now + 5]))
        #expect(clock.advance(to: 1, rate: 60, mixes: true) == .init(times: [1]))
    }
}
