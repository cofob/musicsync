#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif
import MilkDropABI

private typealias Engine = Unmanaged<SceneSimulation>
private typealias Prepared = Unmanaged<TranslatedPreset>

/// GPU resources live in the platform backend. Only immutable mesh indices
/// and noise pixels cross this boundary at startup.
@_cdecl("md_create")
public func createRenderer(_ seed: UInt32, _ memoryKiB: UInt32, _ callbacks: UnsafePointer<MDResources>?) -> UnsafeMutableRawPointer? {
    guard let output = callbacks?.pointee, let index = output.indices, let noise = output.noise,
          MemoryLayout<ShaderUniforms>.stride == MD_UNIFORM_BYTES,
          MemoryLayout<ShaderUniforms>.offset(of: \.texsizeUser) == Int(MD_USER_TEXSIZE_OFFSET),
          MemoryLayout<ShaderUniforms>.offset(of: \.compA) == Int(MD_FIXED_OFFSET),
          MemoryLayout<GeometryVertex>.stride == MD_GEOMETRY_STRIDE else { return nil }
    let random = seed == 0 ? RandomStreams { .random(in: 0..<1) } : RandomStreams(seed: seed)
    let grid: SceneSimulation.Grid = output.coarse != 0 ? .projector : .native
    #if os(Android)
    let grids = output.coarse != 0 ? [grid] : [grid, .projector]  // frames from a computer have the projector's mesh
    #else
    let grids = [grid]
    #endif
    for grid in grids {
        for (i, indices) in [WarpMesh.indices(grid.warp), CompCorners.indices(grid.comp)].enumerated() {
            indices.withUnsafeBufferPointer {
                index(output.user, Int32(i), $0.baseAddress, Int32($0.count))
            }
        }
    }
    for (i, zoom) in [1, 4, 8, 1, 4].enumerated() {
        let volume = i >= 3
        let stream = random.stream(.noise([0, 2, 3, 4, 5][i]))
        let image = volume ? Noise.volume(size: 32, zoom: zoom, random: stream) : Noise.plane(size: 256, zoom: zoom, random: stream)
        image.withUnsafeBufferPointer { noise(output.user, Int32(i + 4), $0.baseAddress, volume ? 32 : 256, volume ? 32 : 1) }
    }
    let engine = SceneSimulation(random: random, grid: grid)
    engine.geometry.joins = output.coarse != 0
    engine.globals.budget.limit = Int(min(memoryKiB, 524_288)) * 1024
    return Engine.passRetained(engine).toOpaque()
}

@_cdecl("md_destroy")
public func destroyRenderer(_ pointer: UnsafeMutableRawPointer?) {
    if let pointer { Engine.fromOpaque(pointer).release() }
}

@_cdecl("md_reference_setup")
public func referenceSetup(_ pointer: UnsafeMutableRawPointer?, _ width: Int32, _ height: Int32, _ fps: Double) {
    guard let pointer, width >= 16, height >= 16, fps.isFinite, fps > 0 else { return }
    Engine.fromOpaque(pointer).takeUnretainedValue().prepareReference(size: SIMD2(Int(width), Int(height)), fps: fps)
}

// MSG1 contains two desktop-translated GLES passes, followed by the
// original .milk for equations and a fallback on driver rejection.
private struct GLESBundle {
    var bytes: ArraySlice<UInt8>
    mutating func take(_ n: Int) -> ArraySlice<UInt8>? {
        guard n >= 0, n <= bytes.count else { return nil }
        defer { bytes = bytes.dropFirst(n) }
        return bytes.prefix(n)
    }
    mutating func stage() -> TranslatedShader? {
        guard let size = take(4) else { return nil }
        guard size.first == 0 else { return nil }
        let length = size.reduce(0) { $0 * 256 + Int($1) }
        guard (1...524288).contains(length), let source = take(length), !source.contains(0),
              let blur = take(1)?.first, blur <= 3,
              let count = take(1)?.first, count <= 16 else { return nil }
        let glsl = String(decoding: source, as: UTF8.self)
        guard glsl.hasPrefix("#version 300 es") else { return nil }
        var textures: [UserTexture] = []
        for _ in 0..<count {
            guard let n = take(1)?.first, n > 0, let name = take(Int(n)),
                  name.allSatisfy({ (97...122).contains($0) || (48...57).contains($0) || $0 == 95 }) else { return nil }
            textures.append(UserTexture(name: String(decoding: name, as: UTF8.self), wrap: true, filter: true))
        }
        // Filter and wrap modes are encoded directly in GLES sampler names.
        return TranslatedShader(source: glsl, userTextures: textures, blurLevel: Int(blur), readsRegisters: glsl.contains(ConstantLayout.marker))
    }
}

func needsRootTranslation(_ glsl: String) -> Bool {
    // The generator emits both sqrt(...) and rsqrt(...) with no intervening space.
    let bytes = glsl.utf8
    for i in bytes.indices where bytes[i] == 115 && bytes[i...].starts(with: "sqrt(".utf8) {
        // `md_sqrt` takes the absolute value itself.
        if bytes[..<i].suffix(3).elementsEqual("md_".utf8) { continue }
        if !bytes[i...].starts(with: "sqrt(abs(".utf8) { return true }
    }
    return false
}

@_cdecl("md_set_compat")
public func setCompatibility(_ mode: Int32) {
    Compatibility.selected = Compatibility(rawValue: Int(mode)) ?? .original
}

/// `OriginalShaders.bin`, for a program that is not in Swift. The bytes must stay valid for the life of the program.
@_cdecl("md_original_shaders")
public func setOriginalShaders(_ bytes: UnsafePointer<UInt8>?, _ count: Int) -> Int32 {
    guard let bytes, count > 0 else { return 0 }
    return OriginalCode.use(UnsafeRawBufferPointer(start: bytes, count: count)) ? 1 : 0
}

/// Compilation and texture loading are isolated from the active frame. On
/// Windows this can run on a worker while the old preset continues playing.
@_cdecl("md_compile")
public func compilePreset(_ data: UnsafePointer<UInt8>?, _ count: Int32, _ backend: Int32,
                          _ callbacks: UnsafePointer<MDCompiler>?) -> UnsafeMutableRawPointer? {
    guard let data, (1...1_048_576).contains(count), backend == MD_D3D || backend == MD_GLES,
          let output = callbacks?.pointee, let compile = output.compile else { return nil }
    let language: ShaderLanguage = backend == MD_D3D ? .d3d : .gles
    let input = UnsafeBufferPointer(start: data, count: Int(count))
    var stages: [TranslatedShader] = []
    let text: String
    if backend == MD_GLES && input.starts(with: [77, 83, 71, 49, 0]) {
        var bundle = GLESBundle(bytes: Array(input).dropFirst(5))
        guard let warp = bundle.stage(), let comp = bundle.stage(), !bundle.bytes.isEmpty else { return nil }
        stages = [warp, comp]
        text = String(decoding: bundle.bytes, as: UTF8.self)
    } else {
        text = String(decoding: input, as: UTF8.self)
    }
    let preset = PresetFile.parse(text, name: "", compatibility: .selected)
    /// The preset as another engine shows it. nil: the backend or that engine cannot, so it gets the picture of the original.
    func layered() -> (any LayerPreset)? {
        guard let layer = output.layer else { return nil }
        func compile(_ mode: Int, _ text: String, _ samplers: String, _ stage: ShaderStage) -> Bool {
            text.withCString { text in
                samplers.withCString { samplers in
                    var source = MDLayerShader(mode: Int32(mode), text: text, samplers: samplers)
                    return layer(output.user, stage == .warp ? 0 : 1, &source) != 0
                }
            }
        }
        switch preset.compatibility {
        case .original: return nil
        case .projectM: return PMPrepared(text) { shader, stage in compile(MD_MODE_PROJECTM, shader.text, shader.samplers.map { $0 + "\n" }.joined(), stage) }
        case .butterchurn: return BCPrepared(text) { shader, stage in compile(MD_MODE_BUTTERCHURN, shader, "", stage) }
        }
    }
    if let prepared = layered() {
        let none = TranslatedShader(source: "", userTextures: [], blurLevel: 0)
        return Prepared.passRetained(TranslatedPreset(preset, none, none, sizes: [[], []], hasFallback: false, layers: prepared)).toOpaque()
    }
    var sizes: [[SIMD2<Float>]] = []
    var fallback = false
    func build(_ source: String, _ stage: ShaderStage) -> TranslatedShader? {
        let pass: Int32 = stage == .warp ? 0 : 1
        let version = stage == .warp ? preset.warpVersion : preset.compVersion
        let sources = source.isEmpty ? [""] : [source, DefaultShaders.fallback(stage)]
        // Use the receiver's default for absent or disabled stages, and
        // retranslate a block whose line selection changed in the parser.
        let localStage = source.isEmpty || preset.changedShaderBlocks.contains(stage == .warp ? "warp" : "comp")
        // Older MSG1 bundles emitted unguarded roots and Butterchurn's polar
        // coordinates. Rebuild the affected stage from its included preset.
        let stale = !stages.isEmpty && (needsRootTranslation(stages[Int(pass)].source) ||
            stages[Int(pass)].source.contains("float rad = length(uv_orig - 0.5)"))
        var original = true
        for i in (stages.isEmpty || localStage || stale ? 0 : -1)..<sources.count {
            let input = i < 0 ? source : sources[i]
            var candidate = i < 0 ? stages[Int(pass)] : try? HLSLTranslator.native(input, stage: stage, language: language, version: version)
            if language == .gles, stage == .comp, input.isEmpty, let shader = candidate, let line = shader.source.range(of: "#define MD_PARTS ") {
                // Which parts of the default composite this preset needs.
                let rest = shader.source[line.upperBound...]
                let text = String(shader.source[..<line.upperBound]) + "\(FixedPart.parts(preset))" + String(rest.drop { $0.isNumber })
                candidate = TranslatedShader(source: text, userTextures: shader.userTextures, blurLevel: shader.blurLevel)
            }
            func compiles(_ shader: TranslatedShader) -> Bool { shader.source.withCString { compile(output.user, pass, $0) != 0 } }
            // The text can still work where the code of the original does not.
            if i >= 0, let shader = candidate, shader.isOriginal, !compiles(shader) {
                original = false
                candidate = try? HLSLTranslator.native(input, stage: stage, language: language, version: version, original: false)
            }
            guard var shader = candidate, i >= 0 && shader.isOriginal || compiles(shader) else { continue }
            if input != source { fallback = true }
            var dimensions = [SIMD2<Float>](), missing: Set<String> = []
            func load(_ shader: TranslatedShader) {
                dimensions = []
                for (i, texture) in shader.userTextures.enumerated() {
                    let key = texture.name.lowercased()
                    let result = key.withCString { output.texture?(output.user, pass, Int32(i + 9), $0) ?? 0 }
                    if result == 0 { missing.insert(key) }
                    dimensions.append(SIMD2(Float(max(1, result >> 32)), Float(max(1, result & 0xFFFFFFFF))))
                }
            }
            load(shader)
            // The backend found no image and no substitute for it.
            if !missing.isEmpty, output.texture != nil,
               let unbound = try? HLSLTranslator.native(input, stage: stage, language: language, version: version, missing: missing, original: original), compiles(unbound) {
                shader = unbound
                load(shader)
            }
            sizes.append(dimensions)
            return shader
        }
        return nil
    }
    guard let warp = build(preset.warp, .warp), let comp = build(preset.comp, .comp) else { return nil }
    return Prepared.passRetained(TranslatedPreset(preset, warp, comp, sizes: sizes, hasFallback: fallback)).toOpaque()
}

@_cdecl("md_release_preset")
public func releasePreset(_ preset: UnsafeMutableRawPointer?) {
    if let preset { Prepared.fromOpaque(preset).release() }
}

@_cdecl("md_show")
public func showPreset(_ pointer: UnsafeMutableRawPointer?, _ token: UnsafeMutableRawPointer?, _ seconds: Double) -> Int32 {
    guard let pointer, let token, seconds.isFinite else { return 0 }
    let engine = Engine.fromOpaque(pointer).takeUnretainedValue()
    let prepared = Prepared.fromOpaque(token).takeUnretainedValue()
    engine.globals.budget.exhausted = false
    do {
        if let layers = prepared.layers { try engine.show(layers, blend: min(max(seconds, 0), 30)) } else {
            try engine.show(prepared, blend: min(max(seconds, 0), 30))
            engine.layers = nil
        }
    }
    catch { return 0 }
    return prepared.hasFallback ? 2 : 1
}

/// The noise images of projectM's mode, then those of butterchurn's and its image for a missing one (`MD_LAYER_NOISES`).
@_cdecl("md_layer_noise")
public func layerNoise(_ index: Int32, _ reference: Int32, _ out: UnsafeMutablePointer<UInt32>?) {
    let kinds = [(32, 1, 1), (256, 1, 1), (256, 4, 1), (256, 8, 1), (32, 1, 32), (32, 4, 32)]
    let churn = Int(index) - kinds.count
    if let out, (0...BCNoise.kinds.count).contains(churn) {
        var numbers = BCReference(noise: churn)
        let bytes = churn == BCNoise.kinds.count ? BCClouds.image : BCNoise.image(churn) { reference != 0 ? numbers.next() : .random(in: 0..<1) }
        bytes.withUnsafeBytes { UnsafeMutableRawPointer(out).copyMemory(from: $0.baseAddress!, byteCount: $0.count) }
        return
    }
    guard let out, kinds.indices.contains(Int(index)) else { return }
    let (size, zoom, depth) = kinds[Int(index)]
    let pixels = PMNoise.image(size: size, zoom: zoom, depth: depth, random: PMNoise.library(reference != 0 ? 1 : .random(in: 1..<2_147_483_647)))
    out.update(from: pixels, count: pixels.count)
}

@_cdecl("md_title")
public func showTitle(_ pointer: UnsafeMutableRawPointer?, _ duration: Double) {
    guard let pointer else { return }
    let engine = Engine.fromOpaque(pointer).takeUnretainedValue()
    engine.announcement = duration > 0 && duration.isFinite ? (engine.time, min(duration, 60)) : nil
}

@_cdecl("md_render_steps")
public func renderSteps(_ pointer: UnsafeMutableRawPointer?, _ pcm: UnsafePointer<Float>?,
                        _ width: Int32, _ height: Int32, _ sampleRate: Double, _ now: Double,
                        _ pace: UnsafeMutablePointer<MDPace>?, _ callbacks: UnsafePointer<MDFrame>?) -> Int32 {
    guard let pointer, let pcm, let pace, let output = callbacks?.pointee, width >= 16, height >= 16, sampleRate.isFinite,
          sampleRate >= 8000, now.isFinite, pace.pointee.rate.isFinite, output.mesh != nil, output.geometry != nil else { return 0 }
    let engine = Engine.fromOpaque(pointer).takeUnretainedValue()
    if engine.layers != nil {
        // Other engines draw a frame for each picture of the display, and the samples end 1024 frames after those of a step.
        (pace.pointee.mixes, pace.pointee.phase) = (0, 1)
        return drawLayers(engine, pcm + 2048, width, height, sampleRate, now, output)
    }
    guard engine.current != nil else { return 0 }
    engine.frameSize = SIMD2(Int(width), Int(height))
    let rate = pace.pointee.rate
    let steps = engine.clock.advance(to: now, rate: rate, mixes: pace.pointee.mixes != 0)
    pace.pointee.mixes = steps.mixes ? 1 : 0
    pace.pointee.phase = steps.phase
    if steps.times.isEmpty { return 3 }
    guard let last = engine.run(steps, stereo: pcm, sampleRate: sampleRate, rate: rate, drawn: Int(pace.pointee.drawn), {
        $0.draw(output, pixels: engine.frameSize)
        if $0.comps.isEmpty { output.step?(output.user) }
    }) else { return 0 }
    return last.blends ? 2 : 1
}

private func drawLayers(_ engine: SceneSimulation, _ pcm: UnsafePointer<Float>, _ width: Int32, _ height: Int32, _ sampleRate: Double, _ now: Double,
                        _ output: MDFrame) -> Int32 {
    engine.frameSize = SIMD2(Int(width), Int(height))
    let input = LayerInput(left: (0..<1024).map { pcm[2 * $0] }, right: (0..<1024).map { pcm[2 * $0 + 1] }, size: engine.frameSize, now: now,
                           fps: engine.fps, sampleRate: sampleRate, length: engine.presetSeconds)
    guard let scene = engine.layers, let blends = scene.draw(output, input) else { return 0 }
    return blends ? 2 : 1
}

@_cdecl("md_render")
public func renderFrame(_ pointer: UnsafeMutableRawPointer?, _ pcm: UnsafePointer<Float>?,
                        _ width: Int32, _ height: Int32, _ sampleRate: Double, _ now: Double,
                        _ callbacks: UnsafePointer<MDFrame>?) -> Int32 {
    guard let pointer, let pcm, let output = callbacks?.pointee,
          width >= 16, height >= 16, sampleRate.isFinite, sampleRate >= 8000, now.isFinite else { return 0 }
    let engine = Engine.fromOpaque(pointer).takeUnretainedValue()
    guard output.mesh != nil, output.geometry != nil else { return 0 }
    if engine.layers != nil { return drawLayers(engine, pcm, width, height, sampleRate, now, output) }
    engine.frameSize = SIMD2(Int(width), Int(height))
    guard let frame = SceneFrame(engine, left: (0..<1024).map { pcm[2 * $0] }, right: (0..<1024).map { pcm[2 * $0 + 1] },
                                 sampleRate: sampleRate, now: now, desktop: true) else { return 0 }
    frame.draw(output, pixels: engine.frameSize)
    return frame.blends ? 2 : 1
}
