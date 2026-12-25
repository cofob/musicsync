import Foundation
import Metal

/// What the preset cache keeps of one preset, made as the app makes it (`PresetPrecompiler`): whether it compiles,
/// its picture and its measures on the demo track.
public final class PresetBaker: @unchecked Sendable {
    public struct Result: Codable, Sendable {
        public var status: PresetCacheManifest.Status
        /// `CompiledPreset.shaders`, the warp's first.
        public var shaders: [String] = []
        public var look: PresetLook?
        public var flash: FlashReport?
    }

    private let device: MTLDevice

    /// `texts`: gets the Metal text of each shader (`<name>.metal`).
    public init?(texts: URL) {
        guard let device = MTLCreateSystemDefaultDevice() else { return nil }
        self.device = device
        CompiledPreset.useShaders(from: nil, texts: texts)
    }

    /// Writes the texts of the shaders of the preset file `url` for a variant and returns their names (`CompiledPreset.shaders`). Empty: the
    /// preset does not load in that mode.
    public func shaders(_ url: URL, _ variant: PresetVariant) async -> [String] {
        guard let preset = try? PresetFile.load(url, compatibility: variant.compatibility) else { return [] }
        return (try? await CompiledPreset.compile(preset, device: device, profile: variant.profile, onlyTexts: true).shaders.filter { !$0.isEmpty }) ?? []
    }

    /// Compiles, renders and measures the preset file `url`; the picture goes to `thumbnail` (JPEG). Blocks a thread
    /// while it renders.
    public func bake(_ url: URL, thumbnail: URL) async -> Result {
        do {
            let preset = try PresetFile.load(url)
            let equations = try PresetEquations(preset, globals: EELGlobals(), frame: FrameGlobals())
            let geometry = try PresetGeometry(preset, globals: EELGlobals(), frame: FrameGlobals())
            let waveErrors = geometry.waves.flatMap { $0.eq.scope.skipped + $0.pointScope.skipped }
            let skipped = equations.scope.skipped + equations.pixelScope.skipped + geometry.shapes.flatMap(\.eq.scope.skipped) + waveErrors
            let compiled = try await CompiledPreset.compile(preset, device: device)
            let entry = PresetLibrary.Entry(name: preset.name, url: url, isBuiltIn: false, category: "")
            let thumbnails = PresetThumbnails(folder: thumbnail.deletingLastPathComponent())
            try thumbnails.make(compiled, entry: entry, device: device)
            try? FileManager.default.removeItem(at: thumbnail)
            try FileManager.default.moveItem(at: thumbnails.url(entry), to: thumbnail)
            let measure = try PresetMeasurer.measure(compiled, device: device)
            return Result(status: .init(ok: true, fallbacks: compiled.fallbacks, skipped: skipped), shaders: compiled.shaders, look: measure.look, flash: measure.flash)
        } catch {
            return Result(status: .init(ok: false, error: String(describing: error).prefix(600).description))
        }
    }
}
