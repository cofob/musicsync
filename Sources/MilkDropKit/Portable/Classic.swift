#if !canImport(Metal)
#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
import VisualizerDSP
#endif
import MilkDropABI

// GPU batches for the same bars, peak caps and two-channel trail drawn by
// NativeVisualizers.swift on Apple platforms. Dimensions here are logical points.
final class ClassicRenderer {
    private let spectrum = Spectrum()
    private var analysisClock = AnalysisClock()
    private var bands = [Float]()
    private var decay = Falloff()
    private var last: Double?
    private var previousMode: Int32 = -1
    private var shift = 0.0
    private var trail = [[Float]]()
    private var size = SIMD2<Float>(1, 1)
    private var vertices = [GeometryVertex]()

    func render(_ samples: UnsafePointer<Float>, rate: Double, now: Double, width: Int, height: Int,
                settings: MDClassic, output: MDFrame) {
        let scale = min(max(settings.scale, 0.25), 6)
        size = SIMD2(Float(width), Float(height)) / scale
        if previousMode != settings.mode || now - (last ?? now) > 0.5 {
            trail.removeAll()
            decay = Falloff()
            analysisClock = AnalysisClock()
            previousMode = settings.mode
        }
        let dt = min(max(now - (last ?? now), 0), 0.25)
        last = now
        shift += (Double(settings.palette) * 0.382 - shift) * min(1, dt * 6)
        vertices.removeAll(keepingCapacity: true)
        if settings.mode == 1 {
            trail.append(Array(UnsafeBufferPointer(start: samples.advanced(by: 2048), count: 2048)))
            if trail.count > 3 { trail.removeFirst() }
            for (age, frame) in trail.reversed().enumerated() {
                for channel in 0...1 {
                    let color = hue(channel == 0 ? 0.39 : 0.55, saturation: 0.7)
                    if age == 0 { line(frame, channel, color, 5, 0.2) }
                    line(frame, channel, color, age == 0 ? 2 : 1.5, 1 - Float(age) / 3)
                }
            }
        } else {
            bars(samples, rate, now, dt, settings)
        }
        var batch = MDDraw(primitive: 3, first: 0, count: Int32(vertices.count), additive: 0, sampling: 0,
                           offsetX: 0, offsetY: 0, pointSize: 1)
        vertices.withUnsafeBufferPointer {
            output.geometry?(output.user, $0.baseAddress, Int32($0.count), nil, 0, &batch, 1)
        }
    }

    private func hue(_ value: Double, saturation s: Float, brightness v: Float = 1) -> SIMD4<Float> {
        let h = Float((value + shift).truncatingRemainder(dividingBy: 1)) * 6
        func channel(_ offset: Float) -> Float {
            let k = (h + offset).truncatingRemainder(dividingBy: 6)
            return v * (1 - s * max(0, min(1, min(k, 4 - k))))
        }
        return SIMD4(channel(5), channel(3), channel(1), 1)
    }

    private func vertex(_ xy: SIMD2<Float>, _ c: SIMD4<Float>) -> GeometryVertex {
        GeometryVertex(position: xy * 2 / size - SIMD2(repeating: 1), color: c)
    }

    private func quad(_ a: GeometryVertex, _ b: GeometryVertex, _ c: GeometryVertex, _ d: GeometryVertex) {
        vertices.append(a); vertices.append(b); vertices.append(c)
        vertices.append(c); vertices.append(b); vertices.append(d)
    }

    private func rect(_ x: Float, _ top: Float, _ w: Float, _ bottom: Float, _ color: SIMD4<Float>, _ end: SIMD4<Float>? = nil) {
        guard bottom > top else { return }
        quad(vertex(SIMD2(x, top), color), vertex(SIMD2(x + w, top), color),
             vertex(SIMD2(x, bottom), end ?? color), vertex(SIMD2(x + w, bottom), end ?? color))
    }

    private func bars(_ samples: UnsafePointer<Float>, _ rate: Double, _ now: Double, _ dt: Double, _ config: MDClassic) {
        let small = size.x < 400
        let w: Float = small ? 6 : 12, gap: Float = small ? 2 : 3, pad: Float = small ? 8 : 20
        let count = max(1, Int((size.x - 2 * pad + gap) / (w + gap)))
        decay.barRise = config.limit != 0 ? 4 : .greatestFiniteMagnitude
        decay.barFall = config.falloff
        #if os(Android) || os(WASI)
        let analyze = true
        #else
        if bands.count != count { analysisClock = AnalysisClock() }
        let analyze = analysisClock.tick(now)
        #endif
        if analyze {
            let mono = (0..<2048).map { (samples[$0 * 2] + samples[$0 * 2 + 1]) / 2 }
            bands = spectrum.bands(mono, sampleRate: rate, count: count)
        }
        decay.update(bands, dt: dt)
        let h = max(1, size.y - pad * 2), bottom = size.y - pad
        let x0 = (size.x - Float(count) * (w + gap) + gap) / 2
        let low = hue(0.33, saturation: 0.9, brightness: 0.95)
        let mid = hue(0.165, saturation: 0.9, brightness: 0.95)
        let high = hue(0, saturation: 0.9, brightness: 0.95)
        for i in 0..<count {
            let x = x0 + Float(i) * (gap + w), y = decay.bars[i]
            rect(x, pad, w, bottom, SIMD4(1, 1, 1, 0.05))
            let half = min(0.5, y)
            rect(x, bottom - h * half, w, bottom, low + (mid - low) * (2 * half), low)
            if y > 0.5 {
                rect(x, bottom - h * y, w, bottom - h * 0.5, mid + (high - mid) * (2 * y - 1), mid)
            }
        }
        if config.segmented != 0 {
            var y = bottom - 4
            while y > pad {
                rect(0, y, size.x, y + 1, SIMD4(0, 0, 0, 1))
                y -= 4
            }
        }
        if config.peaks != 0 {
            for i in 0..<count {
                let y = bottom - h * decay.peaks[i]
                rect(x0 + Float(i) * (gap + w), y - 2, w, y, SIMD4(1, 1, 1, 0.85))
            }
        }
    }

    private func line(_ pcm: [Float], _ channel: Int, _ color: SIMD4<Float>, _ width: Float, _ alpha: Float) {
        let n = min(1024, max(Int(size.x / 2), 2))
        var tint = color
        tint.w = alpha
        func point(_ i: Int) -> SIMD2<Float> {
            let sample = min(max(pcm[2 * (i * 1024 / n) + channel], -1), 1)
            return SIMD2(size.x * Float(i) / Float(n - 1), size.y * ((channel == 0 ? 0.3 : 0.7) - sample * 0.25))
        }
        var a = point(0)
        var previous: SIMD2<Float>?
        for i in 1..<n {
            let b = point(i), delta = b - a
            let length = (delta.x * delta.x + delta.y * delta.y).squareRoot()
            let normal = SIMD2(-delta.y, delta.x) * (width * 0.5 / max(0.001, length))
            let start = previous ?? normal
            quad(vertex(a + start, tint), vertex(a - start, tint), vertex(b + normal, tint), vertex(b - normal, tint))
            previous = normal
            a = b
        }
    }
}

@_cdecl("md_classic")
public func classicFrame(_ pointer: UnsafeMutableRawPointer?, _ pcm: UnsafePointer<Float>?, _ width: Int32, _ height: Int32,
                         _ rate: Double, _ now: Double, _ config: UnsafePointer<MDClassic>?, _ callback: UnsafePointer<MDFrame>?) -> Int32 {
    guard let pointer, let pcm, let config, let callback, (16...16384).contains(width), (16...16384).contains(height),
          config.pointee.scale.isFinite, rate >= 8000, rate.isFinite, now.isFinite else { return 0 }
    let engine = Unmanaged<SceneSimulation>.fromOpaque(pointer).takeUnretainedValue()
    engine.classic.render(pcm, rate: rate, now: now, width: Int(width), height: Int(height), settings: config.pointee, output: callback.pointee)
    return 1
}
#endif
