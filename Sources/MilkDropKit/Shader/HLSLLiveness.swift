/// Which names a shader's result depends on. The Direct3D 9 compiler drops the rest, such as `uv += 0 * lum(GetBlur1(uv))`,
/// and MilkDrop then does not blur at all. This also decides how textured shapes repeat (see `PresetGeometry.wraps`) and
/// which registers uniforms get (`ConstantLayout`).
///
/// The search goes back from `ret`. Where it does not follow the code exactly, it keeps too much.
struct HLSLLiveness {
    /// The highest blur level sampled for `ret`, 0 without blur.
    var blurLevel: Int { Self.blurLevel(used) }

    static func blurLevel(_ names: some Sequence<String>) -> Int {
        names.compactMap { name in
            name.hasPrefix("sampler_") && name.dropLast().hasSuffix("blur") ? name.last?.wholeNumberValue : nil
        }.max() ?? 0
    }

    init(_ program: [TopLevel]) {
        findZeros(program)
        var globals: Set = ["ret"]
        for case .variable(let decl) in program {
            globals.formUnion(decl.declarators.map(\.name))
            for item in decl.declarators where item.arraySize == nil { sizes[item.name] = decl.type.size }
        }
        for case .function(let decl) in program {
            var inside = HLSLLiveness()
            (inside.zeros, inside.zeroComponents, inside.functions) = (zeros, zeroComponents, functions)
            inside.useAll(.block(decl.body ?? []))
            // Its own variables are not the globals of the same name.
            let own = Set(decl.params.map(\.name) + Self.declared(decl.body ?? []))
            functions[decl.name, default: []].formUnion(inside.used.subtracting(own))
            if decl.params.contains(where: { !$0.qualifiers.isDisjoint(with: ["out", "inout"]) })
                || !HLSLAssignments.names([.function(decl)]).subtracting(own).isDisjoint(with: globals) { changing.insert(decl.name) }
        }
        for case .shaderBody(let body) in program { _ = walk(.block(body)) }
        // Initializers of globals run first.
        for case .variable(let decl) in program.reversed() {
            for item in decl.declarators.reversed() where decl.qualifiers.contains("static") && live.names.contains(item.name) {
                live.remove(item.name)
                if let value = item.initializer { use(names(value)) }
            }
        }
    }

    private init() {}

    /// What matters at one place of the shader.
    private struct Live {
        var names: Set<String> = []
        /// Components that the code from here on sets before it reads the variable.
        var set: [String: Set<Character>] = [:]

        mutating func insert(_ new: Set<String>) {
            names.formUnion(new)
            for name in new { set[name] = nil }
        }

        mutating func remove(_ name: String) {
            names.remove(name)
            set[name] = nil
        }

        mutating func formUnion(_ other: Live) {
            for name in names.intersection(other.names) { set[name] = set[name].flatMap { mine in other.set[name].map(mine.intersection) } }
            for name in other.names.subtracting(names) { set[name] = other.set[name] }
            names.formUnion(other.names)
        }
    }

    private var live: Live = { var live = Live(); live.insert(["ret"]); return live }()
    /// The variables whose value at the start of the shader matters.
    var needed: Set<String> { live.names }
    /// Every name that was live at some point.
    private(set) var used: Set<String> = []
    /// Variables that are 0 from their declaration on.
    private var zeros: Set<String> = []
    /// Components that are 0 in the same way, as in `float4(1, 0.5, 0, 0)`.
    private var zeroComponents: [String: Set<Character>] = [:]
    /// Functions that set their arguments or other variables.
    private var changing: Set = ["sincos", "modf", "frexp", "clip"]
    /// The names that the functions of the preset use.
    private var functions: [String: Set<String>] = [:]
    /// Sizes of the global vectors.
    private var sizes: [String: Int] = [:]
    /// What matters after the loops around the current place.
    private var exits: [Live] = []

    private mutating func use(_ names: Set<String>) {
        live.insert(names)
        used.formUnion(names)
    }

    // MARK: Statements

    /// Whether the statement matters for `ret`. Goes from the end to the start.
    private mutating func walk(_ statement: Stmt) -> Bool {
        switch statement {
        case .block(let body):
            // Its variables hide outer ones of the same name.
            let own = body.flatMap { s in if case .decl(let decl) = s { decl.declarators.map(\.name) } else { [String]() } }
            let outer = live
            for name in own { live.remove(name) }
            let matters = body.reversed().reduce(false) { walk($1) || $0 }
            for name in own {
                live.remove(name)
                if outer.names.contains(name) { live.names.insert(name); live.set[name] = outer.set[name] }
            }
            return matters
        case .decl(let decl):
            var matters = false
            for item in decl.declarators.reversed() where live.names.contains(item.name) {
                matters = true
                live.remove(item.name)
                if let value = item.initializer { use(names(value)) }
            }
            return matters
        case .expr(let e): return walk(e)
        case .ifElse(let condition, let yes, let no):
            let after = live
            var matters = walk(yes)
            let first = live
            live = after
            if let no { matters = walk(no) || matters }
            live.formUnion(first)
            if matters { use(names(condition)) }
            return matters
        case .forLoop(let start, let condition, let step, let body):
            let matters = loop([body] + (step.map { [.expr($0)] } ?? []), condition)
            return (start.map { walk($0) } ?? false) || matters
        case .whileLoop(let condition, let body), .doWhile(let body, let condition): return loop([body], condition)
        case .ret(let value):
            if let value { use(names(value)) }
            return true
        case .breakLoop, .continueLoop:
            if let exit = exits.last { live.formUnion(exit) }
            return true
        case .discard: return true
        case .empty: return false
        }
    }

    /// Takes the body to run at least once: the compiler unrolls loops, and presets have no others.
    private mutating func loop(_ body: [Stmt], _ condition: Expr?) -> Bool {
        var matters = false, head: Set<String> = []
        let after = live
        while true {
            exits.append(live)
            matters = body.reversed().reduce(false) { walk($1) || $0 } || matters
            exits.removeLast()
            if matters, let condition { use(names(condition)) }
            if live.names.isSubset(of: head) { return matters }
            head.formUnion(live.names)
            live.formUnion(after)
        }
    }

    private mutating func walk(_ e: Expr) -> Bool {
        switch e {
        case .assign(let op, let target, let value) where !changes(value):
            guard let name = Self.root(target), live.names.contains(name) else { return false }
            switch target {
            case .ident where op == "=": live.remove(name)
            case .ident: break
            case .member(.ident, let parts) where op == "=" && sizes[name] != nil:
                let set = live.set[name, default: []].union(parts.map { "xyzwrgba".firstIndex(of: $0).map { Array("xyzwxyzw")["xyzwrgba".distance(from: "xyzwrgba".startIndex, to: $0)] } ?? $0 })
                if set.count >= sizes[name]! { live.remove(name) } else { live.set[name] = set }
            default: use(names(target).subtracting([name]))
            }
            use(names(value))
            return true
        case .unary("++", let x), .unary("--", let x), .postfix(_, let x):
            guard let name = Self.root(x) else { return false }
            return live.names.contains(name)
        case .comma(let a, let b):
            let last = walk(b)
            return walk(a) || last
        default:
            // A call that sets its arguments, as sincos, or an assignment in a larger expression.
            guard changes(e) else { return false }
            useAll(.expr(e))
            return true
        }
    }

    // MARK: Expressions

    /// The names whose values `e` depends on.
    private func names(_ e: Expr) -> Set<String> {
        if isZero(e) { return [] }
        if case .call("lerp", let args, _) = e, args.count == 3, isZero(args[2]) { return names(args[0]) }
        var own = Set(Self.name(e).map { [$0] } ?? [])
        if case .call(let name, _, _) = e { own = functions[name] ?? [] }
        return Self.children(e).reduce(into: own) { $0.formUnion(names($1)) }
    }

    private func isZero(_ e: Expr) -> Bool {
        switch e {
        case .number(let text, _): return !text.isEmpty && text.allSatisfy { "0.fFhH".contains($0) } && text.contains("0")
        case .ident(let name, _): return zeros.contains(name)
        case .member(.ident(let name, _), let parts) where zeroComponents[name] != nil:
            return parts.allSatisfy(zeroComponents[name]!.contains)
        case .binary("*", let a, let b): return isZero(a) || isZero(b)
        case .binary("+", let a, let b), .binary("-", let a, let b): return isZero(a) && isZero(b)
        case .unary("-", let x), .unary("+", let x), .cast(_, let x), .member(let x, _): return isZero(x)
        case .call(let name, let args, _): return ["float2", "float3", "float4"].contains(name) && args.allSatisfy(isZero)
        default: return false
        }
    }

    private mutating func findZeros(_ program: [TopLevel]) {
        let assigned = HLSLAssignments.names(program)
        func visit(_ s: Stmt) {
            switch s {
            case .block(let body): body.forEach(visit)
            case .decl(let decl): decl.declarators.forEach(note)
            default: break
            }
        }
        var counts: [String: Int] = [:], found: Set<String> = [], components: [String: Set<Character>] = [:]
        func note(_ item: Declarator) {
            counts[item.name, default: 0] += 1
            guard item.arraySize == nil, !assigned.contains(item.name), let value = item.initializer else { return }
            if isZero(value) { found.insert(item.name) }
            guard case .call(let type, let args, _) = value, type == "float\(args.count)" else { return }
            components[item.name] = Set(zip("xyzw", zip("rgba", args)).flatMap { isZero($1.1) ? [$0, $1.0] : [] })
        }
        for item in program {
            switch item {
            case .variable(let decl): decl.declarators.forEach(note)
            case .shaderBody(let body): body.forEach(visit)
            case .function: break
            }
        }
        zeros = found.filter { counts[$0] == 1 }
        zeroComponents = components.filter { counts[$0.key] == 1 }
    }

    private mutating func useAll(_ s: Stmt) {
        switch s {
        case .block(let body): for s in body { useAll(s) }
        case .decl(let decl): for item in decl.declarators { if let value = item.initializer { use(names(value)) } }
        case .expr(let e): use(names(e))
        case .ifElse(let c, let yes, let no): use(names(c)); useAll(yes); if let no { useAll(no) }
        case .forLoop(let start, let c, let step, let body):
            if let start { useAll(start) }
            for e in [c, step].compactMap({ $0 }) { use(names(e)) }
            useAll(body)
        case .whileLoop(let c, let body), .doWhile(let body, let c): use(names(c)); useAll(body)
        case .ret(let e): if let e { use(names(e)) }
        case .breakLoop, .continueLoop, .discard, .empty: break
        }
    }

    private static func declared(_ body: [Stmt]) -> [String] {
        body.flatMap { s -> [String] in
            switch s {
            case .block(let body): declared(body)
            case .decl(let decl): decl.declarators.map(\.name)
            case .ifElse(_, let yes, let no): declared([yes] + (no.map { [$0] } ?? []))
            case .forLoop(let start, _, _, let body): declared((start.map { [$0] } ?? []) + [body])
            case .whileLoop(_, let body), .doWhile(let body, _): declared([body])
            default: []
            }
        }
    }

    private static func name(_ e: Expr) -> String? { if case .ident(let name, _) = e { name } else { nil } }

    private static func root(_ e: Expr) -> String? {
        switch e {
        case .ident(let name, _): name
        case .member(let x, _), .index(let x, _), .cast(_, let x): root(x)
        default: nil
        }
    }

    /// Whether `e` can change a variable.
    private func changes(_ e: Expr) -> Bool {
        switch e {
        case .assign, .postfix, .unary("++", _), .unary("--", _): true
        case .call(let name, _, _) where changing.contains(name): true
        default: Self.children(e).contains(where: changes)
        }
    }

    private static func children(_ e: Expr) -> [Expr] {
        switch e {
        case .number, .bool, .ident: []
        case .call(_, let args, _), .list(let args): args
        case .cast(_, let x), .member(let x, _), .unary(_, let x), .postfix(_, let x): [x]
        case .index(let a, let b), .binary(_, let a, let b), .assign(_, let a, let b), .comma(let a, let b): [a, b]
        case .ternary(let a, let b, let c): [a, b, c]
        }
    }
}
