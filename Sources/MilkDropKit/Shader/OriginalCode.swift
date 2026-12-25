#if !os(Android) && !os(WASI)
import Foundation
#endif

/// The code that MilkDrop's own compiler makes of the shaders of known presets.
///
/// The order of the operations decides the last bits of a color, and feedback makes them visible after some frames. No
/// newer compiler keeps that order, so the renderer translates this code instead of the text of the shader. Shaders that
/// are not in the table, of new presets, go the usual way from their text. `scripts/original-shaders.py` makes the table.
struct OriginalCode {
    /// Stands in the code of such a shader. Direct3D.hpp looks for it.
    static let marker = "// original code"
    /// Register → the name in the preset (`sampler_main`).
    var samplers: [Int: String] = [:]
    /// Where the compiler put the uniforms.
    var constants: [ConstantLayout.Constant] = []
    /// Instructions of Direct3D 9.
    var words: [UInt32] = []

    // MARK: The table

    /// Set once, before the first preset.
    nonisolated(unsafe) private static var table: UnsafeRawBufferPointer?
    #if !os(Android) && !os(WASI)
    /// The apps on Swift platforms have it as a resource. Elsewhere the program gives it (`md_original_shaders`).
    nonisolated(unsafe) private static let bundled: UnsafeRawBufferPointer? = {
        guard let url = MilkDropResources.originalShaders, let data = try? Data(contentsOf: url, options: .alwaysMapped) else { return nil }
        let copy = NSData(data: data)
        // It stays for the life of the program.
        _ = Unmanaged.passRetained(copy)
        return check(UnsafeRawBufferPointer(start: copy.bytes, count: copy.length))
    }()
    private static var current: UnsafeRawBufferPointer? { table ?? bundled }
    #else
    private static var current: UnsafeRawBufferPointer? { table }
    #endif

    /// `bytes` must stay valid for the life of the program. false: not a table.
    static func use(_ bytes: UnsafeRawBufferPointer) -> Bool {
        guard let good = check(bytes) else { return false }
        table = good
        return true
    }

    private static let entry = 16
    private static func number(_ bytes: UnsafeRawBufferPointer, _ at: Int) -> UInt32 {
        UInt32(littleEndian: bytes.loadUnaligned(fromByteOffset: at, as: UInt32.self))
    }

    private static func check(_ bytes: UnsafeRawBufferPointer) -> UnsafeRawBufferPointer? {
        guard bytes.count >= 8, bytes.prefix(4).elementsEqual("MDOS".utf8), 8 + Int(number(bytes, 4)) * entry <= bytes.count else { return nil }
        return bytes
    }

    /// FNV-1a of the stage, the shader version (2...4) and the text.
    static func key(_ text: String, _ stage: ShaderStage, version: Int) -> UInt64 {
        var h: UInt64 = 0xcbf2_9ce4_8422_2325
        func add(_ byte: UInt8) { h = (h ^ UInt64(byte)) &* 0x100_0000_01b3 }
        add(stage == .comp ? 1 : 0)
        add(UInt8(truncatingIfNeeded: version))
        for byte in text.utf8 { add(byte) }
        return h
    }

    static func find(_ text: String, _ stage: ShaderStage, version: Int) -> OriginalCode? {
        guard !text.isEmpty, let bytes = current else { return nil }
        let count = Int(number(bytes, 4)), wanted = key(text, stage, version: version)
        func keyAt(_ i: Int) -> UInt64 { UInt64(littleEndian: bytes.loadUnaligned(fromByteOffset: 8 + i * entry, as: UInt64.self)) }
        var low = 0, high = count
        while low < high {
            let middle = (low + high) / 2
            if keyAt(middle) < wanted { low = middle + 1 } else { high = middle }
        }
        guard low < count, keyAt(low) == wanted else { return nil }
        let start = 8 + count * entry + 4 * Int(number(bytes, 16 + low * entry)), length = Int(number(bytes, 20 + low * entry))
        guard length > 0, start + 4 * length <= bytes.count else { return nil }
        return OriginalCode((0..<length).map { number(bytes, start + 4 * $0) })
    }

    init?(_ data: [UInt32]) {
        guard var i = data.isEmpty ? nil : 1 else { return nil }
        for _ in 0..<data[0] {
            guard i + 1 < data.count, i + 2 + Int(data[i + 1] & 0xFFFF) <= data.count else { return nil }
            let end = i + 2 + Int(data[i + 1] & 0xFFFF), register = Int(data[i] >> 16)
            let name = data[(i + 2)..<end].flatMap { word in (0..<4).map { UInt8(truncatingIfNeeded: word >> (8 * $0)) } }.prefix { $0 != 0 }
            if data[i] & 0xFFFF == 3 { samplers[register] = String(decoding: name, as: UTF8.self) }
            else { constants.append(.init(name: String(decoding: name, as: UTF8.self), first: register, count: Int(data[i + 1] >> 16))) }
            i = end
        }
        words = Array(data[i...])
    }
}

/// The components of the registers that can be infinite (made of `1 / x`, a logarithm or a power) or missing (a fraction or
/// a sine of infinity) before each instruction. Infinity is 1e30 in the shaders. With a true one each product would need a
/// test, because 0 times infinity is 0 in Direct3D 9, and the test changes how the driver joins the product with a sum.
/// A missing number is a true NaN, and has the test: 0 times it is 0 as well.
/// The warp mesh can have corners without a place. Few presets have them, and the test costs exact last bits, so what is
/// made of a place has it only in a variant of the shader for such meshes (`MD_PART`).
private struct EndlessValues {
    private typealias Operand = OriginalCodeWriter.Operand
    /// A set of components with what is known of them: the number of the component plus one of the numbers below.
    private struct Marks {
        /// Bits for each component. The first element is the place.
        private var bits: [UInt16] = [0]
        private static func split(_ x: Int) -> (at: Int, bit: UInt16) {
            let at = x & 0xFFFF, kind = x >> 15 & ~1
            return (at == place ? 0 : at + 1, kind == 0 ? 1 : UInt16(truncatingIfNeeded: kind))
        }
        func contains(_ x: Int) -> Bool {
            let (at, bit) = Self.split(x)
            return at < bits.count && bits[at] & bit != 0
        }
        mutating func set(_ x: Int, _ on: Bool) {
            let (at, bit) = Self.split(x)
            if at >= bits.count {
                guard on else { return }
                bits += [UInt16](repeating: 0, count: at + 1 - bits.count)
            }
            if on { bits[at] |= bit } else { bits[at] &= ~bit }
        }
        mutating func formUnion(_ other: Marks) {
            if bits.count < other.bits.count { bits += [UInt16](repeating: 0, count: other.bits.count - bits.count) }
            for i in other.bits.indices { bits[i] |= other.bits[i] }
        }
        func isSubset(of other: Marks) -> Bool {
            bits.indices.allSatisfy { bits[$0] & ~($0 < other.bits.count ? other.bits[$0] : 0) == 0 }
        }
    }
    private var before: [Int: Marks] = [:]
    /// Added to the number of a component for a missing value.
    private static let missing = 1 << 16
    /// The same for a value made of a place in the warp mesh.
    private static let nowhere = 1 << 17
    /// Stands for the place, t0.xy.
    private static let place = 1 << 15
    private let stage: ShaderStage
    /// The fractions of `x` in `x - fract(x)`, which the driver makes a `floor`. That of infinity is infinity.
    private(set) var floors = Set<Int>()
    /// Whether two infinities can meet in a sum, where those of different signs give a missing number. 1e30 in place of infinity
    /// would give 0 or something finite there, so such a shader calculates with infinity itself. That costs exact last bits
    /// elsewhere, so these count:
    /// - Infinities from the numbers of the preset, which all pixels have.
    /// - Of those that single pixels have, one that a sum has with both signs, as in `t * (1 - x) + x`. Others seldom meet: a color
    ///   divided by its own sum, 0 / 0, is 0.
    private(set) var cancels = false
    /// The signs that the infinities of single pixels have in a component, by the instruction that makes them.
    private typealias Signs = [Int: Bool]
    /// Added to the number of a component that is the same for all pixels, and of one that such a number can make infinite.
    private static let steady = 1 << 18, common = 1 << 19
    /// The same for one that is made of constants of the code only, as the step of a loop. Its inverse is finite.
    private static let literal = 1 << 20
    /// The same for `1 / sqrt(x)` of a finite number: never 0, so its inverse is finite.
    private static let root = 1 << 21
    /// The same for a number that a constant limits from below or from above, as in `max(x, -16)`. Both limits, and it is finite.
    private static let above = 1 << 22, below = 1 << 23
    /// The same for a number that can be the true infinity: the product of two of the numbers that stand for it. Its inverse is 0.
    private static let vast = 1 << 24
    /// Bits of the largest number that a component can hold, if every input is up to 4. Only the long iterations of fractals
    /// get past the last float: infinity then, and a missing number from their differences.
    private typealias Sizes = [Int: Double]
    private static let small = 2.0, last = 127.0

    /// - Parameter products: Count the product of two infinities as missing, also after a function of it. In Direct3D 11 the tests
    ///   change how the driver joins operations, so there only what has the infinity itself gets one.
    init(_ words: [UInt32], _ stage: ShaderStage, products isTested: Bool) {
        self.stage = stage
        var made: [Int: Set<[Int]>] = [:] // The factors of the products in the registers.
        var state = Marks(), branches: [(state: Marks, sizes: Sizes)] = [], i = 0
        if stage == .warp { state.set(Self.place + Self.nowhere, true) }
        var loops: [(start: Int, entry: Marks, exits: Marks, sizes: Sizes, pass: Int)] = [], sizes = Sizes()
        var signs: [Int: Signs] = [:], constants: [Int: [Float]] = [:], positive = Marks() // Components that are never less than 0.
        func joined(_ a: Sizes, _ b: Sizes) -> Sizes { a.merging(b, uniquingKeysWith: max) }
        while i < words.count {
            let op = words[i] & 0xFFFF, start = i, length = Int(words[i] >> 24 & 15)
            guard i + length < words.count else { return }
            i += 1 + length
            before[start, default: Marks()].formUnion(state)
            if [38, 39, 41, 42, 43].contains(op) { (signs, positive) = ([:], Marks()) } // Not known where ways meet.
            switch op {
            case 38:
                let pass = loops.last?.start == start ? loops.removeLast().pass + 1 : 1
                loops.append((start, state, Marks(), sizes, pass))
            case 39:
                guard let loop = loops.last else { return }
                // A number that a pass multiplies by itself has no limit.
                if loop.pass == 2 {
                    for (at, bits) in sizes where bits >= 1.9 * (loop.sizes[at] ?? Self.small) { sizes[at] = Self.last + 1 }
                }
                if state.isSubset(of: loop.entry) && loop.pass > 2 || loop.pass > 8 {
                    state.formUnion(loop.exits)
                    loops.removeLast()
                } else { // Once more, with what the pass made.
                    state.formUnion(loop.entry)
                    sizes = joined(sizes, loop.sizes)
                    i = loop.start
                }
            case 45:
                if !loops.isEmpty { loops[loops.count - 1].exits.formUnion(state) }
            case 81: constants[Operand(words[start + 1]).number] = words[(start + 2)..<i].map { Float(bitPattern: $0) }
            case 41: branches.append((state, sizes))
            case 42:
                guard let other = branches.popLast() else { return }
                branches.append((state, sizes))
                (state, sizes) = other
            case 43:
                guard let other = branches.popLast() else { return }
                state.formUnion(other.state)
                sizes = joined(sizes, other.sizes)
            case 31, 48: break
            default:
                guard length > 1 else { return }
                let p = Array(words[(start + 1)..<i]), to = Operand(p[0])
                guard to.type == 0 else { break }
                func has(_ n: Int, _ at: [Int], _ kind: Int = 0) -> Bool { n < p.count && at.contains { Self.at(p[n], $0).map { state.contains($0 + kind) } ?? false } }
                func size(_ n: Int, _ at: [Int]) -> Double { at.map { c in n < p.count ? Self.at(p[n], c).flatMap { sizes[$0] } ?? Self.small : Self.small }.max()! }
                var next = state, grown = sizes, turned = signs, known = positive
                func isLess(_ n: Int, _ c: Int) -> Bool? { // Whether a number is negative, if that is known.
                    let o = Operand(p[n])
                    if o.absolute { return o.negative }
                    if o.type == 2 { return constants[o.number].map { ($0[o.swizzle[c]] < 0) != o.negative } }
                    return Self.at(p[n], c).map(positive.contains) == true ? o.negative : nil
                }
                func infinities(_ n: Int, _ c: Int) -> Signs {
                    let o = Operand(p[n])
                    return (Self.at(p[n], c).flatMap { signs[$0] } ?? [:]).mapValues { o.absolute ? o.negative : $0 != o.negative }
                }
                func times(_ a: Int, _ b: Int, _ c: Int) -> Signs {
                    var all = Signs()
                    for (n, other) in [(a, b), (b, a)] {
                        let these = infinities(n, c)
                        guard !these.isEmpty else { continue }
                        // With a factor of unknown sign it is an infinity of its own.
                        if let less = isLess(other, c) { all.merge(these.mapValues { $0 != less }) { x, _ in x } } else { all[start << 3 + c + 1] = false }
                    }
                    return all
                }
                /// What a sum has, and that it can be missing if one infinity is there with both signs.
                var opposes = false
                func plus(_ terms: [Signs]) -> Signs {
                    terms.reduce(into: Signs()) { all, term in
                        for (source, less) in term {
                            if let other = all[source], other != less { opposes = true }
                            all[source] = less
                        }
                    }
                }
                let written = (0..<4).filter { p[0] >> (16 + $0) & 1 != 0 }
                if op == 19, written.allSatisfy({ c in Self.at(p[1], c).map { Self.isFloor(words, i, 4 * to.number + c, $0, made[$0]) } ?? false }) {
                    floors.insert(start)
                }
                let products = op == 5 && length > 2 && p[0] >> 20 & 1 == 0 ? written.map { c in Set([Self.identity(p[1], c), Self.identity(p[2], c)]) } : []
                for (n, c) in written.enumerated() { made[4 * to.number + c] = products.isEmpty ? nil : products[n] }
                for c in written {
                    let used: [(n: Int, at: [Int])] = switch op {
                    case 1, 19, 35: [(1, [c])]
                    case 2, 5, 10, 11: [(1, [c]), (2, [c])]
                    case 4, 18, 88: [(1, [c]), (2, [c]), (3, [c])]
                    case 6, 7, 14, 15, 37: [(1, [0])]
                    case 32: [(1, [0]), (2, [0])]
                    case 8: [(1, [0, 1, 2]), (2, [0, 1, 2])]
                    case 9: [(1, [0, 1, 2, 3]), (2, [0, 1, 2, 3])]
                    case 90: [(1, [0, 1]), (2, [0, 1]), (3, [0])]
                    default: []
                    }
                    func isMade(of kind: Int, in inputs: ArraySlice<(n: Int, at: [Int])>, _ isConstant: (Operand) -> Bool) -> Bool {
                        !inputs.isEmpty && inputs.allSatisfy { n, at in
                            guard n < p.count else { return false }
                            let o = Operand(p[n])
                            return o.type == 2 ? isConstant(o) : at.allSatisfy { Self.at(p[n], $0).map { state.contains($0 + kind) } ?? false }
                        }
                    }
                    let isSteady = isMade(of: Self.steady, in: used[...]) { _ in true }
                    // A choice between two constants is one, whatever the condition.
                    let isLiteral = isMade(of: Self.literal, in: op == 88 ? used.dropFirst() : used[...]) { constants[$0.number] != nil }
                    let isRoot = op == 7 && !has(1, [0]) && !has(1, [0], Self.missing) && !has(1, [0], Self.nowhere) && size(1, [0]) <= Self.last || op == 1 && has(1, [c], Self.root)
                    let isSquareRoot = op == 6 && has(1, [0], Self.root)
                    func isLimited(_ kind: Int) -> Bool {
                        if op == 1 { return has(1, [c], kind) && !Operand(p[1]).negative && !Operand(p[1]).absolute }
                        return op == (kind == Self.above ? 11 : 10) && [1, 2].contains { Operand(p[$0]).type == 2 && constants[Operand(p[$0]).number] != nil }
                    }
                    let isAbove = isLimited(Self.above), isBelow = isLimited(Self.below)
                    func isClamped() -> Bool {
                        let kind = op == 10 ? Self.above : Self.below
                        return op == 10 && isBelow || op == 11 && isAbove ? [1, 2].contains { has($0, [c], kind) && !Operand(p[$0]).negative && !Operand(p[$0]).absolute } : false
                    }
                    // 1 / sqrt(infinity) is 0, and its inverse is infinity again.
                    let endless = switch op {
                    case 1, 35: has(1, [c])
                    case 2, 5: has(1, [c]) || has(2, [c])
                    case 10, 11: (has(1, [c]) || has(2, [c])) && !isClamped()
                    case 4, 18: has(1, [c]) || has(2, [c]) || has(3, [c])
                    case 6, 14, 15, 32: !isLiteral && !isSquareRoot
                    case 8: has(1, [0, 1, 2]) || has(2, [0, 1, 2])
                    case 9: has(1, [0, 1, 2, 3]) || has(2, [0, 1, 2, 3])
                    case 36: has(1, [0, 1, 2])
                    case 88: has(2, [c]) || has(3, [c])
                    case 90: has(1, [0, 1]) || has(2, [0, 1]) || has(3, [0])
                    default: false // Textures.
                    }
                    let isCommon = [6, 14, 15, 32].contains(op) && isSteady && !isLiteral && !isSquareRoot || ![10, 11, 19, 37].contains(op) && used.contains { has($0.n, $0.at, Self.common) }
                    func ends(_ n: Int, _ at: [Int]) -> Bool { has(n, at, Self.common) }
                    let square = p.count > 2 && p[1] == p[2] // Infinities of one sign.
                    let infinite = switch op {
                    case 2: [ends(1, [c]), ends(2, [c])]
                    case 4: [ends(1, [c]) || ends(2, [c]), ends(3, [c])]
                    case 18: [ends(2, [c]), ends(3, [c]), ends(1, [c])]
                    case 8, 9, 90: (square ? [ends(1, [0, 1])] : (0..<(op == 8 ? 3 : op == 9 ? 4 : 2)).map { ends(1, [$0]) || ends(2, [$0]) }) + (op == 90 ? [ends(3, [0])] : [])
                    default: [Bool]()
                    }
                    let products = { (n: Int) in (0..<n).map { times(1, 2, $0) } }
                    opposes = false
                    let carried = switch op {
                    case 1: infinities(1, c)
                    case 35: infinities(1, c).mapValues { _ in false }
                    case 2: plus([infinities(1, c), infinities(2, c)])
                    case 4: plus([times(1, 2, c), infinities(3, c)])
                    case 5: times(1, 2, c)
                    case 8: plus(products(3))
                    case 9: plus(products(4))
                    case 90: plus(products(2) + [infinities(3, 0)])
                    case 6, 15, 32: isSteady || isSquareRoot ? [:] : [start << 3: false]
                    default: Signs()
                    }
                    turned[4 * to.number + c] = p[0] >> 20 & 1 != 0 ? nil : carried
                    let isPositive = switch op {
                    case 1, 2, 4, 5, 8, 9, 10, 88, 90: p[0] >> 20 & 1 != 0 || op == 1 && isLess(1, c) == false
                        || op == 2 && isLess(1, c) == false && isLess(2, c) == false || op == 5 && (isLess(1, c) != nil && isLess(1, c) == isLess(2, c) || p[1] == p[2])
                        || op == 4 && isLess(1, c) != nil && isLess(1, c) == isLess(2, c) && isLess(3, c) == false
                        || op == 88 && isLess(2, c) == false && isLess(3, c) == false
                    case 7, 14, 19, 32, 35, 66, 93, 95: true // The textures have no negative numbers.
                    default: p[0] >> 20 & 1 != 0
                    }
                    known.set(4 * to.number + c, isPositive)
                    // Two of the numbers that stand for infinity give the true one, so 0 times that needs the test as well.
                    func overflows(_ at: [Int]) -> Bool { at.contains { has(1, [$0]) && has(2, [$0]) } }
                    let isTrue = switch op {
                    case 4, 5: overflows([c])
                    case 8: overflows([0, 1, 2])
                    case 9: overflows([0, 1, 2, 3])
                    case 90: overflows([0, 1])
                    default: false
                    }
                    let meets = infinite.filter { $0 }.count > 1 || opposes
                    if meets { cancels = true }
                    func isMissing(_ kind: Int) -> Bool {
                        if meets || isTrue && isTested, kind == Self.missing { return true }
                        func lost(_ n: Int, _ at: [Int]) -> Bool { has(n, at, kind) }
                        return switch op {
                        case 1, 35: lost(1, [c])
                        case 19: lost(1, [c]) || kind == Self.missing && (has(1, [c]) || has(1, [c], Self.vast)) && !floors.contains(start)
                        case 2, 5: lost(1, [c]) || lost(2, [c])
                        case 4, 18: lost(1, [c]) || lost(2, [c]) || lost(3, [c])
                        case 6, 7, 14, 15: lost(1, [0])
                        case 32: lost(1, [0]) || lost(2, [0])
                        case 37: lost(1, [0]) || kind == Self.missing && (has(1, [0]) || has(1, [0], Self.vast))
                        case 8: lost(1, [0, 1, 2]) || lost(2, [0, 1, 2])
                        case 9: lost(1, [0, 1, 2, 3]) || lost(2, [0, 1, 2, 3])
                        case 36: lost(1, [0, 1, 2])
                        case 88: lost(2, [c]) || lost(3, [c])
                        case 90: lost(1, [0, 1]) || lost(2, [0, 1]) || lost(3, [0])
                        default: false // The smaller or larger number is the one that is there.
                        }
                    }
                    let limited = p[0] >> 20 & 1 != 0, at = 4 * to.number + c
                    let bits = switch op {
                    case 1, 35: size(1, [c])
                    case 2, 10, 11: max(size(1, [c]), size(2, [c]))
                    case 4: max(size(1, [c]) + size(2, [c]), size(3, [c]))
                    case 5: size(1, [c]) + size(2, [c])
                    case 8: size(1, [0, 1, 2]) + size(2, [0, 1, 2])
                    case 9: size(1, [0, 1, 2, 3]) + size(2, [0, 1, 2, 3])
                    case 18: size(1, [c]) + max(size(2, [c]), size(3, [c]))
                    case 88: max(size(2, [c]), size(3, [c]))
                    case 90: max(size(1, [0, 1]) + size(2, [0, 1]), size(3, [0]))
                    default: Self.small
                    }
                    grown[at] = limited || bits <= Self.small ? nil : min(bits, Self.last + 1)
                    next.set(at, endless && !limited)
                    next.set(at + Self.steady, isSteady)
                    next.set(at + Self.literal, isLiteral)
                    next.set(at + Self.root, isRoot)
                    next.set(at + Self.above, isAbove && !limited)
                    next.set(at + Self.below, isBelow && !limited)
                    next.set(at + Self.common, isCommon && !limited)
                    let isVast = isMissing(Self.vast), hasInverse = [6, 7, 19, 37].contains(op)
                    next.set(at + Self.vast, !limited && !isTested && !hasInverse && (isTrue || isVast))
                    for kind in [Self.missing, Self.nowhere] {
                        let isLost = isMissing(kind)
                        next.set(at + kind, !limited && (isLost || kind == Self.missing && bits > Self.last))
                    }
                }
                (state, sizes, signs, positive) = (next, grown, turned, known)
            }
        }
    }

    private static func identity(_ token: UInt32, _ c: Int) -> [Int] {
        let o = Operand(token)
        return [o.type, 4 * o.number + o.swizzle[c], o.negative ? 1 : 0, o.absolute ? 1 : 0]
    }

    /// Whether an instruction from `i` takes the fraction in component `to` from the number it is of, in `from`, a product of `factors`.
    private static func isFloor(_ words: [UInt32], _ i: Int, _ to: Int, _ from: Int, _ factors: Set<[Int]>?) -> Bool {
        var i = i
        while i < words.count {
            let op = words[i] & 0xFFFF, length = Int(words[i] >> 24 & 15)
            guard i + length < words.count, ![38, 39, 41, 42, 43, 45].contains(op) else { return false }
            let p = Array(words[(i + 1)..<(i + 1 + length)])
            i += 1 + length
            guard length > 1, op != 81 else { continue }
            for c in 0..<4 where p[0] >> (16 + c) & 1 != 0 {
                func takes(_ n: Int) -> Bool { at(p[n], c) == to && Operand(p[n]).negative }
                if op == 4, length > 3, takes(3), let factors, factors == [identity(p[1], c), identity(p[2], c)] { return true }
                if op == 2, from != to, takes(1) && at(p[2], c) == from || takes(2) && at(p[1], c) == from { return true }
            }
            let o = Operand(p[0])
            if o.type == 0, o.number == to / 4, p[0] >> (16 + to % 4) & 1 != 0 { return false }
        }
        return false
    }

    private static func at(_ token: UInt32, _ component: Int) -> Int? {
        let o = Operand(token)
        return o.type == 0 ? 4 * o.number + o.swizzle[component] : o.type == 3 && o.number == 0 && o.swizzle[component] < 2 ? place : nil
    }

    /// Whether one of the components `at` of an operand can be infinite before the instruction at `start`.
    func contains(_ token: UInt32, _ at: [Int], _ start: Int) -> Bool {
        at.contains { Self.at(token, $0).map { before[start]?.contains($0) ?? false } ?? false }
    }
    /// The code of a factor of the operands `tokens` in a product with `other`: 0 where `other` is 0, if the factor can be missing.
    func factor(_ code: String, _ tokens: [UInt32], _ other: String, _ at: [Int], _ start: Int) -> String {
        Self.guarded(code, test(tokens, at, start), other)
    }
    /// The function that makes such a factor 0, or nothing.
    func test(_ tokens: [UInt32], _ at: [Int], _ start: Int) -> String {
        [Self.missing, Self.vast].contains { misses(tokens, at, start, $0) } || cancels && misses(tokens, at, start, 0) ? "md_unless" : misses(tokens, at, start, Self.nowhere) ? "MD_PART" : ""
    }
    static func guarded(_ code: String, _ test: String, _ other: String) -> String { test.isEmpty ? code : "\(test)(\(code), \(other))" }
    /// The code of a function with a limit. The limit takes the place of a missing number, but the original's result is missing as well:
    /// `number` is missing if an argument is.
    func kept(_ code: String, _ tokens: [UInt32], _ number: String, _ at: [Int], _ start: Int) -> String {
        misses(tokens, at, start, Self.missing) ? "md_kept(\(code), \(number))"
            : misses(tokens, at, start, Self.nowhere) ? "MD_KEPT(\(code), \(number))" : code
    }
    /// Whether one of the components of an operand can be missing.
    func misses(_ token: UInt32, _ at: [Int], _ start: Int) -> Bool { misses([token], at, start, Self.missing) }
    private func misses(_ tokens: [UInt32], _ at: [Int], _ start: Int, _ kind: Int) -> Bool {
        tokens.contains { token in at.contains { Self.at(token, $0).map { before[start]?.contains($0 + kind) ?? false } ?? false } }
    }
}

/// Writes the instructions as the body of a shader in the language of the generator.
struct OriginalCodeWriter {
    fileprivate struct Operand {
        /// Of Direct3D 9: 0 r, 1 v, 2 c, 3 t, 7 i, 8 oC, 10 s.
        var type: Int, number: Int
        var swizzle: Swizzle
        var negative = false, absolute = false
        struct Swizzle {
            var bits: UInt32
            subscript(_ c: Int) -> Int { Int(bits >> (2 * UInt32(truncatingIfNeeded: c)) & 3) }
        }

        init(_ token: UInt32) {
            type = Int(token >> 28 & 7 | token >> 8 & 0x18)
            number = Int(token & 0x7FF)
            swizzle = Swizzle(bits: token >> 16)
            let modifier = token >> 24 & 15
            (negative, absolute) = (modifier == 1 || modifier == 12, modifier == 11 || modifier == 12)
        }
        /// The token of the negative of an operand.
        static func negated(_ token: UInt32) -> UInt32 { token ^ (token >> 24 & 15 > 1 ? 7 : 1) << 24 }
    }

    private static let letters = ["x", "y", "z", "w"]

    let language: ShaderLanguage
    let stage: ShaderStage
    /// The code of a constant register.
    let constants: [Int: String]
    /// Samples a texture: register, suffix of `tex2D`, coordinates.
    let sample: (Int, String, [String]) throws -> String

    /// What keeps the order of the operations. `loosen` in Direct3D.hpp then lets the driver join a product and a sum again,
    /// as it does for Direct3D 9. GLES drivers join nothing then, or anything, so the code for them writes each joined operation.
    /// The header of the shader defines the names (`MSLGenerator.nativeProgram`, `exact` in GLES.hpp).
    private var exact: String { language == .d3d ? "precise " : "MD_EXACT " }
    private var isExplicit: Bool { language == .gles }

    func body(_ code: [UInt32]) throws -> String {
        let words = isExplicit ? Self.takenApart(Self.unrolled(code)) : code
        var declarations: [String] = [], lines: [String] = [], indent = "    "
        var temporaries = Set<Int>(), used = Set<Int>(), defined = Set<Int>(), inputs: [Int: String] = [:], loops = 0, values = 0
        func name(_ o: Operand) throws -> String {
            switch o.type {
            case 0:
                temporaries.insert(o.number)
                return "r\(o.number)"
            case 1: return inputs[o.number] ?? "v\(o.number)"
            case 3: return "t\(o.number)"
            case 2:
                if !defined.contains(o.number) { used.insert(o.number) }
                return "c\(o.number)"
            case 8 where o.number == 0: return "oC0"
            default: throw HLSLError("unknown register \(o.type)")
            }
        }
        /// The components `at` of an operand.
        func read(_ token: UInt32, _ at: [Int]) throws -> String {
            let o = Operand(token)
            var code = try name(o) + "."
            for c in at { code += Self.letters[o.swizzle[c]] }
            if o.absolute { code = "abs(\(code))" }
            return o.negative ? "(-\(code))" : code
        }

        /// The products in the registers since the last branch: the line that makes one, its two factors, the component,
        /// what each factor is, and whether only one instruction reads the product.
        /// `tests` make a factor 0 that can be missing, see `EndlessValues.test`.
        struct Product { var line: Int, factors: (String, String), tests: (String, String), at: Int, parts: ([Int], [Int]), numbers: (Float?, Float?), once: Bool, within: [Product?] = [], isNegative = false }
        /// The components that hold `x + 1`, with what x is.
        var increments: [String: [Int]] = [:]
        var products: [String: Product] = [:], saved: [Int: String] = [:], lineWidths: [Int: Int] = [:]
        /// The components that hold a sum without a product, for a language with explicit joins: its line, the place in it, what
        /// the two terms are, and whether only one instruction reads it. `terms` has the code of the terms of a line.
        struct Sum { var line: Int, at: Int, parts: ([Int], [Int]), numbers: (Float?, Float?), once: Bool }
        var addends: [String: Sum] = [:], terms: [Int: (String, String)] = [:]
        /// The components of the instruction that are the product `(a + b) * s`.
        var groups: [Int: Product] = [:]
        /// The components of the instruction that are such a sum: the code of the two terms, what they are and their numbers.
        var plain: [Int: (code: (String, String), parts: ([Int], [Int]), numbers: (Float?, Float?))] = [:]
        func plainSum(_ first: UInt32, _ second: UInt32, _ c: Int) throws -> String {
            let code = (try read(first, [c]), try read(second, [c]))
            plain[c] = (code, (identity(first, c), identity(second, c)), (known(first, c), known(second, c)))
            return "\(code.0) + \(code.1)"
        }
        /// Keeps the sums of the last line, which has a component for each of `at`.
        func keepSums(_ number: Int, _ at: [Int]) {
            guard !plain.isEmpty else { return }
            let line = lines.count - 1, codes = at.map { plain[$0]?.code ?? ("0.0", "0.0") }
            func all(_ codes: [String]) -> String { codes.count == 1 ? codes[0] : "float\(codes.count)(\(codes.joined(separator: ", ")))" }
            (lineWidths[line], terms[line]) = (at.count, (all(codes.map(\.0)), all(codes.map(\.1))))
            for (n, c) in at.enumerated() {
                guard let sum = plain[c] else { continue }
                addends["\(number)\(Self.letters[c])"] = Sum(line: line, at: n, parts: sum.parts, numbers: sum.numbers, once: isReadOnce(number, c))
            }
        }
        /// The numbers in the code that components hold.
        var moved: [String: Float] = [:]
        /// The components that hold `fract(a * b)`, with what a and b are.
        var fractions: [String: ([Int], [Int])] = [:]
        /// The components that hold `fract(x)`, with what x is. Only for Direct3D 11 (`cancels`).
        var parted: [String: [Int]] = [:]
        /// The components that hold `1 / sqrt(x)`. The inverse of one is the root of x, which is 0 for 0, not the inverse of the largest value.
        var roots = Set<String>()
        /// The components that hold `1 / x`, `exp2(x)` or a power, with the line that makes them and x. The driver makes x of the inverse
        /// of the first, and `exp2(-x)` of the inverse of the second if nothing else reads it.
        struct Origin { var line: Int, number: String }
        var inverses: [String: Origin] = [:], exponents: [String: Origin] = [:], origins: [Int: String] = [:]
        /// What x is, for the identities of the components that hold `1 / x`.
        var inverted: [[Int]: [Int]] = [:]
        func number(_ origin: Origin) -> String {
            if let name = origins[origin.line] { return name }
            values += 1
            lines[origin.line] = "\(indent)\(exact)float s\(values) = \(origin.number);\n" + lines[origin.line]
            origins[origin.line] = "s\(values)"
            return "s\(values)"
        }
        func parts(_ o: Operand, _ at: [Int]) -> [String] { at.map { "\(o.number)\(Self.letters[$0])" } }
        /// The components that hold `-x` alone, by the line that makes them, and those chosen between such ones and others. The
        /// compiler of Direct3D 11 refuses its own code for a choice that depends on such a choice, `(c ? -x : y) >= 0`, so
        /// the minus is made one that it does not see.
        var minuses: [String: Int] = [:], choices: [String: Set<Int>] = [:]
        var hidden: [Int: String] = [:]
        func forget() {
            (products, inverses, exponents, increments, inverted) = ([:], [:], [:], [:], [:])
            (addends, fractions, moved, parted) = ([:], [:], [:], [:])
            (minuses, choices, copies) = ([:], [:], [:])
            roots = []
        }
        /// How often a register component was written, to tell its values apart.
        var writes: [Int: Int] = [:]
        /// What the components hold that a `mov` made. The driver looks through it.
        var copies: [Int: [Int]] = [:]
        /// What an operand is in component `c`: the same numbers mean the same value.
        func identity(_ token: UInt32, _ c: Int) -> [Int] {
            let o = Operand(token), at = 4 * o.number + o.swizzle[c]
            if o.type == 0, var copy = copies[at] {
                if o.absolute { (copy[2], copy[3]) = (0, 1) }
                if o.negative { copy[2] = 1 - copy[2] }
                return copy
            }
            return [o.type, at, o.negative ? 1 : 0, o.absolute ? 1 : 0, o.type == 0 ? writes[at] ?? 0 : 0]
        }
        /// Component `at` of the two values that the code of a line takes, under names of their own.
        func kept(_ line: Int, _ both: (String, String), _ at: Int, isSum: Bool = false) -> (String, String) {
            let key = isSum ? -line - 1 : line
            if saved[key] == nil {
                values += 1
                saved[key] = "s\(values)"
                let width = lineWidths[line] ?? 1, type = width == 1 ? "float" : "float\(width)"
                lines[line] = "\(indent)\(exact)\(type) s\(values)a = \(both.0), s\(values)b = \(both.1);\n" + lines[line]
            }
            let name = saved[key]!, part = lineWidths[line] == 1 ? "" : ".\(Array("xyzw")[at])"
            return ("\(name)a\(part)", "\(name)b\(part)")
        }
        /// The factors that the product had.
        func factors(_ product: Product) -> (String, String) {
            let (a, b) = kept(product.line, product.factors, product.at)
            return (product.isNegative ? "(-\(a))" : a, b)
        }
        /// The product in component `c` of an operand.
        func product(_ token: UInt32, _ c: Int) -> Product? {
            let o = Operand(token)
            return o.type == 0 && !o.absolute ? products["\(o.number)\(Self.letters[o.swizzle[c]])"] : nil
        }
        /// `x * ((1 / x) * w)` is w for the driver of Direct3D 9, also if something else reads the product: the code of w, what it is, its
        /// number in the code and the product that it is. In a joined operation, and with a minus, it is not.
        func quotient(_ first: UInt32, _ second: UInt32, _ c: Int) -> (code: String, part: [Int], number: Float?, product: Product?)? {
            for (token, x) in [(first, second), (second, first)] where !Operand(token).negative {
                guard let product = product(token, c), !product.isNegative else { continue }
                if inverted[product.parts.0] == identity(x, c) { return (factors(product).1, product.parts.1, product.numbers.1, product.within.last ?? nil) }
                if inverted[product.parts.1] == identity(x, c) { return (factors(product).0, product.parts.0, product.numbers.0, product.within.first ?? nil) }
            }
            return nil
        }
        /// A factor of a joined operation: its code, the product that it is, whether it is the negative of that, and its number in the code.
        typealias Factor = (code: String, product: Product?, negative: Bool, number: Float?)
        func factor(_ token: UInt32, _ c: Int) throws -> Factor { (try read(token, [c]), product(token, c), Operand(token).negative, known(token, c)) }
        /// The product that a sum starts with: what the two factors are, their numbers and their code.
        typealias First = (parts: ([Int], [Int]), numbers: (Float?, Float?), code: () -> (String, String))
        /// `(y * s) * b + x * s` is `(y * b + x) * s` for the driver: the value in the brackets and s, if one of the factors
        /// is a product, and `sum` is one with a factor in common. The driver calculates with numbers in the code itself.
        /// With tests for a missing factor anywhere, both have such a test: `test` is its name.
        typealias Grouped = (inner: String, factor: String, part: [Int], test: String)
        func grouped(_ a: Factor, _ b: Factor, _ sum: Product?, tests: (String, String) = ("", "")) -> Grouped? {
            guard let sum else { return nil }
            return grouped(a, b, (sum.parts, sum.numbers, { factors(sum) }), tests: [tests.0, tests.1, sum.tests.0, sum.tests.1]) { $0.line == sum.line && $0.at == sum.at }
        }
        func grouped(_ a: Factor, _ b: Factor, _ sum: First, tests: [String] = [], _ isSum: (Product) -> Bool = { _ in false }) -> Grouped? {
            for (one, other) in [(a, b), (b, a)] {
                // `b * p + p` is as it stands.
                guard let inner = one.product, !isSum(inner) else { continue }
                let all = tests + [inner.tests.0, inner.tests.1], test = all.contains("md_unless") ? "md_unless" : all.contains("MD_PART") ? "MD_PART" : ""
                for (part, y, s) in [(inner.parts.0, 1, 0), (inner.parts.1, 0, 1)] where part == sum.parts.0 || part == sum.parts.1 {
                    // The driver of Direct3D 11 does this itself where it finds the products, not behind a test.
                    guard isExplicit || !test.isEmpty else { return nil }
                    let own = factors(inner), rest = sum.code(), names = [own.0, own.1], isFirst = part == sum.parts.0
                    if let number = [inner.numbers.0, inner.numbers.1][y], let times = other.number, let plus = isFirst ? sum.numbers.1 : sum.numbers.0 {
                        let isNegative = one.negative != (inner.isNegative && y == 0)
                        return (literal(plus.addingProduct(isNegative ? -number : number, times)), names[s], part, "")
                    }
                    let factor = (one.negative ? "-" : "") + names[y]
                    let value = add((EndlessValues.guarded(factor, test, other.code), EndlessValues.guarded(other.code, test, names[y])), part == sum.parts.0 ? rest.1 : rest.0)
                    guard !test.isEmpty else { return (value, names[s], part, "") }
                    values += 1
                    lines.append("\(indent)\(exact)float s\(values) = \(value);")
                    return ("s\(values)", names[s], part, test)
                }
            }
            return nil
        }
        /// A sum with products, as the driver of Direct3D 9 makes it, because it decides the last bit:
        /// - `a * s + b * s` is `(a + b) * s`. The driver of Direct3D 11 does the same.
        /// - Else it joins the first product with the sum if nothing else reads that product, and if not, the second one.
        ///   Direct3D 11 prefers the second one, so the first one is written as a joined operation, with the factors it had.
        /// The driver of Direct3D 11 finds no product behind the test for a missing factor, so all of these are written.
        func joined(_ first: UInt32, _ second: UInt32, _ at: [Int], copied: (Int) -> UInt32?) throws -> String? {
            let operands = [Operand(first), Operand(second)], tokens = [first, second]
            func isTested(_ p: Product?) -> Bool { p.map { !$0.tests.0.isEmpty || !$0.tests.1.isEmpty } ?? false }
            func tested(_ x: String, _ y: String, _ tests: (String, String)) -> (String, String) {
                (EndlessValues.guarded(x, tests.0, y), EndlessValues.guarded(y, tests.1, x))
            }
            var isPlain = true
            let sums = try at.map { c -> String in
                if let token = copied(c) {
                    isPlain = false
                    return try read(token, [c])
                }
                let found = [product(first, c), product(second, c)], signs = operands.map { $0.negative ? "-" : "" }
                func join(_ n: Int) throws -> String {
                    isPlain = false
                    let own = found[n]!, (x, y) = factors(own), factors = tested(x, y, own.tests)
                    if own.within.count == 2, signs[1 - n].isEmpty,
                       let both = grouped((signs[n] + x, own.within[0], !signs[n].isEmpty, own.numbers.0), (y, own.within[1], false, own.numbers.1), found[1 - n], tests: own.tests) {
                        return "\(EndlessValues.guarded(both.inner, both.test, both.factor)) * \(EndlessValues.guarded(both.factor, both.test, both.inner))"
                    }
                    return add((signs[n] + factors.0, factors.1), try read(tokens[1 - n], [c]))
                }
                if let short = try shortenedSum(first, second, c) {
                    isPlain = false
                    return short
                }
                let hides = found.contains(where: isTested)
                if let x = found[0], let y = found[1], signs == ["", ""], !Set([x.parts.0, x.parts.1]).isDisjoint(with: [y.parts.0, y.parts.1]) {
                    guard hides || isExplicit, x.once, y.once else {
                        if isExplicit, x.once { return try join(0) }
                        if isExplicit, y.once { return try join(1) }
                        return try plainSum(first, second, c)
                    }
                    isPlain = false
                    let a = factors(x), b = factors(y)
                    let i = x.parts.0 == y.parts.0 || x.parts.0 == y.parts.1, j = y.parts.0 == (i ? x.parts.0 : x.parts.1)
                    values += 1
                    lines.append("\(indent)\(exact)float s\(values) = \(i ? a.1 : a.0) + \(j ? b.1 : b.0);")
                    if isExplicit, !hides {
                        // It is still a product for the next sum. The empty line is the place for the names of its factors.
                        lines.append("")
                        lineWidths[lines.count - 1] = 1
                        groups[c] = Product(line: lines.count - 1, factors: ("s\(values)", i ? a.0 : a.1), tests: ("", ""), at: 0,
                                            parts: ([-2, values], i ? x.parts.0 : x.parts.1), numbers: (nil, nil), once: true)
                    }
                    let tests = [x.tests.0, x.tests.1, y.tests.0, y.tests.1], test = tests.contains("md_unless") ? "md_unless" : "MD_PART"
                    let both = tested("s\(values)", i ? a.0 : a.1, (test, test))
                    return "\(both.0) * \(both.1)"
                }
                if let x = found[0], x.once, isExplicit || found[1] != nil || isTested(x) { return try join(0) }
                if let y = found[1], y.once, isExplicit || isTested(y) { return try join(1) }
                return try plainSum(first, second, c)
            }
            return isPlain ? nil : at.count == 1 ? sums[0] : "float\(at.count)(\(sums.joined(separator: ", ")))"
        }

        /// The compiler of NVIDIA for OpenGL takes the polynomial of a cosine, whose last step is `a * b + 1`, for `cos` itself. It does not see
        /// that in the negative.
        func add(_ product: (String, String), one sum: String) -> String {
            language == .gles ? "-MD_JOIN(-\(product.0), \(product.1), -\(sum))" : add(product, sum)
        }
        func add(_ product: (String, String), _ sum: String) -> String {
            switch language {
            case .d3d: "mad(\(product.0), \(product.1), \(sum))"
            case .gles: "MD_JOIN(\(product.0), \(product.1), \(sum))"
            }
        }

        /// `(a + b) - b` is a, and `(x + 0.3) + 0.4` is `x + 0.7` for two numbers in the code if nothing else reads the first sum.
        /// `(a + b) - (c + b)` is `a - c` if nothing else reads the two sums.
        func shortenedSum(_ first: UInt32, _ second: UInt32, _ c: Int, isSecondOnce: Bool = true) throws -> String? {
            func sum(_ token: UInt32) -> Sum? {
                let o = Operand(token)
                return o.type == 0 && !o.absolute ? addends[parts(o, [o.swizzle[c]])[0]] : nil
            }
            if let one = sum(first), let other = sum(second), one.once, other.once, isSecondOnce, Operand(first).negative != Operand(second).negative {
                let isFirst = Operand(second).negative, (plus, minus) = isFirst ? (one, other) : (other, one)
                for (n, part, number) in [(0, plus.parts.0, plus.numbers.0), (1, plus.parts.1, plus.numbers.1)] {
                    for (m, same, value) in [(0, minus.parts.0, minus.numbers.0), (1, minus.parts.1, minus.numbers.1)] where part == same || number != nil && number == value {
                        let a = kept(plus.line, terms[plus.line]!, plus.at, isSum: true), b = kept(minus.line, terms[minus.line]!, minus.at, isSum: true)
                        return "\(n == 0 ? a.1 : a.0) - \(m == 0 ? b.1 : b.0)"
                    }
                }
            }
            for (token, other) in [(first, second), (second, first)] {
                let o = Operand(token)
                guard let sum = sum(token) else { continue }
                let once = sum.once && (token == first || isSecondOnce)
                let number = known(other, c), numbers = [sum.numbers.0, sum.numbers.1], parts = [sum.parts.0, sum.parts.1]
                func minus(_ part: [Int]) -> [Int] { [part[0], part[1], 1 - part[2]] + part[3...] }
                for n in 0..<2 {
                    let part = o.negative ? parts[n] : minus(parts[n])
                    guard part == identity(other, c) || number != nil && numbers[n].map({ o.negative ? $0 : -$0 }) == number else { continue }
                    let names = kept(sum.line, terms[sum.line]!, sum.at, isSum: true), rest = n == 0 ? names.1 : names.0
                    return o.negative ? "-\(rest)" : rest
                }
                guard let number, !o.negative, once, let n = [0, 1].first(where: { numbers[$0] != nil }), numbers[1 - n] == nil else { continue }
                let names = kept(sum.line, terms[sum.line]!, sum.at, isSum: true)
                return "\(n == 0 ? names.1 : names.0) + \(literal(numbers[n]! + number))"
            }
            return nil
        }
        /// The product in a component of an operand, joined with a sum of others.
        func joined(_ token: UInt32, _ sum: String, _ c: Int = 0) -> String? {
            let o = Operand(token)
            guard let product = product(token, c), product.once else { return nil }
            let (x, y) = factors(product)
            return add(((o.negative ? "-" : "") + EndlessValues.guarded(x, product.tests.0, y), EndlessValues.guarded(y, product.tests.1, x)), sum)
        }

        let endless = EndlessValues(words, stage, products: isExplicit)
        var i = 0, constant: [Int: [Float]] = [:]
        /// The number in the code that an operand is, also by way of a register.
        func known(_ token: UInt32, _ c: Int) -> Float? {
            let o = Operand(token)
            guard let x = o.type == 0 ? moved[parts(o, [o.swizzle[c]])[0]] : o.type == 2 ? constant[o.number]?[o.swizzle[c]] : nil else { return nil }
            return (o.negative ? -1 : 1) * (o.absolute ? abs(x) : x)
        }
        typealias Shortened = (x: String, y: String, identities: [([Int], [Int])], numbers: [(Float?, Float?)], within: [[Product?]])
        /// The factors of a product whose one factor is a product with a number, and whose other one is a number. Times 1 or -1,
        /// a product stays one if nothing else reads it.
        func shortened(_ first: UInt32, _ second: UInt32, _ at: [Int]) throws -> Shortened? {
            var isShorter = false
            let parts = try at.map { c -> (String, String, ([Int], [Int]), (Float?, Float?), [Product?]) in
                for (token, other) in [(first, second), (second, first)] {
                    let o = Operand(token)
                    guard let number = known(other, c), let product = product(token, c), product.tests == ("", "") else { continue }
                    guard let inner = product.numbers.1 ?? product.numbers.0 else {
                        guard abs(number) == 1, product.once else { continue }
                        isShorter = true
                        let (a, b) = factors(product), isNegative = o.negative != (number < 0)
                        var part = product.parts.0
                        if isNegative { part[2] = 1 - part[2] }
                        return ((isNegative ? "-" : "") + a, b, (part, product.parts.1), (nil, nil), isNegative ? [nil, nil] : product.within)
                    }
                    isShorter = true
                    let (a, b) = factors(product), isSecond = product.numbers.1 != nil, both = (o.negative ? -1 : 1) * inner * number
                    return (isSecond ? a : b, literal(both), (isSecond ? product.parts.0 : product.parts.1, [-1, Int(truncatingIfNeeded: both.bitPattern)]), (nil, both), [])
                }
                return (try read(first, [c]), try read(second, [c]), (identity(first, c), identity(second, c)), (known(first, c), known(second, c)), [])
            }
            guard isShorter else { return nil }
            func all(_ values: [String]) -> String { values.count == 1 ? values[0] : "float\(values.count)(\(values.joined(separator: ", ")))" }
            return (all(parts.map(\.0)), all(parts.map(\.1)), parts.map(\.2), parts.map(\.3), parts.map(\.4))
        }
        /// How many instructions read a component from `start` on, and whether each of them can join a product in it: it is a sum that takes no
        /// other product before this one. For a language with explicit joins, the readers of a copy count, and not the `mov`.
        func readers(_ number: Int, _ c: Int, from start: Int) -> (count: Int, join: Bool) {
            var products = Set<Int>(), join = true, copies = 0
            func magnitude(_ token: UInt32, _ c: Int) -> Float? {
                let o = Operand(token)
                return o.type == 2 ? constant[o.number].map { abs($0[o.swizzle[c]]) } : nil
            }
            let count = Self.reads(words, from: start, number, c) { op, p, n, at, next in
                let to = Operand(p[0])
                if isExplicit, op == 1, to.type == 0, p[0] >> 20 & 1 == 0, !Operand(p[1]).absolute {
                    let own = readers(to.number, at, from: next)
                    copies += own.count - 1
                    if own.count > 0, !own.join { join = false }
                } else {
                    // `a * 1 + b` is a sum too.
                    let terms = op == 2 ? [1, 2] : op == 4 ? [(1, 2), (2, 1)].first { magnitude(p[$0.0], at) == 1 }.map { [$0.1, 3] } ?? [] : []
                    let other = n == terms.last ? Operand(p[terms[0]]) : nil
                    if !terms.contains(n) || Operand(p[n]).absolute || other?.type == 0 && products.contains(4 * other!.number + other!.swizzle[at]) { join = false }
                }
            } writes: { op, number, mask in
                for c in 0..<4 where mask >> c & 1 != 0 { if op == 5 { products.insert(4 * number + c) } else { products.remove(4 * number + c) } }
            }
            return (count + copies, join)
        }
        /// Whether the product that the instruction before `i` puts in a component can join what reads it: one instruction, or for a
        /// language with explicit joins more of them.
        func joins(_ number: Int, _ c: Int) -> Bool {
            let (count, join) = readers(number, c, from: i)
            return count == 1 || isExplicit && join && count > 1
        }
        func isReadOnce(_ number: Int, _ c: Int) -> Bool { readers(number, c, from: i).count == 1 }
        while i < words.count {
            let token = words[i], op = token & 0xFFFF, control = Int(token >> 16 & 0xFF), length = Int(token >> 24 & 15), start = i
            guard i + length < words.count else { throw HLSLError("cut code") }
            let p = Array(words[(i + 1)..<(i + 1 + length)])
            i += 1 + length
            func compare() throws -> String {
                guard p.count == 2, (1...6).contains(control) else { throw HLSLError("unknown comparison") }
                return "\(try read(p[0], [0])) \(["", ">", "==", ">=", "<", "!=", "<="][control]) \(try read(p[1], [0]))"
            }
            switch op {
            case 31: // dcl
                let to = Operand(p[1]), usage = p[0] & 0x1F, index = Int(p[0] >> 16 & 15)
                // Only version 3 says what the input is.
                if to.type == 1, usage == 5 { inputs[to.number] = "t\(index)" } else if to.type == 1 { inputs[to.number] = "v0" }
                continue
            case 81: // def
                let n = Operand(p[0]).number
                defined.insert(n)
                constant[n] = p[1...4].map { Float(bitPattern: $0) }
                declarations.append("const float4 c\(n) = float4(\(p[1...4].map { literal(Float(bitPattern: $0)) }.joined(separator: ", ")));")
                continue
            case 48: // defi
                declarations.append("const int i\(Operand(p[0]).number) = \(Int32(bitPattern: p[1]));")
                continue
            case 38: // rep
                forget()
                loops += 1
                lines.append("\(indent)for (int n\(loops) = 0; n\(loops) < i\(Operand(p[0]).number); n\(loops)++) {")
                indent += "    "
                continue
            case 41:
                forget()
                lines.append("\(indent)if (\(try compare())) {")
                indent += "    "
                continue
            case 42:
                forget()
                lines.append("\(indent.dropLast(4))} else {")
                continue
            case 39, 43:
                forget()
                indent.removeLast(4)
                lines.append(indent + "}")
                continue
            case 45:
                forget()
                lines.append("\(indent)if (\(try compare())) break;")
                continue
            default: break
            }

            guard p.count >= 2 else { throw HLSLError("unknown instruction \(op)") }
            let to = Operand(p[0]), saturates = p[0] >> 20 & 1 != 0
            let at = (0..<4).filter { p[0] >> (16 + $0) & 1 != 0 }, width = at.count
            guard width > 0 else { throw HLSLError("no components") }
            let target = "\(try name(to)).\(String(at.map { Array("xyzw")[$0] }))"
            /// The numbers that an instruction gives from numbers alone.
            let folded = !isExplicit || to.type != 0 || saturates ? [] : at.map { c -> Float? in
                let x = p[1...].prefix(3).map { known($0, [6, 7].contains(op) ? 0 : c) }
                // 0 times anything is 0.
                if [4, 5].contains(op), x.count == (op == 4 ? 3 : 2), x[0] == 0 || x[1] == 0 { return op == 5 ? 0 : x[2] }
                return switch (op, x.count) {
                case (2, 2): x[0].flatMap { a in x[1].map { a + $0 } }
                case (5, 2): x[0].flatMap { a in x[1].map { a * $0 } }
                case (4, 3): x[0].flatMap { a in x[1].flatMap { b in x[2].map { $0.addingProduct(a, b) } } }
                case (6, 1): x[0].flatMap { $0 == 0 ? nil : 1 / $0 }
                case (19, 1): x[0].map { $0 - $0.rounded(.down) }
                default: nil
                }
            }
            defer { for (c, x) in zip(at, folded) where x?.isFinite == true { moved[parts(to, [c])[0]] = x } }
            func source(_ n: Int) throws -> String {
                guard n < p.count else { throw HLSLError("too few operands") }
                return try read(p[n], at)
            }
            func part(_ n: Int, _ at: [Int]) throws -> String {
                guard n < p.count else { throw HLSLError("too few operands") }
                return try read(p[n], at)
            }
            /// The factors of a product.
            func factors(_ a: UInt32, _ b: UInt32, _ at: [Int]) throws -> (String, String) {
                let x = try read(a, at), y = try read(b, at), (first, second) = tests(a, b, at)
                return (EndlessValues.guarded(x, first, y), EndlessValues.guarded(y, second, x))
            }
            /// The tests of the factors. One times a number that is not 0 needs none, but only explicit code may lose it: the text for
            /// Direct3D 11 decides what its driver finds.
            func tests(_ a: UInt32, _ b: UInt32, _ at: [Int]) -> (String, String) {
                func test(_ one: UInt32, _ other: UInt32) -> String {
                    isExplicit && at.allSatisfy { known(other, $0) ?? 0 != 0 } ? "" : endless.test([one], at, start)
                }
                return (test(a, b), test(b, a))
            }
            func dot(_ at: [Int]) throws -> String {
                guard p.count > 2 else { throw HLSLError("too few operands") }
                guard !isExplicit else { return try dot(p[1], p[2], at) }
                let (x, y) = try factors(p[1], p[2], at)
                return "dot(\(x), \(y))"
            }
            /// A value in the brackets times a factor, on a line of its own.
            func named(_ both: Grouped) -> Product {
                values += 1
                lines.append("\(indent)\(exact)float s\(values) = \(EndlessValues.guarded(both.inner, both.test, both.factor)) * \(EndlessValues.guarded(both.factor, both.test, both.inner));")
                lineWidths[lines.count - 1] = 1
                return Product(line: lines.count - 1, factors: (both.inner, both.factor), tests: (both.test, both.test), at: 0, parts: ([-2, values], both.part),
                               numbers: (nil, nil), once: true)
            }
            /// The product that the last `dot` is as a whole.
            var whole: Product?
            /// The sum starts with the product of the first components, and each other product joins it. A factor 1 or -1 goes away, so
            /// a product times that joins the sum itself, or starts one that `grouped` can take.
            func dot(_ a: UInt32, _ b: UInt32, _ at: [Int]) throws -> String {
                // `lone` has the factors while the sum is one product.
                var sum = "", start: Product?, lone: (String, String)?, first: First?
                defer { whole = start }
                func plus(_ value: String) {
                    if let start, start.once, start.tests == ("", "") { lone = kept(start.line, start.factors, start.at) }
                    (sum, start) = (lone.map { add($0, value) } ?? "\(value) + \(sum)", nil)
                    (lone, first) = (nil, nil)
                }
                for c in at {
                    // 0 times anything is no part of the sum.
                    if isZero(a, c) || isZero(b, c) { continue }
                    let pair = try factors(a, b, [c]), isTested = tests(a, b, [c]) != ("", "")
                    if !isTested, let x = known(a, c), let y = known(b, c) {
                        if sum.isEmpty { sum = literal(x * y) } else { plus(literal(x * y)) }
                        continue
                    }
                    if !isTested, let (token, one) = [(a, known(b, c)), (b, known(a, c))].first(where: { $0.1.map { abs($0) == 1 } ?? false }) {
                        let isNegative = Operand(token).negative != (one! < 0), own = product(token, c), value = "\(one! < 0 ? "-" : "")\(try read(token, [c]))"
                        if sum.isEmpty {
                            (sum, start) = (value, isNegative ? nil : own)
                        } else if let own, own.tests == ("", ""), own.once {
                            let (x, y) = kept(own.line, own.factors, own.at)
                            if !isNegative, let begun = start, begun.tests == ("", ""), let part = [own.parts.0, own.parts.1].first(where: { $0 == begun.parts.0 || $0 == begun.parts.1 }) {
                                let rest = kept(begun.line, begun.factors, begun.at), isFirst = part == own.parts.0
                                start = named(("(\(isFirst ? y : x) + \(part == begun.parts.0 ? rest.1 : rest.0))", isFirst ? x : y, part, ""))
                                sum = "s\(values)"
                            } else {
                                (sum, start) = (add(((isNegative ? "-" : "") + x, y), sum), nil)
                            }
                            (lone, first) = (nil, nil)
                        } else {
                            plus(value)
                        }
                        continue
                    }
                    let short = isTested ? nil : try shortened(a, b, [c]), x = short?.x ?? pair.0, y = short?.y ?? pair.1
                    if sum.isEmpty {
                        (sum, lone) = ("\(x) * \(y)", (x, y))
                        if !isTested {
                            first = (short?.identities[0] ?? (identity(a, c), identity(b, c)), short?.numbers[0] ?? (known(a, c), known(b, c)), { (x, y) })
                        }
                        continue
                    }
                    let begun = first
                    (lone, first) = (nil, nil)
                    if !isTested, let both = try begun.map({ grouped(try factor(a, c), try factor(b, c), $0) }) ?? grouped(try factor(a, c), try factor(b, c), start) {
                        start = named(both)
                        sum = "s\(values)"
                    } else {
                        (sum, start) = (add((x, y), sum), nil)
                    }
                }
                // One product alone is one for the next sum.
                if let (x, y) = lone, let first, at.contains(where: { isZero(a, $0) || isZero(b, $0) }) {
                    values += 1
                    lines.append("\(indent)\(exact)float s\(values) = \(sum);")
                    lineWidths[lines.count - 1] = 1
                    start = Product(line: lines.count - 1, factors: (x, y), tests: ("", ""), at: 0, parts: first.parts, numbers: first.numbers, once: true)
                    sum = "s\(values)"
                }
                return sum.isEmpty ? "0.0" : sum
            }
            func store(_ code: String) {
                if to.type == 0 {
                    for c in parts(to, at) {
                        (products[c], inverses[c], exponents[c], increments[c]) = (nil, nil, nil, nil)
                        (addends[c], fractions[c], moved[c], parted[c]) = (nil, nil, nil, nil)
                        (minuses[c], choices[c]) = (nil, nil)
                        roots.remove(c)
                    }
                    for c in at {
                        writes[4 * to.number + c, default: 0] += 1
                        copies[4 * to.number + c] = nil
                    }
                }
                lines.append("\(indent)\(target) = \(saturates ? "saturate(\(code))" : code);")
            }
            /// What an operand is in component `c`, for the component that gets a copy of it.
            typealias Held = (origin: [Int], number: Float?, product: Product?, sum: Sum?, inverse: Origin?, power: Origin?, fraction: ([Int], [Int])?, isRoot: Bool)
            func hold(_ token: UInt32, _ c: Int) -> Held {
                let o = Operand(token), name = parts(o, [o.swizzle[c]])[0], isWhole = o.type == 0 && !o.negative && !o.absolute
                var made = product(token, c)
                if o.negative, made != nil {
                    made!.isNegative.toggle()
                    made!.parts.0[2] = 1 - made!.parts.0[2]
                }
                return (identity(token, c), known(token, c), made, isWhole ? addends[name] : nil, isWhole ? inverses[name] : nil, isWhole ? exponents[name] : nil,
                        isWhole ? fractions[name] : nil, isWhole && roots.contains(name))
            }
            func keep(_ held: Held, _ c: Int) {
                let name = parts(to, [c])[0]
                copies[4 * to.number + c] = held.origin
                (moved[name], products[name], addends[name], inverses[name], exponents[name], fractions[name]) = (held.number, held.product, held.sum, held.inverse, held.power, held.fraction)
                if held.isRoot { roots.insert(name) }
            }
            func keepCopies(_ held: [Held?]) {
                for case (let c, var held?) in zip(at, held) {
                    if held.product?.once == true, !joins(to.number, c) { held.product!.once = false }
                    keep(held, c)
                }
            }
            func isZero(_ token: UInt32, _ c: Int) -> Bool { isExplicit && known(token, c) == 0 }
            /// `x + 0` and `0 * y + x` are copies of x for the driver: the operand x of such a sum. The driver of Direct3D 11 finds them itself.
            func copied(_ c: Int) -> UInt32? {
                switch op {
                case 2: isZero(p[1], c) ? p[2] : isZero(p[2], c) ? p[1] : nil
                case 4: isZero(p[1], c) || isZero(p[2], c) ? p[3] : nil
                default: nil
                }
            }
            /// Whether x goes away in a sum of `a`, a fraction of x, and `b`, a sum with x: `(x + 1) - fract(x)`. The driver of Direct3D 11
            /// makes that `floor(x) + 1` and also skips the rounding of `x + 1`. That of Direct3D 9 does not.
            func cancels(_ a: UInt32, _ b: UInt32, _ c: Int) -> Bool {
                let fraction = Operand(a), sum = Operand(b)
                guard language == .d3d, fraction.type == 0, sum.type == 0, !fraction.absolute, !sum.absolute,
                      let x = parted[parts(fraction, [fraction.swizzle[c]])[0]], let both = addends[parts(sum, [sum.swizzle[c]])[0]]?.parts else { return false }
                return [both.0, both.1].contains { part in
                    [part[0], part[1], part[3], part[4]] == [x[0], x[1], x[3], x[4]] && (part[2] == x[2]) == (fraction.negative != sum.negative)
                }
            }
            /// The same number, but the driver does not know.
            func unseen(_ code: String) -> String { "asfloat(asuint(\(code)) ^ (md_u.timing.z < 0.0 ? 1u : 0u))" }
            /// One number for all components.
            func spread(_ code: String) {
                if width == 1 { return store(code) }
                values += 1
                lines.append("\(indent)\(exact)float s\(values) = \(code);")
                store("float\(width)(\(Array(repeating: "s\(values)", count: width).joined(separator: ", ")))")
            }
            let xyz = [0, 1, 2]
            switch op {
            case 1:
                let o = Operand(p[1]), held = at.map { hold(p[1], $0) }
                store(try source(1))
                if to.type == 0, !saturates {
                    for (n, c) in at.enumerated() { if isExplicit { keep(held[n], c) } else { moved[parts(to, [c])[0]] = held[n].number } }
                }
                if language == .d3d, to.type == 0, o.type == 0, o.negative, !o.absolute, !saturates {
                    hidden[lines.count - 1] = "\(indent)\(target) = md_minus(\(try read(p[1] & ~(15 << 24), at)));"
                    for c in parts(to, at) { minuses[c] = lines.count - 1 }
                }
            case 2:
                let sum = try source(2), other = [p[2], p[1]]
                // `x + 1`, by the component that gets it.
                let ones = at.map { c in
                    (0..<2).first { n in
                        let one = Operand(other[n]), x = Operand(other[1 - n])
                        return one.type == 2 && !one.negative && !one.absolute && constant[one.number]?[one.swizzle[c]] == 1 && !x.negative && !x.absolute
                    }.map { identity(other[1 - $0], c) }
                }
                let first = try source(1), kinds = at.map { (identity(p[1], $0), identity(p[2], $0)) }, numbers = at.map { (known(p[1], $0), known(p[2], $0)) }
                (plain, groups) = ([:], [:])
                let held = at.map { c in copied(c).map { hold($0, c) } }
                let special = try joined(p[1], p[2], at, copied: copied)
                let shown = at.contains { cancels(p[1], p[2], $0) } ? "\(unseen(first)) + \(sum)" : at.contains { cancels(p[2], p[1], $0) } ? "\(first) + \(unseen(sum))" : "\(first) + \(sum)"
                store(special ?? shown)
                if to.type == 0, !saturates { for (c, x) in zip(parts(to, at), ones) { increments[c] = x } }
                if special == nil, to.type == 0, !saturates {
                    let line = lines.count - 1
                    (lineWidths[line], terms[line]) = (width, (first, sum))
                    for (n, c) in at.enumerated() {
                        addends[parts(to, [c])[0]] = Sum(line: line, at: n, parts: kinds[n], numbers: numbers[n], once: isReadOnce(to.number, c))
                    }
                }
                if special != nil, to.type == 0, !saturates {
                    keepSums(to.number, at)
                    for (c, var product) in groups {
                        product.once = joins(to.number, c)
                        products[parts(to, [c])[0]] = product
                    }
                    keepCopies(held)
                }
            case 4:
                let sum = try source(3), end = Operand(p[3]), isTested = tests(p[1], p[2], at) != ("", "")
                // With the number 0 in the code, only the product stays, and the next sum can join it.
                let zeros = try !isExplicit || isTested || to.type != 0 || saturates ? [] : at.filter { known(p[3], $0) == 0 && copied($0) == nil }.map {
                    (at: $0, factors: try factors(p[1], p[2], at), parts: (identity(p[1], $0), identity(p[2], $0)), numbers: (known(p[1], $0), known(p[2], $0)))
                }
                func keepProducts() {
                    guard !zeros.isEmpty else { return }
                    lineWidths[lines.count - 1] = width
                    for zero in zeros where plain[zero.at] == nil {
                        products[parts(to, [zero.at])[0]] = Product(
                            line: lines.count - 1, factors: zero.factors, tests: ("", ""), at: at.firstIndex(of: zero.at)!, parts: zero.parts, numbers: zero.numbers,
                            once: joins(to.number, zero.at), within: [nil, nil])
                    }
                }
                var found: [Int: Product] = [:]
                plain = [:]
                let held = at.map { c in copied(c).map { hold($0, c) } }
                func group(_ c: Int) throws -> String? {
                    guard let both = grouped(try factor(p[1], c), try factor(p[2], c), end.negative ? nil : product(p[3], c), tests: tests(p[1], p[2], [c])) else { return nil }
                    found[c] = named(both)
                    return "s\(values)"
                }
                let own = try at.map { c -> String? in
                    guard isExplicit else { return try group(c) }
                    if let token = copied(c) { return try read(token, [c]) }
                    // `a * b - fract(a * b)` is the whole part of the rounded product.
                    if end.type == 0, end.negative, !end.absolute, let (x, y) = fractions[parts(end, [end.swizzle[c]])[0]] {
                        let (a, b) = (identity(p[1], c), identity(p[2], c))
                        if (x, y) == (a, b) || (y, x) == (a, b) {
                            let own = try factors(p[1], p[2], [c])
                            // The browser's compiler joins this product with the sum if nothing hides it (542).
                            return "MD_KEEP(\(own.0) * \(own.1)) + \(try read(p[3], [c]))"
                        }
                    }
                    guard !isTested else { return try group(c) }
                    // One times 1 or -1 is only a term, and so are two numbers.
                    let (one, other) = (known(p[1], c), known(p[2], c))
                    if let one, let other {
                        let number = literal(one * other)
                        if let sum = joined(p[3], number, c) { return sum }
                        let rest = try read(p[3], [c])
                        plain[c] = ((rest, number), (identity(p[3], c), [-1, Int(truncatingIfNeeded: (one * other).bitPattern), 0, 0, 0]), (known(p[3], c), one * other))
                        return "\(rest) + \(number)"
                    }
                    if let (token, number) = [(p[1], other), (p[2], one)].first(where: { $0.1.map { abs($0) == 1 } ?? false }) {
                        let term = number! < 0 ? Operand.negated(token) : token
                        return try joined(term, p[3], [c]) { _ in nil } ?? plainSum(term, p[3], c)
                    }
                    let short = try shortened(p[1], p[2], [c])
                    return try group(c) ?? short.map { add(($0.x, $0.y), try read(p[3], [c])) }
                }
                guard own.contains(where: { $0 != nil }) else {
                    let isOne = isExplicit && at.allSatisfy { known(p[3], $0) == 1 && known(p[1], $0) == nil && known(p[2], $0) == nil }
                    store(try isOne ? add(factors(p[1], p[2], at), one: sum) : add(factors(p[1], p[2], at), sum))
                    keepProducts()
                    break
                }
                let codes = try zip(own, at).map { try $0 ?? add(factors(p[1], p[2], [$1]), read(p[3], [$1])) }
                store(width == 1 ? codes[0] : "float\(width)(\(codes.joined(separator: ", ")))")
                guard to.type == 0, !saturates else { break }
                keepSums(to.number, at)
                keepProducts()
                for (c, var product) in found {
                    product.once = joins(to.number, c)
                    products[parts(to, [c])[0]] = product
                }
                keepCopies(held)
            case 5:
                // The driver makes `x * (x + 1)` one joined operation. With another number in place of 1, or of the second x, it does not.
                var y = try source(2)
                func isIncrement(_ n: Int, _ c: Int) -> Bool {
                    let sum = Operand(p[n]), x = Operand(p[3 - n])
                    return sum.type == 0 && !sum.negative && !sum.absolute && !x.negative && !x.absolute
                        && increments[parts(sum, [sum.swizzle[c]])[0]] == identity(p[3 - n], c)
                }
                if let n = [1, 2].first(where: { n in at.allSatisfy { isIncrement(n, $0) } }) {
                    let x = n == 2 ? try source(1) : y
                    store(add((x, x), x))
                    break
                }
                var x = try source(1), within: [[Product?]] = [], tests = tests(p[1], p[2], at)
                var identities = at.map { (identity(p[1], $0), identity(p[2], $0)) }, numbers = at.map { (known(p[1], $0), known(p[2], $0)) }
                // `(x * 2.1) * 3.1` is `x * 6.51` for two numbers in the code.
                if isExplicit, tests == ("", ""), let shorter = try shortened(p[1], p[2], at) {
                    (x, y) = (shorter.x, shorter.y)
                    (identities, numbers, tests, within) = (shorter.identities, shorter.numbers, ("", ""), shorter.within)
                }
                if within.isEmpty { within = at.map { c in [p[1], p[2]].map { Operand($0).negative ? nil : product($0, c) } } }
                let quotients = at.map { quotient(p[1], p[2], $0) }
                if quotients.contains(where: { $0 != nil }) {
                    let codes = try zip(quotients, at).map { q, c in
                        if let q { return q.code }
                        let own = try factors(p[1], p[2], [c])
                        return "\(own.0) * \(own.1)"
                    }
                    store(width == 1 ? codes[0] : "float\(width)(\(codes.joined(separator: ", ")))")
                } else {
                    store("\(EndlessValues.guarded(x, tests.0, y)) * \(EndlessValues.guarded(y, tests.1, x))")
                }
                if to.type == 0, !saturates {
                    lineWidths[lines.count - 1] = width
                    for (n, c) in at.enumerated() { products["\(to.number)\(Self.letters[c])"] = Product(
                        line: lines.count - 1, factors: (x, y), tests: tests, at: n, parts: identities[n], numbers: numbers[n], once: joins(to.number, c), within: within[n]) }
                    for (c, q) in zip(at, quotients) {
                        guard let q else { continue }
                        let name = parts(to, [c])[0]
                        products[name] = q.product
                        products[name]?.once = q.product!.once && joins(to.number, c)
                        if isExplicit { (copies[4 * to.number + c], moved[name]) = (q.part, q.number) }
                    }
                }
            case 6:
                let x = try part(1, [0]), from = Operand(p[1]), argument = identity(p[1], 0), at0 = parts(from, [from.swizzle[0]])[0]
                if from.type == 0, !from.absolute, let origin = inverses[at0] {
                    spread((from.negative ? "-" : "") + number(origin))
                    break
                }
                if from.type == 0, !from.absolute, !from.negative, let origin = exponents[at0] {
                    let x = number(origin)
                    spread(endless.cancels ? "exp2(-\(x))" : endless.kept("md_exp2(-\(x))", [p[1]], x, [0], start))
                    break
                }
                let root = from.type == 0 && !from.negative && !from.absolute && roots.contains(parts(from, [from.swizzle[0]])[0])
                // Where the original's infinity can become a missing number, 1e30 does not do.
                let inverse = endless.cancels || endless.misses(p[1], [0], start) ? "md_inverse" : "md_rcp"
                let plain = from.negative ? "-\(inverse)(\(try read(p[1] & 0xF0FF_FFFF | (from.absolute ? 11 << 24 : 0), [0])))" : "\(inverse)(\(x))"
                spread(root ? "(\(x) >= 1e19 ? 0.0 : \(inverse)(\(x)))" : plain)
                if to.type == 0, !saturates, !root {
                    // The value itself is the last line that `spread` wrote but one, if there are more components.
                    for c in parts(to, at) { inverses[c] = Origin(line: lines.count - (width == 1 ? 1 : 2), number: x) }
                    for c in at { inverted[[0, 4 * to.number + c, 0, 0, writes[4 * to.number + c] ?? 0]] = argument }
                }
            case 7:
                let x = try part(1, [0])
                spread(endless.kept("md_rsq(\(x))", [p[1]], x, [0], start))
                if to.type == 0, !saturates { roots.formUnion(parts(to, at)) }
            case 8, 9:
                spread(try dot(op == 8 ? xyz : [0, 1, 2, 3]))
                if isExplicit, var product = whole, width == 1, to.type == 0, !saturates {
                    product.once = joins(to.number, at[0])
                    products[parts(to, at)[0]] = product
                }
            case 10: store("min(\(try source(1)), \(try source(2)))")
            case 11: store("max(\(try source(1)), \(try source(2)))")
            case 14:
                let x = try part(1, [0])
                spread(endless.cancels ? "exp2(\(x))" : endless.kept("md_exp2(\(x))", [p[1]], x, [0], start))
                if to.type == 0, !saturates, width == 1, isReadOnce(to.number, at[0]) {
                    exponents[parts(to, at)[0]] = Origin(line: lines.count - 1, number: x)
                }
            case 15:
                let x = try part(1, [0])
                spread(endless.cancels ? "log2(abs(\(x)))" : endless.kept("md_log2(\(x))", [p[1]], x, [0], start))
            case 18:
                // Only for Direct3D 11 (`takenApart`). The driver finds the products, but does not shorten the sum.
                var difference = "(\(try source(2)) - \(try source(3)))"
                let share = try source(1), short = try at.map { try shortenedSum(p[2], Operand.negated(p[3]), $0, isSecondOnce: false) }
                if short.contains(where: { $0 != nil }) {
                    let codes = try zip(short, at).map { try $0 ?? "\(part(2, [$1])) - \(part(3, [$1]))" }
                    difference = width == 1 ? "(\(codes[0]))" : "float\(width)(\(codes.joined(separator: ", ")))"
                }
                let a = endless.factor(share, [p[1]], difference, at, start), b = endless.factor(difference, [p[2], p[3]], share, at, start)
                store(add((a, b), try source(3)))
            case 19:
                let from = at.map { c in Operand(p[1]).negative ? nil : product(p[1], c) }, numbers = at.map { identity(p[1], $0) }
                store("fract(\(endless.contains(p[1], at, start) && !endless.cancels && !endless.floors.contains(start) ? "md_bounded(\(try source(1)))" : try source(1)))")
                guard to.type == 0, !saturates else { break }
                if isExplicit { for (c, x) in zip(parts(to, at), from) { fractions[c] = x?.parts } }
                if language == .d3d { for (c, x) in zip(parts(to, at), numbers) { parted[c] = x } }
            case 32:
                let x = try part(1, [0]), y = try part(2, [0])
                spread(endless.cancels ? "md_power(\(x), \(y))" : endless.kept("md_pow0(\(x), \(y))", [p[1], p[2]], "(md_unless(\(x), \(y)) * \(y))", [0], start))
                if isExplicit, to.type == 0, !saturates, width == 1, isReadOnce(to.number, at[0]) {
                    exponents[parts(to, at)[0]] = Origin(line: lines.count - 1, number: "md_exponent(\(x), \(y))")
                }
            case 35: store("abs(\(try source(1)))")
            case 36:
                let v = try part(1, xyz), square = isExplicit ? try dot(p[1], p[1], xyz) : "dot(\(v), \(v))"
                values += 1
                lines.append("\(indent)\(exact)float s\(values) = \(endless.kept("md_rsq(\(square))", [p[1]], square, xyz, start));")
                let x = try source(1)
                let all = width == 1 ? "s\(values)" : "float\(width)(\(Array(repeating: "s\(values)", count: width).joined(separator: ", ")))"
                let own = at.map { (identity(p[1], $0), known(p[1], $0)) }
                store("\(endless.factor(x, [p[1]], all, xyz, start)) * s\(values)")
                if isExplicit, to.type == 0, !saturates {
                    lineWidths[lines.count - 1] = width
                    for (n, c) in at.enumerated() {
                        products[parts(to, [c])[0]] = Product(line: lines.count - 1, factors: (x, all), tests: (endless.test([p[1]], xyz, start), ""), at: n,
                                                              parts: (own[n].0, [-3, values]), numbers: (own[n].1, nil), once: joins(to.number, c))
                    }
                }
            case 37:
                let x = endless.contains(p[1], [0], start) && !endless.cancels ? "md_bounded(\(try part(1, [0])))" : try part(1, [0])
                values += 1
                lines.append("\(indent)\(exact)float2 s\(values) = float2(cos(\(x)), sin(\(x)));")
                guard at.allSatisfy({ $0 < 2 }) else { throw HLSLError("unknown sincos") }
                if isExplicit, let x = known(p[1], 0) {
                    let numbers = [roundedCos(x), roundedSin(x)]
                    lines.removeLast()
                    store(width == 1 ? literal(numbers[at[0]]) : "float2(\(literal(numbers[0])), \(literal(numbers[1])))")
                    if to.type == 0, !saturates { for c in at { moved[parts(to, [c])[0]] = numbers[c] } }
                    break
                }
                store("s\(values).\(String(at.map { Array("xy")[$0] }))")
            case 88:
                let chosen = try at.map { c in
                    // A missing number is not `>= 0`. The driver would compare the parts of `a - b`, and infinity is `>=` infinity.
                    let x = try part(1, [c]), test = endless.misses(p[1], [c], start) ? "md_reaches(\(x))" : "\(x) >= 0.0"
                    return "(\(test) ? \(try part(2, [c])) : \(try part(3, [c])))"
                }
                func names(_ n: Int, _ c: Int) -> String? {
                    let o = Operand(p[n])
                    return o.type == 0 ? parts(o, [o.swizzle[c]])[0] : nil
                }
                for c in at {
                    for line in names(1, c).flatMap({ choices[$0] }) ?? [] { if let code = hidden[line] { lines[line] = code } }
                }
                let taken = at.map { c in Set([2, 3].compactMap { names($0, c).flatMap { minuses[$0] } }) }
                store(width == 1 ? chosen[0] : "float\(width)(\(chosen.joined(separator: ", ")))")
                if to.type == 0 { for (c, lines) in zip(parts(to, at), taken) where !lines.isEmpty { choices[c] = lines } }
            case 90:
                guard p.count > 3 else { throw HLSLError("too few operands") }
                let sum = try dot([0, 1])
                if isZero(p[3], 0) {
                    spread(sum)
                    if var product = whole, width == 1, to.type == 0, !saturates {
                        product.once = product.once && joins(to.number, at[0])
                        products[parts(to, at)[0]] = product
                    }
                    break
                }
                if isExplicit, let whole, whole.once, whole.tests == ("", "") {
                    let (x, y) = kept(whole.line, whole.factors, whole.at)
                    spread(add((whole.isNegative ? "(-\(x))" : x, y), try part(3, [0])))
                    break
                }
                spread(try isExplicit ? joined(p[3], sum) ?? "\(sum) + \(part(3, [0]))" : "\(sum) + \(part(3, [0]))")
            case 66, 93, 95:
                guard p.count >= 3 else { throw HLSLError("too few operands") }
                let s = Operand(p[2]), all = [0, 1, 2, 3]
                guard s.type == 10 else { throw HLSLError("no sampler") }
                var places = [try read(p[1], all)]
                if op == 93 { places += [try part(3, all), try part(4, all)] }
                var code = try sample(s.number, op == 95 ? "lod" : op == 93 ? "grad" : ["", "proj", "bias"][min(control, 2)], places)
                // `md_near` and `md_far` stand for the infinities that our limits replace. The mesh gives true ones, and huge
                // finite places, which the texture unit reads as in the original.
                if !endless.contains(p[1], [0, 1], start) {
                    code = code.replacingOccurrences(of: "md_near(", with: "md_own_near(").replacingOccurrences(of: "md_far(", with: "md_own_far(")
                }
                store("\(code).\(String(at.map { Array("xyzw")[s.swizzle[$0]] }))")
            default: throw HLSLError("unknown instruction \(op)")
            }
        }

        // In OpenGL ES the value of a `const` must be known when the shader compiles.
        let fixed = language == .gles ? "" : "const "
        var start = [ // What the vertices give, as the inputs of the original.
            "\(fixed)float4 t0 = float4(md_in.uv, md_in.uv_orig);",
            "\(fixed)float4 t1 = float4(rad, ang, 0.0, 1.0);", "\(fixed)float4 v0 = md_in.color;",
        ]
        if lines.contains(where: { $0.contains("MD_PART(") || $0.contains("MD_KEPT(") }) {
            // Direct3D.hpp and GLES.hpp make the variant.
            start.append("\n#ifdef MD_MISSING\n#define MD_PART(a, b) md_unless(a, b)\n#define MD_KEPT(a, b) md_kept(a, b)\n#else\n#define MD_PART(a, b) (a)\n#define MD_KEPT(a, b) (a)\n#endif")
        }
        if lines.contains(where: { $0.contains("md_own_") }) { start.append("\n#define md_own_near(uv) (uv)\n#define md_own_far(uv, pixel) (uv)") }
        // Texture units know infinite and missing coordinates.
        if endless.cancels { start.append("\n#undef md_near\n#undef md_far\n#define md_near(uv) (uv)\n#define md_far(uv, pixel) (uv)") }
        for n in used.sorted() {
            guard let code = constants[n] else { throw HLSLError("unknown constant \(n)") }
            start.append("\(fixed)float4 c\(n) = \(code);")
        }
        start += declarations + (temporaries.sorted().map { "r\($0)" } + ["oC0"]).map { "\(exact)float4 \($0) = float4(0.0, 0.0, 0.0, 0.0);" }
        return OriginalCode.marker + "\n" + (start.map { "    " + $0 } + lines.filter { !$0.isEmpty } + ["    ret = oC0.xyz;"]).joined(separator: "\n")
    }

    /// `lrp d, s, a, b` as `add t, a, -b` and `mad d, s, t, b` with a register of its own, as the driver of Direct3D 9 sees it: its rules for
    /// sums apply to both, and b is read twice.
    private static func takenApart(_ words: [UInt32]) -> [UInt32] {
        var result: [UInt32] = [], i = 0, free = 0
        while i < words.count {
            let next = i + 1 + Int(words[i] >> 24 & 15)
            guard next <= words.count else { return words }
            if words[i] & 0xFFFF != 81, words[i] & 0xFFFF != 48 {
                for token in words[(i + 1)..<next] where token >> 31 == 1 && Operand(token).type == 0 { free = max(free, Operand(token).number + 1) }
            }
            i = next
        }
        i = 0
        while i < words.count {
            let next = i + 1 + Int(words[i] >> 24 & 15)
            if words[i] & 0xFFFF == 18, next == i + 5 {
                let register = 1 << 31 | UInt32(free)
                result += [2 | 3 << 24, register | words[i + 1] & 0xF_0000, words[i + 3], Operand.negated(words[i + 4])]
                result += [4 | 4 << 24, words[i + 1], words[i + 2], register | 0xE4_0000, words[i + 4]]
            } else {
                result += words[i..<next]
            }
            i = next
        }
        return result
    }

    /// The code with the short loops written out, as the driver of Direct3D does it: it then knows the numbers of each round.
    private static func unrolled(_ words: [UInt32]) -> [UInt32] {
        var i = 0, result: [UInt32] = [], counts: [Int: Int] = [:], open: [(start: Int, count: Int)] = []
        while i < words.count {
            let op = words[i] & 0xFFFF, length = Int(words[i] >> 24 & 15), next = i + 1 + length
            guard next <= words.count else { return words }
            switch op {
            case 44, 45: return words
            case 48 where length > 1: counts[Operand(words[i + 1]).number] = Int(Int32(bitPattern: words[i + 2]))
            case 38 where length > 0:
                guard let count = counts[Operand(words[i + 1]).number], (1...8).contains(count) else { return words }
                open.append((result.count, count))
                i = next
                continue
            case 39:
                guard let loop = open.popLast() else { return words }
                let round = Array(result[loop.start...])
                for _ in 1..<loop.count { result += round }
                guard result.count < 20_000 else { return words }
                i = next
                continue
            default: break
            }
            result += words[i..<next]
            i = next
        }
        return open.isEmpty ? result : words
    }

    /// How many times the instructions from `start` read a component before one writes it.
    /// `read` gets each of these: the instruction, its operands, which one it is, the component of the result, and where the next one starts. `writes` gets the
    /// registers that the instructions write, also those before, with a bit for each component.
    private static func reads(_ words: [UInt32], from start: Int, _ number: Int, _ component: Int,
                              read: (UInt32, [UInt32], Int, Int, Int) -> Void = { _, _, _, _, _ in },
                              writes: (UInt32, Int, UInt32) -> Void = { _, _, _ in }) -> Int {
        var i = 0, count = 0, depth = 0, volumes = Set<Int>()
        while i < words.count {
            let op = words[i] & 0xFFFF, control = words[i] >> 16 & 0xFF, length = Int(words[i] >> 24 & 15), first = i + 1
            guard i + length < words.count else { break }
            i += 1 + length
            if op == 31, length > 1, words[first] >> 27 & 15 == 4 { volumes.insert(Operand(words[first + 1]).number) }
            guard i > start else {
                if op != 31, op != 48, op != 81, op != 41, op != 45, length > 1 {
                    let to = Operand(words[first])
                    if to.type == 0 { writes(op, to.number, words[first] >> 16 & 15) }
                }
                continue
            }
            switch op {
            case 31, 48, 81: continue
            case 38, 41: depth += 1
            case 39, 43: depth -= 1
            default: break
            }
            let compares = op == 41 || op == 45
            guard compares || length > 1 else { continue }
            for n in 0..<(compares ? length : length - 1) {
                let o = Operand(words[first + n + (compares ? 0 : 1)])
                guard o.type == 0, o.number == number else { continue }
                let p = Array(words[first..<i]), written = compares ? [] : (0..<4).filter { p[0] >> (16 + $0) & 1 != 0 }
                // The components that count: those of the result, or those that the instruction takes.
                let taken: [Int] = switch op {
                case 41, 45, 6, 7, 14, 15, 32, 37: [0]
                case 8: [0, 1, 2]
                case 9: [0, 1, 2, 3]
                case 66, 93, 95: (p.count > 2 && volumes.contains(Operand(p[2]).number) ? [0, 1, 2] : [0, 1]) + (op == 95 || control != 0 ? [3] : [])
                case 90: n == 2 ? [0] : [0, 1]
                case 36: Array(Set(written + [0, 1, 2]))
                default: written
                }
                for at in taken where o.swizzle[at] == component {
                    count += 1
                    read(op, p, n + (compares ? 0 : 1), at, i)
                }
            }
            let to = Operand(words[first])
            guard !compares, to.type == 0 else { continue }
            writes(op, to.number, words[first] >> 16 & 15)
            if to.number == number, words[first] >> (16 + component) & 1 != 0, depth <= 0 { break }
        }
        return count
    }

    private func literal(_ x: Float) -> String {
        guard x.isFinite else { return x > 0 ? "1e30" : x < 0 ? "-1e30" : "0.0" }
        let text = "\(x)"
        return text.contains(".") || text.contains("e") ? text : text + ".0"
    }
}

extension MSLGenerator {
    /// The body of the shader from the code of the original.
    func body(_ code: OriginalCode, _ layout: ConstantLayout) throws -> String {
        let u = "md_u."
        var constants: [Int: String] = [:], slot = 0
        for constant in layout.unset {
            for i in 0..<constant.count {
                constants[constant.first + i] = "\(u)texsize_user[\(ConstantLayout.slot(slot))]"
                slot += 1
            }
        }
        for constant in layout.constants where !layout.unset.contains(constant) {
            for i in 0..<constant.count { constants[constant.first + i] = try register(constant.name, i, u) }
        }
        let float4 = HType.vector(.float, 4)
        return try OriginalCodeWriter(language: language, stage: stage, constants: constants) { register, suffix, places in
            guard let name = code.samplers[register], let texture = try self.textureRef(name) else { throw HLSLError("unknown sampler") }
            let sampler = Value(code: name, type: .texture2D, texture: texture)
            return try self.sample("tex2D" + suffix, [sampler] + places.map { Value(code: $0, type: float4) }).code
        }.body(code.words)
    }

    private func register(_ name: String, _ i: Int, _ u: String) throws -> String {
        switch name {
        case "_c5": return "float4(\(u)blur_scale.x, \(u)blur_bias.x, \(u)blur_scale.y, \(u)blur_bias.y)"
        case "_c6": return "float4(\(u)blur_scale.z, \(u)blur_bias.z, \(u)blur_min.x, \(u)blur_max.x)"
        case "_c13": return "float4(\(u)blur_min.y, \(u)blur_max.y, \(u)blur_min.z, \(u)blur_max.z)"
        default: break
        }
        // `lookup` gives the copy of a shader that writes to it. The registers never change.
        if name == "rand_preset" || name == "rand_frame" { return u + name }
        // A register is a column of MilkDrop's matrix, whose rows are our columns.
        if let n = MSLPreamble.rotationNames.firstIndex(of: name) { return "float4(\((0..<4).map { "\(u)rot[\(n)][\($0)][\(i)]" }.joined(separator: ", ")))" }
        if let field = ConstantLayout.field(name) { return u + field }
        return try lookup(name, line: 0).code
    }
}
