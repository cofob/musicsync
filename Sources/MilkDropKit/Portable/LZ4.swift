/// The LZ4 block format. Unpacking only copies bytes, so a weak projector CPU does it fast.
enum LZ4 {
    private static let minimumMatch = 4, lastLiterals = 5, matchLimit = 12, hashBits = 13

    /// nil when the result would not be at least a tenth smaller.
    static func compress(_ input: [UInt8]) -> [UInt8]? {
        let n = input.count, capacity = n - n / 10
        guard n > 64 else { return nil }
        var length = 0
        let output = [UInt8](unsafeUninitializedCapacity: capacity) { out, count in
            length = input.withUnsafeBytes { block($0.baseAddress!, n, out.baseAddress!, capacity) }
            count = length
        }
        return length > 0 ? output : nil
    }

    /// The bytes written, or 0 when they do not fit.
    private static func block(_ src: UnsafeRawPointer, _ n: Int, _ dst: UnsafeMutablePointer<UInt8>, _ capacity: Int) -> Int {
        var o = 0, anchor = 0, i = 0
        func word(_ at: Int) -> UInt32 { src.loadUnaligned(fromByteOffset: at, as: UInt32.self) }
        func extra(_ value: Int) {
            var rest = value - 15
            while rest >= 255 { dst[o] = 255; o += 1; rest -= 255 }
            dst[o] = UInt8(rest)
            o += 1
        }
        /// `match`: its length, 0 for the last literals.
        func sequence(_ end: Int, _ match: Int, _ offset: Int) -> Bool {
            let literals = end - anchor
            guard o + literals + literals / 255 + match / 255 + 5 <= capacity else { return false }
            let code = match == 0 ? 0 : match - minimumMatch
            dst[o] = UInt8(min(literals, 15) << 4 | min(code, 15))
            o += 1
            if literals >= 15 { extra(literals) }
            if literals > 0 { UnsafeMutableRawPointer(dst + o).copyMemory(from: src + anchor, byteCount: literals) }
            o += literals
            guard match > 0 else { return true }
            dst[o] = UInt8(offset & 255)
            dst[o + 1] = UInt8(offset >> 8)
            o += 2
            if code >= 15 { extra(code) }
            return true
        }
        return withUnsafeTemporaryAllocation(of: Int32.self, capacity: 1 << hashBits) { table in
            table.initialize(repeating: -1)
            while i + matchLimit < n {
                let value = word(i), slot = Int((value &* 2_654_435_761) >> UInt32(32 - hashBits)), candidate = Int(table[slot])
                table[slot] = Int32(i)
                guard candidate >= 0, i - candidate <= 65535, word(candidate) == value else {
                    // Step faster through data that does not compress.
                    i += 1 + (i - anchor) >> 6
                    continue
                }
                var end = i + minimumMatch
                while end < n - lastLiterals, src.load(fromByteOffset: end, as: UInt8.self) == src.load(fromByteOffset: end - i + candidate, as: UInt8.self) { end += 1 }
                guard sequence(i, end - i, i - candidate) else { return 0 }
                anchor = end
                i = end
            }
            return sequence(n, 0, 0) ? o : 0
        }
    }

    /// nil unless `input` is a valid block of exactly `size` bytes.
    static func decompress(_ input: UnsafeRawBufferPointer, size: Int) -> [UInt8]? {
        guard let src = input.baseAddress, size > 0 else { return nil }
        let n = input.count
        var valid = false
        let output = [UInt8](unsafeUninitializedCapacity: size) { out, count in
            let dst = UnsafeMutableRawPointer(out.baseAddress!)
            var i = 0, o = 0
            func byte() -> Int {
                defer { i += 1 }
                return Int(src.load(fromByteOffset: i, as: UInt8.self))
            }
            func extra(_ length: Int) -> Int? {
                guard length == 15 else { return length }
                var total = length
                while i < n {
                    let more = byte()
                    total += more
                    if total > size { return nil }
                    if more < 255 { return total }
                }
                return nil
            }
            while i < n {
                let token = byte()
                guard let literals = extra(token >> 4), literals <= n - i, literals <= size - o else { break }
                (dst + o).copyMemory(from: src + i, byteCount: literals)
                i += literals
                o += literals
                if i == n {
                    valid = o == size
                    break
                }
                guard n - i >= 2 else { break }
                let low = byte(), offset = low | byte() << 8
                guard offset > 0, offset <= o, let code = extra(token & 15), code + minimumMatch <= size - o else { break }
                let match = code + minimumMatch
                if offset >= match {
                    (dst + o).copyMemory(from: dst + o - offset, byteCount: match)
                } else {
                    for k in 0..<match { dst.storeBytes(of: dst.load(fromByteOffset: o + k - offset, as: UInt8.self), toByteOffset: o + k, as: UInt8.self) }
                }
                o += match
            }
            // Only the first `o` bytes are initialized. An invalid block is dropped.
            count = valid ? size : 0
        }
        return valid ? output : nil
    }
}
