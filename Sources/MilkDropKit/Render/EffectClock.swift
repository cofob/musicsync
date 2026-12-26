/// Presets change their picture by a fixed amount in each step, so twice the steps make an effect twice as strong.
/// This clock runs them at one rate and leaves the frame rate to the display. A slower display gets several steps in
/// a frame. A faster one shows mixtures of the last two pictures.
struct EffectClock {
    struct Steps: Equatable {
        /// When each step of this frame happens. The last one is the time of the frame.
        var times: [Double]
        /// The display is faster than the effect.
        var mixes = false
        /// The share of the newest picture. The rest is the one before it.
        var phase = 1.0
    }

    /// The rates in the settings.
    static let rates = [30.0, 60, 120]
    private static let most = 4
    private var last: Double?
    private var intervals: [Double] = []
    private var credit = 0.0

    /// `rate`: steps per second, 0 for one step per frame. `mixes`: false makes at least one step for every frame.
    mutating func advance(to now: Double, rate: Double, mixes: Bool) -> Steps {
        guard rate > 0, let last, now > last, now - last < 0.25 else {
            (self.last, intervals, credit) = (now, [], 0)
            return Steps(times: [now])
        }
        self.last = now
        intervals.append(now - last)
        if intervals.count > 31 { intervals.removeFirst() }
        // Count whole display frames. Measured times jitter, and 59.94 Hz must not lose a step now and then.
        let usual = intervals.sorted()[intervals.count / 2]
        let period = intervals.reduce(0, +) / intervals.reduce(0) { $0 + max(1, ($1 / usual).rounded()) }
        let ratio = Self.snapped(period * rate), parts = 1 / ratio
        // The first estimates of the period can leave a share of a step that no frame of an even display needs.
        if parts == parts.rounded() { credit = (credit * parts).rounded() / parts }
        credit += max(1, ((now - last) / period).rounded()) * ratio
        let due = max(Int(credit + 1e-6), mixes && ratio < 1 ? 0 : 1)
        credit = min(max(credit - Double(due), 0), 1)
        let count = min(due, Self.most)
        let times = (0..<count).map { $0 == count - 1 ? now : last + (now - last) * Double($0 + 1) / Double(count) }
        // At 120 Hz the newest picture can show at once. At 144 Hz the shares would then pass 1, and the motion would stop and jump.
        let phase = ratio < 1 && parts != parts.rounded() ? credit : min(1, credit + ratio)
        return Steps(times: times, mixes: mixes && ratio < 1, phase: mixes ? phase : 1)
    }

    /// Steps per display frame. Nearly whole numbers, and the inverses of them, become exact.
    private static func snapped(_ ratio: Double) -> Double {
        func near(_ x: Double) -> Double? { abs(x - x.rounded()) <= 0.04 * x ? x.rounded() : nil }
        return ratio >= 0.97 ? near(ratio) ?? ratio : near(1 / ratio).map { 1 / $0 } ?? ratio
    }
}
