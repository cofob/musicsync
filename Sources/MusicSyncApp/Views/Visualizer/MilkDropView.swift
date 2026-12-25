import Foundation
import MilkDropKit
import Support
import SwiftUI

/// MilkDrop presets, rendered natively by `MilkDropKit` from the tap's samples.
typealias MilkDrop = MilkDropController

extension MilkDropController {
    /// The user's presets: `.milk` files (imported, or put there by hand), and images they name.
    nonisolated static var userFolder: URL { Paths.appSupport("Visualizer Presets") }
    /// Packs downloaded in Settings > Visualizer, one folder per category.
    nonisolated static var downloadedFolder: URL { userFolder.appendingPathComponent("Downloaded", isDirectory: true) }

    /// Pictures of the presets on the demo track, for the preset browser.
    nonisolated static var thumbnailFolder: URL { Paths.caches("MilkDrop", "Thumbnails") }
    /// Which presets compile and which do not (`CompileIndex`).
    nonisolated static var compileIndex: URL { Paths.caches("MilkDrop").appendingPathComponent("compiled.json") }
    /// What the demo track showed of each preset: look, mood and flashes (`PresetMeasures`).
    nonisolated static var measuresFile: URL { Paths.caches("MilkDrop").appendingPathComponent("measures.json") }
    nonisolated static var presetFolders: [URL] { [downloadedFolder, userFolder] }

    static func app() -> MilkDropController {
        MilkDropController(folders: presetFolders, textureFolders: [userFolder], index: compileIndex, measures: measuresFile)
    }

    /// Compiles and measures presets ahead in the background; one for the whole app.
    @MainActor static let precompiler = PresetPrecompiler(folders: presetFolders, index: compileIndex,
                                                          thumbnails: thumbnailFolder, textureFolders: [userFolder], measures: measuresFile)

    nonisolated static var cachePlaces: PresetCDN.Places {
        PresetCDN.Places(downloads: downloadedFolder, thumbnails: thumbnailFolder, index: compileIndex, measures: measuresFile)
    }

    @MainActor private static var cacheManifest: Task<PresetCacheManifest?, Never>?
    @MainActor private static var fetches: [PresetVariant: Task<Void, Never>] = [:]

    /// The preset cache's set for this build (`PresetCDN`), fetched once per launch; nil when there is none or it
    /// cannot be reached. Without the user's consent: nil, and `ask` asks for it.
    @MainActor static func cachedPresets(ask: Bool = false) async -> PresetCacheManifest? {
        guard ask ? await NetworkConsent.request(.presetCache) : NetworkConsent.allowed(.presetCache) else { return nil }
        let task = cacheManifest ?? Task { try? await PresetCDN().manifest() }
        cacheManifest = task
        return await task.value
    }

    /// The mode and the profile that this device shows.
    static var variant: PresetVariant {
        let d = UserDefaults.app
        return PresetVariant(Compatibility(rawValue: d.integer(forKey: VisualizerSettings.compatibility)) ?? .original,
                             (d.object(forKey: VisualizerSettings.renderProfile) as? Int).flatMap(RenderProfile.init) ?? VisualizerSettings.defaultRenderProfile)
    }

    /// Pictures and measures of the built-in presets from the preset cache, and the compiled shaders of all installed ones for the
    /// current mode and profile, so that they are not made here. Once per launch for each mode and profile.
    @MainActor static func fetchBuiltIn() async {
        let variant = variant
        let task = fetches[variant] ?? Task {
            guard let manifest = await cachedPresets() else { return }
            _ = try? await PresetCDN().install([PresetLibrary.builtInCategory], variant, shadersOf: Set(PresetPack.installed(in: downloadedFolder).keys),
                                               from: manifest, into: cachePlaces)
        }
        fetches[variant] = task
        await task.value
    }

    /// Reads the presets folders again. Butterchurn `.json` files that an earlier version converted from a `.milk`
    /// next to them are deleted: the native renderer reads the `.milk` itself.
    func loadUserPresets() {
        let fm = FileManager.default
        let files = (try? fm.contentsOfDirectory(at: Self.userFolder, includingPropertiesForKeys: nil)) ?? []
        let milk = Set(files.filter { $0.pathExtension == "milk" }.map { $0.deletingPathExtension().lastPathComponent })
        for file in files where file.pathExtension == "json" && milk.contains(file.deletingPathExtension().lastPathComponent) {
            try? fm.removeItem(at: file)
        }
        reload()
    }
}

struct MilkDropView: View {
    let input: VisualizerInput
    let milkDrop: MilkDrop

    var body: some View {
        ZStack {
            // Until the first frame: the renderer and the preset are still made; then the picture fades in.
            MilkDropSurface(milkDrop).opacity(milkDrop.hasFrame ? 1 : 0)
            if !milkDrop.hasFrame { ProgressView().controlSize(.large).tint(.white).transition(.opacity) }
        }
        .animation(.easeOut(duration: 0.6), value: milkDrop.hasFrame)
        .onAppear { milkDrop.samples = Self.samples(input) }
    }

    /// The samples that play now, from the player's tap or a capture.
    static func samples(_ input: VisualizerInput) -> () -> (left: [Float], right: [Float], rate: Double) {
        {
            let s = input.latest(Renderer.sampleCount)
            return (s.left, s.right, input.tap.sampleRate)
        }
    }
}
