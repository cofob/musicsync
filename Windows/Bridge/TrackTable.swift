import Foundation
import Recommend

/// The library as text: a line per song, fields separated by tabs, in the order of `Swift.Table` in Core/Swift.cs.
enum TrackTable {
    static func read(_ bytes: UnsafeBufferPointer<UInt8>) -> [Track] {
        var names = NameCache(), dates = DateCache()
        return bytes.split(separator: UInt8(ascii: "\n")).compactMap { line in
            let fields = line.split(separator: UInt8(ascii: "\t"), omittingEmptySubsequences: false)
            guard fields.count == 13 else { return nil }
            func text(_ i: Int) -> String { String(decoding: fields[i], as: UTF8.self) }
            func number(_ i: Int) -> Int { Int(text(i)) ?? 0 }
            let album = text(4), year = number(8), duration = number(9)
            return Track(id: text(0), title: text(1), artist: text(2), albumArtist: text(3), albumId: album.isEmpty ? nil : album,
                         genre: text(5), year: year > 0 ? year : nil, duration: duration > 0 ? duration : nil,
                         starred: number(12) != 0, rating: number(10), serverPlays: number(11),
                         created: dates.date(text(6)), lastPlayed: dates.date(text(7)), names: &names)
        }
    }
}

/// Reads the ISO 8601 dates of the server. The usual UTC form does not need the slow formatter.
struct DateCache {
    private var known: [String: Date?] = [:]
    private let seconds = ISO8601DateFormatter()
    private let fractional = ISO8601DateFormatter()

    init() { fractional.formatOptions = [.withInternetDateTime, .withFractionalSeconds] }

    mutating func date(_ text: String) -> Date? {
        if text.isEmpty { return nil }
        if let date = known[text] { return date }
        let date = Self.utc(text) ?? (text.contains(".") ? fractional : seconds).date(from: text)
        known[text] = .some(date)
        return date
    }

    /// "2026-12-25T18:00:00Z" with optional parts of a second.
    static func utc(_ text: String) -> Date? {
        let bytes = Array(text.utf8)
        guard bytes.count >= 20, bytes.last == UInt8(ascii: "Z"), bytes[4] == UInt8(ascii: "-"), bytes[7] == UInt8(ascii: "-"),
              bytes[10] == UInt8(ascii: "T"), bytes[13] == UInt8(ascii: ":"), bytes[16] == UInt8(ascii: ":") else { return nil }
        func number(_ range: Range<Int>) -> Int? {
            var value = 0
            for byte in bytes[range] {
                guard byte >= 48, byte <= 57 else { return nil }
                value = value * 10 + Int(byte - 48)
            }
            return value
        }
        guard let year = number(0..<4), let month = number(5..<7), let day = number(8..<10), let hour = number(11..<13),
              let minute = number(14..<16), let second = number(17..<19), year >= 1970, 1...12 ~= month, 1...31 ~= day,
              hour < 24, minute < 60, second < 60 else { return nil }
        var fraction = 0.0
        if bytes.count > 20 {
            guard bytes[19] == UInt8(ascii: "."), bytes.count <= 30, let digits = number(20..<bytes.count - 1), bytes.count > 21 else { return nil }
            fraction = Double(digits) / pow(10, Double(bytes.count - 21))
        }
        // Days since 1970 in the Gregorian calendar, with years that start in March.
        let y = month > 2 ? year : year - 1, m = (month + 9) % 12
        let days = 365 * y + y / 4 - y / 100 + y / 400 + (153 * m + 2) / 5 + day - 1 - 719_468
        return Date(timeIntervalSince1970: Double(days * 86400 + hour * 3600 + minute * 60 + second) + fraction)
    }
}
