import Foundation

/// Which preset shows and which comes next: on a timer, in random or alphabetical order. The next preset is known in
/// advance (`upcoming`), so its shaders can compile before it shows.
public struct PresetCycler: Sendable {
    public struct Options: Sendable, Equatable {
        /// Change on a timer, every `seconds`.
        public var cycle = true
        public var seconds = 20.0
        /// Seconds two presets mix at a change.
        public var blend = 2.7
        /// Random next preset; else alphabetical.
        public var shuffle = true
        public var builtIn = true
        /// Empty means unrestricted. The browser always keeps the complete library.
        public var favorites: Set<String> = []
        /// The preset of the present song (`SongPresets`): the automatic choice while it is eligible.
        public var preferred: String?
        /// Leave out presets that flash too much or are not measured yet (`FlashReport`).
        public var reduceFlashing = false
        /// Show presets whose files are broken too (`PresetDefect`).
        public var broken = false
        public var compatibility = Compatibility.original
        /// Ease jumps of the picture's brightness (`BrightnessLimiter`).
        public var limitBrightness = false
        /// Render scale: 0.5 low, 1 normal, 2 every screen pixel.
        public var quality = 1.0
        /// Steps of an effect per second, on every display (`EffectClock`).
        public var effectRate = 60.0
        /// Break titles that are too wide into lines. MilkDrop cuts them.
        public var wrapTitles = false

        public init() {}
    }

    /// A change the renderer must make: show `name`, mixing for `blend` seconds.
    public struct Change: Sendable, Equatable {
        public var name: String
        public var blend: Double
    }

    public var options = Options()
    public private(set) var names: [String] = []
    public private(set) var current: String?
    public private(set) var upcoming: String?
    public private(set) var excluded: Set<String> = []
    private var rotation: [String] = []
    private(set) var automaticNames: [String] = []
    public private(set) var manual = false

    public mutating func excludeFromRotation(_ names: Set<String>) {
        guard names != excluded else { return }
        excluded = names
        setNames(self.names)
    }
    private var index = -1
    /// What showed before the song's own preset.
    private var before: String?
    private var preferred: String? {
        options.preferred.flatMap { names.contains($0) && !excluded.contains($0) ? $0 : nil }
    }
    private var changed = 0.0
    private let random: @Sendable () -> Double

    public init(random: @escaping @Sendable () -> Double = { .random(in: 0..<1) }) { self.random = random }

    /// New list of names; the current preset keeps its place if it is still there.
    public mutating func setNames(_ names: [String]) {
        self.names = names
        let favorites = options.favorites.isEmpty ? [] : names.filter(options.favorites.contains)
        rotation = favorites.isEmpty ? names : favorites
        let allowed = rotation.filter { !excluded.contains($0) }
        automaticNames = allowed.isEmpty && !favorites.isEmpty ? names.filter { !excluded.contains($0) } : allowed
        index = current.flatMap(names.firstIndex) ?? -1
        pickUpcoming()
    }

    public mutating func setOptions(_ options: Options) {
        let order = options.shuffle != self.options.shuffle
        let changed = options.favorites != self.options.favorites || options.preferred != self.options.preferred
        self.options = options
        if changed { setNames(names) }
        else if order { pickUpcoming() }
    }

    /// `setOptions` for a song that starts or ends with its own preset (`preferred`): the change to show now, if any.
    public mutating func follow(_ options: Options, now: Double) -> Change? {
        let last = self.options.preferred
        setOptions(options)
        guard options.preferred != last, let current else { return nil }
        if preferred != nil {
            if last == nil { before = current }
            return advance(now: now)
        }
        // The user can have another preset by now.
        guard current == last else { return nil }
        if !options.cycle, let before, before != last, names.contains(before) { return select(before, now: now, automatic: true) }
        return advance(now: now)
    }

    /// `blend` nil: the options' blend time.
    public mutating func select(_ name: String, blend: Double? = nil, now: Double, automatic: Bool = false) -> Change? {
        guard let i = names.firstIndex(of: name) else { return nil }
        manual = !automatic
        index = i
        current = name
        changed = now
        pickUpcoming()
        return Change(name: name, blend: blend ?? options.blend)
    }

    public mutating func step(_ by: Int, now: Double) -> Change? {
        guard !rotation.isEmpty else { return nil }
        let start = current.flatMap(rotation.firstIndex) ?? (by < 0 ? 0 : -1)
        return select(rotation[((start + by) % rotation.count + rotation.count) % rotation.count], now: now)
    }

    /// The upcoming preset in random order (it is compiled already), else any random one.
    public mutating func random(now: Double) -> Change? {
        guard !rotation.isEmpty else { return nil }
        let name = options.shuffle && preferred == nil ? upcoming : nil
        return select(name ?? rotation[min(Int(random() * Double(rotation.count)), rotation.count - 1)], now: now)
    }

    /// The timed change, when it is due.
    public mutating func tick(now: Double) -> Change? {
        guard options.cycle, now - changed > options.seconds else { return nil }
        return advance(now: now)
    }

    public mutating func advance(now: Double) -> Change? {
        guard let upcoming else { return nil }
        if upcoming == current, upcoming == preferred { (changed, manual) = (now, false); return nil }
        return select(upcoming, now: now, automatic: true)
    }

    /// A preset that does not load: it leaves the list, and the next one shows if it was current.
    public mutating func drop(_ name: String, now: Double) -> Change? {
        let wasCurrent = name == current, place = index
        if wasCurrent { current = nil }
        setNames(names.filter { $0 != name })
        guard wasCurrent else { return nil }
        index = place - 1  // the next name moved into the dropped one's place
        pickUpcoming()
        return advance(now: now)
    }

    private mutating func pickUpcoming() {
        if let preferred { upcoming = preferred; return }
        guard !automaticNames.isEmpty else { upcoming = nil; return }
        if options.shuffle {
            upcoming = automaticNames[min(Int(random() * Double(automaticNames.count)), automaticNames.count - 1)]
        } else {
            var i = (index + 1) % names.count
            let restricted = !options.favorites.isEmpty && automaticNames.contains(where: options.favorites.contains)
            while excluded.contains(names[i]) || (restricted && !options.favorites.contains(names[i])) {
                i = (i + 1) % names.count
            }
            upcoming = names[i]
        }
    }
}
