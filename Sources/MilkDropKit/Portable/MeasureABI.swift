#if !canImport(Metal) && !os(Android) && !os(WASI)
import Foundation
import Support

private enum Measurement {
    static let song = (0..<PresetMeasurer.frames).map { DemoTrack.samples(frame: $0) }
}

@_cdecl("md_demo_audio")
public func demoAudio(_ frame: Int32, _ destination: UnsafeMutablePointer<Float>) {
    let source = Measurement.song[max(Int(frame), 0) % PresetMeasurer.frames]
    for i in source.indices {
        destination[2*i] = source[i]
        destination[2*i + 1] = source[i]
    }
}

private final class Clip {
    var pictures: [LookFrame] = []
}

@_cdecl("md_measure_begin")
public func measureBegin() -> UnsafeMutableRawPointer {
    Unmanaged.passRetained(Clip()).toOpaque()
}

@_cdecl("md_measure_add")
public func measureAdd(_ handle: UnsafeMutableRawPointer, _ bytes: UnsafePointer<UInt8>, _ pitch: Int32) {
    let clip = Unmanaged<Clip>.fromOpaque(handle).takeUnretainedValue()
    let size = PresetMeasurer.size
    guard clip.pictures.count < PresetMeasurer.frames, pitch >= size.x * 4 else { return }
    // Downsample while the staging texture is mapped. Only the small look
    // frames survive across draws, even on a padded GPU row stride.
    let pixels = UnsafeBufferPointer(start: bytes, count: Int(pitch) * size.y)
    clip.pictures.append(LookFrame(bgra: pixels, width: size.x, height: size.y, pitch: Int(pitch)))
}

@_cdecl("md_measure_end")
public func measureEnd(_ handle: UnsafeMutableRawPointer, _ results: UnsafeMutablePointer<Double>?) -> Int32 {
    let clip = Unmanaged<Clip>.fromOpaque(handle).takeRetainedValue()
    guard let result = results, clip.pictures.count == PresetMeasurer.frames else { return 0 }
    let report = PresetMeasurer.measure(clip.pictures)
    let mood = report.mood
    result[0] = mood.arousal
    result[1] = mood.valence
    result[2] = mood.tension
    result[3] = report.flash.general
    result[4] = report.flash.red
    result[5] = report.flash.screen
    result[6] = report.flash.isSafe ? 1 : 0
    return 1
}

// The host supplies eligible candidates in stable name order.
@_cdecl("md_match")
public func matchingPreset(_ values: UnsafePointer<Double>, _ count: Int32, _ target: UnsafePointer<Double>,
                           _ random: Double) -> Int32 {
    guard count > 0, count < 1_000_000, random.isFinite, random >= 0, random < 1 else { return -1 }
    func mood(_ input: UnsafePointer<Double>) -> Mood {
        Mood(arousal: input[0], valence: input[1], tension: input[2])
    }
    let choices = (0..<Int(count)).map { i in (name: String(i), mood: mood(values.advanced(by: 3*i))) }
    let requested = mood(target).mixed(with: mood(target.advanced(by: 3)), 0.3)
    guard let pick = MoodMatcher.pick(choices, near: requested, random: random) else { return -1 }
    return Int32(pick) ?? -1
}
#endif
