import Foundation
import Metal
import MilkDropMetal
import Synchronization

/// How the shaders calculate a picture of MilkDrop Original. The other modes of `Compatibility` always have the fastest shaders.
public enum RenderProfile: Int, CaseIterable, Sendable {
    /// The fast functions of the GPU. The picture looks the same.
    case performance
    /// The order of the operations is that of the original, and only the functions of the GPU differ.
    case original
    /// Every pixel of every frame is that of the original. It takes several times longer.
    case exact

    public var title: String {
        switch self {
        case .performance: "Performance"
        case .original: "Original"
        case .exact: "Exact (slow)"
        }
    }
}

/// What the shaders of a preset depend on besides its text. The preset cache has them for every variant.
public enum PresetVariant: String, CaseIterable, Codable, Sendable {
    /// MilkDrop Original in its three profiles.
    case performance, original, exact
    /// The other modes.
    case projectM = "projectm", butterchurn

    public init(_ compatibility: Compatibility, _ profile: RenderProfile) {
        switch compatibility {
        case .original: self = switch profile { case .performance: .performance; case .original: .original; case .exact: .exact }
        case .projectM: self = .projectM
        case .butterchurn: self = .butterchurn
        }
    }

    public var compatibility: Compatibility { self == .projectM ? .projectM : self == .butterchurn ? .butterchurn : .original }
    public var profile: RenderProfile { self == .original ? .original : self == .exact ? .exact : .performance }
}

/// A preset whose shaders are compiled and whose images are loaded, ready to show. This takes 50–300 ms, so the next preset compiles
/// ahead, off the main thread.
public final class CompiledPreset: @unchecked Sendable {
    public struct Failure: Error, CustomStringConvertible { public let description: String }

    public let preset: Preset
    public let profile: RenderProfile
    /// Why a plain shader takes the place of one of the preset; empty when both are its own.
    public let fallbacks: [String]
    /// The names of the fragment shaders of the warp and the composite in the preset cache; empty where a preset has none.
    public let shaders: [String]
    private let make: () -> OpaquePointer?
    private let lock = NSLock()
    /// A renderer takes it.
    private var ready: OpaquePointer?

    private init(_ preset: Preset, _ profile: RenderProfile, _ ready: OpaquePointer, _ make: @escaping () -> OpaquePointer?) {
        (self.preset, self.profile, self.ready, self.make) = (preset, profile, ready, make)
        let hasFallback = Unmanaged<TranslatedPreset>.fromOpaque(mdm_preset_data(ready)).takeUnretainedValue().hasFallback
        fallbacks = hasFallback ? [String(cString: mdm_preset_log(ready)).trimmingCharacters(in: .whitespacesAndNewlines)] : []
        shaders = (0..<2).map { String(cString: mdm_preset_name(ready, $0)) }
    }

    deinit { if let ready { mdm_preset_free(ready) } }

    /// A shader that does not compile is replaced by `DefaultShaders.fallback`, as MilkDrop does when Direct3D rejects it. Throws when
    /// the equations are too long or the device cannot compile. `textureFolders`: of images besides the bundled ones; later ones win on
    /// equal names. `reference`: 0, or the seed of a test. `onlyTexts`: writes the texts of the shaders (`useShaders`) without compiling
    /// them, so the result has their names and no picture.
    public static func compile(_ preset: Preset, device: MTLDevice, profile: RenderProfile = .performance, textureFolders: [URL] = [],
                               reference: UInt32 = 0, onlyTexts: Bool = false) async throws -> CompiledPreset {
        let profile = preset.compatibility == .original ? profile : .performance
        let folders = ([MilkDropResources.textures].compactMap { $0 } + textureFolders).map { $0.path + "\n" }.joined()
        let make = { @Sendable () -> OpaquePointer? in
            Compatibility.$compiled.withValue(preset.compatibility) {
                Array(preset.source.utf8).withUnsafeBufferPointer {
                    mdm_compile(Unmanaged.passUnretained(device as AnyObject).toOpaque(), $0.baseAddress, Int32($0.count),
                                Int32(profile.rawValue) | (onlyTexts ? Int32(MDM_TEXTS) : 0), folders, reference)
                }
            }
        }
        hasFolders.withLock { if !$0 { $0 = true; mdm_libraries(PresetCDN.shaderFolder.path, "") } }
        // It waits for the compiler of the system, which no thread of Swift's tasks may do.
        return try await withCheckedThrowingContinuation { continuation in
            DispatchQueue.global(qos: Task.currentPriority > .utility ? .userInitiated : .utility).async {
                guard let ready = make() else { return continuation.resume(throwing: Failure(description: "The preset does not compile")) }
                continuation.resume(returning: CompiledPreset(preset, profile, ready, make))
            }
        }
    }

    private static let hasFolders = Mutex(false)
    /// Where to look for compiled shaders (`<name>.metallib`, see `shaders`) in place of the preset cache's folder, and where to write
    /// the Metal text of the others (`<name>.metal`), for the whole program.
    public static func useShaders(from folder: URL?, texts: URL? = nil) {
        hasFolders.withLock { $0 = true; mdm_libraries(folder?.path ?? "", texts?.path ?? "") }
    }

    /// Gives it to a renderer. For the second one it compiles again, which is fast: the system keeps the last shaders.
    func take() -> OpaquePointer? {
        lock.lock()
        defer { lock.unlock() }
        guard let ready else { return make() }
        self.ready = nil
        return ready
    }
}
