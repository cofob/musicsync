/// One token of EEL source.
struct EELToken {
    enum Kind: Equatable {
        case number(Double)
        case name(String)
        case symbol(String)
        case end
    }

    var kind: Kind
    var line: Int

    var symbol: String? {
        if case .symbol(let s) = kind { s } else { nil }
    }
}

/// Splits EEL source into tokens; skips whitespace and `//`, `/* */` comments. Names come out lowercased.
enum EELLexer {
    private static let symbols2: Set<String> = ["&&", "||", "==", "!=", "<=", ">=", "+=", "-=", "*=", "/=", "%=", "^="]
    private static let symbols1 = Set("+-*/%^&|!<>=?:(),;".utf8)

    /// `isLimited`: a number without a point stops at the largest 32-bit integer, as in the original.
    static func tokens(_ source: String, isLimited: Bool = true) throws -> [EELToken] {
        let s = Array(source.utf8)
        var tokens: [EELToken] = []
        var i = 0, line = 1
        func at(_ k: Int) -> UInt8 { k < s.count ? s[k] : 0 }
        func isDigit(_ c: UInt8) -> Bool { c >= 48 && c <= 57 }
        func isNameStart(_ c: UInt8) -> Bool { (c | 0x20) >= 97 && (c | 0x20) <= 122 || c == 95 }
        func text(_ from: Int) -> String { String(decoding: s[from..<i], as: UTF8.self) }

        while i < s.count {
            let c = s[i]
            if c == 10 { line += 1; i += 1; continue }
            if c == 32 || c == 9 || c == 13 { i += 1; continue }
            if c == 47, at(i + 1) == 47 {
                while i < s.count, s[i] != 10 { i += 1 }
                continue
            }
            if c == 47, at(i + 1) == 42 {
                i += 2
                while i < s.count, !(s[i] == 42 && at(i + 1) == 47) {
                    if s[i] == 10 { line += 1 }
                    i += 1
                }
                i += 2
                continue
            }
            let start = i
            if isDigit(c) || c == 46 {
                // The original has these forms of a number: `12`, `1.5`, `1.5e3` without a sign, and hexadecimal `1fh`.
                // So `1.5e-3` is 1.5 minus 3, and `1e3` is a number and a name, which is an error.
                var end = i
                while isDigit(at(end)) || (at(end) | 0x20) >= 97 && (at(end) | 0x20) <= 102 { end += 1 }
                if isDigit(c), at(end) | 0x20 == 104 {
                    let value = s[i..<end].reduce(Int32(0)) { $0 << 4 &+ Int32(isDigit($1) ? $1 - 48 : ($1 | 0x20) - 87) }
                    i = end + 1
                    tokens.append(EELToken(kind: .number(Double(value)), line: line))
                    continue
                }
                while isDigit(at(i)) { i += 1 }
                let whole = at(i) != 46
                if !whole {
                    i += 1
                    while isDigit(at(i)) { i += 1 }
                }
                // atof reads as much as makes sense: 0 of a lone `.`, 1.5 of `1.5e`.
                var number = i - start > 1 || whole ? text(start) : "0"
                if !whole, at(i) | 0x20 == 101 {
                    i += 1
                    let digits = i
                    while isDigit(at(i)) { i += 1 }
                    if i > digits { number += "e" + text(digits) }
                }
                guard var value = Double(number) else { throw EELError("line \(line): bad number '\(text(start))'") }
                // It reads a number without a point with atoi, which stops at the largest 32-bit integer.
                if whole, isLimited { value = min(value, 2_147_483_647) }
                tokens.append(EELToken(kind: .number(value), line: line))
            } else if isNameStart(c) {
                while isNameStart(at(i)) || isDigit(at(i)) { i += 1 }
                tokens.append(EELToken(kind: .name(text(start).lowercased()), line: line))
            } else if i + 1 < s.count, symbols2.contains(String(decoding: s[i...i + 1], as: UTF8.self)) {
                i += 2
                tokens.append(EELToken(kind: .symbol(text(start)), line: line))
            } else if symbols1.contains(c) {
                i += 1
                tokens.append(EELToken(kind: .symbol(text(start)), line: line))
            } else {
                throw EELError("line \(line): unexpected character '\(String(decoding: [c], as: UTF8.self))'")
            }
        }
        tokens.append(EELToken(kind: .end, line: line))
        return withoutStraySemicolons(tokens)
    }

    /// MilkDrop's NS-EEL2 keeps a `;` inside parentheses only before a name, number, `(` or `!`; it reads any other as
    /// a space, so `(a;;*b)` is `(a*b)`.
    private static func withoutStraySemicolons(_ tokens: [EELToken]) -> [EELToken] {
        var depth = 0
        return tokens.indices.compactMap { k in
            switch tokens[k].symbol {
            case "(": depth += 1
            case ")": depth = max(depth - 1, 0)
            case ";" where depth > 0:
                switch tokens[k + 1].kind {
                case .name, .number, .symbol("("), .symbol("!"): break
                default: return nil
                }
            default: break
            }
            return tokens[k]
        }
    }
}
