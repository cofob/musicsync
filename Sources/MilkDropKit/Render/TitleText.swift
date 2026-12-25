import CoreGraphics
import CoreText
import Metal

/// MilkDrop's song title animation as butterchurn draws it: italic white text that flies in on a waving mesh over the
/// picture, then is drawn once into the frame texture, where the warp melts it away.
final class TitleText {
    private let device: MTLDevice
    private let pipeline: MTLRenderPipelineState
    private let indices: MTLBuffer
    private var texture: MTLTexture?
    private(set) var start: Double?
    private(set) var duration = 1.7

    init?(device: MTLDevice, library: MTLLibrary) {
        let d = MTLRenderPipelineDescriptor()
        d.vertexFunction = library.makeFunction(name: "md_title_vertex")
        d.fragmentFunction = library.makeFunction(name: "md_title_fragment")
        d.colorAttachments[0].pixelFormat = Targets.format
        d.colorAttachments[0].isBlendingEnabled = true
        d.colorAttachments[0].sourceRGBBlendFactor = .sourceAlpha
        d.colorAttachments[0].sourceAlphaBlendFactor = .sourceAlpha
        d.colorAttachments[0].destinationRGBBlendFactor = .oneMinusSourceAlpha
        d.colorAttachments[0].destinationAlphaBlendFactor = .oneMinusSourceAlpha
        guard let state = try? device.makeRenderPipelineState(descriptor: d) else { return nil }
        let index = TitleMesh.indices
        guard let buffer = device.makeBuffer(bytes: index, length: index.count * 2) else { return nil }
        self.device = device
        pipeline = state
        indices = buffer
    }

    /// Starts the animation of `text` at `time`, drawn for a target of `size` pixels.
    func show(_ text: String, time: Double, duration: Double, size: SIMD2<Int>, wrap: Bool = false) {
        texture = Self.render(text, size: size, wrap: wrap, device: device)
        start = time
        self.duration = duration
    }

    /// Progress at `time`, 0 at the start; nil when no title shows.
    func progress(at time: Double) -> Double? { start.map { (time - $0) / duration } }

    func finish() { start = nil }

    /// Draws the title. `intoTarget`: the offscreen frame texture (once, at the end); else the screen.
    func draw(_ encoder: MTLRenderCommandEncoder, progress t: Double, intoTarget: Bool, time: Double, size: SIMD2<Int>, invAspectY: Float) {
        guard let texture else { return }
        var vertices = TitleMesh.vertices(progress: t, intoTarget: intoTarget, time: time, size: size, invAspectY: invAspectY)
        var color = Float(pow(max(t, 0), 0.3))
        encoder.setRenderPipelineState(pipeline)
        encoder.setVertexBytes(&vertices, length: vertices.count * MemoryLayout<SIMD4<Float>>.stride, index: 0)
        encoder.setFragmentBytes(&color, length: 4, index: 0)
        encoder.setFragmentTexture(texture, index: 0)
        encoder.drawIndexedPrimitives(type: .triangle, indexCount: indices.length / 2, indexType: .uint16, indexBuffer: indices, indexBufferOffset: 0)
    }

    /// White italic Times New Roman, centered, as butterchurn's canvas draws it; rows bottom first (GL order).
    /// `wrap`: a title that is too wide breaks into lines around that place.
    private static func render(_ text: String, size: SIMD2<Int>, wrap: Bool, device: MTLDevice) -> MTLTexture? {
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
        let d = MTLTextureDescriptor.texture2DDescriptor(pixelFormat: .rgba8Unorm, width: w, height: h, mipmapped: false)
        d.usage = .shaderRead
        guard let texture = device.makeTexture(descriptor: d) else { return nil }
        // CoreGraphics memory is top row first; GL order is bottom first, as butterchurn's UNPACK_FLIP_Y gives.
        for row in 0..<h {
            bytes.withUnsafeBytes {
                texture.replace(region: MTLRegionMake2D(0, h - 1 - row, w, 1), mipmapLevel: 0, withBytes: $0.baseAddress! + row * w * 4, bytesPerRow: w * 4)
            }
        }
        return texture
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

    static let source = """
    struct TitleOut { float4 position [[position]]; float2 uv; };

    vertex TitleOut md_title_vertex(uint id [[vertex_id]], const device float4* v [[buffer(0)]]) {
        TitleOut out;
        out.position = float4(v[id].xy, 0, 1);
        out.uv = v[id].zw;
        return out;
    }

    fragment float4 md_title_fragment(TitleOut in [[stage_in]], texture2d<float> t [[texture(0)]], constant float& color [[buffer(0)]]) {
        constexpr sampler s(filter::linear, address::clamp_to_edge);
        return t.sample(s, in.uv) * color;
    }
    """
}
