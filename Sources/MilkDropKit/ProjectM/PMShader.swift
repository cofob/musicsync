#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// The HLSL that projectM makes from a shader of a preset and gives to its translator.
struct PMShader: Sendable {
    let text: String
    /// What follows `sampler_` and `texsize_` in the shader, in the order of their bytes, and `blur1` up to the largest level that it reads.
    let samplers: [String]

    /// The composite of a preset whose own does not work.
    static let plain = PMShader("shader_body\n{\nret = tex2D(sampler_main, uv).xyz;\n}", .comp)!

    /// nil when projectM refuses the shader before the translation.
    init?(_ code: String, _ stage: ShaderStage) {
        var program = Array(code.utf8)
        guard !program.isEmpty else { return nil }
        let clear = Self.withoutComments(program)
        samplers = Self.references(clear)

        // projectM looks for the function in a copy without the states of the samplers, but changes the full text at this place.
        // So a shader with such states becomes damaged, and most of these presets get the plain shader.
        guard let start = Self.find("shader_body", in: Self.withoutStates(clear)) else { return nil }
        let inputs = stage == .warp ? "        float4 _uv : TEXCOORD0," : "        float2 _uv : TEXCOORD0,"
        let outputs = stage == .warp ? "        out float4 _return_value : COLOR0,\n        out float4 _mv_tex_coords : COLOR1)\n" : "        out float4 _return_value : COLOR)\n"
        let head = "\nvoid PS(float4 _vDiffuse : COLOR,\n\(inputs)\n        float2 _rad_ang : TEXCOORD1,\n\(outputs)"
        program.replaceSubrange(start..<min(start + 11, program.count), with: head.utf8)
        guard let open = program[start...].firstIndex(of: UInt8(ascii: "{")) else { return nil }
        program.replaceSubrange(open...open, with: ("{\nfloat3 ret = 0;\n" + (stage == .warp ? "_mv_tex_coords.xy = _uv.xy;\n" : "")).utf8)
        guard let close = program.lastIndex(of: UInt8(ascii: "}")) else { return nil }
        program.replaceSubrange(close..., with: ("_return_value = float4(ret.xyz, 1.0);\n}" + (close == program.count - 1 ? "\n" : "")).utf8)
        text = Self.header + (stage == .warp ? "#define uv_orig _uv.zw\n" : "#define uv_orig _uv.xy\n#define hue_shader _vDiffuse.xyz\n") + String(decoding: program, as: UTF8.self)
    }

    private static func find(_ word: StaticString, in text: [UInt8], from: Int = 0) -> Int? {
        let word = UnsafeBufferPointer(start: word.utf8Start, count: word.utf8CodeUnitCount)
        guard text.count >= word.count, from <= text.count - word.count else { return nil }
        return text.withUnsafeBufferPointer { text in
            (from...(text.count - word.count)).first { at in text[at] == word[0] && word.indices.allSatisfy { text[at + $0] == word[$0] } }
        }
    }

    /// Spaces in place of comments, so that the places stay the same.
    private static func withoutComments(_ text: [UInt8]) -> [UInt8] {
        var result = text, i = 0
        func isEnd(_ c: UInt8) -> Bool { c == 10 || c == 13 }
        while i < text.count {
            let next = i + 1 < text.count ? text[i + 1] : 0
            if text[i] == UInt8(ascii: "/"), next == UInt8(ascii: "/") {
                while i < text.count, !isEnd(text[i]) { result[i] = 32; i += 1 }
            } else if text[i] == UInt8(ascii: "/"), next == UInt8(ascii: "*") {
                (result[i], result[i + 1]) = (32, 32)
                i += 2
                while i < text.count {
                    if text[i] == UInt8(ascii: "*"), i + 1 < text.count, text[i + 1] == UInt8(ascii: "/") {
                        (result[i], result[i + 1]) = (32, 32)
                        i += 2
                        break
                    }
                    if !isEnd(text[i]) { result[i] = 32 }
                    i += 1
                }
            } else {
                i += 1
            }
        }
        return result
    }

    private static func withoutStates(_ text: [UInt8]) -> [UInt8] {
        var text = text
        while let state = find("sampler_state", in: text), let start = text[..<(state + 1)].lastIndex(of: UInt8(ascii: "=")),
              let close = text[start...].firstIndex(of: UInt8(ascii: "}")), let end = text[close...].firstIndex(of: UInt8(ascii: ";")) {
            text.removeSubrange(start..<end)
        }
        return text
    }

    private static func references(_ text: [UInt8]) -> [String] {
        var names: Set<[UInt8]> = [Array("main".utf8)]
        func collect(_ word: StaticString, _ ends: String) {
            let ends = Set(ends.utf8)
            var at = 0
            while let found = find(word, in: text, from: at) {
                at = found + 8
                guard let end = text[at...].firstIndex(where: ends.contains) else { continue }
                let name = Array(text[at..<end])
                if word.utf8Start[0] != UInt8(ascii: "s") || name != Array("state".utf8) { names.insert(name) }
            }
        }
        collect("sampler_", " ;,\n\r)")
        collect("texsize_", " ;,.\n\r)")
        // Of `rand00` and `rand00_name`, only the longer one stays.
        var sorted = names.sorted { $0.lexicographicallyPrecedes($1) }, i = 0
        while i < sorted.count {
            let name = lower(sorted[i])
            if name.count == 6, isRandom(name), i + 1 < sorted.count, sorted[i + 1].count > 7, sorted[i + 1][6] == UInt8(ascii: "_"),
               lower(Array(sorted[i + 1].prefix(6))) == name {
                sorted.remove(at: i)
            }
            i += 1
        }
        var blurs = find("GetBlur3", in: text) != nil ? 3 : find("GetBlur2", in: text) != nil ? 2 : find("GetBlur1", in: text) != nil ? 1 : 0
        for name in sorted {
            // A mark such as `fw_` says how to sample.
            let base = lower(name.count > 3 && name[2] == UInt8(ascii: "_") ? Array(name.dropFirst(3)) : name)
            if base.count == 5, base.starts(with: "blur".utf8), (49...51).contains(base[4]) { blurs = max(blurs, Int(base[4] - 48)) }
        }
        for level in 0..<blurs where !sorted.contains(Array("blur\(level + 1)".utf8)) { sorted.append(Array("blur\(level + 1)".utf8)) }
        return sorted.map { String(decoding: $0, as: UTF8.self) }
    }

    private static func lower(_ name: [UInt8]) -> [UInt8] { name.map { (65...90).contains($0) ? $0 + 32 : $0 } }
    private static func isRandom(_ name: [UInt8]) -> Bool { name.starts(with: "rand".utf8) && name[4..<6].allSatisfy { (48...57).contains($0) } }

    // MARK: Numbers

    /// The names that a shader of MilkDrop can use, over the numbers of `PMShaderValues`.
    private static let header: String = {
        var text = "#define  M_PI   3.14159265359\n#define  M_PI_2 6.28318530718\n#define  M_INV_PI_2  0.159154943091895\n"
        for name in ["rand_frame", "rand_preset"] + (0..<14).map({ "_c\($0)" }) + "abcdefgh".map({ "_q\($0)" }) { text += "uniform float4 \(name);\n" }
        for name in PMShaderValues.rotations { text += "uniform float4x3 \(name);\n" }
        let names = [("time", "_c2.x"), ("fps", "_c2.y"), ("frame", "_c2.z"), ("progress", "_c2.w"), ("bass", "_c3.x"), ("mid", "_c3.y"), ("treb", "_c3.z"),
                     ("vol", "_c3.w"), ("bass_att", "_c4.x"), ("mid_att", "_c4.y"), ("treb_att", "_c4.z"), ("vol_att", "_c4.w")]
            + (0..<32).map { ("q\($0 + 1)", "_q\(Array("abcdefgh")[$0 / 4]).\(Array("xyzw")[$0 % 4])") }
            + [("aspect", "_c0"), ("texsize", "_c7"), ("roam_cos", "_c8"), ("roam_sin", "_c9"), ("slow_roam_cos", "_c10"), ("slow_roam_sin", "_c11"),
               ("mip_x", "_c12.x"), ("mip_y", "_c12.y"), ("mip_xy", "_c12.xy"), ("mip_avg", "_c12.z"), ("blur1_min", "_c6.z"), ("blur1_max", "_c6.w"),
               ("blur2_min", "_c13.x"), ("blur2_max", "_c13.y"), ("blur3_min", "_c13.z"), ("blur3_max", "_c13.w")]
            + ["FC", "PC", "FW", "PW"].map { ("sampler_\($0)_main", "sampler_\($0.lowercased())_main") }
            + [("GetMain(uv)", "(tex2D(sampler_main,uv).xyz)"), ("GetPixel(uv)", "(tex2D(sampler_main,uv).xyz)"),
               ("GetBlur1(uv)", "(tex2D(sampler_blur1,uv).xyz*_c5.x + _c5.y)"), ("GetBlur2(uv)", "(tex2D(sampler_blur2,uv).xyz*_c5.z + _c5.w)"),
               ("GetBlur3(uv)", "(tex2D(sampler_blur3,uv).xyz*_c6.x + _c6.y)"), ("lum(x)", "(dot(x,float3(0.32,0.49,0.29)))"),
               ("tex2d", "tex2D"), ("tex3d", "tex3D"), ("rad", "_rad_ang.x"), ("ang", "_rad_ang.y"), ("uv", "_uv.xy")]
        for (name, value) in names { text += "#define \(name) \(value)\n" }
        return text
    }()
}

/// The numbers of a shader. Each one has its own random numbers, also those of `rand_frame`.
struct PMShaderValues {
    /// rand_frame, rand_preset, _c0…_c13, _qa…_qh, and three rows of four for each rotation.
    static let count = 24 * 4 + 24 * 12
    static let rotations = ["s", "d", "f", "vf", "uf", "rand"].flatMap { kind in (1...4).map { "rot_\(kind)\($0)" } }

    private let preset: [Float]
    private let centers: [SIMD3<Float>], speeds: [SIMD3<Float>]

    init(_ random: () -> Float) {
        preset = (0..<4).map { _ in random() }
        var centers: [SIMD3<Float>] = [], speeds = centers
        for i in 0..<20 {
            let speed = 0.9 * powf(Float(i) / 8, 3.2)
            // The three numbers of a shift, which the shader does not get.
            for _ in 0..<3 { _ = random() }
            var center = SIMD3<Float>(), fast = center
            for k in 0..<3 { center[k] = random() * 6.28 }
            for k in 0..<3 { fast[k] = (random() * 2 - 1) * speed }
            centers.append(center)
            speeds.append(fast)
        }
        (self.centers, self.speeds) = (centers, speeds)
    }

    func frame(_ context: PMContext, _ audio: PMAudio, q: [Double], blurs: (low: SIMD3<Float>, high: SIMD3<Float>), _ random: () -> Float) -> [Float] {
        var out: [Float] = []
        out.reserveCapacity(Self.count)
        let (w, h) = (Float(context.size.x), Float(context.size.y)), time = context.time, (low, high) = blurs
        for _ in 0..<4 { out.append(random()) }
        out += preset
        let aspect = context.aspect
        out += [aspect.x, aspect.y, 1 / aspect.x, 1 / aspect.y, 0, 0, 0, 0]
        out += [time - Float(Int32(Double(time) / 10000) &* 10000), context.fps, Float(context.frame), context.progress]
        out += [audio.bass, audio.mid, audio.treb, audio.volume, audio.bassAtt, audio.midAtt, audio.trebAtt, audio.volumeAtt]
        out += [high.x - low.x, low.x, high.y - low.y, low.y, high.z - low.z, low.z, low.x, high.x, w, h, 1 / w, 1 / h]
        for (speeds, starts) in [([0.329, 1.293, 5.070, 20.051] as [Float], [1.2, 3.9, 2.5, 5.4] as [Float]), ([0.0050, 0.0085, 0.0133, 0.0217], [2.7, 5.3, 4.5, 3.8])] {
            for wave in [cosf, sinf] { for i in 0..<4 { out.append(0.5 + 0.5 * wave(time * speeds[i] + starts[i])) } }
        }
        let across = logf(w) / logf(2), down = logf(h) / logf(2)
        out += [across, down, 0.5 * (across + down), 0, low.y, high.y, low.z, high.z]
        for value in q { out.append(Float(value)) }
        for i in 0..<20 { Self.rotation(centers[i] + speeds[i] * time, &out) }
        for _ in 0..<4 {
            var angles = SIMD3<Float>()
            for i in 0..<3 { angles[i] = random() * 6.28 }
            for _ in 0..<3 { _ = random() }
            Self.rotation(angles, &out)
        }
        return out
    }

    /// About x, then z, then y. The steps of the products are those of the matrix library of projectM.
    private static func rotation(_ angles: SIMD3<Float>, _ out: inout [Float]) {
        typealias Matrix = [SIMD3<Float>]
        func about(_ axis: Int, _ angle: Float) -> Matrix {
            let c = cosf(angle), s = sinf(angle), next = (axis + 1) % 3, last = (axis + 2) % 3
            var m = Matrix(repeating: SIMD3(), count: 3)
            m[axis][axis] = c + (1 - c)
            (m[next][next], m[last][last], m[next][last], m[last][next]) = (c, c, s, -s)
            return m
        }
        func product(_ a: Matrix, _ b: Matrix) -> Matrix {
            b.map { column in
                var sum = a[0] * column.x
                sum += a[1] * column.y
                sum += a[2] * column.z
                return sum
            }
        }
        for column in product(about(1, angles.y), product(about(2, angles.z), about(0, angles.x))) { out += [column.x, column.y, column.z, 0] }
    }
}

/// The mesh of the composite with a shader. The cells become smaller at the middle, whose row and column are there twice so that the
/// angle has no jump inside a cell.
enum PMGrid {
    static let width = 32, height = 24
    /// Place, color, texture coordinates, radius and angle.
    static let stride = 10

    static func vertices(_ context: PMContext, _ hue: [SIMD3<Float>]) -> [Float] {
        let w = Float(context.size.x), h = Float(context.size.y), aspect = context.aspect, pi: Float = 3.1415926535898
        func toMiddle(_ x: Float) -> Float { x > 0.5 ? powf(x * 2 - 1, 3) * 0.5 + 0.5 : (1 - powf(1 - x * 2, 3)) * 0.5 }
        var out: [Float] = []
        out.reserveCapacity(width * height * stride)
        for row in 0..<height {
            let v = toMiddle(Float(row - row / (height / 2)) * (1 / Float(height - 2))), y = -(v * 2 - 1)
            for column in 0..<width {
                let u = toMiddle(Float(column - column / (width / 2)) * (1 / Float(width - 2))), x = u * 2 - 1
                let px = (u * 2 - 1) * aspect.x, py = (v * 2 - 1) * aspect.y
                let radius = sqrtf(px * px + py * py) / sqrtf(aspect.x * aspect.x + aspect.y * aspect.y)
                var angle = atan2f(py, px)
                if angle < 0 { angle += 6.2831853071796 }
                let isLeft = column == width / 2 - 1, isAbove = row == height / 2 - 1, isBelow = row == height / 2
                if isLeft || column == width / 2 {
                    angle = pi * (isAbove ? (isLeft ? 1.25 : 1.75) : isBelow ? (isLeft ? 0.75 : 0.25) : row < height / 2 ? 1.5 : 0.5)
                } else if isAbove || isBelow {
                    angle = pi * (column < width / 2 ? 1 : isAbove ? 2 : 0)
                }
                out += [x, y]
                let right = x * 0.5 + 0.5, up = y * 0.5 + 0.5
                for i in 0..<3 {
                    let above = hue[0][i] * right * up + hue[1][i] * (1 - right) * up
                    out.append(above + hue[2][i] * right * (1 - up) + hue[3][i] * (1 - right) * (1 - up))
                }
                out += [1, u + 0.5 / w, v + 0.5 / h, radius, angle]
            }
        }
        return out
    }

    static let indices: [UInt32] = {
        var out: [UInt32] = []
        for row in 0..<height - 1 where row != height / 2 - 1 {
            for column in 0..<width - 1 where column != width / 2 - 1 {
                let marks = [column < width / 2, row < height / 2, column == width / 2 && row == height / 2].filter { $0 }.count
                let a = UInt32(row * width + column), b = a + 1, c = a + UInt32(width), d = c + 1
                out += marks % 2 == 1 ? [a, b, d, d, c, a] : [c, a, b, b, d, c]
            }
        }
        return out
    }()
}

/// The noise images of projectM. Their smoothing differs from MilkDrop's, and in a volume it moves over the rows of other layers.
enum PMNoise {
    /// Of an image with `size` pixels on each side: RGBA in the order of the bytes.
    static func image(size: Int, zoom: Int, depth: Int, random: () -> UInt32) -> [UInt32] {
        let range: UInt32 = zoom > 1 ? 216 : 256
        var out = [UInt32](repeating: 0, count: size * size * depth)
        for row in 0..<size * depth {
            let start = row * size
            for x in 0..<size {
                var pixel: UInt32 = 0
                for shift in [24, 16, 8, 0] as [UInt32] { pixel |= (random() % range + range / 2) << shift }
                out[start + x] = pixel
            }
            for _ in 0..<size {
                let a = Int(random()) % size, b = Int(random()) % size
                out.swapAt(start + a, start + b)
            }
        }
        guard zoom > 1 else { return out }
        /// Fills the pixels between those at the multiples of `zoom`.
        func smooth(_ i: Int, _ pixel: (Int) -> Int) {
            guard i % zoom != 0 else { return }
            let base = i / zoom * zoom + size
            let near = [-1, 0, 1, 2].map { out[pixel((base + $0 * zoom) % size)] }
            out[pixel(i)] = cubic(near, Float(i % zoom) / Float(zoom))
        }
        if depth == 1 {
            for y in stride(from: 0, to: size, by: zoom) { for x in 0..<size { smooth(x) { y * size + $0 } } }
            for x in 0..<size { for y in 0..<size { smooth(y) { $0 * size + x } } }
            return out
        }
        // projectM forgets one factor `size` of the layers here.
        for z in stride(from: 0, to: size, by: zoom) {
            for y in stride(from: 0, to: size, by: zoom) { for x in 0..<size { smooth(x) { z * size + y * size + $0 } } }
        }
        for z in stride(from: 0, to: size, by: zoom) {
            for x in 0..<size { for y in 0..<size { smooth(y) { $0 * size + z * size + x } } }
        }
        for x in 0..<size { for y in 0..<size { for z in 0..<size { smooth(z) { $0 * size + y * size + x } } } }
        return out
    }

    private static func cubic(_ y: [UInt32], _ t: Float) -> UInt32 {
        var out: UInt32 = 0
        for shift in [0, 8, 16, 24] as [UInt32] {
            let v = y.map { Float($0 >> shift & 0xFF) / 255 }, t2 = t * t
            let a0 = v[3] - v[2] - v[0] + v[1], a1 = v[0] - v[1] - a0, a2 = v[2] - v[0]
            let value = a0 * t * t2 + a1 * t2 + a2 * t + v[1]
            out |= UInt32((value < 0 ? 0 : value > 1 ? 1 : value) * 255) << shift
        }
        return out
    }

    /// The numbers 0…2³¹−1 that projectM gets from the C++ library of GCC.
    static func library(_ seed: UInt64) -> () -> UInt32 {
        var state = seed
        func next() -> UInt64 {
            state = state * 16807 % 2_147_483_647
            return state - 1
        }
        return {
            // The generator has two numbers less than the range, so a second one selects the part.
            while true {
                var part = next()
                while part >= 2_147_483_644 { part = next() }
                let value = part / 1_073_741_822 * 2_147_483_646 + next()
                if value <= 2_147_483_647 { return UInt32(value) }
            }
        }
    }
}
