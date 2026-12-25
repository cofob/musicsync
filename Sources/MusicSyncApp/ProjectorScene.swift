#if os(macOS)
import Foundation
import MilkDropKit
import Playback

/// Computes the projector's frames on this Mac from the PCM packets that the projector gets, for the times at which
/// it plays them. Its state belongs to the queue.
final class ProjectorScene: @unchecked Sendable {
    /// What the projector reports. id: the digest of the preset whose shaders are ready.
    struct Target: Equatable { var id = "", preset = Data(), width = 0, height = 0, fps = 30, steps = 4, live = false, blend = 0.0, effect = 60.0 }

    /// 20 Mbit/s.
    private static let second = 2_500_000
    private let queue = DispatchQueue(label: "MusicSync.projector.scene", qos: .userInteractive)
    private let send: @MainActor @Sendable (Data, Int64) -> Void
    /// The projector computes this preset: it failed here or draws too much for the network.
    private let refuse: @MainActor @Sendable (String) -> Void
    private let sender = SceneSender()
    private var target = Target()
    private var shown = "", blocked = ""
    /// The last stereo frames, up to the time end. More than one frame of the picture needs, for those between packets.
    private var samples = [Float](repeating: 0, count: 2 * (2048 + ProjectorPCM.frames))
    private var end: Int64 = 0, next = 0.0, last: Int64 = 0
    private var window: Int64 = 0, bytes = 0
    /// This preset needs more network than there is for all its steps.
    private var single = false

    init(send: @escaping @MainActor @Sendable (Data, Int64) -> Void, refuse: @escaping @MainActor @Sendable (String) -> Void) {
        (self.send, self.refuse) = (send, refuse)
    }

    func aim(_ target: Target) { queue.async { self.target = target } }

    func title(_ caption: String, seconds: Double) {
        queue.async { self.sender.title(caption.isEmpty ? 0 : SceneSender.name(caption), seconds: caption.isEmpty ? 0 : seconds) }
    }

    /// pcm: 20 ms of 16-bit stereo that the projector plays from the time at.
    func push(_ pcm: Data, at: Int64) { queue.async { self.add(pcm, at) } }

    private func add(_ pcm: Data, _ at: Int64) {
        guard pcm.count == ProjectorPCM.frames * 4 else { return }
        if abs(at - end) > 60 {
            samples = samples.map { _ in 0 }
            next = Double(at)
        }
        end = at + 20
        samples.removeFirst(2 * ProjectorPCM.frames)
        pcm.withUnsafeBytes { raw in
            for i in 0..<2 * ProjectorPCM.frames {
                samples.append(Float(Int16(littleEndian: raw.loadUnaligned(fromByteOffset: 2 * i, as: Int16.self))) / 32767)
            }
        }
        while next <= Double(end) {
            frame(Int64(next.rounded()))
            next += 1000 / min(Double(target.fps), target.effect)
        }
    }

    private func frame(_ at: Int64) {
        guard !target.id.isEmpty, target.id != blocked, at > last || last - at > 1000 else { return }
        if shown != target.id {
            // The projector has the last preset only if it has drawn these frames until now.
            let blend = !shown.isEmpty && target.live && at - last < 500
            guard let id = UInt64(target.id.prefix(16), radix: 16),
                  sender.show(String(decoding: target.preset, as: UTF8.self), id: id, blend: blend ? target.blend : 0) else { return stop() }
            shown = target.id
            single = false
        }
        let later = min(max(Int(end - at) * 48, 0), ProjectorPCM.frames)
        let first = 2 * (ProjectorPCM.frames - later)
        let result = samples.withUnsafeBufferPointer {
            sender.render($0.baseAddress! + first, width: target.width, height: target.height, sampleRate: 48000, now: Double(at) / 1000,
                          rate: target.effect, drawn: single ? 1 : target.steps)
        }
        guard case .packet(let packet) = result else { return stop() }
        if !(0..<1000).contains(at - window) { (window, bytes) = (at, 0) }
        bytes += packet.count
        if bytes > Self.second, !single { (single, window, bytes) = (true, at, packet.count) }
        guard bytes <= Self.second else { return stop() }
        last = at
        let (data, send) = (Data(packet), send)
        DispatchQueue.main.async { MainActor.assumeIsolated { send(data, at) } }
    }

    private func stop() {
        (blocked, shown) = (target.id, "")
        let (id, refuse) = (blocked, refuse)
        DispatchQueue.main.async { MainActor.assumeIsolated { refuse(id) } }
    }
}
#endif
