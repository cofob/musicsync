#if os(macOS)
import AppKit
import Support
import SwiftUI

enum ProjectorEvent: String, CaseIterable {
    case start = "playback_started", resume = "playback_resumed", pause = "playback_paused", stop = "playback_stopped"
    var key: String { "projectorHook." + rawValue }
    var title: String { rawValue.replacingOccurrences(of: "_", with: " ").capitalized }
}

@Observable @MainActor final class ProjectorHooks {
    private(set) var result = ""
    var paths = Dictionary(uniqueKeysWithValues: ProjectorEvent.allCases.map { ($0, UserDefaults.app.string(forKey: $0.key) ?? "") })
    @ObservationIgnored private var running: [String: Process] = [:]

    func set(_ event: ProjectorEvent, path: String) {
        paths[event] = path
        UserDefaults.app.set(path, forKey: event.key)
    }

    func choose(_ event: ProjectorEvent) {
        let picker = NSOpenPanel()
        picker.canChooseDirectories = false
        picker.allowsMultipleSelection = false
        guard picker.runModal() == .OK, let url = picker.url else { return }
        guard FileManager.default.isExecutableFile(atPath: url.path) else {
            result = "Select an executable file. Scripts need a shebang and execute permission."
            return
        }
        set(event, path: url.path)
        if event == .start, paths[.resume] == "" { set(.resume, path: url.path) }
    }

    func run(_ event: ProjectorEvent, device: String) {
        guard let path = paths[event], !path.isEmpty, running[path] == nil else { return }
        let process = Process(), pipe = Pipe()
        process.executableURL = URL(fileURLWithPath: path)
        var env = ProcessInfo.processInfo.environment
        env["MUSICSYNC_EVENT"] = event.rawValue
        env["MUSICSYNC_RECEIVER_HOST"] = UserDefaults.app.string(forKey: "displayHost") ?? ""
        env["MUSICSYNC_RECEIVER_NAME"] = device
        process.environment = env
        process.standardInput = FileHandle.nullDevice
        process.standardOutput = pipe
        process.standardError = pipe
        do { try process.run() } catch { result = error.localizedDescription; return }
        running[path] = process
        result = "Running \(event.title)…"
        let timeout = UserDefaults.app.object(forKey: "projectorTimeout") as? Int ?? 30
        let reader = Task.detached(priority: .utility) {
            var tail = Data()
            while let data = try? pipe.fileHandleForReading.read(upToCount: 4096), !data.isEmpty {
                tail.append(data)
                tail = Data(tail.suffix(2048))
            }
            return String(decoding: tail, as: UTF8.self)
        }
        Task {
            let start = ContinuousClock.now
            var timedOut = false
            while process.isRunning {
                try? await Task.sleep(for: .milliseconds(100))
                if start.duration(to: .now) > .seconds(timeout), process.isRunning {
                    if timedOut { kill(process.processIdentifier, SIGKILL) } else { process.terminate(); timedOut = true }
                }
            }
            running[path] = nil
            let message = timedOut ? "Timed out" : "Exit \(process.terminationStatus)"
            result = "\(event.title) • \(message) \(await reader.value)"
        }
    }
}
#endif
