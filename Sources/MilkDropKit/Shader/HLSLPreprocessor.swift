/// The C preprocessor subset MilkDrop shaders use: comments, `#define` (also with parameters), `#undef`,
/// `#if`/`#ifdef`/`#ifndef`/`#elif`/`#else`/`#endif`. Other directives are ignored.
struct HLSLPreprocessor {
    struct Macro {
        var params: [String]?
        var body: [Token]
    }

    /// The macros of MilkDrop's `include.fx`.
    static let builtins = """
    #define M_PI 3.14159265359
    #define M_PI_2 6.28318530718
    #define M_INV_PI_2 0.159154943091895
    #define GetMain(uv) (tex2D(sampler_main,uv).xyz)
    #define GetPixel(uv) (tex2D(sampler_main,uv).xyz)
    #define GetBlur1(uv) (tex2D(sampler_blur1,uv).xyz*scale1 + bias1)
    #define GetBlur2(uv) (tex2D(sampler_blur2,uv).xyz*scale2 + bias2)
    #define GetBlur3(uv) (tex2D(sampler_blur3,uv).xyz*scale3 + bias3)
    #define lum(x) (dot(x,float3(0.32,0.49,0.29)))
    #define tex2d tex2D
    #define tex3d tex3D
    """

    private var macros: [String: Macro] = [:]

    /// After the macros of MilkDrop. The source is fixed, so it always works.
    private static let start: HLSLPreprocessor = {
        var pp = HLSLPreprocessor()
        _ = pp.expand(try! pp.scan(builtins, firstLine: -1000))
        pp.pendingMacros = []
        return pp
    }()

    /// Tokens of `source` after preprocessing, ending with an `.eof` token.
    static func process(_ source: String) throws -> [Token] {
        var pp = start
        let stream = try pp.scan(source, firstLine: 1)
        pp.macros = start.macros
        var out = pp.expand(stream)
        out.append(Token(kind: .eof, text: "", line: out.last?.line ?? 0))
        return out
    }

    /// Lexes the active lines. Directives that change macros stay in the stream as `.directive` tokens.
    private mutating func scan(_ source: String, firstLine: Int) throws -> [Token] {
        var out: [Token] = []
        var conditions: [(active: Bool, taken: Bool)] = []
        let bytes = Self.stripComments(source)
        var number = firstLine - 1, next = 0
        while next <= bytes.count {
            let start = next, end = bytes[start...].firstIndex(of: 10) ?? bytes.count
            next = end + 1
            number += 1
            let active = conditions.allSatisfy(\.active)
            let trimmed = bytes[start..<end].drop { $0 == 32 || $0 == 9 }
            guard trimmed.first == 35 else {
                if active { try HLSLLexer.add(trimmed, line: number, to: &out) }
                continue
            }
            var words = try HLSLLexer.tokens(trimmed.dropFirst(), line: number)
            guard !words.isEmpty else { continue }
            let directive = words.removeFirst().text
            switch directive {
            case "if", "ifdef", "ifndef":
                let value = directive == "if" ? evaluate(words) : (macros[words.first?.text ?? ""] != nil) == (directive == "ifdef")
                conditions.append((value, value))
            case "elif":
                guard let last = conditions.popLast() else { throw HLSLError("#elif without #if", line: number) }
                let value = !last.taken && evaluate(words)
                conditions.append((value, last.taken || value))
            case "else":
                guard let last = conditions.popLast() else { throw HLSLError("#else without #if", line: number) }
                conditions.append((!last.taken, true))
            case "endif":
                guard conditions.popLast() != nil else { throw HLSLError("#endif without #if", line: number) }
            case "define" where active:
                guard let name = words.first, name.kind == .ident else { throw HLSLError("bad #define", line: number) }
                var macro = Macro(params: nil, body: Array(words.dropFirst()))
                // A `(` right after the name (no space) starts a parameter list.
                if words.count > 1, words[1].text == "(", String(decoding: trimmed, as: UTF8.self).contains("\(name.text)(") {
                    guard let close = words.firstIndex(where: { $0.text == ")" }) else { throw HLSLError("bad #define", line: number) }
                    macro.params = words[2..<close].filter { $0.kind == .ident }.map(\.text)
                    macro.body = Array(words[(close + 1)...])
                }
                macros[name.text] = macro
                out.append(Token(kind: .directive, text: name.text, line: number))
                pendingMacros.append(macro)
            case "undef" where active:
                if let name = words.first?.text {
                    macros[name] = nil
                    out.append(Token(kind: .directive, text: name, line: number))
                    pendingMacros.append(nil)
                }
            default:
                break
            }
        }
        return out
    }

    /// Macro definitions in stream order, replayed by `expand`; nil is an `#undef`.
    private var pendingMacros: [Macro?] = []

    private mutating func expand(_ stream: [Token]) -> [Token] {
        var input = Array(stream.reversed())
        var out: [Token] = []
        var directive = 0
        while let token = input.popLast() {
            if token.kind == .directive {
                macros[token.text] = pendingMacros[directive]
                directive += 1
                continue
            }
            guard token.kind == .ident, let macro = macros[token.text], !token.hidden.contains(token.text) else {
                out.append(token)
                continue
            }
            var body = macro.body
            if let params = macro.params {
                guard input.last?.text == "(", let args = Self.arguments(&input) else {
                    out.append(token)
                    continue
                }
                let expanded = args.map { arg in
                    var sub = HLSLPreprocessor()
                    sub.macros = macros
                    return sub.expand(arg)
                }
                body = body.flatMap { t in
                    if t.kind == .ident, let i = params.firstIndex(of: t.text), i < expanded.count { return expanded[i] }
                    return [t]
                }
            }
            let hidden = token.hidden.union([token.text])
            input += body.reversed().map { t in
                var t = t
                t.line = token.line
                t.hidden.formUnion(hidden)
                return t
            }
        }
        return out
    }

    /// Reads `( a, b )` from the reversed input. Returns nil when the parentheses do not close.
    private static func arguments(_ input: inout [Token]) -> [[Token]]? {
        let saved = input
        _ = input.popLast()
        var args: [[Token]] = [[]]
        var depth = 0
        while let t = input.popLast() {
            if t.kind == .directive { continue }
            if t.text == "(" { depth += 1 }
            if t.text == ")" {
                if depth == 0 { return args.count == 1 && args[0].isEmpty ? [] : args }
                depth -= 1
            }
            if t.text == ",", depth == 0 { args.append([]) } else { args[args.count - 1].append(t) }
        }
        input = saved
        return nil
    }

    /// Value of a `#if` expression: numbers, `defined(X)`, macro names, `!`, `&&`, `||`, `==`, `!=`, parentheses.
    private func evaluate(_ tokens: [Token]) -> Bool {
        var i = 0
        func atom() -> Int {
            guard i < tokens.count else { return 0 }
            let t = tokens[i]
            i += 1
            switch t.text {
            case "!": return atom() == 0 ? 1 : 0
            case "(":
                let v = or()
                i += 1
                return v
            case "defined":
                let paren = i < tokens.count && tokens[i].text == "("
                if paren { i += 1 }
                let name = i < tokens.count ? tokens[i].text : ""
                i += paren ? 2 : 1
                return macros[name] != nil ? 1 : 0
            default:
                if t.kind == .number { return Int(Double(t.text.filter { $0.isNumber || $0 == "." }) ?? 0) }
                if let body = macros[t.text]?.body, let first = body.first, first.kind == .number { return Int(Double(first.text) ?? 0) }
                return 0
            }
        }
        func compare() -> Int {
            var v = atom()
            while i < tokens.count, tokens[i].text == "==" || tokens[i].text == "!=" {
                let op = tokens[i].text
                i += 1
                let r = atom()
                v = (op == "==") == (v == r) ? 1 : 0
            }
            return v
        }
        func and() -> Int {
            var v = compare()
            while i < tokens.count, tokens[i].text == "&&" {
                i += 1
                v = (compare() != 0 && v != 0) ? 1 : 0
            }
            return v
        }
        func or() -> Int {
            var v = and()
            while i < tokens.count, tokens[i].text == "||" {
                i += 1
                v = (and() != 0 || v != 0) ? 1 : 0
            }
            return v
        }
        return or() != 0
    }

    /// Replaces `//` and `/* */` comments with spaces, keeping line breaks, which all become `\n`. A `\` at the end of a line joins
    /// it with the next one.
    static func stripComments(_ source: String) -> [UInt8] {
        var source = source
        return source.withUTF8 { s in
            var out: [UInt8] = [], i = 0
            out.reserveCapacity(s.count)
            /// The line break at `at`: its length, 0 for none.
            func lineBreak(_ at: Int) -> Int {
                guard at < s.count, s[at] == 10 || s[at] == 13 else { return 0 }
                return s[at] == 13 && at + 1 < s.count && s[at + 1] == 10 ? 2 : 1
            }
            func add(_ byte: UInt8) {
                if byte == 10, out.last == 92 { out[out.count - 1] = 32 } else { out.append(byte) }
            }
            while i < s.count {
                let next = i + 1 < s.count ? s[i + 1] : 0
                if s[i] == 47, next == 47 {
                    while i < s.count, lineBreak(i) == 0 { i += 1 }
                } else if s[i] == 47, next == 42 {
                    i += 2
                    while i < s.count, !(s[i] == 42 && i + 1 < s.count && s[i + 1] == 47) {
                        let length = lineBreak(i)
                        if length > 0 { add(10) }
                        i += max(length, 1)
                    }
                    i += 2
                    add(32)
                } else {
                    let length = lineBreak(i)
                    add(length > 0 ? 10 : s[i])
                    i += max(length, 1)
                }
            }
            return out
        }
    }
}
