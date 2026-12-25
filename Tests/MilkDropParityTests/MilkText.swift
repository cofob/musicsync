import Foundation
@testable import MilkDropKit
import Testing

func bundledPresets() throws -> [(name: String, text: String)] {
    try FileManager.default.contentsOfDirectory(at: #require(MilkDropResources.presets), includingPropertiesForKeys: nil)
        .filter { $0.pathExtension == "milk" }
        .sorted { $0.lastPathComponent < $1.lastPathComponent }
        .map { ($0.lastPathComponent, String(decoding: try Data(contentsOf: $0), as: UTF8.self)) }
}
