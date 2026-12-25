#if !os(Android) && !os(WASI)
import Foundation
#endif

/// Reads `.milk` files: `key=value` lines under `[preset00]`. Numbered lines (`per_frame_1=`, `warp_1=` …) make the code
/// blocks, joined in number order; shader lines start with a backtick.
public enum PresetFile {
    #if !os(Android) && !os(WASI)
    public static func load(_ url: URL, compatibility: Compatibility = .original) throws -> Preset {
        let data = try Data(contentsOf: url)
        let text = String(data: data, encoding: .utf8) ?? String(decoding: data, as: UTF8.self)
        #if canImport(Metal)
        var preset = parse(text, name: url.deletingPathExtension().lastPathComponent, compatibility: compatibility)
        preset.sourceHash = PresetCacheManifest.sha256(data)
        return preset
        #else
        return parse(text, name: url.deletingPathExtension().lastPathComponent, compatibility: compatibility)
        #endif
    }

    #endif

    public static func parse(_ text: String, name: String, compatibility: Compatibility = .original) -> Preset {
        var values: [String: Double] = [:]
        var waveValues = Array(repeating: [String: Double](), count: 4), shapeValues = waveValues
        var blocks: [String: [Int: String]] = [:]
        var seen = Set<String>()
        var changedShaders = Set<String>()
        for (key, value) in lines(text) {
            guard seen.insert(key).inserted else {
                if key.hasPrefix("warp_") { changedShaders.insert("warp") }
                if key.hasPrefix("comp_") { changedShaders.insert("comp") }
                continue
            }
            if let (block, index) = codeKey(key) {
                if blocks[block]?[index] == nil { blocks[block, default: [:]][index] = value }
            } else if let (n, rest) = indexed(key, "wavecode_") {
                waveValues[n][PresetKeys.names[rest] ?? rest] = setting(value)
            } else if let (n, rest) = indexed(key, "shapecode_") {
                shapeValues[n][PresetKeys.names[rest] ?? rest] = setting(value)
            } else if let n = setting(value) {
                values[PresetKeys.names[key] ?? key] = n
            }
        }
        // As MilkDrop's `CState::Import`: without `mv_a`, motion vectors show only with `bMotionVectorsOn`.
        if values["mv_a"] == nil { values["mv_a"] = (values["bmotionvectorson"] ?? 0) != 0 ? 1 : 0 }
        // CState::Import passes the rotation, 0 at that point, as the default of these five.
        for key in ["wave_r", "wave_g", "wave_b", "wave_x", "wave_y"] where values[key] == nil { values[key] = 0 }
        // ReadCode in MilkDrop and GetCode in projectM read keys 1, 2, …
        // until the first absent key. Keep the first occurrence of duplicates.
        func code(_ block: String, shader: Bool = false) -> String {
            let numbered = blocks[block] ?? [:]
            var lines: [String] = []
            while let line = numbered[lines.count + 1] { lines.append(line) }
            if shader && lines.count != numbered.count { changedShaders.insert(block) }
            return shader ? shaderText(lines) : EELScope.joinCodeLines(lines)
        }
        let version = values.removeValue(forKey: "milkdrop_preset_version") ?? 100
        func shaderEnabled(_ stage: String) -> Bool {
            if version < 200 { return false }
            return (values[version == 200 ? "psversion" : "psversion_" + stage] ?? 2) > 0
        }
        var preset = Preset(name: name, version: version >= 200 ? 2 : 1, values: values.merging(PresetKeys.preset) { file, _ in file })
        preset.compatibility = compatibility
        preset.initCode = code("per_frame_init")
        preset.frameCode = code("per_frame")
        preset.pixelCode = code("per_pixel")
        preset.warp = shaderEnabled("warp") ? code("warp", shader: true) : ""
        preset.comp = shaderEnabled("comp") ? code("comp", shader: true) : ""
        // A preset for shaders without the code of one gets MilkDrop's default for it, with the numbers of the file.
        if preset.warp.isEmpty && shaderEnabled("warp") { preset.warp = DefaultShaders.warp(preset.values) }
        if preset.comp.isEmpty && shaderEnabled("comp") { preset.comp = DefaultShaders.comp(preset.values) }
        for (stage, version) in [("warp", \Preset.warpVersion), ("comp", \Preset.compVersion)] {
            preset[keyPath: version] = Int(min(max(values["psversion_" + stage] ?? values["psversion"] ?? 2, 0), 99))
        }
        for (stage, code) in [(ShaderStage.warp, \Preset.warp), (.comp, \Preset.comp)] where !preset[keyPath: code].isEmpty {
            let version = values["psversion_\(stage)"] ?? values["psversion"] ?? 2
            guard !DefaultShaders.isAccepted(preset[keyPath: code], version: version) else { continue }
            preset[keyPath: code] = DefaultShaders.fallback(stage)
            changedShaders.insert("\(stage)")
        }
        preset.changedShaderBlocks = changedShaders
        preset.waves = (0..<4).map { i in
            Preset.Wave(values: waveValues[i].merging(PresetKeys.wave) { file, _ in file },
                        initCode: code("wave_\(i)_init"), frameCode: code("wave_\(i)_per_frame"), pointCode: code("wave_\(i)_per_point"))
        }
        preset.shapes = (0..<4).map { i in
            Preset.Shape(values: shapeValues[i].merging(PresetKeys.shape) { file, _ in file },
                         initCode: code("shape_\(i)_init"), frameCode: code("shape_\(i)_per_frame"))
        }
        return preset
    }

    /// The key, in lower case, and the value of each line with a `=`.
    private static func lines(_ text: String) -> [(key: String, value: String)] {
        var text = text
        return text.withUTF8 { bytes in
            var result: [(key: String, value: String)] = [], next = 0
            while next < bytes.count {
                let start = next, end: Int
                (end, next) = bytes.line(from: start)
                guard let equals = bytes[start..<end].firstIndex(of: 61) else { continue }
                let range = bytes.trimmed(start..<equals)
                let key = bytes[range].allSatisfy { $0 < 0x80 }
                    ? String(unsafeUninitializedCapacity: range.count) { to in
                        for (i, from) in range.enumerated() { to[i] = (65...90).contains(bytes[from]) ? bytes[from] + 32 : bytes[from] }
                        return range.count
                    } : bytes.trimmedText(range).lowercased()
                result.append((key, String(bytes, (equals + 1)..<end)))
            }
            return result
        }
    }

    /// The lines of a shader without the marks at their starts.
    private static func shaderText(_ lines: [String]) -> String {
        var result = ""
        result.reserveCapacity(lines.reduce(0) { $0 + $1.utf8.count + 1 })
        for (i, line) in lines.enumerated() {
            if i > 0 { result += "\n" }
            result += line.utf8.first == 96 ? Substring(line.utf8.drop { $0 == 96 }) : line[...]
        }
        return result
    }

    /// The names of the code blocks → those in `blocks`.
    private static let codeBlocks: [String: String] = {
        var result = ["per_vertex": "per_pixel"]
        for name in ["per_frame_init", "per_frame", "per_pixel", "warp", "comp"] { result[name] = name }
        for n in 0..<4 {
            for part in ["init", "per_frame", "per_point"] { result["wave_\(n)_\(part)"] = "wave_\(n)_\(part)" }
            for part in ["init", "per_frame"] { result["shape_\(n)_\(part)"] = "shape_\(n)_\(part)" }
        }
        return result
    }()

    /// `per_frame_12` → ("per_frame", 12), `wave_0_per_point3` → ("wave_0_per_point", 3).
    private static func codeKey(_ key: String) -> (String, Int)? {
        let digits = key.utf8.reversed().prefix { (48...57).contains($0) }.count
        guard digits > 0, let index = Int(Substring(key.utf8.suffix(digits))) else { return nil }
        var block = key.utf8.dropLast(digits)
        if block.last == 95 { block.removeLast() }
        guard let name = codeBlocks[String(Substring(block))] else { return nil }
        return (name, index)
    }

    /// `wavecode_2_samples` with prefix `wavecode_` → (2, "samples") for indexes 0...3.
    private static func indexed(_ key: String, _ prefix: String) -> (Int, String)? {
        guard key.hasPrefix(prefix) else { return nil }
        let rest = key.dropFirst(prefix.count)
        guard let n = rest.first?.wholeNumberValue, n < 4, rest.dropFirst().first == "_" else { return nil }
        return (n, String(rest.dropFirst(2)))
    }

    /// A number of the file, in the 32 bits in which MilkDrop keeps it.
    private static func setting(_ text: String) -> Double? { number(text).map { Double(Float($0)) } }

    /// Leading number of the text, as JavaScript's `parseFloat` reads it (`1.5f` is 1.5).
    static func number(_ text: String) -> Double? {
        var text = text
        let s = text.withUTF8 { $0.trimmedText(0..<$0.count) }
        if let n = Double(s) { return n }
        var prefix = String(s.prefix { "0123456789.-+eE".contains($0) })
        while !prefix.isEmpty, Double(prefix) == nil { prefix.removeLast() }
        return Double(prefix)
    }
}
