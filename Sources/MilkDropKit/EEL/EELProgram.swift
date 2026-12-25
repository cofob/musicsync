/// Compiled EEL code. Run it only on the scope that compiled it.
public struct EELProgram: Sendable {
    let code: [EELInstruction]
    /// One more than the highest variable slot the code uses.
    let slotCount: Int

    public var isEmpty: Bool { code.isEmpty }
}

extension EELProgram {
    /// Whether runs on copies of one scope give the same results as runs one after another on that scope: the code
    /// writes no registers or memory, takes no random numbers, and reads no variable it writes unless that variable
    /// is in `fresh` (set before each run) or was written before on every path to the read.
    /// `results`: the variables read after the run.
    func isIndependent(fresh: Set<Int>, results: [Int] = []) -> Bool {
        let stored = stored
        // What each path has written. nil: no path comes here. The way back in a loop adds nothing, since it goes to a place where
        // less was written.
        var written: Set<Int>? = fresh, waiting: [Int: Set<Int>] = [:]
        func meet(_ a: Set<Int>?, _ b: Set<Int>?) -> Set<Int>? { a.map { a in b.map { a.intersection($0) } ?? a } ?? b }
        for (pc, i) in code.enumerated() {
            if let other = waiting.removeValue(forKey: pc) { written = meet(written, other) }
            guard let now = written else { continue }
            if [.storeReg, .storeRegRaw, .storeMem, .storeGMem, .storeMemRaw, .storeGMemRaw, .memcpy, .memset, .rand].contains(i.op) { return false }
            if i.operands.contains(where: { $0 >= 0 && stored.contains($0) && !now.contains($0) }) { return false }
            if i.op.hasResult {
                if i.to >= 0 { written?.insert(Int(i.to)) }
            } else {
                if i.to > pc { waiting[Int(i.to)] = meet(waiting[Int(i.to)], now) }
                if i.op == .jump { written = nil }
            }
        }
        let end = meet(written, waiting[code.count]) ?? fresh
        return results.allSatisfy { !stored.contains($0) || end.contains($0) }
    }

    /// The variables that the code sets.
    var stored: Set<Int> { Set(code.lazy.filter(\.op.hasResult).map { Int($0.to) }.filter { $0 >= 0 }) }

    /// The code changes what other code reads: the registers, gmegabuf, the random numbers. megabuf counts too, for its share of the
    /// memory of all.
    var writesShared: Bool {
        code.contains { [.storeReg, .storeRegRaw, .storeGMem, .storeGMemRaw, .rand, .storeMem, .storeMemRaw, .memcpy, .memset].contains($0.op) }
    }
    var readsShared: Bool { code.contains { $0.op == .loadReg || $0.op == .loadGMem } }
}

/// A compile error, with the line in the message.
public struct EELError: Error, CustomStringConvertible {
    public let message: String

    init(_ message: String) { self.message = message }

    public var description: String { message }
}

/// Operations. The code works on the cells of its scope: `to` gets the result of `a`, `b` and `c`.
enum EELOp: UInt8, Sendable {
    /// Copies `a`. `store` is a `=`, which turns infinities, NaN and denormals into 0; the compound assignments keep them.
    case move, store
    /// `a` is the number of the register.
    case loadReg, loadMem, loadGMem
    /// Stores `b` in register or cell `a`, and in `to`, as the value of the assignment.
    case storeReg, storeMem, storeGMem, storeRegRaw, storeMemRaw, storeGMemRaw
    case neg, not, truth, sin, cos, tan, asin, acos, atan, exp, log, log10, sqrt, sqr, abs, sign, floor, ceil, invsqrt, rand
    case add, sub, mul, div, mod, pow, bitAnd, bitOr, eq, ne, lt, gt, le, ge, min, max, atan2, sigmoid, band, bor
    /// The operation and `store`.
    case addStore, subStore, mulStore, divStore, sinStore, cosStore
    case memcpy, memset
    /// Go on at instruction `to`. With a condition: `a`, or a comparison of `a` and `b`.
    case jump, jumpIfFalse, jumpIfTrue, jumpUnlessBelow, jumpUnlessEqual
    /// `loopStart` makes a loop count of `a`; `loopNext` counts `a` down, or goes on at `to` when it is used up.
    case loopStart, loopNext
    /// Only in the syntax tree.
    case and, or

    var hasResult: Bool {
        switch self {
        case .jump, .jumpIfFalse, .jumpIfTrue, .jumpUnlessBelow, .jumpUnlessEqual, .loopNext: false
        default: true
        }
    }

    /// How many of `a`, `b` and `c` are cells.
    var operands: Int {
        switch self {
        case .loadReg, .jump: 0
        case .move, .store, .loadMem, .loadGMem, .neg, .not, .truth, .sin, .cos, .tan, .asin, .acos, .atan, .exp, .log, .log10, .sqrt, .sqr,
             .abs, .sign, .floor, .ceil, .invsqrt, .rand, .sinStore, .cosStore, .jumpIfFalse, .jumpIfTrue, .loopStart, .loopNext: 1
        case .memcpy, .memset: 3
        default: 2
        }
    }
}

struct EELInstruction: Sendable {
    var op: EELOp
    var to: Int32 = 0, a: Int32 = 0, b: Int32 = 0, c: Int32 = 0

    /// The cells that it reads.
    var operands: [Int] {
        if op == .storeReg || op == .storeRegRaw { return [Int(b)] }
        return [Int(a), Int(b), Int(c)].prefix(op.operands).map { $0 }
    }
}

/// Turns a syntax tree into code. Its cells are the variables from 0, and below them the constants and the intermediate results.
struct EELCompiler {
    /// Most iterations of one `loop` or `while`, as in MilkDrop.
    static let maxIterations = 1_048_576.0

    private var code: [EELInstruction] = []
    private var slotCount = 0
    /// Last jump target: the instruction there must stay, so none before it changes any more.
    private var label = -1
    private let scope: EELScope

    static func compile(_ node: EELNode, _ scope: EELScope) -> EELProgram {
        var compiler = EELCompiler(scope: scope)
        compiler.run(node, 0)
        return EELProgram(code: compiler.code, slotCount: compiler.slotCount)
    }

    private init(scope: EELScope) { self.scope = scope }

    /// The cell with the value of `node`. `depth`: how many intermediate results must stay; the next one is free.
    private mutating func value(_ node: EELNode, _ depth: Int) -> Int32 {
        let free = scope.intermediate(depth)
        switch node {
        case .number(let n): return scope.constant(n)
        case .read(.variable(let slot)):
            if slot < 0 { return emit(.loadReg, free, Int32(-1 - slot)) }
            slotCount = Swift.max(slotCount, slot + 1)
            return Int32(slot)
        case .read(.memory(let index, let global)): return emit(global ? .loadGMem : .loadMem, free, value(index, depth))
        case .assign(.variable(let slot), let op, let new):
            let to = slot < 0 ? free : Int32(slot)
            if let op {
                let old = keep(value(.read(.variable(slot)), depth), depth, over: [new]), x = value(new, after(old, depth))
                emit(op, to, old, x)
                if slot < 0 { emit(.storeRegRaw, to, Int32(-1 - slot), to) }
                return to
            }
            let x = value(new, depth)
            if slot < 0 { return emit(.storeReg, to, Int32(-1 - slot), x) }
            slotCount = Swift.max(slotCount, slot + 1)
            if label != code.count, let last = code.last, last.op.hasResult, last.to == x, x == free, let whole = Self.stores[last.op] {
                (code[code.count - 1].op, code[code.count - 1].to) = (whole, to)
                return to
            }
            return emit(.store, to, x)
        case .assign(.memory(let index, let global), let op, let new):
            let at = keep(value(index, depth), depth, over: [new])
            var next = after(at, depth), x: Int32
            if let op {
                let old = emit(global ? .loadGMem : .loadMem, scope.intermediate(next), at)
                next += 1
                x = emit(op, old, old, value(new, next))
            } else {
                x = value(new, next)
            }
            return emit(op == nil ? (global ? .storeGMem : .storeMem) : (global ? .storeGMemRaw : .storeMemRaw), free, at, x)
        case .call(let op, let args):
            var cells: [Int32] = [], next = depth
            for (n, arg) in args.enumerated() {
                cells.append(keep(value(arg, next), next, over: args[(n + 1)...]))
                next = after(cells[n], next)
            }
            if let x = fold(op, cells) { return x }
            cells += [0, 0]
            return emit(op, free, cells[0], cells[1], args.count > 2 ? cells[2] : 0)
        case .and(let a, let b), .or(let a, let b):
            let isAnd = if case .and = node { true } else { false }
            let skip = isAnd ? jump(unless: a, depth) : emitJump(.jumpIfTrue, value(a, depth))
            emit(.truth, free, value(b, depth))
            let end = emitJump(.jump)
            place(skip)
            emit(.move, free, scope.constant(isAnd ? 0 : 1))
            place(end)
            return free
        case .select(let condition, let a, let b):
            let otherwise = jump(unless: condition, depth)
            copy(value(a, depth), to: free)
            let end = emitJump(.jump)
            place(otherwise)
            copy(value(b, depth), to: free)
            place(end)
            return free
        case .sequence(let items):
            guard let last = items.last else { return scope.constant(0) }
            for item in items.dropLast() { run(item, depth) }
            return value(last, depth)
        case .loop(let count, let body):
            emit(.loopStart, free, value(count, depth))
            loop(free) { compiler in
                compiler.run(body, depth + 1)
                return compiler.emitJump(.jump)
            }
            return scope.constant(0)
        case .whileLoop(let body):
            emit(.move, free, scope.constant(Self.maxIterations))
            loop(free) { compiler in compiler.emitJump(.jumpIfTrue, compiler.value(body, depth + 1)) }
            return scope.constant(0)
        }
    }

    /// The code of `node` where nothing needs its value.
    private mutating func run(_ node: EELNode, _ depth: Int) {
        switch node {
        case .sequence(let items): for item in items { run(item, depth) }
        case .select(let condition, let a, let b):
            let otherwise = jump(unless: condition, depth)
            run(a, depth)
            if case .number = b { return place(otherwise) }
            let end = emitJump(.jump)
            place(otherwise)
            run(b, depth)
            place(end)
        case .and(let a, let b):
            let skip = jump(unless: a, depth)
            run(b, depth)
            place(skip)
        case .or(let a, let b):
            let skip = emitJump(.jumpIfTrue, value(a, depth))
            run(b, depth)
            place(skip)
        default: _ = value(node, depth)
        }
    }

    /// `x` itself, or a copy when a variable changes in one of the expressions that come before its use.
    private mutating func keep(_ x: Int32, _ depth: Int, over others: some Sequence<EELNode>) -> Int32 {
        guard x >= 0, others.contains(where: { $0.assigns(Int(x)) }) else { return x }
        return emit(.move, scope.intermediate(depth), x)
    }

    private func after(_ x: Int32, _ depth: Int) -> Int { x == scope.intermediate(depth) ? depth + 1 : depth }

    private mutating func copy(_ x: Int32, to: Int32) { if x != to { emit(.move, to, x) } }

    /// A jump to a place that comes later, for a condition that is false.
    private mutating func jump(unless condition: EELNode, _ depth: Int) -> Int {
        if case .call(let op, let args) = condition, op == .lt || op == .gt || op == .eq {
            let x = keep(value(args[0], depth), depth, over: [args[1]]), y = value(args[1], after(x, depth))
            return emitJump(op == .eq ? .jumpUnlessEqual : .jumpUnlessBelow, op == .gt ? y : x, op == .gt ? x : y)
        }
        return emitJump(.jumpIfFalse, value(condition, depth))
    }

    /// Loop around the counter in `count`; `body` emits the code with the jump back.
    private mutating func loop(_ count: Int32, _ body: (inout EELCompiler) -> Int) {
        let top = code.count
        label = top
        let exit = emitJump(.loopNext, count)
        code[body(&self)].to = Int32(top)
        place(exit)
    }

    @discardableResult
    private mutating func emit(_ op: EELOp, _ to: Int32, _ a: Int32, _ b: Int32 = 0, _ c: Int32 = 0) -> Int32 {
        code.append(EELInstruction(op: op, to: to, a: a, b: b, c: c))
        return to
    }

    private static let stores: [EELOp: EELOp] = [
        .add: .addStore, .sub: .subStore, .mul: .mulStore, .div: .divStore, .sin: .sinStore, .cos: .cosStore,
    ]

    /// The result for constants, if it does not depend on the rounding (`EELNearest`).
    private func fold(_ op: EELOp, _ cells: [Int32]) -> Int32? {
        let x = cells.compactMap(scope.value(ofConstant:))
        guard x.count == cells.count else { return nil }
        func result<R: EELRounding>(_: R.Type) -> Double? {
            switch op {
            case .add: R.add(x[0], x[1])
            case .sub: R.sub(x[0], x[1])
            case .mul: R.mul(x[0], x[1])
            case .div: R.div(x[0], x[1])
            case .neg: -x[0]
            default: nil
            }
        }
        guard let a = result(EELMath.self), let b = result(EELNearest.self), a.bitPattern == b.bitPattern else { return nil }
        return scope.constant(a)
    }

    private mutating func emitJump(_ op: EELOp, _ a: Int32 = 0, _ b: Int32 = 0) -> Int {
        emit(op, 0, a, b)
        return code.count - 1
    }

    private mutating func place(_ jump: Int) {
        code[jump].to = Int32(code.count)
        label = code.count
    }
}

extension EELNode {
    /// Whether the expression has an assignment to a variable.
    func assigns(_ slot: Int) -> Bool {
        switch self {
        case .number, .read(.variable): false
        case .read(.memory(let index, _)): index.assigns(slot)
        case .assign(.variable(let to), _, let value): to == slot || value.assigns(slot)
        case .assign(.memory(let index, _), _, let value): index.assigns(slot) || value.assigns(slot)
        case .call(_, let args), .sequence(let args): args.contains { $0.assigns(slot) }
        case .and(let a, let b), .or(let a, let b), .loop(let a, let b): a.assigns(slot) || b.assigns(slot)
        case .select(let a, let b, let c): a.assigns(slot) || b.assigns(slot) || c.assigns(slot)
        case .whileLoop(let body): body.assigns(slot)
        }
    }
}
