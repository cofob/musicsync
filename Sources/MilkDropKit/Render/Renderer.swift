#if canImport(Metal)
import Foundation
import Metal
import simd

/// Draws MilkDrop frames as butterchurn's `render()`: equations, warp of the last frame, blur, shapes and waves,
/// title, then the comp pass to the screen. While two presets blend, both run and mix.
public final class Renderer: SceneSimulation {
    public let device: MTLDevice
    let queue: MTLCommandQueue
    private let library: MTLLibrary
    private let blur: Blur
    private let noise: Noise.Textures
    private let textures: TextureLibrary
    private let title: TitleText
    private let copy: MTLRenderPipelineState, mixer: MTLRenderPipelineState
    /// The pictures of the last two steps, the newest first, for a display faster than the effect.
    private var steps: [MTLTexture] = []
    private var lastShown: Double?
    private let limiter: BrightnessLimiter?
    /// Eases jumps of the picture's brightness (`BrightnessLimiter`).
    public var limitsBrightness = false {
        didSet { if limitsBrightness, !oldValue { limiter?.reset() } }
    }
    /// Triangles of the warp mesh and of the comp grid, made once.
    private let warpIndices: MTLBuffer, compIndices: MTLBuffer
    private let pipelines: GeometryPipelines
    private let arenas: FrameArenas
    private let wrapSampler: MTLSamplerState, clampSampler: MTLSamplerState
    private var targets: Targets?

    /// `noise`: textures made earlier (`Noise.makeTextures`), to save making them again for each renderer.
    public convenience init?(device: MTLDevice, textureFolders: [URL] = [], random: @escaping () -> Double = { .random(in: 0..<1) },
                             noise: Noise.Textures? = nil) {
        self.init(device: device, textureFolders: textureFolders, random: RandomStreams(random), noise: noise)
    }

    init?(device: MTLDevice, textureFolders: [URL] = [], random: RandomStreams, noise: Noise.Textures? = nil) {
        guard let queue = device.makeCommandQueue(),
              let library = try? FixedShaders.library(device: device, extra: []),
              let blur = Blur(device: device, library: library, size: SIMD2(16, 16)),
              let noise = noise ?? Noise.makeTextures(device: device, queue: queue, random),
              let title = TitleText(device: device, library: library),
              let copy = Self.quadPipeline(device, library, "md_copy", Targets.format),
              let mixer = Self.quadPipeline(device, library, "md_mix", MilkDropController.screenFormat),
              let pipelines = GeometryPipelines(device: device, library: library),
              let wrap = Self.sampler(device, .repeat), let clamp = Self.sampler(device, .clampToEdge) else { return nil }
        self.device = device
        self.queue = queue
        self.library = library
        self.blur = blur
        self.noise = noise
        self.title = title
        self.copy = copy
        self.mixer = mixer
        limiter = BrightnessLimiter(device: device, library: library, format: MilkDropController.screenFormat)
        arenas = FrameArenas(device: device)
        guard let wi = Self.indexBuffer(device, WarpMesh.indices(Grid.native.warp)), let ci = Self.indexBuffer(device, CompCorners.indices(Grid.native.comp)) else { return nil }
        warpIndices = wi
        compIndices = ci
        self.pipelines = pipelines
        wrapSampler = wrap
        clampSampler = clamp
        textures = TextureLibrary(device: device, folders: [MilkDropResources.textures].compactMap { $0 } + textureFolders, random: random)
        super.init(random: random)
    }

    /// Shows `compiled`, mixing it in over `blend` seconds. Throws when its equations do not compile.
    public func show(_ compiled: CompiledPreset, blend: Double) throws {
        // Images of the old preset stay while it blends out; random picks are new for the new preset.
        let old = (current.map { [$0.compiled.warp, $0.compiled.comp] } ?? []).flatMap { $0.userTextures.map(\.name) }
        try show(compiled as any PresetShaders, blend: blend)
        textures.keep(Set(old))
    }

    /// MilkDrop's song title animation, shown for `seconds`. `wrap`: break a title that is too wide into lines.
    public func showTitle(_ text: String, seconds: Double, wrap: Bool = false) {
        title.show(text, time: time, duration: seconds, size: targets?.size ?? SIMD2(512, 512), wrap: wrap)
    }

    /// Renders one frame into `screen`. `size`: pixels of the frame textures (the screen size times the quality).
    /// `left`/`right`: the samples that play now, `now`: seconds of a steady clock. `effectRate`: steps of the effect
    /// per second (`EffectClock`), 0 for one step in each call.
    public func render(into screen: MTLTexture, buffer: MTLCommandBuffer, size: SIMD2<Int>,
                       left: [Float], right: [Float], sampleRate: Double, now: Double, effectRate: Double = 0) {
        let last = time
        resize(size, buffer)
        guard current != nil, targets != nil else { return }
        arenas.begin(buffer)
        // Pictures of another size cannot mix.
        let same = steps.first.map { $0.width == screen.width && $0.height == screen.height } ?? true
        if !same { steps = [] }
        let due = clock.advance(to: now, rate: effectRate, mixes: same)
        if !due.mixes { steps = [] }
        let limited = limitsBrightness ? limiter.flatMap { $0.frame(like: screen, device: device) } : nil
        let output = limited ?? screen
        for (i, step) in due.times.enumerated() {
            let shown = i == due.times.count - 1
            if shown, due.mixes { newStep(like: screen) }
            draw(into: shown ? (due.mixes ? steps.first ?? output : output) : nil, buffer: buffer, left: left, right: right,
                 sampleRate: sampleRate, now: step, desktop: effectRate <= 0 || effectRate > 61)
        }
        if let newest = steps.first, let encoder = pass(buffer, output, clear: true) {
            var phase = Float(due.phase)
            encoder.setRenderPipelineState(mixer)
            encoder.setFragmentTexture(steps.last, index: 0)
            encoder.setFragmentTexture(newest, index: 1)
            encoder.setFragmentBytes(&phase, length: 4, index: 0)
            encoder.drawPrimitives(type: .triangleStrip, vertexStart: 0, vertexCount: 4)
            encoder.endEncoding()
        }
        let elapsed = effectRate > 0 ? lastShown.map { min(max(now - $0, 0), 0.1) } ?? 0 : time - last
        lastShown = now
        if limited != nil { limiter?.encode(buffer, into: screen, dt: elapsed) }
    }

    /// Makes room for a new picture. The newest one becomes the one before it.
    private func newStep(like screen: MTLTexture) {
        if steps.count == 2 { steps.swapAt(0, 1); return }
        let d = MTLTextureDescriptor.texture2DDescriptor(pixelFormat: MilkDropController.screenFormat, width: screen.width, height: screen.height, mipmapped: false)
        (d.usage, d.storageMode) = ([.renderTarget, .shaderRead], .private)
        if let texture = device.makeTexture(descriptor: d) { steps.insert(texture, at: 0) }
    }

    /// One step of the effect. `screen`: nil for a step that only the next one sees.
    private func draw(into screen: MTLTexture?, buffer: MTLCommandBuffer, left: [Float], right: [Float], sampleRate: Double, now: Double, desktop: Bool) {
        guard let current, var targets = self.targets else { return }
        let plan = beginFrame(current, left: left, right: right, sampleRate: sampleRate, now: now, desktop: desktop)
        let (old, g, progress, mixed) = (plan.old, plan.globals, plan.progress, plan.mixed)

        targets.swap()
        self.targets = targets
        let (mins, maxs) = Blur.ranges(mixed)

        if !geometry.vectors.draws.isEmpty, let encoder = pass(buffer, targets.prev, clear: false) {
            pipelines.encode(geometry.vectors, into: encoder, arena: arenas, prev: targets.target)
            encoder.endEncoding()
        }
        // Warp the last frame into the target.
        if let encoder = pass(buffer, targets.target, clear: true) {
            if let old {
                drawWarp(encoder, old, values: old.equations.values, blend: false, mins: mins, maxs: maxs)
            }
            drawWarp(encoder, current, values: old == nil ? current.equations.values : mixed, blend: old != nil, mins: mins, maxs: maxs)
            encoder.endEncoding()
        }
        let edge = Float(current.equations.values["blur1_edge_darken"] ?? 0.25)
        if followsRegisters {
            let (scale, bias) = Blur.scaleAndBias(mins: mins, maxs: maxs)
            blurRegisters(scale: scale, bias: bias, edge: edge)
        }
        if current.compiled.blurLevel > 0 {
            blur.encode(buffer, source: targets.prev, count: current.compiled.blurLevel, mins: mins, maxs: maxs, edgeDarken: edge)
        }
        if let encoder = pass(buffer, targets.target, clear: false) {
            geometry.build(current: (current.geometry, current.equations), previous: old.map { ($0.geometry, $0.equations) },
                           blendProgress: min(progress, 1), mixed: mixed, frame: g, audio: audio)
            pipelines.encode(geometry.batch, into: encoder, arena: arenas, prev: targets.prev)
            if let t = title.progress(at: time), t >= 1 {
                title.draw(encoder, progress: t, intoTarget: true, time: time, size: targets.size, invAspectY: Float(1 / aspect.y))
            }
            encoder.endEncoding()
        }

        if let screen, let encoder = pass(buffer, screen, clear: true) {
            if let old { drawComp(encoder, old, values: old.equations.values, blend: false, mins: mins, maxs: maxs) }
            drawComp(encoder, current, values: mixed, blend: old != nil, mins: mins, maxs: maxs)
            if let t = title.progress(at: time) {
                title.draw(encoder, progress: t, intoTarget: false, time: time, size: targets.size, invAspectY: Float(1 / aspect.y))
                if t >= 1 { title.finish() }
            }
            encoder.endEncoding()
        } else if followsRegisters {
            // A step that is not shown still writes the registers of its composite.
            if let old { _ = uniforms(old, comp: true, values: old.equations.values, mins: mins, maxs: maxs) }
            _ = uniforms(current, comp: true, values: mixed, mins: mins, maxs: maxs)
        }
    }

    // MARK: Passes

    /// Call it once for each pass, in drawing order.
    private func uniforms(_ active: Active, comp: Bool, values: [String: Double], mins: SIMD3<Float>, maxs: SIMD3<Float>) -> ShaderUniforms {
        let sizes = (comp ? active.compiled.comp : active.compiled.warp).userTextures.map { textures.texture($0.name) }.map { SIMD2(Float($0?.width ?? 1), Float($0?.height ?? 1)) }
        var uniforms = ShaderUniforms(shaderFrame(values, active, mins: mins, maxs: maxs, user: sizes))
        bindRegisters(active, comp: comp, &uniforms)
        return uniforms
    }

    private func drawWarp(_ encoder: MTLRenderCommandEncoder, _ active: Active, values: [String: Double], blend: Bool,
                          mins: SIMD3<Float>, maxs: SIMD3<Float>) {
        guard let targets, let compiled = active.compiled as? CompiledPreset else { return }
        var vertices = mesh.vertices(alpha: blend, pixels: frameSize, aspect: SIMD2(Float(aspect.x), Float(aspect.y)))
        encoder.setRenderPipelineState(compiled.warpPipeline)
        bind(encoder, vertices: &vertices, indices: warpIndices, active, comp: false, values: values, wraps: active.compiled.preset.wrapsWarp(values), main: targets.prev, mins: mins, maxs: maxs)
    }

    private func drawComp(_ encoder: MTLRenderCommandEncoder, _ active: Active, values: [String: Double], blend: Bool,
                          mins: SIMD3<Float>, maxs: SIMD3<Float>) {
        guard let targets, let compiled = active.compiled as? CompiledPreset else { return }
        var vertices = compVertices(active, values: values, blend: blend)
        encoder.setRenderPipelineState(compiled.compPipeline)
        bind(encoder, vertices: &vertices, indices: compIndices, active, comp: true, values: values,
             wraps: !active.compiled.preset.comp.isEmpty || active.geometry.wraps(active.compiled.preset, values),
             main: active.compiled.composesLastFrame ? targets.prev : targets.target, mins: mins, maxs: maxs)
    }

    /// Sets vertices, uniforms, textures and the `sampler_main` sampler, then draws the triangles.
    private func bind(_ encoder: MTLRenderCommandEncoder, vertices: inout [Float], indices: MTLBuffer, _ active: Active, comp: Bool,
                      values: [String: Double], wraps: Bool, main: MTLTexture, mins: SIMD3<Float>, maxs: SIMD3<Float>) {
        let user = (comp ? active.compiled.comp : active.compiled.warp).userTextures.map { textures.texture($0.name) }
        var uniforms = self.uniforms(active, comp: comp, values: values, mins: mins, maxs: maxs)
        guard let (buffer, offset) = vertices.withUnsafeBytes({ arenas.append($0) }) else { return }
        encoder.setVertexBuffer(buffer, offset: offset, index: 0)
        encoder.setFragmentBytes(&uniforms, length: MemoryLayout<ShaderUniforms>.stride, index: 1)
        let fixed: [MTLTexture?] = [main] + blur.textures + [noise.lq, noise.mq, noise.hq, noise.volumeLQ, noise.volumeHQ]
        for (i, t) in (fixed + user).enumerated() { encoder.setFragmentTexture(t ?? noise.lq, index: i) }
        encoder.setFragmentSamplerState(wraps ? wrapSampler : clampSampler, index: 0)
        encoder.drawIndexedPrimitives(type: .triangle, indexCount: indices.length / 4, indexType: .uint32, indexBuffer: indices, indexBufferOffset: 0)
    }

    // MARK: Metal helpers

    private func pass(_ buffer: MTLCommandBuffer, _ texture: MTLTexture, clear: Bool) -> MTLRenderCommandEncoder? {
        let d = MTLRenderPassDescriptor()
        d.colorAttachments[0].texture = texture
        d.colorAttachments[0].loadAction = clear ? .clear : .load
        d.colorAttachments[0].clearColor = MTLClearColor(red: 0, green: 0, blue: 0, alpha: 1)
        d.colorAttachments[0].storeAction = .store
        return buffer.makeRenderCommandEncoder(descriptor: d)
    }

    /// New frame textures for a new size, with the picture scaled over, as butterchurn's resample shader.
    private func resize(_ size: SIMD2<Int>, _ buffer: MTLCommandBuffer) {
        let size = SIMD2(max(size.x, 16), max(size.y, 16))
        guard targets?.size != size, let fresh = Targets(device: device, size: size) else { return }
        let old = targets
        targets = fresh
        frameSize = size
        blur.resize(device: device, size: size)
        // New textures hold garbage; butterchurn's start black.
        for texture in [fresh.prev, fresh.target] + blur.textures + blur.horizontalTextures {
            pass(buffer, texture, clear: true)?.endEncoding()
        }
        if let old, let encoder = pass(buffer, fresh.target, clear: true) {
            encoder.setRenderPipelineState(copy)
            encoder.setFragmentTexture(old.target, index: 0)
            encoder.drawPrimitives(type: .triangleStrip, vertexStart: 0, vertexCount: 4)
            encoder.endEncoding()
        }
    }

    private static func indexBuffer(_ device: MTLDevice, _ indices: [UInt32]) -> MTLBuffer? {
        device.makeBuffer(bytes: indices, length: indices.count * 4)
    }

    private static func quadPipeline(_ device: MTLDevice, _ library: MTLLibrary, _ fragment: String, _ format: MTLPixelFormat) -> MTLRenderPipelineState? {
        let d = MTLRenderPipelineDescriptor()
        d.vertexFunction = library.makeFunction(name: "md_quad")
        d.fragmentFunction = library.makeFunction(name: fragment)
        d.colorAttachments[0].pixelFormat = format
        return try? device.makeRenderPipelineState(descriptor: d)
    }

    private static func sampler(_ device: MTLDevice, _ mode: MTLSamplerAddressMode) -> MTLSamplerState? {
        let d = MTLSamplerDescriptor()
        (d.minFilter, d.magFilter, d.mipFilter) = (.linear, .linear, .linear)
        (d.sAddressMode, d.tAddressMode) = (mode, mode)
        return device.makeSamplerState(descriptor: d)
    }
}
#else
/// Direct3D and OpenGL ES draw the frames of the simulation through the C boundary.
typealias Renderer = SceneSimulation
#endif
