import Foundation
import Playback
import Testing

@Suite struct ProjectorScheduleTests {
    @Test func driftAndStalls() {
        var timing = ProjectorSchedule()
        #expect(timing.due(now: 100) == 200)
        timing.advance(from: 200)
        #expect(timing.due(now: 119) == nil)
        #expect(timing.due(now: 123) == 220)
        timing.update(requested: 5000)
        #expect(timing.lead == 240)
        #expect(timing.due(now: 124) == 220)
        #expect(timing.due(now: 900) == 1140)
        timing.reset()
        timing.update(requested: -1)
        #expect(timing.captured(now: 1000, backlog: 20) == 1020)
        #expect(timing.captured(now: 1000, backlog: 0) == 1040)
        #expect(timing.captured(now: 1024, backlog: 0) == 1061)
    }

    @Test func wireCompatibility() {
        let pcm = Data(repeating: 7, count: 3840)
        let legacy = ProjectorSchedule.packet(pcm, frame: 960, sent: 700, playAt: nil)
        let timed = ProjectorSchedule.packet(pcm, frame: 960, sent: 700, playAt: 800)
        #expect(legacy.count == 3856)
        #expect(timed.count == 3864)
        #expect(legacy.prefix(16) == timed.prefix(16))
        #expect(Array(timed[16..<24]) == [0,0,0,0,0,0,3,32])
        #expect(timed.suffix(3840) == pcm)
    }
}
