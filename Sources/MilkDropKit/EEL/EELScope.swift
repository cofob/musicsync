#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// One variable namespace (MilkDrop: the main preset, each custom wave, each custom shape has its own).
public final class EELScope {
    private let memory: EELMemory
    private let globals: EELGlobals
    private let random: () -> Double
    private var slots: [String: Int] = [:]
    /// The cells of the variables, and below the first one the constants and intermediate results of the programs, from -1 down.
    private var vars: UnsafeMutablePointer<Double>
    private var count = 0, capacity = 64
    private var lower = 0, lowerCapacity = 64
    private var constants: [UInt64: Int32] = [:], numbers: [Int32: Double] = [:], intermediates: [Int32] = []

    public init(memory: EELMemory, globals: EELGlobals, random: @escaping () -> Double = { .random(in: 0..<1) }) {
        self.memory = memory
        self.globals = globals
        self.random = random
        vars = .allocate(capacity: lowerCapacity + capacity) + lowerCapacity
    }

    deinit { (vars - lowerCapacity).deallocate() }

    private func grow(capacity: Int, lowerCapacity: Int) {
        let bigger = UnsafeMutablePointer<Double>.allocate(capacity: lowerCapacity + capacity) + lowerCapacity
        (bigger - lower).moveInitialize(from: vars - lower, count: lower + count)
        (vars - self.lowerCapacity).deallocate()
        (vars, self.capacity, self.lowerCapacity) = (bigger, capacity, lowerCapacity)
    }

    private func newLower(_ x: Double) -> Int32 {
        if lower == lowerCapacity { grow(capacity: capacity, lowerCapacity: lowerCapacity * 2) }
        lower += 1
        vars[-lower] = x
        return Int32(-lower)
    }

    /// The cell of a constant.
    func constant(_ x: Double) -> Int32 {
        if let cell = constants[x.bitPattern] { return cell }
        let cell = newLower(x)
        constants[x.bitPattern] = cell
        numbers[cell] = x
        return cell
    }
    func value(ofConstant cell: Int32) -> Double? { numbers[cell] }

    /// The cell of the intermediate result number `n`. No program needs them after its run.
    func intermediate(_ n: Int) -> Int32 {
        while n >= intermediates.count { intermediates.append(newLower(0)) }
        return intermediates[n]
    }

    /// Slot of a variable; names are case-insensitive. Creates the slot if new. regNN names go to the globals
    /// and get negative slots.
    public func slot(_ name: String) -> Int {
        let name = name.lowercased()
        if let slot = slots[name] { return slot }
        if name.count == 5, name.hasPrefix("reg"), let n = Int(name.dropFirst(3)), n >= 0 { return -1 - n }
        if count == capacity { grow(capacity: capacity * 2, lowerCapacity: lowerCapacity) }
        vars[count] = 0
        slots[name] = count
        count += 1
        return count - 1
    }

    public subscript(slot: Int) -> Double {
        get { slot >= 0 ? vars[slot] : globals.regs[-1 - slot] }
        set {
            if slot >= 0 { vars[slot] = newValue } else { globals.regs[-1 - slot] = newValue }
        }
    }

    public subscript(name: String) -> Double {
        get { self[slot(name)] }
        set { self[slot(name)] = newValue }
    }

    /// Whole statements text; `;` separated, `//` and `/* */` comments allowed. Throws EELError with a message.
    public func compile(_ source: String) throws -> EELProgram {
        var parser = try EELParser(source, resolve: slot)
        return EELCompiler.compile(try parser.parseProgram(), self)
    }

    /// Errors of blocks `compileOrSkip` left out.
    public private(set) var skipped: [String] = []

    /// As MilkDrop's preset loader: a block that does not compile is left out (an empty program) and the preset runs
    /// without it; the error goes to `skipped`.
    public func compileOrSkip(_ source: String) -> EELProgram {
        do { return try compile(source) } catch {
            skipped.append("\(error)")
            return try! compile("")  // empty code always compiles
        }
    }

    /// Joins the code lines of one .milk block (`per_frame_1`, `per_frame_2`...) as MilkDrop and butterchurn do:
    /// drops each line's `//` or `\\` comment (MilkDrop takes both), trims it, and joins with no separator, since old
    /// editors wrapped long lines in the middle of names.
    public static func joinCodeLines(_ lines: [String]) -> String {
        var result = ""
        for var line in lines {
            result += line.withUTF8 { bytes in
                let comment = [bytes.first("//", from: 0), bytes.first("\\\\", from: 0)].compactMap { $0 }.min()
                return bytes.trimmedText(0..<(comment ?? bytes.count))
            }
        }
        return result
    }

    /// Number of variable slots (regNN not included).
    var variableCount: Int { count }

    /// A scope with the same slots and values that shares memory, globals and random numbers, so programs compiled
    /// here also run there. For running independent code on other threads (`EELProgram.isIndependent`).
    func copy() -> EELScope {
        let other = EELScope(memory: memory, globals: globals, random: random)
        other.grow(capacity: capacity, lowerCapacity: lowerCapacity)
        (other.vars - lower).initialize(from: vars - lower, count: lower + count)
        (other.slots, other.count, other.lower) = (slots, count, lower)
        (other.constants, other.numbers, other.intermediates) = (constants, numbers, intermediates)
        return other
    }

    /// Copy of all variable values (regNN not included).
    public func snapshot() -> [Double] { Array(UnsafeBufferPointer(start: vars, count: count)) }

    /// Puts back the values of a `snapshot()`.
    public func restore(_ values: [Double]) {
        values.withUnsafeBufferPointer {
            if let base = $0.baseAddress { vars.update(from: base, count: min($0.count, count)) }
        }
    }

    public func run(_ program: EELProgram) {
        guard !program.isEmpty else { return }
        precondition(program.slotCount <= count, "EELProgram run on a scope that did not compile it")
        program.code.withUnsafeBufferPointer { execute(EELMath.self, $0.baseAddress!, $0.count, from: 0) }
    }

    /// `start`: where to go on after a change of the rounding.
    private func execute<Rounding: EELRounding>(_ rounding: Rounding.Type, _ code: UnsafePointer<EELInstruction>, _ end: Int, from start: Int) {
        let v = vars, r = globals.regs, mem = memory, gmem = globals.gmegabuf
        var pc = start
        while pc < end {
            let i = code + pc
            pc += 1
            let a = v + Int(i.pointee.a), to = v + Int(i.pointee.to)
            var b: UnsafeMutablePointer<Double> { @inline(__always) get { v + Int(i.pointee.b) } }
            switch i.pointee.op {
            case .move: to.pointee = a.pointee
            case .store: to.pointee = EELMath.stored(a.pointee)
            case .loadReg: to.pointee = r[Int(i.pointee.a)]
            case .loadMem: to.pointee = mem[Rounding.index(a.pointee)]
            case .loadGMem: to.pointee = gmem[Rounding.index(a.pointee)]
            case .storeReg: let x = EELMath.stored(b.pointee); r[Int(i.pointee.a)] = x; to.pointee = x
            case .storeMem: let x = EELMath.stored(b.pointee); mem[Rounding.index(a.pointee)] = x; to.pointee = x
            case .storeGMem: let x = EELMath.stored(b.pointee); gmem[Rounding.index(a.pointee)] = x; to.pointee = x
            case .storeRegRaw: let x = b.pointee; r[Int(i.pointee.a)] = x; to.pointee = x
            case .storeMemRaw: let x = b.pointee; mem[Rounding.index(a.pointee)] = x; to.pointee = x
            case .storeGMemRaw: let x = b.pointee; gmem[Rounding.index(a.pointee)] = x; to.pointee = x
            case .neg: to.pointee = -a.pointee
            case .not: to.pointee = EELMath.bool(!EELMath.isTrue(a.pointee))
            case .truth: to.pointee = EELMath.bool(EELMath.isTrue(a.pointee))
            case .sin: to.pointee = Rounding.transcendental(EELMath.sine(a.pointee))
            case .sinStore: to.pointee = EELMath.stored(Rounding.transcendental(EELMath.sine(a.pointee)))
            case .cos: to.pointee = a.pointee == 0 ? 1 : Rounding.transcendental(EELMath.cosine(a.pointee))
            case .cosStore: to.pointee = a.pointee == 0 ? 1 : EELMath.stored(Rounding.transcendental(EELMath.cosine(a.pointee)))
            case .tan: to.pointee = EELMath.tangent(a.pointee)
            case .asin: to.pointee = EELMath.asin(a.pointee)
            case .acos: to.pointee = EELMath.acos(a.pointee)
            case .atan: to.pointee = atan(a.pointee)
            case .exp: to.pointee = EELMath.exponential(a.pointee)
            case .log: to.pointee = log(a.pointee)
            case .log10: to.pointee = Rounding.transcendental(log10(a.pointee))
            case .sqrt: to.pointee = Rounding.sqrt(Swift.abs(a.pointee))
            case .sqr: to.pointee = Rounding.mul(a.pointee, a.pointee)
            case .abs: to.pointee = Swift.abs(a.pointee)
            case .sign: to.pointee = EELMath.sign(a.pointee)
            case .floor: to.pointee = a.pointee.rounded(.down)
            case .ceil: to.pointee = a.pointee.rounded(.up)
            case .invsqrt: to.pointee = Rounding.invsqrt(a.pointee)
            case .rand: to.pointee = EELMath.rand(a.pointee, random)
            case .add: to.pointee = Rounding.add(a.pointee, b.pointee)
            case .sub: to.pointee = Rounding.sub(a.pointee, b.pointee)
            case .mul: to.pointee = Rounding.mul(a.pointee, b.pointee)
            case .div: to.pointee = Rounding.div(a.pointee, b.pointee)
            case .addStore: to.pointee = EELMath.stored(Rounding.add(a.pointee, b.pointee))
            case .subStore: to.pointee = EELMath.stored(Rounding.sub(a.pointee, b.pointee))
            case .mulStore: to.pointee = EELMath.stored(Rounding.mul(a.pointee, b.pointee))
            case .divStore: to.pointee = EELMath.stored(Rounding.div(a.pointee, b.pointee))
            case .mod: to.pointee = Rounding.mod(a.pointee, b.pointee)
            case .pow:
                let changes = a.pointee.isNaN || b.pointee.isNaN
                to.pointee = EELMath.pow(a.pointee, b.pointee)
                if changes, Rounding.self != EELNearest.self { return execute(EELNearest.self, code, end, from: pc) }
            case .bitAnd: to.pointee = Double(Rounding.integer(a.pointee) & Rounding.integer(b.pointee))
            case .bitOr: to.pointee = Double(Rounding.integer(a.pointee) | Rounding.integer(b.pointee))
            case .eq: to.pointee = EELMath.bool(Rounding.equal(a.pointee, b.pointee))
            case .ne: to.pointee = EELMath.bool(!Rounding.equal(a.pointee, b.pointee))
            case .lt: to.pointee = EELMath.bool(EELMath.below(a.pointee, b.pointee))
            case .gt: to.pointee = EELMath.bool(EELMath.below(b.pointee, a.pointee))
            case .le: to.pointee = EELMath.bool(a.pointee <= b.pointee)
            case .ge: to.pointee = EELMath.bool(a.pointee >= b.pointee)
            case .min: to.pointee = EELMath.below(a.pointee, b.pointee) ? a.pointee : b.pointee
            case .max: to.pointee = EELMath.below(a.pointee, b.pointee) ? b.pointee : a.pointee
            case .atan2: to.pointee = atan2(a.pointee, b.pointee)
            case .sigmoid: to.pointee = EELMath.sigmoid(a.pointee, b.pointee)
            case .band: to.pointee = EELMath.bool(EELMath.isTrue(a.pointee) && EELMath.isTrue(b.pointee))
            case .bor: to.pointee = EELMath.bool(EELMath.isTrue(a.pointee) || EELMath.isTrue(b.pointee))
            case .memcpy: to.pointee = mem.copy(to: a.pointee, from: b.pointee, count: v[Int(i.pointee.c)])
            case .memset: to.pointee = mem.fill(a.pointee, value: b.pointee, count: v[Int(i.pointee.c)])
            case .jump: pc = Int(i.pointee.to)
            case .jumpIfFalse: if !EELMath.isTrue(a.pointee) { pc = Int(i.pointee.to) }
            case .jumpIfTrue: if EELMath.isTrue(a.pointee) { pc = Int(i.pointee.to) }
            case .jumpUnlessBelow: if !EELMath.below(a.pointee, b.pointee) { pc = Int(i.pointee.to) }
            case .jumpUnlessEqual: if !Rounding.equal(a.pointee, b.pointee) { pc = Int(i.pointee.to) }
            case .loopStart: to.pointee = Rounding.iterations(a.pointee)
            case .loopNext: if a.pointee >= 1 { a.pointee -= 1 } else { pc = Int(i.pointee.to) }
            case .and, .or: break
            }
        }
    }
}
