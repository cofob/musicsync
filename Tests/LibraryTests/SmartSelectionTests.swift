import Foundation
import Testing
import Library

struct SmartSelectionTests {
    @Test func sharedRecordingAndUserPins() {
        var settings = SmartSettings()
        settings.favorites.isOn = true
        settings.playlists.isOn = true
        settings.budgetGB = 1
        let chosen = SmartSelection.choose([.favorites: ["a", "a", "b"], .playlists: ["pin", "b", "c"]], settings: settings,
            lastPlayed: ["b": Date()], freeDisk: nil, onDisk: 0, id: { $0 }, cost: { $0 == "pin" ? 0 : 800_000_000 })
        #expect(chosen.songs == [.favorites: ["b"], .playlists: ["pin", "b"]])
        #expect(chosen.bytes == 800_000_000)
    }

    @Test func diskPressure() {
        var settings = SmartSettings()
        settings.recentAlbums.isOn = true
        let chosen = SmartSelection.choose([.recentAlbums: ["a", "b", "c"]], settings: settings, lastPlayed: [:],
            freeDisk: SmartSelection.reserveBytes - 42, onDisk: 49, id: { $0 }, cost: { $0 == "a" ? Int64.max : 7 })
        #expect(chosen.songs == [.recentAlbums: ["b"]])
        #expect(chosen.bytes == 7)
    }
}
