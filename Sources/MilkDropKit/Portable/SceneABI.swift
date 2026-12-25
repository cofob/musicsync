#if !canImport(Metal)
#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif
import MilkDropABI

@_cdecl("md_scene_version")
public func sceneVersion() -> Int32 { Int32(SceneCodec.version) }

@_cdecl("md_scene_info")
public func sceneInfo(_ packet: UnsafePointer<UInt8>?, _ count: Int32, _ out: UnsafeMutablePointer<MDSceneInfo>?) -> Int32 {
    guard let packet, count > 0, let header = SceneCodec.header(UnsafeRawBufferPointer(start: packet, count: Int(count))) else { return 0 }
    out?.pointee = MDSceneInfo(current: header.current, old: header.old, title: header.title, width: header.width, height: header.height)
    return 1
}

@_cdecl("md_scene_draw")
public func drawScene(_ packet: UnsafePointer<UInt8>?, _ count: Int32, _ width: Int32, _ height: Int32, _ callbacks: UnsafePointer<MDFrame>?) -> Int32 {
    guard let packet, count > 0, width >= 16, height >= 16, let output = callbacks?.pointee,
          let steps = SceneCodec.decode(UnsafeRawBufferPointer(start: packet, count: Int(count))), let last = steps.last else { return 0 }
    for step in steps {
        step.draw(output, pixels: SIMD2(Int(width), Int(height)))
        if step.comps.isEmpty { output.step?(output.user) }
    }
    return last.blends ? 2 : 1
}

#if !os(Android) && !os(WASI)
private typealias Sender = Unmanaged<SceneSender>

@_cdecl("md_scene_create")
public func createScene(_ seed: UInt32) -> UnsafeMutableRawPointer? { Sender.passRetained(SceneSender(seed: seed)).toOpaque() }

@_cdecl("md_scene_destroy")
public func destroyScene(_ pointer: UnsafeMutableRawPointer?) {
    if let pointer { Sender.fromOpaque(pointer).release() }
}

@_cdecl("md_scene_show")
public func showScene(_ pointer: UnsafeMutableRawPointer?, _ data: UnsafePointer<UInt8>?, _ count: Int32, _ id: UInt64, _ blend: Double) -> Int32 {
    guard let pointer, let data, (1...1_048_576).contains(count) else { return 0 }
    let text = String(decoding: UnsafeBufferPointer(start: data, count: Int(count)), as: UTF8.self)
    return Sender.fromOpaque(pointer).takeUnretainedValue().show(text, id: id, blend: blend) ? 1 : 0
}

@_cdecl("md_scene_title")
public func titleScene(_ pointer: UnsafeMutableRawPointer?, _ name: UInt32, _ seconds: Double) {
    if let pointer { Sender.fromOpaque(pointer).takeUnretainedValue().title(name, seconds: seconds) }
}

@_cdecl("md_scene_render")
public func renderScene(_ pointer: UnsafeMutableRawPointer?, _ stereo: UnsafePointer<Float>?, _ width: Int32, _ height: Int32, _ sampleRate: Double,
                        _ now: Double, _ rate: Double, _ drawn: Int32, _ out: UnsafeMutablePointer<UInt8>?, _ capacity: Int32) -> Int32 {
    guard let pointer, let stereo, let out else { return -1 }
    switch Sender.fromOpaque(pointer).takeUnretainedValue().render(stereo, width: Int(width), height: Int(height), sampleRate: sampleRate, now: now,
                                                                   rate: rate, drawn: Int(drawn)) {
    case .packet(let bytes):
        guard bytes.count <= capacity else { return 0 }
        out.update(from: bytes, count: bytes.count)
        return Int32(bytes.count)
    case .tooLarge: return 0
    case .failed: return -1
    }
}
#endif
#endif
