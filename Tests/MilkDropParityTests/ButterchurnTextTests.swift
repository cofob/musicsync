import Foundation
@testable import MilkDropKit
import Testing

/// Writes the presets as Butterchurn's converter can read them, for `scripts/butterchurn-render.py`:
/// MILKDROP_PACK_DIR=… MILKDROP_BUTTERCHURN_TEXT=<out> swift test --filter ButterchurnTextTests
/// A file is named by the FNV-1a hash of its source. Shaders that do not parse stay as they are.
@Suite(.enabled(if: ProcessInfo.processInfo.environment["MILKDROP_BUTTERCHURN_TEXT"] != nil))
struct ButterchurnTextTests {
    @Test func write() throws {
        let env = ProcessInfo.processInfo.environment
        let out = URL(fileURLWithPath: try #require(env["MILKDROP_BUTTERCHURN_TEXT"]))
        try FileManager.default.createDirectory(at: out, withIntermediateDirectories: true)
        for root in [try #require(MilkDropResources.presets).path] + [env["MILKDROP_PACK_DIR"]].compactMap({ $0 }) {
            for case let name as String in try #require(FileManager.default.enumerator(atPath: root)) where name.lowercased().hasSuffix(".milk") {
                let data = try Data(contentsOf: URL(fileURLWithPath: root + "/" + name)), text = String(decoding: data, as: UTF8.self)
                let milk = HLSLPrinter.referenceMilk(text, PresetFile.parse(text, name: name))
                let hash = data.reduce(0xCBF2_9CE4_8422_2325 as UInt64) { ($0 ^ UInt64($1)) &* 0x100_0000_01B3 }
                try Data(milk.utf8).write(to: out.appendingPathComponent(String(format: "%016lx.milk", UInt(hash))))
            }
        }
    }
}

extension HLSLPrinter {
    /// The .milk text for butterchurn, with the shaders that parse printed in full parentheses.
    static func referenceMilk(_ milk: String, _ preset: Preset) -> String {
        var lines = milk.components(separatedBy: .newlines)
        for (prefix, hlsl) in [("warp_", preset.warp), ("comp_", preset.comp)] {
            guard let text = parenthesized(hlsl) else { continue }
            lines.removeAll { $0.lowercased().hasPrefix(prefix) }
            lines += text.split(separator: "\n").enumerated().map { "\(prefix)\($0.offset + 1)=`\($0.element)" }
        }
        return lines.joined(separator: "\n")
    }
}
