import Foundation
import Metal
import MilkDropMetal

/// Draws presets with Metal. The engine is the one of Windows, Android and the web library (`Renderer/Metal/Library.mm`), and it calls
/// `SceneSimulation` for the frames. Use it from one thread at a time.
public final class Renderer {
    /// How many samples of each channel `render` reads. With fewer, the picture still needs `AudioLevels.sampleCount`.
    public static let sampleCount = 2048
    public let device: MTLDevice
    public let profile: RenderProfile
    let queue: MTLCommandQueue
    private let engine: OpaquePointer
    private var size = SIMD2(512, 512)
    /// Eases jumps of the picture's brightness.
    public var limitsBrightness = false {
        didSet { if limitsBrightness != oldValue { mdm_limit(engine, limitsBrightness ? 1 : 0) } }
    }

    /// `seed`: of the random numbers, 0 for others each time.
    public init?(device: MTLDevice, profile: RenderProfile = .performance, seed: UInt32 = 0) {
        guard let queue = device.makeCommandQueue(),
              let engine = mdm_create(Unmanaged.passUnretained(queue as AnyObject).toOpaque(), Int32(profile.rawValue), seed) else { return nil }
        (self.device, self.profile, self.queue, self.engine) = (device, profile, queue, engine)
    }

    deinit { mdm_destroy(engine) }

    /// The numbers and the start of the original, for a test that compares pictures.
    func prepareReference(size: SIMD2<Int>, fps: Double) { mdm_reference(engine, Int32(size.x), Int32(size.y), fps) }

    /// Shows `compiled`, mixing it in over `blend` seconds. Throws when its equations do not compile.
    public func show(_ compiled: CompiledPreset, blend: Double) throws {
        guard let preset = compiled.take(), mdm_show(engine, preset, blend) != 0 else {
            throw CompiledPreset.Failure(description: "The code of the preset has an error")
        }
    }

    /// MilkDrop's song title animation, shown for `seconds`. `wrap`: break a title that is too wide into lines.
    public func showTitle(_ text: String, seconds: Double, wrap: Bool = false) {
        guard let pixels = TitleText.pixels(text, size: size, wrap: wrap) else { return }
        mdm_title(engine, pixels, Int32(size.x), Int32(size.y), seconds)
    }

    /// Renders one frame into `screen`. `size`: pixels of the frame textures (the screen size times the quality).
    /// `left`/`right`: the samples until now, `now`: seconds of a steady clock. `effectRate`: steps of the effect
    /// per second (`EffectClock`), 0 for one step in each call.
    public func render(into screen: MTLTexture, buffer: MTLCommandBuffer, size: SIMD2<Int>,
                       left: [Float], right: [Float], sampleRate: Double, now: Double, effectRate: Double = 0) {
        self.size = SIMD2(max(size.x, 16), max(size.y, 16))
        let n = Self.sampleCount
        let stereo = [Float](unsafeUninitializedCapacity: 2 * n) { out, count in
            out.initialize(repeating: 0)
            for (c, channel) in [left, right].enumerated() {
                let have = min(channel.count, n)
                for i in 0..<have { out[2 * (n - have + i) + c] = channel[channel.count - have + i] }
            }
            count = 2 * n
        }
        mdm_render(engine, Unmanaged.passUnretained(screen as AnyObject).toOpaque(), Unmanaged.passUnretained(buffer as AnyObject).toOpaque(),
                   stereo, Int32(self.size.x), Int32(self.size.y), sampleRate, now, effectRate)
    }
}
