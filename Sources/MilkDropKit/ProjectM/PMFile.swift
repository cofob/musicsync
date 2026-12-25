#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// A `.milk` file as projectM reads it: the case of the keys counts, a key ends at the first space or `=`, and what C's
/// `strtof` cannot read has the default value.
struct PMFile: Sendable {
    private var texts: [String: String] = [:]

    /// nil for an empty file or one with a zero byte.
    init?(_ text: String) {
        let bytes = Array(text.utf8)
        guard !bytes.contains(0) else { return nil }
        for line in bytes.split(whereSeparator: { $0 == 10 || $0 == 13 }) {
            guard let end = line.firstIndex(where: { $0 == 32 || $0 == 61 }), end > line.startIndex else { continue }
            let key = String(decoding: line[..<end], as: UTF8.self)
            if texts[key] == nil { texts[key] = String(decoding: line[(end + 1)...], as: UTF8.self) }
        }
        if texts.isEmpty { return nil }
    }

    func text(_ key: String) -> String? { texts[key] }

    func number(_ key: String, _ missing: Float) -> Float {
        texts[key]?.withCString { text in
            var end: UnsafeMutablePointer<CChar>?
            errno = 0
            let value = strtof(text, &end)
            return end == UnsafeMutablePointer(mutating: text) || errno == ERANGE ? nil : value
        } ?? missing
    }

    func whole(_ key: String, _ missing: Int) -> Int {
        texts[key]?.withCString { text in
            var end: UnsafeMutablePointer<CChar>?
            errno = 0
            let value = strtol(text, &end, 10)
            return end == UnsafeMutablePointer(mutating: text) || errno == ERANGE || Int32(exactly: value) == nil ? nil : Int(value)
        } ?? missing
    }

    func flag(_ key: String, _ missing: Bool) -> Bool { whole(key, missing ? 1 : 0) > 0 }

    /// `PSVERSION` of a stage, 0 for a preset without shaders.
    func shaderVersion(_ stage: ShaderStage) -> Int {
        let version = whole("MILKDROP_PRESET_VERSION", 100)
        return version < 200 ? 0 : whole(version == 200 ? "PSVERSION" : stage == .warp ? "PSVERSION_WARP" : "PSVERSION_COMP", 2)
    }

    /// The lines `prefix1`, `prefix2` … up to the first that is missing, without the mark of shader code.
    func code(_ prefix: String) -> String {
        var result = "", i = 1
        while i <= 99999, let line = texts["\(prefix)\(i)"] {
            result += line.utf8.first == 96 ? String(line.dropFirst()) : line
            result += "\n"
            i += 1
        }
        return result
    }
}
