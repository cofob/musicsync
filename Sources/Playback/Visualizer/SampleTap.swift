import AVFoundation
import Synchronization

/// The last second of what the audio taps put out, for the visualizer. The taps write on the audio thread
/// without waiting or allocating; the main thread reads the frames that play now.
public final class SampleTap: Sendable {
    static let capacity = 32768
    /// The tap gets audio ahead of the output; reads go back at most this far.
    static let maxDelay: TimeInterval = 0.5

    private struct Ring {
        var left = [Float](repeating: 0, count: SampleTap.capacity)
        var right = [Float](repeating: 0, count: SampleTap.capacity)
        /// Index of the next frame to write.
        var head = 0
        var written: Int64 = 0
        var contiguous = 0
        /// Item time just after the last written frame.
        var end: TimeInterval = 0
        var sampleRate: Double = 44100
    }

    private let ring = Mutex(Ring())
    private let on = Atomic<Bool>(false)

    public init() {}

    /// Off: the taps write nothing.
    public var isOn: Bool {
        get { on.load(ordering: .relaxed) }
        set { on.store(newValue, ordering: .relaxed) }
    }

    /// Copies 32-bit float frames, interleaved or not; one channel goes to both sides. Skips the buffer when a reader holds the lock.
    func write(_ list: UnsafeMutableAudioBufferListPointer, frames: Int, time: TimeInterval, sampleRate: Double) {
        guard isOn, frames > 0, sampleRate > 0, sampleRate <= 384000 else { return }
        _ = ring.withLockIfAvailable { r in
            let first = list.first.flatMap { b in b.mData.map { ($0.assumingMemoryBound(to: Float.self), Int(b.mNumberChannels)) } }
            guard let (data, stride) = first, stride > 0 else { return }
            // Planar stereo has the right channel in the second buffer; interleaved has it at offset 1.
            let rightData: UnsafeMutablePointer<Float>, rightOffset: Int
            if stride > 1 { rightData = data; rightOffset = 1 }
            else if list.count > 1, let d = list[1].mData { rightData = d.assumingMemoryBound(to: Float.self); rightOffset = 0 }
            else { rightData = data; rightOffset = 0 }
            if r.sampleRate != sampleRate || !time.isFinite || abs(time - r.end) > 0.002 {
                r.contiguous = 0
            }
            r.contiguous = min(Self.capacity, r.contiguous + frames)
            for frame in 0..<frames {
                r.left[r.head] = data[frame * stride]
                r.right[r.head] = rightData[frame * stride + rightOffset]
                r.head = (r.head + 1) % Self.capacity
            }
            r.written += Int64(frames)
            r.end = time.isFinite ? time + Double(frames) / sampleRate : r.end
            r.sampleRate = sampleRate
        }
    }

    /// Rate of the last written audio.
    public var sampleRate: Double { ring.withLock { $0.sampleRate } }
    /// Discard audio that predates a seek or a switch to process capture.
    public var writePosition: Int64 { ring.withLock { $0.written } }

    /// Sequential output for a process tap. Keep at most 100 ms of backlog.
    public func packet(cursor: inout Int64) -> Data? {
        ring.withLock { r in
            let rate = r.sampleRate
            guard rate.isFinite, (8000...192000).contains(rate) else { return nil }
            let count = Int64((rate / 50).rounded())
            if cursor < r.written - 5 * count { cursor = r.written - count }
            guard cursor >= 0, cursor + count <= r.written else { return nil }
            let start = Int(cursor % Int64(Self.capacity))
            cursor += count
            return ProjectorPCM.encode(frames: Int(count)) { i in
                let index = (start + i) % Self.capacity
                return (r.left[index], r.right[index])
            }
        }
    }

    /// Pull only decoded samples from this item. Never repeat the newest
    /// block when AVFoundation has not decoded the requested time yet.
    func projected(at start: Double, rate: Double) -> [(Float, Float)]? {
        guard start.isFinite, rate.isFinite, rate > 0, rate <= 4 else { return nil }
        return ring.withLock { r in
            let distance = (r.end - start) * r.sampleRate
            // Item time is floating point. Round before comparing with the
            // integer write cursor so exact buffer boundaries stay readable.
            guard distance.isFinite, distance >= 0.5, distance < Double(Self.capacity) + 0.5 else { return nil }
            let count = Int(distance.rounded())
            let step = rate * r.sampleRate / 48000
            guard count <= r.contiguous, count >= Int((Double(ProjectorPCM.frames) * step).rounded()) else { return nil }
            let first = (r.head - count + Self.capacity) % Self.capacity
            var block = [(Float, Float)]()
            block.reserveCapacity(ProjectorPCM.frames)
            for frame in 0..<ProjectorPCM.frames {
                let phase = Double(frame) * step
                let whole = min(Int(phase), count - 1)
                let i = (first + whole) % Self.capacity
                let j = whole + 1 < count ? (i + 1) % Self.capacity : i
                let fraction = Float(phase - Double(whole))
                let left = r.left[i] + fraction * (r.left[j] - r.left[i])
                let right = r.right[i] + fraction * (r.right[j] - r.right[i])
                block.append((left, right))
            }
            return block
        }
    }

    /// The `count` frames that end at item time `time` (the newest ones when the tap is not ahead of it).
    public func latest(_ count: Int, at time: TimeInterval) -> (left: [Float], right: [Float]) {
        let count = min(count, Self.capacity / 2)
        return ring.withLock { r in
            let delay = min(max(r.end - time, 0), Self.maxDelay)
            let back = Int(delay * r.sampleRate)
            let start = (r.head - back - count + 2 * Self.capacity) % Self.capacity
            let indexes = (0..<count).map { (start + $0) % Self.capacity }
            return (indexes.map { r.left[$0] }, indexes.map { r.right[$0] })
        }
    }
}
