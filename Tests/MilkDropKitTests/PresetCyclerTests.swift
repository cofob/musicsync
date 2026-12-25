import Foundation
@testable import MilkDropKit
import Testing

@Suite struct PresetCyclerTests {
    private func cycler(shuffle: Bool) -> PresetCycler {
        var c = PresetCycler(random: { 0.5 })
        var o = PresetCycler.Options()
        o.shuffle = shuffle
        o.seconds = 10
        c.setOptions(o)
        c.setNames(["a", "b", "c", "d"])
        return c
    }

    @Test func receiverExclusionsOnlyAffectAutomaticSelection() {
        for shuffle in [true, false] {
            var c = cycler(shuffle: shuffle)
            c.excludeFromRotation(["a", "c", "d"])
            #expect(c.advance(now: 0)?.name == "b")
            #expect(!c.manual)
            #expect(c.select("c", now: 1)?.name == "c")
            #expect(c.manual)
            #expect(c.tick(now: 12)?.name == "b")
            c.excludeFromRotation(Set(c.names))
            #expect(c.advance(now: 23) == nil)
            #expect(c.step(1, now: 24)?.name == "c")
            c.excludeFromRotation([])
            #expect(c.upcoming != nil)
        }
    }

    @Test func favoritesRotateWithoutHidingOtherPresets() {
        for shuffle in [false, true] {
            var c = cycler(shuffle: shuffle)
            var o = c.options
            o.favorites = ["b", "d", "missing"]
            c.setOptions(o)
            #expect(c.names == ["a", "b", "c", "d"])
            #expect(c.automaticNames == ["b", "d"])
            #expect(c.select("c", now: 0)?.name == "c")
            #expect(c.step(1, now: 1)?.name == "b")
            #expect(c.step(-1, now: 2)?.name == "d")
            #expect(o.favorites.contains(c.random(now: 3)?.name ?? ""))
            c.excludeFromRotation(["d"])
            #expect(c.tick(now: 15)?.name == "b")
            c.excludeFromRotation(["b", "d"])
            #expect(c.automaticNames == ["a", "c"])
            #expect(c.advance(now: 16) != nil)
            c.setNames(["a", "c"])
            #expect(c.step(1, now: 17) != nil)
            o.favorites = []
            c.setOptions(o)
            c.excludeFromRotation([])
            c.setNames(["a", "b"])
            #expect(c.automaticNames == ["a", "b"])
        }
    }

    @Test func songWithItsOwnPreset() {
        for shuffle in [false, true] {
            var c = cycler(shuffle: shuffle)
            _ = c.select("b", now: 0)
            var o = c.options
            o.favorites = ["a", "b"]
            o.preferred = SongPresets.name(for: ["CaramellDansen (Original)", nil]).map { _ in "d" }
            #expect(c.follow(o, now: 1)?.name == "d")
            #expect(!c.manual)
            #expect(c.tick(now: 12) == nil)  // it stays
            #expect(c.current == "d")
            #expect(c.step(1, now: 13)?.name != "d")
            #expect(c.manual)
            #expect(c.tick(now: 24)?.name == "d")
            o.preferred = nil
            #expect(o.favorites.contains(c.follow(o, now: 25)?.name ?? ""))
        }
        var c = cycler(shuffle: true)
        _ = c.select("b", now: 0)
        var o = c.options
        (o.cycle, o.preferred) = (false, "d")
        #expect(c.follow(o, now: 1)?.name == "d")
        o.preferred = nil
        #expect(c.follow(o, now: 2)?.name == "b")  // no timer: the user's preset returns
        o.preferred = "missing"
        #expect(c.follow(o, now: 3) == nil || c.current != "missing")
        #expect(SongPresets.name(for: ["Vad heter du", "Supergott"]) == nil)
    }

    @Test func alphabeticalSteps() {
        var c = cycler(shuffle: false)
        #expect(c.select("d", now: 0)?.name == "d")
        #expect(c.upcoming == "a")
        #expect(c.step(1, now: 1)?.name == "a")
        #expect(c.step(-1, now: 2)?.name == "d")
    }

    @Test func timerChangesWhenDue() {
        var c = cycler(shuffle: false)
        _ = c.select("a", now: 0)
        #expect(c.tick(now: 5) == nil)
        #expect(c.tick(now: 11) == .init(name: "b", blend: 2.7))
    }

    @Test func randomShowsTheUpcomingPreset() {
        var c = cycler(shuffle: true)
        let upcoming = c.upcoming
        #expect(c.random(now: 0)?.name == upcoming)
    }

    @Test func droppedCurrentMovesOn() {
        var c = cycler(shuffle: false)
        _ = c.select("b", now: 0)
        #expect(c.drop("b", now: 1)?.name == "c")
        #expect(c.names == ["a", "c", "d"])
    }

    @Test func brokenPresetsAreFoundByContent() {
        let list = BrokenPresets(Data(#"{"version":1,"presets":{"00ff":{"name":"Bad One","reasons":["image","blank"]}}}"#.utf8))
        func defects(_ name: String, _ digest: String) -> [PresetDefect] { list.defects(URL(fileURLWithPath: "/x/\(name).milk")) { _ in digest } }
        #expect(defects("bad one", "00ff") == [.image, .blank] && defects("00012 - Bad One", "00ff") == [.image, .blank])
        #expect(defects("Bad One", "0100") == [] && defects("Other", "00ff") == [])
        #expect(BrokenPresets(nil).defects(URL(fileURLWithPath: "/x/Bad One.milk")) { _ in "00ff" } == [])
        #expect(BrokenPresets(Data(#"{"version":2,"presets":{}}"#.utf8)).defects(URL(fileURLWithPath: "/x/a.milk")) == [])
    }

    @Test func libraryHidesBuiltInOnlyWhenAskedAndHasOwn() throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: dir.appendingPathComponent("Fractal"), withIntermediateDirectories: true)
        try Data("[preset00]\n".utf8).write(to: dir.appendingPathComponent("Fractal/Mine.milk"))
        defer { try? FileManager.default.removeItem(at: dir) }
        let library = PresetLibrary(folders: [dir])
        #expect(library.names(includingBuiltIn: false) == ["Mine"])
        #expect(library.names(includingBuiltIn: true).count > 500)
        #expect(PresetLibrary(folders: []).names(includingBuiltIn: false).count > 500)
    }
}
