#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation

/// Computes the frames of a projector on this computer: audio analysis, preset code, meshes, shapes and waves. The
/// projector only draws the packets. Use it from one thread.
public final class SceneSender {
    /// What the frames need of a preset. The projector compiles the shaders and knows the sizes of its textures.
    private final class Shaders: PresetShaders {
        let preset: Preset, warp: TranslatedShader, comp: TranslatedShader
        var sizes: [[SIMD2<Float>]] { [warp, comp].map { $0.userTextures.map { _ in SIMD2(1, 1) } } }

        init?(_ text: String) {
            func shader(_ source: String, _ stage: ShaderStage, _ version: Int) -> TranslatedShader? {
                (try? HLSLTranslator.native(source, stage: stage, language: .gles, version: version)) ?? (try? HLSLTranslator.native("", stage: stage, language: .gles))
            }
            // The packets have no place for the pictures of the other modes. The projector computes those presets itself.
            preset = PresetFile.parse(text, name: "")
            guard let warp = shader(preset.warp, .warp, preset.warpVersion), let comp = shader(preset.comp, .comp, preset.compVersion) else { return nil }
            (self.warp, self.comp) = (warp, comp)
        }
    }

    public enum Result {
        case packet([UInt8])
        /// The preset draws too much for the network.
        case tooLarge
        /// No preset, or its code failed.
        case failed
    }

    /// The projector must name the same one.
    public static var version: Int { Int(SceneCodec.version) }

    private let engine: SceneSimulation
    private var header = SceneHeader()

    /// `seed`: repeats the random values of a renderer with the same one. 0: random.
    public init(seed: UInt32 = 0, memoryKiB: Int = 32_768) {
        engine = SceneSimulation(random: seed == 0 ? RandomStreams { .random(in: 0..<1) } : RandomStreams(seed: seed), grid: .projector)
        engine.globals.budget.limit = memoryKiB * 1024
    }

    /// `text`: the preset file. `id`: the first 8 bytes of the asset's digest, as a big-endian number.
    public func show(_ text: String, id: UInt64, blend: Double) -> Bool {
        engine.globals.budget.exhausted = false
        guard blend.isFinite, let shaders = Shaders(text), (try? engine.show(shaders, blend: min(max(blend, 0), 30))) != nil else { return false }
        header.old = header.current
        header.current = id
        return true
    }

    /// Starts the title animation of the caption that `Self.name` names. No animation for 0 seconds.
    public func title(_ name: UInt32, seconds: Double) {
        header.title = name
        engine.announcement = seconds > 0 && seconds.isFinite ? (engine.time, min(seconds, 60)) : nil
    }

    /// FNV-1a of a caption, by which the projector knows whether it has made its picture yet.
    public static func name(_ caption: String) -> UInt32 {
        caption.utf8.reduce(2_166_136_261) { ($0 ^ UInt32($1)) &* 16_777_619 }
    }

    /// `stereo`: the 2048 frames before `now`, the time at which the projector shows the picture.
    /// `rate`: steps of the effect per second, 0 for one per frame. `drawn`: the most steps the projector draws for a frame.
    public func render(_ stereo: UnsafePointer<Float>, width: Int, height: Int, sampleRate: Double, now: Double,
                       rate: Double = 60, drawn: Int = 4) -> Result {
        guard (16...4096).contains(width), (16...4096).contains(height), sampleRate.isFinite, sampleRate >= 8000, now.isFinite, rate.isFinite,
              engine.current != nil else { return .failed }
        engine.frameSize = SIMD2(width, height)
        var frames: [SceneFrame] = []
        guard engine.run(engine.clock.advance(to: now, rate: rate, mixes: false), stereo: stereo, sampleRate: sampleRate, rate: rate, drawn: drawn,
                         { frames.append($0) }) != nil else { return .failed }
        (header.width, header.height) = (UInt16(width), UInt16(height))
        var sent = header
        if !frames.contains(where: \.blends) { sent.old = 0 }
        return (SceneCodec.encode(frames, sent) ?? SceneCodec.encode(frames.suffix(1), sent)).map { .packet($0) } ?? .tooLarge
    }
}
#endif
