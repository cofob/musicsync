import CryptoKit
import Foundation

/// `index.json` of the preset cache: the sets in it, and the newest for each renderer version.
public struct PresetCacheIndex: Codable, Equatable, Sendable {
    public struct Dataset: Codable, Equatable, Sendable {
        public var id: String
        public var renderer: Int
        public var created: String
        /// Path of `manifest.json.gz`, from the cache's root.
        public var manifest: String
        public var presets: Int
        public var bytes: Int
        /// Paths of the lists for the other platforms, by `PresetCatalog.Platform`.
        public var catalogs: [String: String]?

        public init(id: String, renderer: Int, created: String, manifest: String, presets: Int, bytes: Int, catalogs: [String: String]? = nil) {
            (self.id, self.renderer, self.created, self.manifest, self.presets, self.bytes) = (id, renderer, created, manifest, presets, bytes)
            self.catalogs = catalogs
        }
    }

    public var format = PresetCacheFormat.format
    public var datasets: [Dataset] = []
    /// Renderer version ("1") → dataset id.
    public var latest: [String: String] = [:]

    public init() {}
}

/// One set of the preset cache: every preset with its compile status and measures, and where its parts are in the
/// chunks (`chunks/<sha256>.bin`, which are just the parts one after another).
public struct PresetCacheManifest: Codable, Equatable, Sendable {
    public struct Part: Codable, Hashable, Sendable {
        public var chunk: String
        public var offset: Int
        public var length: Int
        public var sha256: String
    }

    public struct Status: Codable, Equatable, Sendable {
        public var ok: Bool
        /// `CompiledPreset.fallbacks`.
        public var fallbacks: [String] = []
        /// Equation blocks left out (`EELScope.skipped`).
        public var skipped: [String] = []
        public var error: String?

        public init(ok: Bool, fallbacks: [String] = [], skipped: [String] = [], error: String? = nil) {
            (self.ok, self.fallbacks, self.skipped, self.error) = (ok, fallbacks, skipped, error)
        }
    }

    public struct Entry: Codable, Equatable, Sendable {
        public var name: String
        /// "builtin" or "cream-of-the-crop".
        public var pack: String
        public var category: String
        /// Of the `.milk` file.
        public var sha256: String
        public var size: Int
        public var mtime: Double
        public var status: Status
        public var look: PresetLook?
        public var flash: FlashReport?
        /// "milk", "thumb".
        public var parts: [String: Part]

        public init(name: String, pack: String, category: String, sha256: String, size: Int, mtime: Double, status: Status,
                    look: PresetLook?, flash: FlashReport?, parts: [String: Part]) {
            (self.name, self.pack, self.category, self.sha256, self.size, self.mtime) = (name, pack, category, sha256, size, mtime)
            (self.status, self.look, self.flash, self.parts) = (status, look, flash, parts)
        }
    }

    public struct Texture: Codable, Equatable, Sendable {
        public var name: String
        public var part: Part
        public init(name: String, part: Part) { (self.name, self.part) = (name, part) }
    }

    public struct Chunk: Codable, Equatable, Sendable {
        public var id: String
        public var bytes: Int
        /// "<group>/<category>": "milk/Dancer", "thumbs/Built-in", "shaders.ios.exact/Fractal", "gles/Dancer", "textures/".
        public var group: String
    }

    public var format = PresetCacheFormat.format
    public var renderer = PresetCacheFormat.renderer
    public var presets: [Entry]
    public var textures: [Texture]
    public var chunks: [Chunk]
    /// Not in the file: `PresetCDN.manifest` adds the list of this platform.
    public var shaders: PresetShaderList?

    public init(presets: [Entry], textures: [Texture], chunks: [Chunk]) {
        (self.presets, self.textures, self.chunks) = (presets, textures, chunks)
    }

    public static func sha256(_ data: Data) -> String {
        SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
    }

    /// Bytes to the device per category: `.milk`, picture and the shaders of `variant`, each for the first category that has it.
    public func bytes(_ variant: PresetVariant = .performance) -> [String: Int] {
        let own = shaders?.presets[variant.rawValue] ?? []
        var sum: [String: Int] = [:], known = Set<Int>()
        for (i, entry) in presets.enumerated() {
            sum[entry.category, default: 0] += entry.parts.values.map(\.length).reduce(0, +)
            for shader in own.indices.contains(i) ? own[i] : [] where known.insert(shader).inserted {
                sum[entry.category]! += shaders!.places[shader][2]
            }
        }
        return sum
    }
}

/// The compiled Metal shaders of a set for one system: `macos.json.gz` or `ios.json.gz` next to its manifest. Their parts are compressed
/// (DEFLATE without a header).
public struct PresetShaderList: Codable, Equatable, Sendable {
    public var format = PresetCacheFormat.format
    public var renderer = PresetCacheFormat.renderer
    public var chunks: [String]
    /// The names of the shaders (`CompiledPreset.shaders`), and where each is: the number of its chunk, its first byte there and its length.
    public var names: [String]
    public var places: [PresetCatalog.Place]
    /// By `PresetVariant`, for each preset in the order of the manifest: the numbers of its shaders. Presets with the same text share them.
    public var presets: [String: [[Int]]]

    /// Whether every number in it has something to point at.
    public var isWhole: Bool {
        format == PresetCacheFormat.format && renderer == PresetCacheFormat.renderer && names.count == places.count
            && names.allSatisfy { !$0.isEmpty && $0.allSatisfy(\.isHexDigit) }
            && places.allSatisfy { $0.count == 3 && chunks.indices.contains($0[0]) && $0[1] >= 0 && $0[2] >= 0 }
            && presets.values.allSatisfy { $0.allSatisfy { $0.allSatisfy(names.indices.contains) } }
    }

    /// `shaders`: by variant, the names of each preset. One without a part is left out, and the device then compiles it.
    public init(_ shaders: [PresetVariant: [[String]]], parts: [String: PresetCacheManifest.Part]) {
        let known = parts.sorted { $0.key < $1.key }
        let numbers = Dictionary(uniqueKeysWithValues: known.enumerated().map { ($1.key, $0) })
        let files = Set(known.map(\.value.chunk)).sorted()
        let order = Dictionary(uniqueKeysWithValues: files.enumerated().map { ($1, $0) })
        (chunks, names) = (files, known.map(\.key))
        places = known.map { [order[$0.value.chunk]!, $0.value.offset, $0.value.length] }
        presets = Dictionary(uniqueKeysWithValues: shaders.map { ($0.key.rawValue, $0.value.map { $0.compactMap { numbers[$0] } }) })
    }
}

/// Packs parts into chunks the same way every time: by group and category, then key, cut at `limit` bytes. Equal
/// parts give equal chunks, so a new set reuses the chunks of the last one where nothing changed.
public enum PresetCachePacker {
    public struct Item: Sendable {
        public var group: String, category: String, key: String
        public var read: @Sendable () throws -> Data
        public init(group: String, category: String, key: String, read: @escaping @Sendable () throws -> Data) {
            (self.group, self.category, self.key, self.read) = (group, category, key, read)
        }
    }

    public static let limit = 32 << 20

    /// A part for each item, in their order, and the chunks; `write(id, bytes)` gets each chunk once.
    public static func pack(_ items: [Item], limit: Int = limit, write: (String, Data) throws -> Void) throws
        -> (parts: [PresetCacheManifest.Part], chunks: [PresetCacheManifest.Chunk]) {
        var parts = [PresetCacheManifest.Part?](repeating: nil, count: items.count)
        var chunks: [PresetCacheManifest.Chunk] = []
        var buffer = Data(), pending: [(index: Int, offset: Int, length: Int, sha256: String)] = [], group = ""
        func flush() throws {
            guard !buffer.isEmpty else { return }
            let id = PresetCacheManifest.sha256(buffer)
            if !chunks.contains(where: { $0.id == id }) {
                try write(id, buffer)
                chunks.append(.init(id: id, bytes: buffer.count, group: group))
            }
            for p in pending { parts[p.index] = .init(chunk: id, offset: p.offset, length: p.length, sha256: p.sha256) }
            buffer = Data()
            pending = []
        }
        let order = items.indices.sorted { (items[$0].group, items[$0].category, items[$0].key) < (items[$1].group, items[$1].category, items[$1].key) }
        for i in order {
            let item = items[i], bucket = item.group + "/" + item.category
            if bucket != group { try flush(); group = bucket }
            let data = try item.read()
            if !buffer.isEmpty, buffer.count + data.count > limit { try flush() }
            pending.append((i, buffer.count, data.count, PresetCacheManifest.sha256(data)))
            buffer.append(data)
        }
        try flush()
        return (parts.map { $0! }, chunks)
    }
}
