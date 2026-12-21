#if os(Android)
// Importing Foundation solely for this small set of string operations
// pulls the entire internationalization data set into the Android APK.
enum PresetWhitespace { case whitespaces }

extension StringProtocol {
    func trimmingCharacters(in _: PresetWhitespace) -> String {
        var part = self[...]
        while part.first?.isWhitespace == true { part = part.dropFirst() }
        while part.last?.isWhitespace == true { part = part.dropLast() }
        return String(part)
    }

    func range(of part: String) -> Range<Index>? { firstRange(of: part) }

    func replacingOccurrences(of part: String, with replacement: String) -> String {
        var remaining = self[...], result = ""
        while !part.isEmpty, let range = remaining.firstRange(of: part) {
            result += remaining[..<range.lowerBound]
            result += replacement
            remaining = remaining[range.upperBound...]
        }
        result += remaining
        return result
    }
}
#endif
