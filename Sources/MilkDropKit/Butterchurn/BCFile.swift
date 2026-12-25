#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// The names of a `.milk` file that butterchurn has others for, and the values that a preset has without them.
enum BCKeys {
    private static let settings = [
        "frating": "rating", "fgammaadj": "gammaadj", "fdecay": "decay", "fvideoechozoom": "echo_zoom", "fvideoechoalpha": "echo_alpha",
        "nvideoechoorientation": "echo_orient", "nwavemode": "wave_mode", "badditivewaves": "additivewave", "bwavedots": "wave_dots",
        "bwavethick": "wave_thick", "bmodwavealphabyvolume": "modwavealphabyvolume", "bmaximizewavecolor": "wave_brighten", "btexwrap": "wrap",
        "bdarkencenter": "darken_center", "bredbluestereo": "red_blue", "bbrighten": "brighten", "bdarken": "darken", "bsolarize": "solarize",
        "binvert": "invert", "fwavealpha": "wave_a", "fwavescale": "wave_scale", "fwavesmoothing": "wave_smoothing", "fwaveparam": "wave_mystery",
        "fmodwavealphastart": "modwavealphastart", "fmodwavealphaend": "modwavealphaend", "fwarpanimspeed": "warpanimspeed", "fwarpscale": "warpscale",
        "fzoomexponent": "zoomexp", "nmotionvectorsx": "mv_x", "nmotionvectorsy": "mv_y",
    ]
    private static let parts = [
        "thick": "thickoutline", "instances": "num_inst", "num_instances": "num_inst", "badditive": "additive", "busedots": "usedots",
        "bspectrum": "spectrum", "bdrawthick": "thick",
    ]

    /// Code can use both names of a setting.
    static func variable(_ name: String) -> String { settings[name] ?? name }
    static func setting(_ name: String) -> String { settings[name] ?? parts[name] ?? name }

    static let preset: [String: Double] = [
        "decay": 0.98, "gammaadj": 2, "echo_zoom": 2, "echo_alpha": 0, "echo_orient": 0, "red_blue": 0, "brighten": 0, "darken": 0, "wrap": 1,
        "darken_center": 0, "solarize": 0, "invert": 0, "fshader": 0, "b1n": 0, "b2n": 0, "b3n": 0, "b1x": 1, "b2x": 1, "b3x": 1, "b1ed": 0.25,
        "wave_mode": 0, "additivewave": 0, "wave_dots": 0, "wave_thick": 0, "wave_a": 0.8, "wave_scale": 1, "wave_smoothing": 0.75,
        "wave_mystery": 0, "modwavealphabyvolume": 0, "modwavealphastart": 0.75, "modwavealphaend": 0.95, "wave_r": 1, "wave_g": 1, "wave_b": 1,
        "wave_x": 0.5, "wave_y": 0.5, "wave_brighten": 1, "mv_x": 12, "mv_y": 9, "mv_dx": 0, "mv_dy": 0, "mv_l": 0.9, "mv_r": 1, "mv_g": 1,
        "mv_b": 1, "mv_a": 1, "warpanimspeed": 1, "warpscale": 1, "zoomexp": 1, "zoom": 1, "rot": 0, "cx": 0.5, "cy": 0.5, "dx": 0, "dy": 0,
        "warp": 1, "sx": 1, "sy": 1, "ob_size": 0.01, "ob_r": 0, "ob_g": 0, "ob_b": 0, "ob_a": 0, "ib_size": 0.01, "ib_r": 0.25, "ib_g": 0.25,
        "ib_b": 0.25, "ib_a": 0,
    ]
    static let shape: [String: Double] = [
        "enabled": 0, "sides": 4, "additive": 0, "thickoutline": 0, "textured": 0, "num_inst": 1, "tex_zoom": 1, "tex_ang": 0, "x": 0.5, "y": 0.5,
        "rad": 0.1, "ang": 0, "r": 1, "g": 0, "b": 0, "a": 1, "r2": 0, "g2": 1, "b2": 0, "a2": 0, "border_r": 1, "border_g": 1, "border_b": 1,
        "border_a": 0.1,
    ]
    static let wave: [String: Double] = [
        "enabled": 0, "samples": 512, "sep": 0, "scaling": 1, "smoothing": 0.5, "r": 1, "g": 1, "b": 1, "a": 1, "spectrum": 0, "usedots": 0,
        "thick": 0, "additive": 0,
    ]

    /// What each kind of code has from butterchurn. The converter sets every other name that the code uses to 0 before the start.
    static let always: Set = ["mid", "aspecty", "aspectx", "frame", "bass", "meshx", "treb", "time", "treb_att", "fps", "pixelsx", "bass_att", "meshy",
                              "pixelsy", "mid_att"]
    static let inFrame: Set = Set(preset.keys).union(["rating", "monitor"])
    static let inPixel: Set = inFrame.union(["x", "y", "rad", "ang"])
    static let inShape: Set = Set(shape.keys).subtracting(["enabled"]).union(["instance"])
    static let inWave: Set = Set(wave.keys).subtracting(["enabled"])
    static let inPoint: Set = ["x", "y", "r", "g", "b", "a", "sample", "value1", "value2"]
}

/// A `.milk` file as butterchurn's converter reads it.
struct BCFile: Sendable {
    struct Part: Sendable {
        var values: [String: Double]
        var start = "", frame = "", point = ""
        var isEnabled: Bool { values["enabled"] != 0 }
    }

    /// Whether `rand` gives whole numbers.
    let isOld: Bool
    /// The shaders are those of a preset that butterchurn publishes, in GLSL. The adapter in Web/src/convert/preset.ts writes such texts.
    let isGLSL: Bool
    let main: Part
    let waves: [Part], shapes: [Part]
    let warp: String, comp: String

    init(_ text: String) {
        // The converter looks for the version after `[preset00]`, but the line is before it. So `rand` is whole in nearly all presets.
        let section = Self.section(ArraySlice(text.utf8))
        isOld = Self.find("MILKDROP_PRESET_VERSION=201", in: section) == nil
        isGLSL = Self.find("\nshader_language=glsl\n", in: section) != nil
        // A last line without an end keeps its `\r`.
        let lines = section.split(separator: 10, omittingEmptySubsequences: false).map { $0.last == 13 && $0.endIndex < section.endIndex ? $0.dropLast() : $0 }
        let marks = ["per_frame", "wavecode", "shapecode", "warp_1", "comp_1"].map { Array($0.utf8) }
        let start = lines.firstIndex { line in marks.contains { line.starts(with: $0) } } ?? lines.count
        let code = lines[start...]
        // Of every block, so most lines are not read once for each of them.
        let numbered = code.filter { $0.contains(95) && $0.contains(61) }

        /// `prefix12=…`, also after other text of the line, in the order of the file.
        func block(_ prefix: String, marked: Bool = false) -> String {
            let prefix = Array(prefix.utf8)
            let parts = numbered.compactMap { Self.rest(of: $0, after: prefix, marked: marked) }
            return String(decoding: Array(parts.joined(separator: [10])), as: UTF8.self)
        }
        func values(_ lines: some Sequence<Line>, _ missing: [String: Double]) -> [String: Double] {
            var result = missing
            for line in lines {
                let sides = line.split(separator: 61, omittingEmptySubsequences: false)
                guard sides.count > 1 else { continue }
                // A preset travels as JSON, which has no place for what is not a number. JavaScript then counts with 0.
                let number = Self.number(sides[1])
                result[BCKeys.setting(String(decoding: sides[0], as: UTF8.self).lowercased())] = number.isNaN ? 0 : number
            }
            return result
        }
        func part(_ kind: String, _ i: Int, _ missing: [String: Double]) -> Part {
            let prefix = Array("\(kind)code_\(i)_".utf8)
            return Part(values: values(numbered.filter { $0.starts(with: prefix) }.map { $0.dropFirst(prefix.count) }, missing), start: block("\(kind)_\(i)_init"),
                        frame: block("\(kind)_\(i)_per_frame"), point: block("\(kind)_\(i)_per_point"))
        }
        main = Part(values: values(lines[..<start], BCKeys.preset), start: block("per_frame_init_", marked: true),
                    frame: block("per_frame_", marked: true), point: block("per_pixel_", marked: true))
        waves = (0..<4).map { part("wave", $0, BCKeys.wave) }
        shapes = (0..<4).map { part("shape", $0, BCKeys.shape) }
        warp = block("warp_", marked: true)
        comp = block("comp_", marked: true)
    }

    private typealias Line = ArraySlice<UInt8>

    private static func find(_ word: StaticString, in text: Line) -> Range<Int>? {
        let word = UnsafeBufferPointer(start: word.utf8Start, count: word.utf8CodeUnitCount)
        return word.withMemoryRebound(to: UInt8.self) { find($0, in: text, from: text.startIndex) }
    }

    private static func find(_ word: some RandomAccessCollection<UInt8>, in text: Line, from: Int) -> Range<Int>? {
        let first = word.first!, start = text.startIndex
        guard text.count >= word.count else { return nil }
        return text.withUnsafeBufferPointer { bytes in
            var at = from - start
            while at + word.count <= bytes.count {
                if bytes[at] == first, zip(bytes[at...], word).allSatisfy(==) { return start + at..<start + at + word.count }
                at += 1
            }
            return nil
        }
    }

    private static func section(_ text: Line) -> Line {
        guard let mark = find("[preset00]", in: text) else { return text }
        let rest = text[mark.upperBound...]
        return rest[..<(find("[preset00]", in: rest)?.lowerBound ?? rest.endIndex)]
    }

    private static func rest(of line: Line, after prefix: [UInt8], marked: Bool) -> Line? {
        var found: Line?, at = line.startIndex
        while let word = find(prefix, in: line, from: at) {
            var end = word.upperBound
            while end < line.endIndex, (48...57).contains(line[end]) { end += 1 }
            guard end > word.upperBound, end < line.endIndex, line[end] == 61 else {
                at = word.lowerBound + 1
                continue
            }
            end += 1
            while marked, end < line.endIndex, line[end] == 96 { end += 1 }
            (found, at) = (line[end...], end)
        }
        return found
    }

    /// JavaScript's `parseFloat`: the longest start that is a number.
    private static func number(_ text: Line) -> Double {
        let bytes = Array(text.drop { $0 == 32 || (9...13).contains($0) }) + [0, 0, 0]
        var i = bytes[0] == 43 || bytes[0] == 45 ? 1 : 0, digits = 0
        if bytes[i...].starts(with: "Infinity".utf8) { return bytes[0] == 45 ? -.infinity : .infinity }
        while (48...57).contains(bytes[i]) { (i, digits) = (i + 1, digits + 1) }
        if bytes[i] == 46 {
            i += 1
            while (48...57).contains(bytes[i]) { (i, digits) = (i + 1, digits + 1) }
        }
        guard digits > 0 else { return .nan }
        if bytes[i] | 32 == 101 {
            var end = bytes[i + 1] == 43 || bytes[i + 1] == 45 ? i + 2 : i + 1
            if (48...57).contains(bytes[end]) {
                while (48...57).contains(bytes[end]) { end += 1 }
                i = end
            }
        }
        return strtod(String(decoding: bytes[..<i], as: UTF8.self), nil)
    }

    /// The lines of a block as one text. The converter joins them without a space.
    static func code(_ text: String) -> String {
        text.split(separator: "\n").map { line in
            let bytes = Array(line.utf8)
            let end = bytes.indices.first { bytes[$0] == 47 && $0 + 1 < bytes.count && bytes[$0 + 1] == 47 } ?? bytes.count
            return String(decoding: bytes[..<end], as: UTF8.self).trimmed
        }.joined()
    }
}

extension String {
    fileprivate var trimmed: String {
        let isSpace = { (c: UInt8) in c == 32 || (9...13).contains(c) }
        let bytes = utf8.drop(while: isSpace)
        return String(decoding: Array(bytes.reversed().drop(while: isSpace).reversed()), as: UTF8.self)
    }
}
