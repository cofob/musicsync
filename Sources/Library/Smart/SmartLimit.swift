import Foundation
import Recommend

extension SmartPlaylist {
    /// Applies the limit to rows in their query order (shuffled first for a random pick).
    package static func limited(_ rows: [(id: String, duration: Int, size: Int64)], _ playlist: SmartPlaylist) -> SmartPlaylist.Matches {
        let limit = playlist.limit
        var rows = rows
        if limit.isOn && limit.by == .random {
            var random = SeededRandom(seed: playlist.seed)
            rows.shuffle(using: &random)
        }
        var out = SmartPlaylist.Matches()
        let amount = max(0, limit.amount)
        for row in rows {
            if limit.isOn {
                let full = switch limit.unit {
                case .songs: Double(out.ids.count + 1) > amount
                case .minutes: Double(out.duration + row.duration) > amount * 60
                case .hours: Double(out.duration + row.duration) > amount * 3600
                case .megabytes: Double(out.size + row.size) > amount * 1_000_000
                case .gigabytes: Double(out.size + row.size) > amount * 1_000_000_000
                }
                if full { break }
            }
            out.ids.append(row.id)
            out.duration += row.duration
            out.size += row.size
        }
        return out
    }
}
