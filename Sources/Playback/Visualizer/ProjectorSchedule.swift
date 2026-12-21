import Foundation

/// Milliseconds on the sender's monotonic clock. The deadline refers to
/// the first stereo frame, even when several blocks leave in one burst.
public struct ProjectorSchedule: Sendable {
    public private(set) var lead: Int64 = 100
    public private(set) var next: Int64?
    public init() {}

    public mutating func update(requested: Int) {
        lead = Int64(max(40, min(240, requested)))
    }

    public mutating func reset() { next = nil }

    public mutating func due(now: Int64) -> Int64? {
        if next.map({ $0 < now - 60 }) ?? true { next = now + lead }
        guard let next, next <= now + lead else { return nil }
        return next
    }

    public mutating func advance(from time: Int64) { next = time + 20 }

    /// Keep a continuous playout timeline for process-tap audio. This
    /// source cannot be read ahead. Slew its target rather than insert gaps.
    public mutating func captured(now: Int64, backlog: Int64) -> Int64 {
        let target = now + lead - backlog
        let delta = target - (next ?? target)
        let at = abs(delta) > 100 ? target : (next ?? target) + max(-1, min(1, delta))
        advance(from: at)
        return at
    }

    public static func packet(_ pcm: Data, frame: Int64, sent: Int64, playAt: Int64?) -> Data {
        var result = Data(capacity: pcm.count + (playAt == nil ? 16 : 24))
        func append(_ value: Int64) {
            var big = value.bigEndian
            withUnsafeBytes(of: &big) { result.append(contentsOf: $0) }
        }
        append(frame)
        append(sent)
        if let playAt { append(playAt) }
        result.append(pcm)
        return result
    }
}
