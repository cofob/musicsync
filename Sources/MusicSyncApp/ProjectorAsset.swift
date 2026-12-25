#if os(macOS)
import CryptoKit
import Foundation
import ImageIO
import MilkDropKit
import UniformTypeIdentifiers

/// The receiver requests an asset only by its advertised digest. No network-controlled
/// file paths reach the filesystem. Cap both compressed transfer and decoded texture size.
struct ProjectorAsset: Sendable {
    let digest: String
    let encoded: String
    let preset: Data

    nonisolated init?(_ entry: PresetLibrary.Entry, textures: URL) {
        guard let file = try? FileHandle(forReadingFrom: entry.url) else { return nil }
        defer { try? file.close() }
        guard let data = try? file.read(upToCount: 1048577), !data.isEmpty, data.count <= 1048576 else { return nil }
        var packet = Data()
        func append(_ bytes: Data) {
            var length = UInt32(bytes.count).bigEndian
            withUnsafeBytes(of: &length) { packet.append(contentsOf: $0) }
            packet.append(bytes)
        }
        append(data)
        let text = String(decoding: data, as: UTF8.self).lowercased()
        let files = (try? FileManager.default.contentsOfDirectory(at: textures, includingPropertiesForKeys: [.isRegularFileKey, .isSymbolicLinkKey])) ?? []
        var count = 0
        for url in files.sorted(by: { $0.lastPathComponent < $1.lastPathComponent }) {
            let name = url.deletingPathExtension().lastPathComponent.lowercased()
            guard count < 8, ["png","jpg","jpeg","bmp","tga","dds"].contains(url.pathExtension.lowercased()),
                  name.range(of: "^[a-z0-9_]{1,80}$", options: .regularExpression) != nil,
                  ["","fc_","fw_","pc_","pw_"].contains(where: { text.contains("sampler_" + $0 + name) }),
                  let attributes = try? url.resourceValues(forKeys: [.isRegularFileKey,.isSymbolicLinkKey]),
                  attributes.isRegularFile == true, attributes.isSymbolicLink == false,
                  let image = Self.thumbnail(url), packet.count + image.count + 100 <= 2 * 1024 * 1024 else { continue }
            append(Data((name + ".png").utf8))
            append(image)
            count += 1
        }
        digest = SHA256.hash(data: packet).map { String(format: "%02x", $0) }.joined()
        encoded = packet.base64EncodedString()
        preset = data
    }

    nonisolated private static func thumbnail(_ url: URL) -> Data? {
        let options: [CFString: Any] = [kCGImageSourceCreateThumbnailFromImageAlways: true,
                                       kCGImageSourceThumbnailMaxPixelSize: 512]
        let bytes = NSMutableData()
        guard let source = CGImageSourceCreateWithURL(url as CFURL, nil),
              let image = CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary),
              let dest = CGImageDestinationCreateWithData(bytes, UTType.png.identifier as CFString, 1, nil) else { return nil }
        CGImageDestinationAddImage(dest, image, nil)
        return CGImageDestinationFinalize(dest) ? bytes as Data : nil
    }
}
#endif
