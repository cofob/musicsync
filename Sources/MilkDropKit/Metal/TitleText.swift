import CoreGraphics
import CoreText
import Foundation

/// The picture of a caption for MilkDrop's song title animation (`TitleMesh`).
enum TitleText {
    /// RGBA bytes of `size` pixels, the top row first: white italic Times New Roman, centered, as butterchurn's canvas draws it.
    /// `wrap`: a title that is too wide breaks into lines around that place.
    static func pixels(_ text: String, size: SIMD2<Int>, wrap: Bool) -> [UInt8]? {
        let (w, h) = (max(size.x, 1), max(size.y, 1))
        let fontSize = CGFloat(max(w * 16 / 256, 6))
        let font = CTFontCreateWithName("TimesNewRomanPS-ItalicMT" as CFString, fontSize, nil)
        func styled(_ s: String) -> NSAttributedString {
            NSAttributedString(string: s, attributes: [
                NSAttributedString.Key(kCTFontAttributeName as String): font,
                NSAttributedString.Key(kCTForegroundColorFromContextAttributeName as String): true,
            ])
        }
        func line(_ s: String) -> CTLine { CTLineCreateWithAttributedString(styled(s)) }
        var shown = line(text), width = CTLineGetTypographicBounds(shown, nil, nil, nil)
        let pitch = Double(fontSize) * 1.15
        var rows: [CTLine] = []
        if width > Double(w), wrap {
            // The title mesh crops a canvas that is nearly square.
            let most = max(1, Int(0.9 * min(Double(h), 0.75 * Double(max(w, h))) / pitch))
            rows = lines(styled(text), column: Double(w) * 0.94, most: most, more: line("…"))
        } else if width > Double(w) {
            let keep = Int(Double(text.count) * Double(w) / width * 0.91)
            shown = line(String(text.prefix(keep)) + "...")
            width = CTLineGetTypographicBounds(shown, nil, nil, nil)
        }
        var bytes = [UInt8](repeating: 0, count: w * h * 4)
        bytes.withUnsafeMutableBytes { raw in
            guard let context = CGContext(data: raw.baseAddress, width: w, height: h, bitsPerComponent: 8, bytesPerRow: w * 4,
                                          space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return }
            context.setFillColor(CGColor(red: 1, green: 1, blue: 1, alpha: 1))
            // Canvas puts the baseline at h/2 from the top; CoreGraphics counts from the bottom.
            context.textPosition = CGPoint(x: (Double(w) - width) / 2, y: Double(h) / 2)
            if rows.isEmpty { CTLineDraw(shown, context) }
            // More lines have their middle where a single one is.
            for (i, row) in rows.enumerated() {
                let length = CTLineGetTypographicBounds(row, nil, nil, nil) - CTLineGetTrailingWhitespaceWidth(row)
                context.textPosition = CGPoint(x: (Double(w) - length) / 2, y: Double(h) / 2 + (Double(rows.count - 1) / 2 - Double(i)) * pitch)
                CTLineDraw(row, context)
            }
        }
        // Not premultiplied, as canvas data: the text is white wherever it has alpha.
        for i in stride(from: 0, to: bytes.count, by: 4) where bytes[i + 3] > 0 { (bytes[i], bytes[i + 1], bytes[i + 2]) = (255, 255, 255) }
        return bytes
    }

    /// Lines of about the same width, at most `most`. The last one ends with `more` when the text is longer.
    private static func lines(_ text: NSAttributedString, column: Double, most: Int, more: CTLine) -> [CTLine] {
        let setter = CTTypesetterCreateWithAttributedString(text), length = text.length
        func breaks(_ width: Double) -> [CFRange] {
            var ranges: [CFRange] = [], start = 0
            while start < length {
                let count = max(1, CTTypesetterSuggestLineBreak(setter, start, width))
                ranges.append(CFRange(location: start, length: count))
                start += count
            }
            return ranges
        }
        var ranges = breaks(column)
        guard ranges.count <= most else {
            let start = ranges[most - 1].location
            let rest = CTTypesetterCreateLine(setter, CFRange(location: start, length: length - start))
            return ranges.prefix(most - 1).map { CTTypesetterCreateLine(setter, $0) } + [CTLineCreateTruncatedLine(rest, column, .end, more) ?? rest]
        }
        // The narrowest column with as many lines leaves no single word on the last one.
        var (least, width) = (column / 2, column)
        for _ in 0..<8 {
            let middle = (least + width) / 2, narrow = breaks(middle)
            if narrow.count == ranges.count { (width, ranges) = (middle, narrow) } else { least = middle }
        }
        return ranges.map { CTTypesetterCreateLine(setter, $0) }
    }
}
