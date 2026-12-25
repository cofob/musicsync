#if !os(Android) && !os(WASI)
import Foundation
#endif

/// The texts of presets are read as bytes. Swift compares whole characters, which is slow on small devices, and Foundation
/// makes UTF-16 first. Only the parts that are not ASCII go through the functions for characters.
extension String {
    init(_ bytes: UnsafeBufferPointer<UInt8>, _ range: Range<Int>) {
        self = String(decoding: UnsafeBufferPointer(rebasing: bytes[range]), as: UTF8.self)
    }

    /// Whether the text has these bytes.
    func hasBytes(_ part: StaticString) -> Bool {
        var text = self
        return text.withUTF8 { $0.first(part, from: 0) != nil }
    }
}

extension UnsafeBufferPointer<UInt8> {
    /// Where these bytes are for the first time.
    func first(_ part: StaticString, from start: Int) -> Int? {
        let count = part.utf8CodeUnitCount, wanted = part.utf8Start
        guard count > 0, self.count - start >= count else { return nil }
        let head = wanted[0]
        for i in start...(self.count - count) where self[i] == head {
            var k = 1
            while k < count, self[i + k] == wanted[k] { k += 1 }
            if k == count { return i }
        }
        return nil
    }

    /// The range without spaces and tabs at its ends.
    func trimmed(_ range: Range<Int>) -> Range<Int> {
        var (low, high) = (range.lowerBound, range.upperBound)
        while low < high, self[low] == 32 || self[low] == 9 { low += 1 }
        while low < high, self[high - 1] == 32 || self[high - 1] == 9 { high -= 1 }
        return low..<high
    }

    /// The text of the range without white space at its ends.
    func trimmedText(_ range: Range<Int>) -> String {
        let range = trimmed(range)
        guard let first = range.first, self[first] | self[range.upperBound - 1] >= 0x80 else { return String(self, range) }
        return String(self, range).trimmingCharacters(in: .whitespaces)
    }

    /// The end of the line that starts at `i`, and the start of the next one. These are the line breaks of `Character.isNewline`.
    func line(from i: Int) -> (end: Int, next: Int) {
        var i = i
        while i < count {
            let byte = self[i]
            if (10...13).contains(byte) { return (i, i + 1) }
            if byte == 0xC2, i + 1 < count, self[i + 1] == 0x85 { return (i, i + 2) }
            if byte == 0xE2, i + 2 < count, self[i + 1] == 0x80, self[i + 2] == 0xA8 || self[i + 2] == 0xA9 { return (i, i + 3) }
            i += 1
        }
        return (i, i)
    }
}
