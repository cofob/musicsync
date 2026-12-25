#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// The memory of projectM's preset code: 8M numbers, whose blocks are made at their first use.
final class PMMemory {
    static let blockSize = 4096, blocks = 2048
    private var parts = [UnsafeMutablePointer<Double>?](repeating: nil, count: blocks)
    /// Shared by the memories of one engine, so that a preset cannot take all of the computer's.
    private let budget: EELBudget

    init(budget: EELBudget) { self.budget = budget }

    deinit {
        for case let part? in parts {
            part.deallocate()
            budget.bytes -= Self.blockSize * 8
        }
    }

    /// nil outside of the memory.
    func place(_ index: Int32) -> UnsafeMutablePointer<Double>? {
        guard index >= 0, index < Self.blockSize * Self.blocks else { return nil }
        let block = Int(index) / Self.blockSize, offset = Int(index) % Self.blockSize
        if let part = parts[block] { return part + offset }
        guard budget.acquire(Self.blockSize * 8) else { return nil }
        let part = UnsafeMutablePointer<Double>.allocate(capacity: Self.blockSize)
        part.initialize(repeating: 0, count: Self.blockSize)
        parts[block] = part
        return part + offset
    }

    func copy(to: Double, from: Double, count: Double) {
        var to = Int(PMCode.int32(to + 0.0001)), from = Int(PMCode.int32(from + 0.0001)), count = Int(PMCode.int32(count + 0.0001))
        if from < 0 { (count, to, from) = (count + from, to - from, 0) }
        if to < 0 { (count, from, to) = (count + to, from - to, 0) }
        let size = Self.blockSize
        while count > 0, to < size * Self.blocks, from < size * Self.blocks {
            let part = min(count, size - to % size, size - from % size)
            guard let source = place(Int32(from)), let target = place(Int32(to)) else { return }
            memmove(target, source, part * 8)
            (from, to, count) = (from + part, to + part, count - part)
        }
    }

    func fill(at: Double, _ value: Double, count: Double) {
        var at = Int(PMCode.int32(at + 0.0001)), count = Int(PMCode.int32(count + 0.0001))
        if at < 0 { (count, at) = (count + at, 0) }
        count = min(count, Self.blockSize * Self.blocks - at)
        while count > 0, let target = place(Int32(at)) {
            let part = min(count, Self.blockSize - at % Self.blockSize)
            target.update(repeating: value, count: part)
            (at, count) = (at + part, count - part)
        }
    }
}

/// What the code blocks of one preset share.
final class PMGlobals {
    let memory: PMMemory
    /// reg00 … reg99.
    let registers = UnsafeMutablePointer<Double>.allocate(capacity: 100)
    let random: () -> Double

    init(budget: EELBudget, random: @escaping () -> Double) {
        memory = PMMemory(budget: budget)
        registers.initialize(repeating: 0, count: 100)
        self.random = random
    }

    deinit { registers.deallocate() }
}

/// The variables of a code context. The blocks of one context share them and `megabuf`.
final class PMScope {
    let globals: PMGlobals
    let memory: PMMemory
    private var names: [String: UnsafeMutablePointer<Double>] = [:]

    init(_ globals: PMGlobals, budget: EELBudget) {
        self.globals = globals
        memory = PMMemory(budget: budget)
    }

    deinit { for place in names.values { place.deallocate() } }

    /// The place of a variable, whose name can have any case.
    func variable(_ name: String) -> UnsafeMutablePointer<Double> {
        let name = name.lowercased(), bytes = Array(name.utf8)
        if bytes.count == 5, name.hasPrefix("reg"), let n = Int(name.dropFirst(3)), bytes[3...].allSatisfy({ (48...57).contains($0) }) {
            return globals.registers + n
        }
        if let place = names[name] { return place }
        let place = UnsafeMutablePointer<Double>.allocate(capacity: 1)
        place.initialize(to: 0)
        names[name] = place
        return place
    }

    func variables(_ prefix: String, _ count: Int) -> [UnsafeMutablePointer<Double>] { (1...count).map { variable("\(prefix)\($0)") } }
}

/// Preset code as projectM-eval runs it. Its expressions have places, not only values: `if(c,x,y)=2` sets one of the two,
/// `x+(x=3)` is 6, and `a*b=c` sets a place that nothing reads. All numbers have 64 bits.
final class PMCode {
    enum Operation: UInt8 {
        case constant, variable, list
        case or, and, choose, bothTrue, eitherTrue, loop, repeatWhile, not, equal, notEqual, below, above, belowEqual, aboveEqual
        case set, add, subtract, multiply, divide, modulo
        case addTo, subtractFrom, multiplyBy, divideBy, moduloBy, orWith, andWith, powerOf
        case sin, cos, tan, asin, acos, atan, atan2, square, root, power, exp, negative, log, log10, absolute, minimum, maximum, sign
        case random, floor, ceil, inverseRoot, sigmoid, bothSet, eitherSet, exec2, exec3
        case memory, globalMemory, free, copyMemory, fillMemory
    }

    struct Node {
        var operation: Operation
        /// The arguments, or the first item and the number of the items of a list.
        var a: Int32 = 0, b: Int32 = 0, c: Int32 = 0
        /// Whether the evaluation leaves all variables alone, so the order of the operands does not matter.
        var isPlain = false
        var place: UnsafeMutablePointer<Double>
    }

    private let nodes: UnsafeMutableBufferPointer<Node>
    private let items: UnsafeMutableBufferPointer<Int32>
    /// Constants, and the results of lists and loops.
    private let numbers: UnsafeMutablePointer<Double>
    private let start: Int32
    private let scope: PMScope
    private let result = UnsafeMutablePointer<Double>.allocate(capacity: 1)

    fileprivate init(nodes: [Node], items: [Int32], values: [Double], start: Int32, scope: PMScope) {
        self.nodes = .allocate(capacity: nodes.count)
        self.items = .allocate(capacity: max(1, items.count))
        numbers = .allocate(capacity: nodes.count)
        _ = self.nodes.initialize(from: nodes)
        _ = self.items.initialize(from: items)
        for (i, node) in nodes.enumerated() {
            (numbers + i).initialize(to: values[i])
            if node.operation != .variable { self.nodes[i].place = numbers + i }
        }
        self.start = start
        self.scope = scope
        result.initialize(to: 0)
    }

    deinit {
        nodes.deallocate()
        items.deallocate()
        numbers.deallocate()
        result.deallocate()
    }

    static func int32(_ x: Double) -> Int32 { x > -2_147_483_649 && x < 2_147_483_648 ? Int32(x) : .min }
    static func int64(_ x: Double) -> Int64 { x >= -0x1p63 && x < 0x1p63 ? Int64(x) : .min }

    static let close = 0.00001
    private static let mostLoops: Int64 = 1_048_576

    func run() {
        var at = result
        place(start, &at)
    }

    /// The value of an operation whose operands do not change variables.
    private func value(_ i: Int32) -> Double {
        let node = nodes[Int(i)]
        switch node.operation {
        case .constant, .variable: return node.place.pointee
        default: break
        }
        if node.isPlain {
            switch node.operation {
            case .add: return value(node.a) + value(node.b)
            case .subtract: return value(node.a) - value(node.b)
            case .multiply: return value(node.a) * value(node.b)
            case .choose: return value(Self.isTrue(value(node.a)) ? node.b : node.c)
            case .memory, .globalMemory:
                let memory = node.operation == .memory ? scope.memory : scope.globals.memory
                return memory.place(Self.int32(value(node.a) + 0.0001))?.pointee ?? 0
            default: return apply(node, node.a >= 0 ? value(node.a) : 0, node.b >= 0 ? value(node.b) : 0)
            }
        }
        return withUnsafeTemporaryAllocation(of: Double.self, capacity: 1) { own in
            own.initialize(repeating: 0)
            var at = own.baseAddress!
            place(i, &at)
            return at.pointee
        }
    }

    /// Functions of one or two numbers.
    @inline(__always)
    private func apply(_ node: Node, _ x: Double, _ y: Double) -> Double {
        switch node.operation {
        case .add: return x + y
        case .subtract: return x - y
        case .multiply: return x * y
        case .divide: return Self.quotient(x, y)
        case .modulo:
            let divisor = Self.int64(y)
            return divisor == 0 ? 0 : Double(Self.int64(x).remainderReportingOverflow(dividingBy: divisor).partialValue)
        case .or: return Double(Self.int64(x) | Self.int64(y))
        case .and: return Double(Self.int64(x) & Self.int64(y))
        case .not: return fabs(x) < Self.close ? 1 : 0
        case .equal: return fabs(x - y) < Self.close ? 1 : 0
        case .notEqual: return fabs(x - y) > Self.close ? 1 : 0
        case .below: return x < y ? 1 : 0
        case .above: return x > y ? 1 : 0
        case .belowEqual: return x <= y ? 1 : 0
        case .aboveEqual: return x >= y ? 1 : 0
        case .bothSet: return fabs(x) > Self.close && fabs(y) > Self.close ? 1 : 0
        case .eitherSet: return fabs(x) > Self.close || fabs(y) > Self.close ? 1 : 0
        #if os(Android)
        case .sin: return Android.sin(x)
        case .cos: return Android.cos(x)
        case .tan: return Android.tan(x)
        case .asin: return x < -1 || x > 1 ? 0 : Android.asin(x)
        case .acos: return x < -1 || x > 1 ? 0 : Android.acos(x)
        case .atan: return Android.atan(x)
        case .atan2: return Android.atan2(x, y)
        case .exp: return Android.exp(x)
        case .log: return x <= 0 ? 0 : Android.log(x)
        case .log10: return x <= 0 ? 0 : Android.log10(x)
        case .floor: return x.rounded(.down)
        case .ceil: return x.rounded(.up)
        #elseif os(WASI)
        case .sin: return WASILibc.sin(x)
        case .cos: return WASILibc.cos(x)
        case .tan: return WASILibc.tan(x)
        case .asin: return x < -1 || x > 1 ? 0 : WASILibc.asin(x)
        case .acos: return x < -1 || x > 1 ? 0 : WASILibc.acos(x)
        case .atan: return WASILibc.atan(x)
        case .atan2: return WASILibc.atan2(x, y)
        case .exp: return WASILibc.exp(x)
        case .log: return x <= 0 ? 0 : WASILibc.log(x)
        case .log10: return x <= 0 ? 0 : WASILibc.log10(x)
        case .floor: return x.rounded(.down)
        case .ceil: return x.rounded(.up)
        #else
        case .sin: return Foundation.sin(x)
        case .cos: return Foundation.cos(x)
        case .tan: return Foundation.tan(x)
        case .asin: return x < -1 || x > 1 ? 0 : Foundation.asin(x)
        case .acos: return x < -1 || x > 1 ? 0 : Foundation.acos(x)
        case .atan: return Foundation.atan(x)
        case .atan2: return Foundation.atan2(x, y)
        case .exp: return Foundation.exp(x)
        case .log: return x <= 0 ? 0 : Foundation.log(x)
        case .log10: return x <= 0 ? 0 : Foundation.log10(x)
        case .floor: return x.rounded(.down)
        case .ceil: return x.rounded(.up)
        #endif
        case .square: return x * x
        case .root: return fabs(x).squareRoot()
        case .power: return Self.power(x, y)
        case .negative: return -x
        case .absolute: return fabs(x)
        case .minimum: return x < y ? x : y
        case .maximum: return x > y ? x : y
        case .sign: return x == 0 ? 0 : x < 0 ? -1 : 1
        case .random:
            let most = x.rounded(.down)
            return scope.globals.random() * (most > 1 ? most : 1)
        case .inverseRoot:
            let first = Double(bitPattern: 0x5FE6_EB50_C7B5_37A9 &- x.bitPattern >> 1), result = first * (1.5 - x * 0.5 * (first * first))
            return result
        case .sigmoid:
            #if os(Android)
            let t = 1 + Android.exp(-x * y)
            #elseif os(WASI)
            let t = 1 + WASILibc.exp(-x * y)
            #else
            let t = 1 + Foundation.exp(-x * y)
            #endif
            return fabs(t) > Self.close ? 1 / t : 0
        default: return 0
        }
    }

    private static func power(_ x: Double, _ y: Double) -> Double {
        fabs(x) < close && y < 0 ? 0 : pow(x, y)
    }

    private static func quotient(_ x: Double, _ y: Double) -> Double { fabs(y) >= close ? x / y : 0 }

    /// Of `if`. The releases of projectM are built with `-ffast-math`: a value that is not a number counts as false, and stays
    /// one where the source code replaces it with 0.
    private static func isTrue(_ x: Double) -> Bool { x != 0 && x == x }

    /// Evaluates a node. A place in memory or of a variable replaces `at`; other results go to where `at` points.
    private func place(_ i: Int32, _ at: inout UnsafeMutablePointer<Double>) {
        let node = nodes[Int(i)]
        switch node.operation {
        case .constant: at.pointee = node.place.pointee
        case .variable: at = node.place
        case .list:
            var last = node.place
            for item in items[Int(node.a)..<Int(node.a + node.b)] {
                node.place.pointee = 0
                last = node.place
                place(item, &last)
            }
            at = last
        case .loop:
            node.place.pointee = 0
            var last = node.place
            place(node.a, &last)
            for _ in 0..<max(0, min(Self.int64(last.pointee), Self.mostLoops)) {
                node.place.pointee = 0
                last = node.place
                place(node.b, &last)
            }
            at = last
        case .repeatWhile:
            node.place.pointee = 0
            var last = node.place, left = Self.mostLoops
            repeat {
                place(node.a, &last)
                if fabs(last.pointee) > Self.close { left -= 1 } else { break }
            } while left > 0
            at = last
        case .choose: place(Self.isTrue(value(node.a)) ? node.b : node.c, &at)
        case .bothTrue: at.pointee = fabs(value(node.a)) > Self.close && fabs(value(node.b)) > Self.close ? 1 : 0
        case .eitherTrue: at.pointee = fabs(value(node.a)) >= Self.close || fabs(value(node.b)) > Self.close ? 1 : 0
        case .exec2:
            _ = value(node.a)
            place(node.b, &at)
        case .exec3:
            withUnsafeTemporaryAllocation(of: Double.self, capacity: 1) { own in
                own.initialize(repeating: 0)
                // The second expression gets the place of the first.
                var first = own.baseAddress!
                place(node.a, &first)
                place(node.b, &first)
            }
            place(node.c, &at)
        case .set:
            place(node.a, &at)
            at.pointee = value(node.b)
        case .addTo, .subtractFrom, .multiplyBy, .divideBy, .moduloBy, .orWith, .andWith, .powerOf:
            place(node.a, &at)
            let y = value(node.b), x = at.pointee
            switch node.operation {
            case .addTo: at.pointee = x + y
            case .subtractFrom: at.pointee = x - y
            case .multiplyBy: at.pointee = x * y
            case .divideBy: at.pointee = Self.quotient(x, y)
            case .moduloBy:
                let divisor = Self.int64(y)
                at.pointee = divisor == 0 ? 0 : Double(Self.int64(x).remainderReportingOverflow(dividingBy: divisor).partialValue)
            case .orWith: at.pointee = Double(Self.int64(x) | Self.int64(y))
            case .andWith: at.pointee = Double(Self.int64(x) & Self.int64(y))
            default: at.pointee = Self.power(x, y)
            }
        case .memory, .globalMemory:
            let memory = node.operation == .memory ? scope.memory : scope.globals.memory
            if let found = memory.place(Self.int32(value(node.a) + 0.0001)) { at = found } else { at.pointee = 0 }
        case .free: place(node.a, &at)
        case .copyMemory, .fillMemory:
            node.place.pointee = 0
            var target = node.place
            place(node.a, &target)
            withUnsafeTemporaryAllocation(of: Double.self, capacity: 2) { own in
                own.initialize(repeating: 0)
                var second = own.baseAddress!, third = second + 1
                place(node.b, &second)
                place(node.c, &third)
                if node.operation == .copyMemory { scope.memory.copy(to: target.pointee, from: second.pointee, count: third.pointee) } else {
                    scope.memory.fill(at: target.pointee, second.pointee, count: third.pointee)
                }
            }
            at = target
        default:
            if node.isPlain {
                at.pointee = apply(node, node.a >= 0 ? value(node.a) : 0, node.b >= 0 ? value(node.b) : 0)
                return
            }
            withUnsafeTemporaryAllocation(of: Double.self, capacity: 2) { own in
                own.initialize(repeating: 0)
                var x = own.baseAddress!, y = x + 1
                if node.a >= 0 { place(node.a, &x) }
                if node.b >= 0 { place(node.b, &y) }
                at.pointee = apply(node, x.pointee, y.pointee)
            }
        }
    }
}

// MARK: Compiler

extension PMCode {
    /// Any error makes projectM refuse the whole preset.
    struct InvalidCode: Error {}

    /// nil for a block without instructions.
    static func compile(_ text: String, in scope: PMScope) throws -> PMCode? {
        var compiler = PMCompiler(tokens: try PMCompiler.tokens(text), scope: scope)
        return try compiler.program()
    }
}

private struct PMCompiler {
    enum Token: Equatable {
        case number(Double), name(String), function(String), memory, symbol(String), end
    }

    struct Function {
        let operation: PMCode.Operation, arguments: Int
        /// Whether a result of constants is one. Whether the function changes something itself.
        var isPure = true, changes = false
    }

    private static let functions: [String: Function] = {
        typealias F = Function
        var all: [String: Function] = [
            "if": F(operation: .choose, arguments: 3), "_if": F(operation: .choose, arguments: 3),
            "_and": F(operation: .bothTrue, arguments: 2), "_or": F(operation: .eitherTrue, arguments: 2),
            "loop": F(operation: .loop, arguments: 2), "while": F(operation: .repeatWhile, arguments: 1),
            "_not": F(operation: .not, arguments: 1), "bnot": F(operation: .not, arguments: 1),
            "_equal": F(operation: .equal, arguments: 2), "equal": F(operation: .equal, arguments: 2), "_noteq": F(operation: .notEqual, arguments: 2),
            "_below": F(operation: .below, arguments: 2), "below": F(operation: .below, arguments: 2),
            "_above": F(operation: .above, arguments: 2), "above": F(operation: .above, arguments: 2),
            "_beleq": F(operation: .belowEqual, arguments: 2), "_aboeq": F(operation: .aboveEqual, arguments: 2),
            "_add": F(operation: .add, arguments: 2), "_sub": F(operation: .subtract, arguments: 2), "_mul": F(operation: .multiply, arguments: 2),
            "_div": F(operation: .divide, arguments: 2), "_mod": F(operation: .modulo, arguments: 2),
            "sin": F(operation: .sin, arguments: 1), "cos": F(operation: .cos, arguments: 1), "tan": F(operation: .tan, arguments: 1),
            "asin": F(operation: .asin, arguments: 1), "acos": F(operation: .acos, arguments: 1), "atan": F(operation: .atan, arguments: 1),
            "atan2": F(operation: .atan2, arguments: 2), "sqr": F(operation: .square, arguments: 1), "sqrt": F(operation: .root, arguments: 1),
            "pow": F(operation: .power, arguments: 2), "exp": F(operation: .exp, arguments: 1), "_neg": F(operation: .negative, arguments: 1),
            "log": F(operation: .log, arguments: 1), "log10": F(operation: .log10, arguments: 1), "abs": F(operation: .absolute, arguments: 1),
            "min": F(operation: .minimum, arguments: 2), "max": F(operation: .maximum, arguments: 2), "sign": F(operation: .sign, arguments: 1),
            "rand": F(operation: .random, arguments: 1, isPure: false), "floor": F(operation: .floor, arguments: 1), "int": F(operation: .floor, arguments: 1),
            "ceil": F(operation: .ceil, arguments: 1), "invsqrt": F(operation: .inverseRoot, arguments: 1), "sigmoid": F(operation: .sigmoid, arguments: 2),
            "band": F(operation: .bothSet, arguments: 2), "bor": F(operation: .eitherSet, arguments: 2),
            "exec2": F(operation: .exec2, arguments: 2), "exec3": F(operation: .exec3, arguments: 3),
            "|": F(operation: .or, arguments: 2), "&": F(operation: .and, arguments: 2),
        ]
        let changing: [(String, PMCode.Operation, Int)] = [
            ("_set", .set, 2), ("assign", .set, 2), ("_mulop", .multiplyBy, 2), ("_divop", .divideBy, 2), ("_orop", .orWith, 2), ("_andop", .andWith, 2),
            ("_addop", .addTo, 2), ("_subop", .subtractFrom, 2), ("_modop", .moduloBy, 2), ("_powop", .powerOf, 2), ("_mem", .memory, 1),
            ("megabuf", .memory, 1), ("_gmem", .globalMemory, 1), ("gmegabuf", .globalMemory, 1), ("freembuf", .free, 1),
            ("memcpy", .copyMemory, 3), ("memset", .fillMemory, 3),
        ]
        for (name, operation, count) in changing { all[name] = F(operation: operation, arguments: count, isPure: false, changes: true) }
        return all
    }()

    /// Each operator with its precedence, the name of its function and whether a chain of it groups from the right.
    private static let operators: [String: (level: Int, function: String, fromRight: Bool)] = [
        "=": (1, "_set", true), "+=": (2, "_addop", true), "-=": (2, "_subop", true), "*=": (3, "_mulop", true), "/=": (3, "_divop", true),
        "%=": (3, "_modop", true), "^=": (4, "_powop", true), "|=": (4, "_orop", true), "&=": (4, "_andop", true), "?": (5, "_if", true),
        "||": (6, "_or", false), "&&": (7, "_and", false), "|": (8, "|", false), "&": (9, "&", false), "==": (10, "_equal", false), "!=": (10, "_noteq", false),
        ">": (11, "_above", false), ">=": (11, "_aboeq", false), "<": (12, "_below", false), "<=": (12, "_beleq", false),
        "-": (13, "_sub", false), "+": (13, "_add", false), "*": (14, "_mul", false), "/": (14, "_div", false), "%": (15, "_mod", false),
        "^": (17, "pow", false),
    ]
    private static let not = 16, sign = 18

    /// A node, or a list of instructions.
    struct Part {
        var node: Int32 = 0
        /// The instructions of a list, else nil.
        var list: [Int32]?
        /// Of the last instruction, and of all.
        var isConstant = true, changes = false, allConstant = true, anyChanges = false
    }

    private let tokens: [Token]
    private var next = 0
    private let scope: PMScope
    private var nodes: [PMCode.Node] = [], values: [Double] = [], items: [Int32] = []
    private var depth = 0

    init(tokens: [Token], scope: PMScope) {
        self.tokens = tokens
        self.scope = scope
    }

    private var token: Token { tokens[next] }

    private mutating func take(_ symbol: String) -> Bool {
        guard token == .symbol(symbol) else { return false }
        next += 1
        return true
    }

    private mutating func need(_ symbol: String) throws {
        guard take(symbol) else { throw PMCode.InvalidCode() }
    }

    mutating func program() throws -> PMCode? {
        if token == .end { return nil }
        let part = try instructions()
        guard token == .end else { throw PMCode.InvalidCode() }
        let start = finished(part)
        return PMCode(nodes: nodes, items: items, values: values, start: start, scope: scope)
    }

    private mutating func instructions() throws -> Part {
        depth += 1
        defer { depth -= 1 }
        guard depth < 500 else { throw PMCode.InvalidCode() }
        var all = try expression(0)
        while take(";") {
            switch token {
            case .end, .symbol(")"), .symbol(","), .symbol(";"): continue
            case .symbol("(") where tokens[next + 1] == .symbol(")"): next += 2
            default: all = join(all, try expression(0))
            }
        }
        return all
    }

    /// Instructions that change nothing are left out, but the last one is the value of the list.
    private mutating func join(_ list: Part, _ part: Part) -> Part {
        var list = list
        if list.list == nil {
            if !list.changes { return part }
            list.list = [list.node]
        }
        if !list.changes, list.list!.count > 1 { list.list!.removeLast() }
        list.list!.append(finished(part))
        (list.isConstant, list.changes) = (part.allConstant, part.anyChanges)
        list.allConstant = list.allConstant && part.allConstant
        list.anyChanges = list.anyChanges || part.anyChanges
        return list
    }

    /// The node of a part. That of a list is made here.
    private mutating func finished(_ part: Part) -> Int32 {
        guard let list = part.list else { return part.node }
        items += list
        return append(PMCode.Node(operation: .list, a: Int32(items.count - list.count), b: Int32(list.count), place: scope.globals.registers))
    }

    private mutating func append(_ node: PMCode.Node, _ value: Double = 0) -> Int32 {
        nodes.append(node)
        values.append(value)
        return Int32(nodes.count - 1)
    }

    private mutating func constant(_ value: Double) -> Part {
        Part(node: append(PMCode.Node(operation: .constant, isPlain: true, place: scope.globals.registers), value))
    }

    private mutating func expression(_ least: Int) throws -> Part {
        depth += 1
        defer { depth -= 1 }
        guard depth < 500 else { throw PMCode.InvalidCode() }
        var left = try operand()
        while case .symbol(let symbol) = token, let operation = Self.operators[symbol], operation.fromRight ? operation.level >= least : operation.level > least {
            next += 1
            if symbol == "?" {
                let yes = try expression(0)
                try need(":")
                left = try call("_if", [left, yes, try expression(operation.level)])
            } else {
                left = try call(operation.function, [left, try expression(operation.level)])
            }
        }
        return left
    }

    private mutating func operand() throws -> Part {
        if take("-") { return try call("_neg", [try expression(Self.sign)]) }
        if take("+") { return try expression(Self.sign) }
        if take("!") { return try call("_not", [try expression(Self.not)]) }
        var part: Part
        let first = token
        next += 1
        switch first {
        case .number(let value): part = constant(value)
        case .name(let name):
            let node = append(PMCode.Node(operation: .variable, isPlain: true, place: scope.variable(name)))
            part = Part(node: node, isConstant: false, allConstant: false)
        case .memory:
            try need("[")
            let index = token == .symbol("]") ? constant(0) : try expression(0)
            try need("]")
            part = try call("_gmem", [index])
        case .function(let name):
            try need("(")
            var arguments = [try instructions()]
            while take(",") { arguments.append(try instructions()) }
            try need(")")
            part = try call(name.lowercased(), arguments)
        case .symbol("("):
            part = try instructions()
            try need(")")
        default: throw PMCode.InvalidCode()
        }
        while take("[") {
            if !take("]") {
                part = try call("_add", [part, try expression(0)])
                try need("]")
            }
            part = try call("_mem", [part])
        }
        return part
    }

    private mutating func call(_ name: String, _ arguments: [Part]) throws -> Part {
        guard let function = Self.functions[name], function.arguments == arguments.count else { throw PMCode.InvalidCode() }
        let isConstant = function.isPure && arguments.allSatisfy(\.allConstant), changes = function.changes || arguments.contains(where: \.anyChanges)
        let places = arguments.map { finished($0) } + [-1, -1, -1]
        let ownPlace: Set<PMCode.Operation> = [.loop, .repeatWhile, .exec2, .exec3, .bothTrue, .eitherTrue]
        // projectM counts a read of the memory as a change, but it leaves the variables alone.
        let reads = function.operation == .memory || function.operation == .globalMemory
        let isPlain = (reads || !function.changes) && !ownPlace.contains(function.operation) && places.allSatisfy { $0 < 0 || nodes[Int($0)].isPlain }
        let node = append(PMCode.Node(operation: function.operation, a: places[0], b: places[1], c: places[2], isPlain: isPlain, place: scope.globals.registers))
        if isConstant && !changes {
            // All operands are constants already.
            let operands = places.filter { $0 >= 0 }.map(Int.init)
            var own = nodes[Int(node)]
            (own.a, own.b, own.c) = (places[0] < 0 ? -1 : 0, places[1] < 0 ? -1 : 1, places[2] < 0 ? -1 : 2)
            return constant(PMCode(nodes: operands.map { nodes[$0] } + [own], items: [], values: operands.map { values[$0] } + [0],
                                   start: Int32(operands.count), scope: scope).constantValue)
        }
        return Part(node: node, isConstant: isConstant, changes: changes, allConstant: isConstant, anyChanges: changes)
    }

    // MARK: Text

    static func tokens(_ source: String) throws -> [Token] {
        let bytes = Array(source.utf8) + [0, 0, 0]
        let end = bytes.count - 3
        var tokens: [Token] = [], i = 0
        func isDigit(_ c: UInt8) -> Bool { (48...57).contains(c) }
        func isLetter(_ c: UInt8) -> Bool { (65...90).contains(c) || (97...122).contains(c) || c == 95 }
        func text(_ range: Range<Int>) -> String { String(decoding: bytes[range], as: UTF8.self) }
        while i < end {
            let c = bytes[i]
            switch c {
            case 9...13, 32: i += 1
            case UInt8(ascii: "/") where bytes[i + 1] == c:
                while i < end, bytes[i] != 10 { i += 1 }
            case UInt8(ascii: "/") where bytes[i + 1] == UInt8(ascii: "*"):
                i += 2
                while i < end, !(bytes[i] == UInt8(ascii: "*") && bytes[i + 1] == UInt8(ascii: "/")) { i += 1 }
                i += 2
            case UInt8(ascii: "$"):
                let rest = text(i + 1..<min(end, i + 4)).lowercased()
                if rest.hasPrefix("x") {
                    var j = i + 2, value: UInt64 = 0, overflows = false
                    while let digit = Character(UnicodeScalar(bytes[j])).hexDigitValue {
                        let (high, over) = value.multipliedReportingOverflow(by: 16)
                        (value, overflows) = (high | UInt64(digit), overflows || over)
                        j += 1
                    }
                    guard j > i + 2 else { throw PMCode.InvalidCode() }
                    tokens.append(.number(Double(overflows ? .max : value)))
                    i = j
                } else if bytes[i + 1] == 39, i + 3 < end, bytes[i + 2] != 10, bytes[i + 3] == 39 {
                    tokens.append(.number(Double(Int8(bitPattern: bytes[i + 2]))))
                    i += 4
                } else if rest == "phi" {
                    tokens.append(.number(Double(1.61803399 as Float)))
                    i += 4
                } else if rest.hasPrefix("pi") {
                    tokens.append(.number(Double(3.141592653589793 as Float)))
                    i += 3
                } else if rest.hasPrefix("e") {
                    tokens.append(.number(Double(2.71828183 as Float)))
                    i += 2
                } else { throw PMCode.InvalidCode() }
            case _ where isDigit(c) || c == 46:
                var j = i, whole = true
                while isDigit(bytes[j]) { j += 1 }
                if bytes[j] == 46 {
                    whole = false
                    j += 1
                    while isDigit(bytes[j]) { j += 1 }
                    guard j - i > 1 else { throw PMCode.InvalidCode() }
                }
                if bytes[j] | 32 == UInt8(ascii: "e") {
                    let signed = bytes[j + 1] == 43 || bytes[j + 1] == 45 ? j + 2 : j + 1
                    if isDigit(bytes[signed]) {
                        whole = false
                        j = signed
                        while isDigit(bytes[j]) { j += 1 }
                    }
                }
                // C's atoi keeps the low half of a 64-bit number.
                tokens.append(.number(whole ? Double(Int32(truncatingIfNeeded: Int64(text(i..<j)) ?? .max)) : strtod(text(i..<j), nil)))
                i = j
            case _ where isLetter(c):
                var j = i
                while isLetter(bytes[j]) || isDigit(bytes[j]) { j += 1 }
                let name = text(i..<j), lower = name.lowercased()
                tokens.append(lower == "gmem" ? .memory : functions[lower] != nil ? .function(name) : .name(name))
                i = j
            default:
                let pair = i + 1 < end ? text(i..<i + 2) : ""
                if ["+=", "-=", "%=", "|=", "&=", "/=", "*=", "^=", "==", "<=", ">=", "!=", "||", "&&"].contains(pair) {
                    tokens.append(.symbol(pair))
                    i += 2
                } else {
                    guard "<>+-*/%^&|!=()[]?:,;".utf8.contains(c) else { throw PMCode.InvalidCode() }
                    tokens.append(.symbol(text(i..<i + 1)))
                    i += 1
                }
            }
        }
        return tokens + [.end]
    }
}

extension PMCode {
    fileprivate var constantValue: Double {
        run()
        return result.pointee
    }
}
