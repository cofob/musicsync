// Compare the raw RGBA frames saved by the native renderer suites.
// Usage: swift Renderer/Tests/CompareFrames.swift <reference> <candidate>
import Foundation

guard CommandLine.arguments.count == 3 else {
    print("Provide two folders containing the frames recorded by Scenes.hpp")
    exit(2)
}
func load(_ directory: String, _ scene: String) throws -> [UInt8] {
    let path = URL(fileURLWithPath: directory).appendingPathComponent(scene + ".rgba")
    let data = try Data(contentsOf: path)
    guard data.count == 320 * 180 * 4 else {
        print("Unexpected frame dimensions in \(path.path)")
        exit(2)
    }
    return Array(data)
}

let reference = CommandLine.arguments[1], candidate = CommandLine.arguments[2]
print("scene\tmean absolute RGB error\tmax error\tbias\tchannels over 4")
for scene in ["scope", "spectrum", "title", "probe", "spirals-blend", "spirals", "crystal-blend", "crystal"] {
    let left = try load(reference, scene), right = try load(candidate, scene)
    var maximum = 0, absolute = 0, bias = 0, aboveFour = 0
    // Comparison excludes alpha. A pbuffer may omit its alpha channel.
    for i in left.indices where i % 4 != 3 {
        let delta = Int(left[i]) - Int(right[i])
        bias += delta
        absolute += abs(delta)
        maximum = max(maximum, abs(delta))
        if abs(delta) > 4 { aboveFour += 1 }
    }
    let count = Double(left.count / 4 * 3)
    print(scene + String(format: "\t%.4f\t%d\t%+.4f\t%.2f%%",
                         Double(absolute) / count, maximum, Double(bias) / count, Double(aboveFour) * 100 / count))
}
