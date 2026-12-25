import Preferences
import SwiftUI

extension View {
    /// The Mac window fits the page: its width, and its height or the height of its content.
    /// An iPad page fills the sheet.
    @ViewBuilder func settingsPageSize(width: CGFloat, height: CGFloat? = nil) -> some View {
        #if os(macOS)
        if let height { frame(width: width, height: height) } else { frame(width: width).fixedSize(horizontal: false, vertical: true) }
        #else
        self
        #endif
    }
}

#if os(iOS)
/// Closes the Settings sheet.
struct SettingsDoneButton: View {
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        Button("Done") { dismiss() }.buttonStyle(.borderedProminent).tint(Color.musicAccent).padding(16)
    }
}
#endif

/// A page of the Settings window, with its sidebar icon and the words the search finds it by.
enum SettingsPage: String, CaseIterable, Identifiable {
    case general, appearance, playback, visualizer, projector, server, library, downloads, sync, shortcuts, remote, sharing, advanced

    var id: Self { self }

    /// iPad has no iPod sync and no global shortcuts.
    var isAvailable: Bool {
        #if os(macOS)
        true
        #else
        self != .sync && self != .shortcuts && self != .projector
        #endif
    }

    var title: String {
        switch self {
        case .sync: "iPod Sync"
        default: rawValue.capitalized
        }
    }

    var symbol: String {
        switch self {
        case .general: "gearshape.fill"
        case .appearance: "paintpalette.fill"
        case .playback: "play.fill"
        case .visualizer: "waveform"
        case .projector: "videoprojector"
        case .server: "server.rack"
        case .library: "books.vertical.fill"
        case .downloads: "arrow.down.circle.fill"
        case .sync: "ipod"
        case .shortcuts: "keyboard.fill"
        case .remote: "iphone.radiowaves.left.and.right"
        case .sharing: "square.and.arrow.up.fill"
        case .advanced: "wrench.and.screwdriver.fill"
        }
    }

    /// Fixed like the System Settings icons; not the accent color.
    var color: Color {
        switch self {
        case .general, .advanced: .gray
        case .appearance: .indigo
        case .playback: Color(red: 0.98, green: 0.14, blue: 0.24)
        case .visualizer: .pink
        case .projector: .indigo
        case .server, .sharing: .blue
        case .library: .orange
        case .downloads: .green
        case .sync: .teal
        case .shortcuts: Color(white: 0.45)
        case .remote: .purple
        }
    }

    var keywords: [String] {
        switch self {
        case .general: ["menu bar", "song title", "notifications", "spotlight"]
        case .appearance: ["accent color", "theme", "album covers", "grid", "density", "size", "sidebar", "now playing", "background",
                           "start page", "song list", "columns", "rating", "plays", "format", "row height", "compact", "album color", "animated"]
        case .playback: ["crossfade", "sound check", "replaygain", "volume", "streaming quality", "bitrate", "speed", "gapless", "autoplay"]
        case .visualizer: ["milkdrop", "winamp", "aimp", "spectrum", "oscilloscope", "presets", ".milk", "import", "lyrics", "announce", "blend", "full screen",
                           "compatibility", "projectm", "butterchurn", "render profile", "performance", "original", "exact"]
        case .projector: ["android", "receiver", "wake", "script", "milkdrop", "visualizer", "render profile", "performance", "exact"]
        case .server: ["navidrome", "subsonic", "url", "address", "username", "password", "connection", "account"]
        case .library: ["background sync", "mirror", "lyrics", "covers", "home", "shelves", "top picks", "made for you", "recently played",
                        "because you listened", "most played", "discover", "scrobble", "play counts", "history", "stats", "recommendations", "lrclib"]
        case .downloads: ["offline", "storage", "cache", "smart downloads", "space"]
        case .sync: ["ipod", "preset", "format", "aac", "alac", "apple lossless", "flac", "opus", "rockbox", "bitrate", "ffmpeg", "workers",
                     "sound check", "eject", "whole albums", "playlists", "lyrics", "convert on the server", "free space", "capacity",
                     "auto sync", "connect", "play counts", "name", "guid", "firewire", "cover size"]
        case .shortcuts: ["keyboard", "global", "hot keys", "media keys"]
        case .remote: ["iphone", "ipad", "apple watch", "web", "pairing", "port"]
        case .sharing: ["share links", "expire", "public"]
        case .advanced: ["network", "timeout", "cover cache", "clear", "diagnostics", "logs", "export", "reset all settings"]
        }
    }

    func matches(_ query: String) -> Bool { SettingsSearch.matches(query, title: title, keywords: keywords) }
}

/// White symbol on a colored rounded square, as in System Settings.
struct SettingsIcon: View {
    let page: SettingsPage

    var body: some View {
        Image(systemName: page.symbol)
            .font(.system(size: 11, weight: .semibold))
            .foregroundStyle(.white)
            .frame(width: 20, height: 20)
            .background(page.color.gradient, in: RoundedRectangle(cornerRadius: 5, style: .continuous))
    }
}

/// One-sentence explanation under a settings section.
struct SettingsFooter: View {
    let text: String

    init(_ text: String) { self.text = text }

    var body: some View { Text(text).font(.caption).foregroundStyle(.secondary) }
}
