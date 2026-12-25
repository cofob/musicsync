#if canImport(CryptoKit)
import CryptoKit
#endif
import Foundation

/// What is wrong with a preset's own file, so that it cannot look as its author saw it.
public enum PresetDefect: String, Codable, CaseIterable, Sendable {
    /// A block of equations does not compile, or lines are missing from it.
    case code
    /// A shader is missing, cut, or original MilkDrop cannot compile it.
    case shader
    /// A shader reads an image that does not come with the app.
    case image
    /// The picture stays one color.
    case blank

    public var title: String {
        switch self {
        case .code: "Part of its code is damaged"
        case .shader: "A shader is missing or does not compile"
        case .image: "It needs an image that is not included"
        case .blank: "It shows an empty picture"
        }
    }
}

/// The presets known as broken, by the content of their files (`BrokenPresets.json`, from `scripts/broken-presets.py`).
public struct BrokenPresets: Sendable {
    struct File: Codable {
        struct Item: Codable { var name: String; var reasons: [PresetDefect] }
        var version: Int
        var presets: [String: Item]
    }

    public static let bundled = BrokenPresets(MilkDropResources.brokenPresets.flatMap { try? Data(contentsOf: $0) })

    private let reasons: [String: [PresetDefect]]
    private let names: Set<String>

    init(_ data: Data?) {
        let file = data.flatMap { try? JSONDecoder().decode(File.self, from: $0) }
        let presets = file?.version == 1 ? file?.presets ?? [:] : [:]
        reasons = presets.mapValues(\.reasons)
        names = Set(presets.values.map { Self.plain($0.name) })
    }

    /// Reads the file only when a broken preset has its name.
    public func defects(_ url: URL, digest: (URL) -> String? = BrokenPresets.digest) -> [PresetDefect] {
        guard names.contains(Self.plain(url.deletingPathExtension().lastPathComponent)) else { return [] }
        return digest(url).flatMap { reasons[$0] } ?? []
    }

    /// The Windows app numbers the presets of packs ("00012 - name") and cuts long names.
    private static func plain(_ name: String) -> String {
        let numbered = name.dropFirst(5).hasPrefix(" - ") && name.prefix(5).allSatisfy(\.isNumber)
        return String(name.dropFirst(numbered ? 8 : 0).lowercased().prefix(130))
    }

    /// The first 16 hex digits of the file's SHA-256.
    public static func digest(_ url: URL) -> String? {
        #if canImport(CryptoKit)
        guard let data = try? Data(contentsOf: url) else { return nil }
        return SHA256.hash(data: data).prefix(8).map { String(format: "%02x", $0) }.joined()
        #else
        return nil  // The Windows app looks them up itself.
        #endif
    }
}
