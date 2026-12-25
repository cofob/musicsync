/// One HLSL token. `hidden` holds the macros that made it, so a macro does not expand inside itself.
struct Token: Equatable {
    enum Kind { case ident, number, punct, directive, eof }
    var kind: Kind
    var text: String
    var line: Int
    var hidden: Set<String> = []
}

/// Splits one line of HLSL (comments already removed) into tokens.
enum HLSLLexer {
    /// The operators of two characters. Those of three are a shift and a `=`.
    private static let pairs = Set(["++", "--", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "<<", ">>", "<=", ">=", "==", "!=", "&&", "||", "##"].map(code))
    private static func code(_ text: String) -> UInt16 { text.utf8.reduce(0) { $0 << 8 | UInt16($1) } }
    /// The operators of one character, by its code.
    private static let single = (0..<128).map { "+-*/%<>=!&|^~?:;,.(){}[]#".utf8.contains(UInt8($0)) }
    private static let operators = (0..<128).map { String(Unicode.Scalar(UInt8($0))) }

    private static func isDigit(_ c: UInt8) -> Bool { (48...57).contains(c) }
    private static func isIdent(_ c: UInt8) -> Bool { (97...122).contains(c) || (65...90).contains(c) || c == 95 || isDigit(c) }

    static func tokens(_ line: ArraySlice<UInt8>, line number: Int) throws -> [Token] {
        var out: [Token] = []
        try add(line, line: number, to: &out)
        return out
    }

    static func add(_ line: ArraySlice<UInt8>, line number: Int, to out: inout [Token]) throws {
        try line.withUnsafeBufferPointer { try add($0, line: number, to: &out) }
    }

    private static func add(_ chars: UnsafeBufferPointer<UInt8>, line number: Int, to out: inout [Token]) throws {
        var i = 0
        func at(_ i: Int) -> UInt8 { i < chars.count ? chars[i] : 0 }
        while i < chars.count {
            let c = chars[i]
            if c <= 32 { i += 1; continue }
            let start = i
            if isDigit(c) || (c == 46 && isDigit(at(i + 1))) {
                if c == 48, at(i + 1) | 32 == 120 {
                    i += 2
                    while isDigit(at(i)) || (97...102).contains(at(i) | 32) { i += 1 }
                } else {
                    while isDigit(at(i)) || at(i) == 46 { i += 1 }
                    if at(i) | 32 == 101 {
                        let j = at(i + 1) == 43 || at(i + 1) == 45 ? i + 2 : i + 1
                        if isDigit(at(j)) {
                            i = j
                            while isDigit(at(i)) { i += 1 }
                        }
                    }
                }
                while [102, 104, 108, 117].contains(at(i) | 32) { i += 1 }
                out.append(Token(kind: .number, text: String(chars, start..<i), line: number))
            } else if isIdent(c) {
                while isIdent(at(i)) { i += 1 }
                out.append(Token(kind: .ident, text: String(chars, start..<i), line: number))
            } else if c < 0x80 {
                guard single[Int(c)] else { throw HLSLError("unexpected character '\(operators[Int(c)])'", line: number) }
                let next = at(i + 1)
                if c == next, c == 60 || c == 62, at(i + 2) == 61 {
                    i += 3
                } else if pairs.contains(UInt16(c) << 8 | UInt16(next)) {
                    i += 2
                } else {
                    i += 1
                }
                out.append(Token(kind: .punct, text: i == start + 1 ? operators[Int(c)] : String(chars, start..<i), line: number))
            } else {
                let scalar = String(chars, i..<chars.count).unicodeScalars.first!
                guard scalar.properties.isWhitespace else { throw HLSLError("unexpected character '\(scalar)'", line: number) }
                i += UTF8.width(scalar)
            }
        }
    }
}
