#if !canImport(Metal)
#if os(Android)
import Android
#else
import Foundation
#endif
import MilkDropABI

private typealias Engine = Unmanaged<Renderer>
private typealias Prepared = Unmanaged<CompiledPreset>

/// GPU resources live in the platform backend. Only immutable mesh indices
/// and noise pixels cross this boundary at startup.
@_cdecl("md_create")
public func createRenderer(_ seed: UInt32, _ memoryKiB: UInt32, _ callbacks: UnsafePointer<MDResources>?) -> UnsafeMutableRawPointer? {
    guard let output = callbacks?.pointee, let index = output.indices, let noise = output.noise,
          MemoryLayout<ShaderUniforms>.stride == MD_UNIFORM_BYTES,
          MemoryLayout<GeometryVertex>.stride == MD_GEOMETRY_STRIDE else { return nil }
    var state = UInt64(seed)
    let random: () -> Double = seed == 0 ? { .random(in: 0..<1) } : {
        state = state &* 6364136223846793005 &+ 1442695040888963407
        return Double(state >> 11) * 0x1p-53
    }
    for (i, dimensions) in [Renderer.meshSize, Renderer.compSize].enumerated() {
        WarpMesh.indices(dimensions).withUnsafeBufferPointer {
            index(output.user, Int32(i), $0.baseAddress, Int32($0.count))
        }
    }
    for (i, zoom) in [1, 4, 8, 1, 4].enumerated() {
        let volume = i >= 3
        let image = volume ? Noise.volume(size: 32, zoom: zoom, random: random) : Noise.plane(size: 256, zoom: zoom, random: random)
        image.withUnsafeBufferPointer { noise(output.user, Int32(i + 4), $0.baseAddress, volume ? 32 : 256, volume ? 32 : 1) }
    }
    let engine = Renderer(random: random)
    engine.globals.budget.limit = Int(min(memoryKiB, 524_288)) * 1024
    return Engine.passRetained(engine).toOpaque()
}

@_cdecl("md_destroy")
public func destroyRenderer(_ pointer: UnsafeMutableRawPointer?) {
    if let pointer { Engine.fromOpaque(pointer).release() }
}

/// Compilation and texture loading are isolated from the active frame. On
/// Windows this can run on a worker while the old preset continues playing.
@_cdecl("md_compile")
public func compilePreset(_ data: UnsafePointer<UInt8>?, _ count: Int32, _ backend: Int32,
                          _ callbacks: UnsafePointer<MDCompiler>?) -> UnsafeMutableRawPointer? {
    guard let data, (1...1_048_576).contains(count), backend == MD_D3D || backend == MD_GLES,
          let output = callbacks?.pointee, let compile = output.compile else { return nil }
    let language: ShaderLanguage = backend == MD_D3D ? .d3d : .gles
    let text = String(decoding: UnsafeBufferPointer(start: data, count: Int(count)), as: UTF8.self)
    let preset = PresetFile.parse(text, name: "")
    var sizes: [[SIMD2<Float>]] = []
    var fallback = false
    func build(_ source: String, _ stage: ShaderStage) -> TranslatedShader? {
        let pass: Int32 = stage == .warp ? 0 : 1
        for input in source.isEmpty ? [""] : [source, ""] {
            guard let shader = try? HLSLTranslator.native(input, stage: stage, language: language),
                  shader.source.withCString({ compile(output.user, pass, $0) != 0 }) else { continue }
            if input != source { fallback = true }
            var dimensions = [SIMD2<Float>]()
            for (i, texture) in shader.userTextures.enumerated() {
                let key = texture.name.lowercased()
                let result = key.withCString { output.texture?(output.user, pass, Int32(i + 9), $0) ?? 0 }
                dimensions.append(SIMD2(Float(max(1, result >> 32)), Float(max(1, result & 0xFFFFFFFF))))
            }
            sizes.append(dimensions)
            return shader
        }
        return nil
    }
    guard let warp = build(preset.warp, .warp), let comp = build(preset.comp, .comp) else { return nil }
    return Prepared.passRetained(CompiledPreset(preset, warp, comp, sizes: sizes, hasFallback: fallback)).toOpaque()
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
    do { try engine.show(prepared, blend: min(max(seconds, 0), 30)) }
    catch { return 0 }
    return prepared.hasFallback ? 2 : 1
}

@_cdecl("md_title")
public func showTitle(_ pointer: UnsafeMutableRawPointer?, _ duration: Double) {
    guard let pointer else { return }
    let engine = Engine.fromOpaque(pointer).takeUnretainedValue()
    engine.announcement = duration > 0 && duration.isFinite ? (engine.time, min(duration, 60)) : nil
}

@_cdecl("md_render")
public func renderFrame(_ pointer: UnsafeMutableRawPointer?, _ pcm: UnsafePointer<Float>?,
                        _ width: Int32, _ height: Int32, _ sampleRate: Double, _ now: Double,
                        _ callbacks: UnsafePointer<MDFrame>?) -> Int32 {
    guard let pointer, let pcm, let output = callbacks?.pointee,
          width >= 16, height >= 16, sampleRate.isFinite, sampleRate >= 8000, now.isFinite else { return 0 }
    let engine = Engine.fromOpaque(pointer).takeUnretainedValue()
    guard let current = engine.current, let mesh = output.mesh, let geometry = output.geometry else { return 0 }
    engine.frameSize = SIMD2(Int(width), Int(height))
    let l = (0..<1024).map { pcm[2 * $0] }, r = (0..<1024).map { pcm[2 * $0 + 1] }
    let plan = engine.beginFrame(current, left: l, right: r, sampleRate: sampleRate, now: now)
    let (mins, maxs) = Blur.ranges(plan.mixed)
    func draw(_ active: Renderer.Active, old: Bool, comp: Bool) {
        let blend = !old && plan.old != nil
        let values = old ? active.equations.values : plan.mixed
        let vertices = comp ? engine.compVertices(active, blend: blend) : engine.mesh.vertices(alpha: blend)
        var uniforms = ShaderUniforms(engine.shaderFrame(values, active, mins: mins, maxs: maxs, user: active.compiled.sizes[comp ? 1 : 0]))
        let wrap = (values["wrap"] ?? 1) != 0
        vertices.withUnsafeBufferPointer { buffer in
            withUnsafePointer(to: &uniforms) {
                mesh(output.user, comp ? 1 : 0, old ? 1 : 0, wrap ? 1 : 0, buffer.baseAddress,
                     Int32(buffer.count / WarpMesh.floatsPerVertex), $0)
            }
        }
    }

    if let old = plan.old { draw(old, old: true, comp: false) }
    draw(current, old: false, comp: false)
    if current.compiled.blurLevel > 0 {
        let (scale, bias) = Blur.scaleAndBias(mins: mins, maxs: maxs)
        for i in 0..<min(current.compiled.blurLevel, 3) {
            output.blur?(output.user, Int32(i), scale[i], bias[i], i == 0 ? Float(current.equations.values["b1ed"] ?? 0.25) : 0)
        }
    }
    engine.geometry.build(current: (current.geometry, current.equations),
                          previous: plan.old.map { ($0.geometry, $0.equations) },
                          blendProgress: min(1, plan.progress), mixed: plan.mixed,
                          frame: plan.globals, audio: engine.audio, mesh: engine.mesh)
    let batch = engine.geometry.batch
    let commands = batch.draws.map { draw -> MDDraw in
        let sampling: Int32 = switch draw.sampling { case .none: 0; case .clamp: 1; case .wrap: 2 }
        return MDDraw(primitive: draw.primitive.rawValue, first: Int32(draw.start), count: Int32(draw.count),
                      additive: draw.additive ? 1 : 0, sampling: sampling, offsetX: draw.offset.x,
                      offsetY: draw.offset.y, pointSize: draw.pointSize)
    }
    batch.vertices.withUnsafeBufferPointer { vertices in
        commands.withUnsafeBufferPointer { draws in
            geometry(output.user, vertices.baseAddress, Int32(vertices.count), draws.baseAddress, Int32(draws.count))
        }
    }
    func title(_ feedback: Bool) {
        guard let info = engine.announcement, let title = output.title else { return }
        let t = (engine.time - info.start) / info.duration
        if feedback && t < 1 { return }
        let points = TitleMesh.vertices(progress: t, intoTarget: feedback, time: engine.time,
                                        size: engine.frameSize, invAspectY: Float(1 / engine.aspect.y))
        points.withUnsafeBytes { bytes in
            TitleMesh.indices.withUnsafeBufferPointer {
                title(output.user, bytes.bindMemory(to: Float.self).baseAddress, $0.baseAddress, Int32($0.count),
                      Float(pow(max(t, 0), 0.3)), feedback ? 1 : 0)
            }
        }
        if !feedback && t >= 1 { engine.announcement = nil }
    }
    title(true)
    if let old = plan.old { draw(old, old: true, comp: true) }
    draw(current, old: false, comp: true)
    title(false)
    if engine.globals.budget.exhausted { return 0 }
    return plan.old == nil ? 1 : 2
}
#endif
