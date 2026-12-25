/// Single render-thread budget shared by the two blending presets, their
/// element scopes and gmegabuf. Zero means no application-level limit.
final class EELBudget {
    var limit = 0, bytes = 0
    var exhausted = false
    func acquire(_ count: Int) -> Bool {
        guard limit == 0 || bytes + count <= limit else { exhausted = true; return false }
        bytes += count
        return true
    }
}

/// 8M doubles in sparse blocks. Unwritten cells read zero.
public final class EELMemory {
    #if canImport(Metal)
    static let blockSize = 65536
    #else
    static let blockSize = 4096
    #endif
    static let blockCount = 8_388_608 / blockSize
    private static let blockBytes = blockSize * MemoryLayout<Double>.stride
    private let budget: EELBudget?
    /// gmegabuf: only 2^20 cells, and an index outside of them starts again at the other end.
    private var wraps = false
    static let size = blockSize * blockCount

    private var blocks = [UnsafeMutablePointer<Double>?](repeating: nil, count: blockCount)

    public init() { budget = nil }
    init(budget: EELBudget, wraps: Bool = false) {
        self.budget = budget
        self.wraps = wraps
    }

    deinit {
        for case let block? in blocks {
            block.deallocate()
            budget?.bytes -= Self.blockBytes
        }
    }

    /// The cell at an index from `EELMath.index`. Out of range reads 0 and ignores writes.
    subscript(index: Int32) -> Double {
        @inline(__always) get {
            guard let i = cell(index), let block = blocks[i / Self.blockSize] else { return 0 }
            return block[i % Self.blockSize]
        }
        @inline(__always) set {
            guard let i = cell(index) else { return }
            block(i / Self.blockSize)?[i % Self.blockSize] = newValue
        }
    }

    /// EEL `memcpy(dest, src, count)`: copies like `memmove`, clipped to the buffer as butterchurn does. Returns `dest`.
    func copy(to dest: Double, from src: Double, count: Double) -> Double {
        var (d, s, n) = (Self.offset(dest), Self.offset(src), Self.offset(count))
        if s < 0 { (n, d, s) = (n + s, d - s, 0) }
        if d < 0 { (n, s, d) = (n + d, s - d, 0) }
        n = min(n, Double(Self.size) - max(d, s))
        if d < s {
            var k = 0.0
            while k < n { self[Int32(d + k)] = self[Int32(s + k)]; k += 1 }
        } else if d > s {
            var k = n - 1
            while k >= 0 { self[Int32(d + k)] = self[Int32(s + k)]; k -= 1 }
        }
        return dest
    }

    /// EEL `memset(dest, value, count)`, clipped to the buffer. Returns `dest`.
    func fill(_ dest: Double, value: Double, count: Double) -> Double {
        let start = Self.offset(dest), d = max(start, 0)
        let n = min(Self.offset(count) + min(start, 0), Double(Self.size) - d)
        var k = 0.0
        while k < n { self[Int32(d + k)] = value; k += 1 }
        return dest
    }

    /// What `memcpy` and `memset` make of an argument.
    private static func offset(_ x: Double) -> Double {
        let i = (x + 0.0001).rounded(.towardZero)
        return abs(i) < 0x1p31 ? i : -0x1p31
    }

    @inline(__always) private func cell(_ index: Int32) -> Int? {
        if wraps { return Int(index & 0xF_FFFF) }
        return index >= 0 && index < Self.size ? Int(index) : nil
    }

    private func block(_ n: Int) -> UnsafeMutablePointer<Double>? {
        if let block = blocks[n] { return block }
        guard budget?.acquire(Self.blockBytes) != false else { return nil }
        let block = UnsafeMutablePointer<Double>.allocate(capacity: Self.blockSize)
        block.initialize(repeating: 0, count: Self.blockSize)
        blocks[n] = block
        return block
    }
}

/// reg00..reg99 and gmegabuf: shared by all presets, survive preset changes.
public final class EELGlobals: @unchecked Sendable {
    let regs = UnsafeMutablePointer<Double>.allocate(capacity: 100)
    let budget = EELBudget()
    let gmegabuf: EELMemory

    public init() {
        gmegabuf = EELMemory(budget: budget, wraps: true)
        regs.initialize(repeating: 0, count: 100)
    }

    deinit { regs.deallocate() }
}
