import Foundation
import Subsonic

/// What smart downloads keep after one evaluation.
public struct SmartPlan: Equatable, Sendable {
    /// Kept songs of each rule, in the rule's order. Disabled rules have none.
    public var songs: [SmartRule: [Song]] = [:]
    /// Songs that are new to the store, sorted by id.
    public var added: [String] = []
    /// Songs only rules kept that go now, sorted by id.
    public var removed: [String] = []
    /// Bytes the kept songs take that user downloads do not already take.
    public var bytes: Int64 = 0
}

/// Picks the songs smart downloads keep. Pure and deterministic: the same input gives the same plan.
public enum SmartPlanner {
    /// Kept free on the disk.
    public static let reserveBytes: Int64 = SmartSelection.reserveBytes

    /// `candidates`: the songs each rule wants, best first. Each rule takes its best songs within its own budget; when
    /// they do not fit the global budget (or the free disk space less `reserveBytes`), the least recently played go first.
    /// Songs the user keeps cost nothing, as they stay anyway. `estimate` sizes songs that are not downloaded yet.
    public static func plan(_ candidates: [SmartRule: [Song]], settings: SmartSettings, entries: [DownloadEntry],
                            lastPlayed: [String: Date], freeDisk: Int64?, estimate: (Song) -> Int64) -> SmartPlan {
        let stored = Dictionary(entries.map { ($0.id, $0) }) { a, _ in a }
        func cost(_ song: Song) -> Int64 {
            guard let entry = stored[song.id] else { return estimate(song) }
            if entry.isUserKept { return 0 }
            return entry.state == .done ? entry.size : estimate(entry.song)
        }

        let onDisk = entries.reduce(Int64(0)) { $0 + (!$1.isUserKept && $1.state == .done ? $1.size : 0) }
        let chosen = SmartSelection.choose(candidates, settings: settings, lastPlayed: lastPlayed, freeDisk: freeDisk,
                                           onDisk: onDisk, id: \.id, cost: cost)
        let keep = Set(chosen.songs.values.flatMap { $0.map(\.id) })
        return SmartPlan(
            songs: chosen.songs,
            added: keep.filter { stored[$0] == nil }.sorted(),
            removed: entries.filter { !$0.isUserKept && !$0.smartRules.isEmpty && !keep.contains($0.id) }.map(\.id).sorted(),
            bytes: chosen.bytes)
    }
}
