import Foundation

/// The preset cache for the platforms without Metal, next to the manifest of its set: `windows.json.gz`, and `gles.json.gz` for the
/// projector and the web library. It is small, since those load a preset at a time or have little memory.
///
/// All parts but `milk` and `picture` are compressed (DEFLATE without a header).
public struct PresetCatalog: Codable, Equatable, Sendable {
    /// The number of a chunk in `chunks`, the first byte in it and the length.
    public typealias Place = [Int]

    public struct Shader: Codable, Equatable, Sendable {
        /// The file that the renderer looks for. Presets with the same text share it.
        public var name: String
        public var place: Place
    }

    public struct Preset: Codable, Equatable, Sendable {
        public var name: String
        /// The number of its category in `categories`.
        public var category: Int
        /// Only when the preset does not load.
        public var error: String?
        public var defects: [PresetDefect]?
        public var picture: Place?
        /// Mood (arousal, valence, tension), flashes in a second (general, red, whole screen) and 1 when those are safe, as `md_measure_end`
        /// gives them.
        public var measure: [Double]?
        /// Of the `.milk` file. Windows only, as the two below.
        public var sha256: String?
        public var milk: Place?
        /// Compiled for Direct3D 11.
        public var shaders: [Shader]?
        /// The first 16 digits of the SHA-256 of the `.milk` file, to find a preset by its content under any name. Windows has all digits.
        public var id: String?
        /// For OpenGL ES: the preset with its translated shaders, or its `.milk` file. The renderer takes both.
        public var gles: Place?
    }

    public enum Platform: String, CaseIterable, Sendable { case windows, gles }

    public var format = PresetCacheFormat.format
    public var renderer = PresetCacheFormat.renderer
    public var categories: [String]
    public var chunks: [String]
    public var presets: [Preset]

    /// `shaders`: the names and parts of the compiled shaders of a preset for Direct3D 11, `gles`: its part for OpenGL ES, both by
    /// the number of the preset in `manifest`.
    public init(_ platform: Platform, _ manifest: PresetCacheManifest, shaders: [Int: [(name: String, part: PresetCacheManifest.Part)]] = [:],
                gles: [Int: PresetCacheManifest.Part] = [:], defects: (PresetCacheManifest.Entry) -> [PresetDefect] = { _ in [] }) {
        var categories: [String] = [], chunks: [String] = [], numbers: [String: Int] = [:]
        func number(_ name: String, _ list: inout [String]) -> Int {
            if let known = numbers[name] { return known }
            list.append(name)
            numbers[name] = list.count - 1
            return list.count - 1
        }
        func place(_ part: PresetCacheManifest.Part?) -> Place? { part.map { [number($0.chunk, &chunks), $0.offset, $0.length] } }
        presets = manifest.presets.enumerated().map { i, entry in
            let bad = defects(entry)
            var preset = Preset(name: entry.name, category: number(entry.category, &categories), error: entry.status.ok ? nil : entry.status.error ?? "",
                                defects: bad.isEmpty ? nil : bad, picture: place(entry.parts["thumb"]))
            if let look = entry.look, let flash = entry.flash {
                let mood = look.mood
                preset.measure = [mood.arousal, mood.valence, mood.tension, flash.general, flash.red, flash.screen, flash.isSafe ? 1 : 0]
                    .map { ($0 * 1e5).rounded() / 1e5 }
            }
            switch platform {
            case .windows:
                (preset.sha256, preset.milk) = (entry.sha256, place(entry.parts["milk"]))
                preset.shaders = shaders[i]?.compactMap { shader in place(shader.part).map { Shader(name: shader.name, place: $0) } }
            case .gles: (preset.id, preset.gles) = (String(entry.sha256.prefix(16)), place(gles[i]))
            }
            return preset
        }
        (self.categories, self.chunks) = (categories, chunks)
    }
}
