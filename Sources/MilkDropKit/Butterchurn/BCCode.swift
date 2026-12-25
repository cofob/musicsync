#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// The memory of the code in butterchurn: a JavaScript array of 1M zeros. A place outside of it exists after its first write,
/// also one with a negative number.
final class BCMemory {
    static let blockSize = 4096, blocks = 256
    private var parts = [UnsafeMutablePointer<Double>?](repeating: nil, count: blocks)
    private var others: [Double: Double] = [:]
    /// Shared by the memories of one engine, so that a preset cannot take all of the computer's.
    private let budget: EELBudget

    init(budget: EELBudget) { self.budget = budget }

    deinit {
        for case let part? in parts {
            part.deallocate()
            budget.bytes -= Self.blockSize * 8
        }
        budget.bytes -= others.count * 32
    }

    subscript(index: Double) -> Double {
        get {
            if index >= 0, index < Double(Self.blockSize * Self.blocks) {
                let index = Int(index)
                return parts[index / Self.blockSize]?[index % Self.blockSize] ?? 0
            }
            return others[index.isNaN ? .infinity : index] ?? .nan
        }
        set {
            if index >= 0, index < Double(Self.blockSize * Self.blocks) {
                let index = Int(index), block = index / Self.blockSize
                if parts[block] == nil {
                    guard budget.acquire(Self.blockSize * 8) else { return }
                    let part = UnsafeMutablePointer<Double>.allocate(capacity: Self.blockSize)
                    part.initialize(repeating: 0, count: Self.blockSize)
                    parts[block] = part
                }
                parts[block]![index % Self.blockSize] = newValue
            } else {
                let index = index.isNaN ? .infinity : index
                if others[index] == nil { guard budget.acquire(32) else { return } }
                others[index] = newValue
            }
        }
    }

    func copy(to: Double, from: Double, count: Double) {
        guard to.isFinite, from.isFinite, count.isFinite else { return }
        let numbers = (0..<Int(min(max(count, 0), Double(Self.blockSize * Self.blocks)))).map { self[(from + Double($0)).rounded(.down)] }
        for (i, number) in numbers.enumerated() { self[(to + Double(i)).rounded(.down)] = number }
    }

    func fill(at: Double, _ value: Double, count: Double) {
        guard at.isFinite, count.isFinite else { return }
        for i in 0..<Int(min(max(count, 0), Double(Self.blockSize * Self.blocks))) { self[(at + Double(i)).rounded(.down)] = value }
    }
}

/// The names of the variables that some blocks of code share. The numbers are in a `BCState`.
final class BCNames {
    private(set) var slots: [String: Int] = [:]
    var count: Int { slots.count }

    func slot(_ name: String) -> Int {
        if let slot = slots[name] { return slot }
        slots[name] = slots.count
        return slots.count - 1
    }
}

/// The variables of a block as a JavaScript object. A name that nobody set is not a number, as `undefined` in a sum.
struct BCState {
    var values: [Double]
    let memory: BCMemory, globals: BCMemory

    init(_ count: Int, memory: BCMemory, globals: BCMemory) {
        values = Array(repeating: .nan, count: count)
        self.memory = memory
        self.globals = globals
    }
}

/// Preset code as butterchurn runs it: its converter makes JavaScript of it, whose numbers have 64 bits.
struct BCCode {
    enum Operation: UInt8 {
        case constant, variable, memory, global
        case set, addTo, subtractFrom, multiplyBy, divideBy, moduloBy, powerOf
        case list, choose, loop, repeatWhile
        case add, subtract, multiply, divide, modulo, or, and, power
        case less, more, lessEqual, moreEqual, close, far, bothTrue, eitherTrue
        case negative, not, sin, cos, tan, asin, acos, atan, exp, log, log10, root, square, absolute, sign, floor, ceil, inverseRoot, random, randomWhole
        case atan2, minimum, maximum, sigmoid, bothSet, eitherSet
        case copyMemory, fillMemory
    }

    struct Node {
        var operation: Operation
        /// The operands. Those of a list are its first item and their number.
        var a: Int32 = 0, b: Int32 = 0, c: Int32 = 0
        var value = 0.0
    }

    private let nodes: [Node], items: [Int32], start: Int32
    /// The variables in it.
    let used: Set<String>

    /// `isOld`: the random numbers are whole ones.
    init(_ text: String, isOld: Bool, names: BCNames) throws {
        var compiler = try BCCompiler(text, isOld: isOld, names: names)
        (nodes, items, start) = try compiler.program()
        used = compiler.used
    }

    var isEmpty: Bool { start < 0 }

    func run(_ state: inout BCState, random: @escaping () -> Double) {
        guard start >= 0 else { return }
        nodes.withUnsafeBufferPointer { nodes in
            items.withUnsafeBufferPointer { items in
                state.values.withUnsafeMutableBufferPointer { values in
                    let machine = BCMachine(nodes: nodes.baseAddress!, items: items.baseAddress, values: values.baseAddress!, memory: state.memory,
                                            globals: state.globals, random: random)
                    _ = machine.value(start)
                }
            }
        }
    }
}

private struct BCMachine {
    let nodes: UnsafePointer<BCCode.Node>, items: UnsafePointer<Int32>?, values: UnsafeMutablePointer<Double>
    let memory: BCMemory, globals: BCMemory
    let random: () -> Double
    private static let close = 0.00001, most = 1_048_576

    /// The value of a node. Most operands are variables and constants, which need no call.
    @inline(__always) private func operand(_ index: Int32) -> Double {
        let node = nodes + Int(index)
        switch node.pointee.operation {
        case .constant: return node.pointee.value
        case .variable: return values[Int(node.pointee.a)]
        default: return value(index)
        }
    }

    func value(_ index: Int32) -> Double {
        let node = nodes + Int(index), a = node.pointee.a, b = node.pointee.b
        switch node.pointee.operation {
        case .constant: return node.pointee.value
        case .variable: return values[Int(a)]
        case .add: return operand(a) + operand(b)
        case .subtract: return operand(a) - operand(b)
        case .multiply: return operand(a) * operand(b)
        case .divide:
            let x = operand(a), y = operand(b)
            return y == 0 ? 0 : x / y
        case .less: return operand(a) < operand(b) ? 1 : 0
        case .more: return operand(a) > operand(b) ? 1 : 0
        case .negative: return -operand(a)
        case .square:
            let x = operand(a)
            return x * x
        case .sin: return BCMath.sine(operand(a))
        case .cos: return BCMath.cosine(operand(a))
        case .memory: return memory[operand(a).rounded(.down)]
        case .global: return globals[operand(a).rounded(.down)]
        case .set where nodes[Int(a)].operation == .variable:
            let new = operand(b)
            values[Int(nodes[Int(a)].a)] = new
            return new
        case .set, .addTo, .subtractFrom, .multiplyBy, .divideBy, .moduloBy, .powerOf: return assign(node.pointee)
        case .list:
            let items = items! + Int(a)
            var last = 0.0
            for i in 0..<Int(b) { last = value(items[i]) }
            return last
        case .choose: return abs(operand(a)) > Self.close ? operand(b) : operand(node.pointee.c)
        case .loop:
            // The count is asked for again before each turn.
            var turn = 0
            while Double(turn) < operand(a), turn < Self.most {
                _ = value(b)
                turn += 1
            }
            return 0
        case .repeatWhile:
            var turn = 0
            repeat { turn += 1 } while abs(value(a)) > Self.close && turn < Self.most
            return 0
        case .bothTrue: return Self.isTrue(operand(a)) && Self.isTrue(operand(b)) ? 1 : 0
        case .eitherTrue: return Self.isTrue(operand(a)) || Self.isTrue(operand(b)) ? 1 : 0
        case .copyMemory, .fillMemory:
            let x = value(a), y = value(b), z = value(node.pointee.c)
            if node.pointee.operation == .copyMemory { memory.copy(to: x, from: y, count: z) } else { memory.fill(at: x, y, count: z) }
            return x
        default:
            let x = operand(a)
            return apply(node.pointee.operation, x, b >= 0 ? operand(b) : 0)
        }
    }

    private func assign(_ node: BCCode.Node) -> Double {
        let target = nodes[Int(node.a)]
        func result(_ old: @autoclosure () -> Double) -> Double {
            if node.operation == .set { return value(node.b) }
            let x = old(), y = value(node.b)
            switch node.operation {
            case .addTo: return x + y
            case .subtractFrom: return x - y
            case .multiplyBy: return x * y
            case .divideBy: return x / y
            case .powerOf: return apply(.power, x, y)
            default: return fmod(x, y)
            }
        }
        if target.operation == .variable {
            let new = result(values[Int(target.a)])
            values[Int(target.a)] = new
            return new
        }
        let place = value(target.a).rounded(.down), memory = target.operation == .memory ? memory : globals
        let new = result(memory[place])
        memory[place] = new
        return new
    }

    private static func isTrue(_ x: Double) -> Bool { x != 0 && !x.isNaN }

    /// JavaScript keeps the low 32 bits.
    private static func int32(_ x: Double) -> Int32 {
        guard x.isFinite else { return 0 }
        if abs(x) < 0x1p62 { return Int32(truncatingIfNeeded: Int64(x)) }
        return Int32(truncatingIfNeeded: Int64(fmod(x.rounded(.towardZero), 0x1p32)))
    }

    private func apply(_ operation: BCCode.Operation, _ x: Double, _ y: Double) -> Double {
        switch operation {
        case .add: return x + y
        case .subtract: return x - y
        case .multiply: return x * y
        case .divide: return y == 0 ? 0 : x / y
        case .modulo: return y == 0 ? 0 : fmod(x.rounded(.down), y.rounded(.down))
        case .or: return Double(Self.int32(x.rounded(.down)) | Self.int32(y.rounded(.down)))
        case .and: return Double(Self.int32(x.rounded(.down)) & Self.int32(y.rounded(.down)))
        case .power:
            // JavaScript has no number for a power of 1 without an end.
            if abs(x) == 1, y.isInfinite || y.isNaN { return 0 }
            let result = ExactMath.power(x, y)
            return result.isFinite ? result : 0
        case .less: return x < y ? 1 : 0
        case .more: return x > y ? 1 : 0
        case .lessEqual: return x <= y ? 1 : 0
        case .moreEqual: return x >= y ? 1 : 0
        case .close: return abs(x - y) < Self.close ? 1 : 0
        case .far: return abs(x - y) < Self.close ? 0 : 1
        case .negative: return -x
        case .not: return abs(x) < Self.close ? 1 : 0
        case .sin: return BCMath.sine(x)
        case .cos: return BCMath.cosine(x)
        case .tan: return x.isFinite ? ExactMath.tangent(x) : .nan
        case .asin: return ExactMath.arcSine(x)
        case .acos: return ExactMath.arcCosine(x)
        case .atan: return ExactMath.arcTangent(x)
        case .exp: return ExactMath.exponent(x)
        case .log: return ExactMath.logarithm(x)
        case .log10: return ExactMath.logarithm(x) * 0.4342944819032518
        case .root: return abs(x).squareRoot()
        case .square: return x * x
        case .absolute: return abs(x)
        case .sign: return x > 0 ? 1 : x < 0 ? -1 : 0
        case .floor: return x.rounded(.down)
        case .ceil: return x.rounded(.up)
        case .inverseRoot: return 1 / abs(x).squareRoot()
        case .random: return random(x)
        case .randomWhole: return random(x).rounded(.down)
        case .atan2: return ExactMath.arcTangent(x, y)
        case .minimum: return x.isNaN || y.isNaN ? .nan : min(x, y)
        case .maximum: return x.isNaN || y.isNaN ? .nan : max(x, y)
        case .sigmoid:
            let below = 1 + ExactMath.exponent(-x * y)
            return abs(below) > Self.close ? 1 / below : 0
        case .bothSet: return abs(x) > Self.close && abs(y) > Self.close ? 1 : 0
        case .eitherSet: return abs(x) > Self.close || abs(y) > Self.close ? 1 : 0
        default: return 0
        }
    }

    private func random(_ most: Double) -> Double {
        let whole = most.rounded(.down)
        return whole < 1 ? random() : random() * whole
    }
}

// MARK: Compiler

struct BCCompiler {
    struct InvalidCode: Error {}

    /// The operators from the loosest to the tightest. Each level groups from the left. `^` is not in butterchurn's language.
    private static let levels: [[String: BCCode.Operation]] = [
        ["+": .add, "-": .subtract], ["*": .multiply, "/": .divide, "%": .modulo], ["^": .power],
    ]
    /// All looser than those above, with an order of their own: see `conditions()`.
    private static let comparisons: [String: BCCode.Operation] = [
        "||": .eitherTrue, "&&": .bothTrue, "==": .close, "!=": .far, "<": .less, ">": .more, "<=": .lessEqual, ">=": .moreEqual,
    ]
    private static let bits: [String: BCCode.Operation] = ["|": .or, "&": .and]
    private static let assignments: [String: BCCode.Operation] = ["=": .set, "+=": .addTo, "-=": .subtractFrom, "*=": .multiplyBy, "/=": .divideBy,
                                                                  "%=": .moduloBy, "^=": .powerOf]
    static let functions: [String: (BCCode.Operation, Int)] = [
        "sin": (.sin, 1), "cos": (.cos, 1), "tan": (.tan, 1), "asin": (.asin, 1), "acos": (.acos, 1), "atan": (.atan, 1), "exp": (.exp, 1),
        "log": (.log, 1), "log10": (.log10, 1), "sqrt": (.root, 1), "sqr": (.square, 1), "abs": (.absolute, 1), "sign": (.sign, 1),
        "floor": (.floor, 1), "int": (.floor, 1), "ceil": (.ceil, 1), "invsqrt": (.inverseRoot, 1), "rand": (.random, 1), "bnot": (.not, 1),
        "atan2": (.atan2, 2), "pow": (.power, 2), "min": (.minimum, 2), "max": (.maximum, 2), "above": (.more, 2), "below": (.less, 2),
        "equal": (.close, 2), "band": (.bothSet, 2), "bor": (.eitherSet, 2), "sigmoid": (.sigmoid, 2), "if": (.choose, 3), "loop": (.loop, 2),
        "while": (.repeatWhile, 1), "memcpy": (.copyMemory, 3), "memset": (.fillMemory, 3), "megabuf": (.memory, 1), "gmegabuf": (.global, 1),
    ]

    private let tokens: [EELToken], isOld: Bool, names: BCNames
    private var next = 0, depth = 0
    private var nodes: [BCCode.Node] = [], items: [Int32] = []
    private(set) var used: Set<String> = []

    init(_ text: String, isOld: Bool, names: BCNames) throws {
        tokens = Self.joined(try EELLexer.tokens(text, isLimited: false))
        self.isOld = isOld
        self.names = names
    }

    mutating func program() throws -> ([BCCode.Node], [Int32], Int32) {
        let start = try instructions(isArgument: false)
        guard tokens[next].kind == .end else { throw InvalidCode() }
        return (nodes, items, start ?? -1)
    }

    private mutating func take(_ symbol: String) -> Bool {
        guard tokens[next].symbol == symbol else { return false }
        next += 1
        return true
    }

    private mutating func need(_ symbol: String) throws {
        guard take(symbol) else { throw InvalidCode() }
    }

    private mutating func node(_ operation: BCCode.Operation, _ a: Int32 = -1, _ b: Int32 = -1, _ c: Int32 = -1, value: Double = 0) -> Int32 {
        nodes.append(BCCode.Node(operation: operation, a: a, b: b, c: c, value: value))
        return Int32(nodes.count - 1)
    }

    /// nil for a list without instructions. An argument needs no `;` between them, and `if`, `loop` and `while` never need one after them.
    private mutating func instructions(isArgument: Bool) throws -> Int32? {
        depth += 1
        defer { depth -= 1 }
        guard depth < 200 else { throw InvalidCode() }
        var all: [Int32] = []
        while true {
            while take(";") {}
            if tokens[next].kind == .end || [")", ","].contains(tokens[next].symbol) { break }
            let first = next
            all.append(try choice())
            if take(";") || isArgument { continue }
            guard case .name(let name) = tokens[first].kind, ["if", "loop", "while"].contains(name), tokens[next - 1].symbol == ")" else { break }
        }
        if all.count < 2 { return all.first }
        items += all
        return node(.list, Int32(items.count - all.count), Int32(all.count))
    }

    private mutating func choice() throws -> Int32 {
        let condition = try conditions()
        guard take("?") else { return condition }
        let yes = try choice()
        try need(":")
        return node(.choose, condition, yes, try choice())
    }

    /// The converter's grammar lets a condition stand on both sides of a condition, and its parser takes one of the
    /// possible trees: `a > b && c` is `(a > b) && c`, `a > b && c == d` is `a > ((b && c) == d)`. `|` and `&` hold a
    /// whole condition on their left, but only back to the first `|` or `&`: `a > b & c > d & e` is `a > (((b & c) > d) & e)`.
    private mutating func conditions() throws -> Int32 {
        var values = [try binary(0)], signs: [BCCode.Operation] = [], firstBits: Int?
        while let symbol = tokens[next].symbol {
            if let sign = Self.comparisons[symbol] {
                next += 1
                signs.append(sign)
                values.append(try binary(0))
            } else if let sign = Self.bits[symbol] {
                next += 1
                let first = firstBits ?? values.count - 1
                firstBits = first
                let left = grouped(values[first...], signs[first...])
                values.removeSubrange(first...)
                signs.removeSubrange(first...)
                values.append(node(sign, left, try binary(0)))
            } else { break }
        }
        return grouped(values[...], signs[...])
    }

    /// An even number of values: the first stands alone. An odd number: the first two belong together.
    private mutating func grouped(_ values: ArraySlice<Int32>, _ signs: ArraySlice<BCCode.Operation>) -> Int32 {
        guard let sign = signs.first else { return values.first! }
        if values.count % 2 == 0 { return node(sign, values.first!, grouped(values.dropFirst(), signs.dropFirst())) }
        let left = node(sign, values.first!, values.dropFirst().first!)
        return node(signs.dropFirst().first!, left, grouped(values.dropFirst(2), signs.dropFirst(2)))
    }

    /// The converter reads `a * (b > c) && (d > e)` as `a * ((b > c) && (d > e))`, because a condition may take single
    /// brackets on its sides.
    private static func joined(_ tokens: [EELToken]) -> [EELToken] {
        var open: [Int] = [], groups: [Int: (end: Int, isCondition: Bool)] = [:], hasSign = [false]
        for (at, token) in tokens.enumerated() {
            switch token.symbol {
            case "(":
                open.append(at)
                hasSign.append(false)
            case ")":
                guard let start = open.popLast() else { return tokens }
                groups[start] = (at, hasSign.removeLast())
            case ",", ";": hasSign[hasSign.count - 1] = false
            case let symbol?: if comparisons[symbol] != nil { hasSign[hasSign.count - 1] = true }
            default: break
            }
        }
        var starts: [Int: Int] = [:], ends: [Int: Int] = [:]
        for (start, group) in groups where group.isCondition && start > 0 && ["+", "-", "*", "/", "%"].contains(tokens[start - 1].symbol) {
            var end = group.end, run = [start]
            while end + 2 < tokens.count, let sign = tokens[end + 1].symbol, comparisons[sign] != nil, let other = groups[end + 2], other.isCondition {
                run.append(end + 2)
                end = other.end
            }
            for start in run.dropLast() { starts[start, default: 0] += 1 }
            ends[end, default: 0] += run.count - 1
        }
        guard !starts.isEmpty else { return tokens }
        return tokens.enumerated().flatMap { at, token in
            Array(repeating: EELToken(kind: .symbol("("), line: token.line), count: starts[at] ?? 0) + [token]
                + Array(repeating: EELToken(kind: .symbol(")"), line: token.line), count: ends[at] ?? 0)
        }
    }

    private mutating func binary(_ level: Int) throws -> Int32 {
        guard level < Self.levels.count else { return try operand() }
        var left = try binary(level + 1)
        while let symbol = tokens[next].symbol, let operation = Self.levels[level][symbol] {
            next += 1
            left = node(operation, left, try binary(level + 1))
        }
        return left
    }

    private mutating func operand() throws -> Int32 {
        depth += 1
        defer { depth -= 1 }
        guard depth < 200 else { throw InvalidCode() }
        if take("+") { return try operand() }
        if take("-") { return node(.negative, try operand()) }
        if take("!") { return node(.not, try operand()) }
        let token = tokens[next]
        next += 1
        switch token.kind {
        case .number(let number): return node(.constant, value: number)
        case .name(let name):
            if take("(") { return try call(name) }
            let variable = BCKeys.variable(name)
            used.insert(variable)
            return try assignment(to: node(.variable, Int32(names.slot(variable))))
        case .symbol("("):
            guard let inner = try instructions(isArgument: false) else { throw InvalidCode() }
            try need(")")
            return inner
        default: throw InvalidCode()
        }
    }

    private mutating func assignment(to target: Int32) throws -> Int32 {
        guard let symbol = tokens[next].symbol, let operation = Self.assignments[symbol] else { return target }
        next += 1
        return node(operation, target, try choice())
    }

    private mutating func call(_ name: String) throws -> Int32 {
        var arguments: [Int32] = []
        repeat {
            guard let argument = try instructions(isArgument: true) else { throw InvalidCode() }
            arguments.append(argument)
        } while take(",")
        try need(")")
        if name == "exec2" && arguments.count == 2 || name == "exec3" && arguments.count == 3 {
            items += arguments
            return node(.list, Int32(items.count - arguments.count), Int32(arguments.count))
        }
        if name == "freembuf", arguments.count == 1 { return arguments[0] }
        guard let (operation, count) = Self.functions[name], count == arguments.count else { throw InvalidCode() }
        let places = arguments + [-1, -1]
        let result = node(operation == .random && isOld ? .randomWhole : operation, places[0], places[1], places[2])
        return operation == .memory || operation == .global ? try assignment(to: result) : result
    }
}
