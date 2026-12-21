import Foundation

/// Shared selection algorithm. Each platform supplies the cost of a recording on
/// its filesystem. A recording kept by the listener has no additional cost.
public enum SmartSelection {
    public static let reserveBytes: Int64 = 2_000_000_000

    public static func choose<Track>(_ candidates: [SmartRule: [Track]], settings: SmartSettings,
                                     lastPlayed: [String: Date], freeDisk: Int64?, onDisk: Int64,
                                     id: (Track) -> String, cost: (Track) -> Int64)
        -> (songs: [SmartRule: [Track]], bytes: Int64) {
        var chosen: [SmartRule: [Track]] = [:]
        var rank: [String: Int] = [:]
        var costs: [String: Int64] = [:]
        for rule in SmartRule.allCases where settings[rule].isOn {
            let budget = SmartSettings.bytes(settings[rule].budgetGB)
            var used: Int64 = 0, seen = Set<String>(), list: [Track] = []
            for (i, song) in (candidates[rule] ?? []).enumerated() {
                let key = id(song)
                guard seen.insert(key).inserted else { continue }
                let size = max(0, cost(song))
                guard size <= budget - used else { continue }
                used += size
                list.append(song)
                rank[key] = min(rank[key] ?? i, i)
                costs[key] = size
            }
            chosen[rule] = list
        }

        // Files exclusively managed by rules free their space when they go.
        var room = SmartSettings.bytes(settings.budgetGB)
        if let freeDisk {
            let available = max(0, onDisk).addingReportingOverflow(max(0, freeDisk))
            if !available.overflow { room = min(room, max(0, available.partialValue - reserveBytes)) }
        }

        let order = costs.keys.sorted { a, b in
            let x = lastPlayed[a] ?? .distantPast, y = lastPlayed[b] ?? .distantPast
            if x != y { return x > y }
            if rank[a] != rank[b] { return rank[a] ?? 0 < rank[b] ?? 0 }
            return a < b
        }
        var keep = Set<String>(), used: Int64 = 0
        for key in order {
            guard let size = costs[key], size <= room - used else { continue }
            used += size
            keep.insert(key)
        }
        return (chosen.mapValues { $0.filter { keep.contains(id($0)) } }, used)
    }
}
