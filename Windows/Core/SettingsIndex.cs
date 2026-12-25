namespace MusicSync;

public enum SettingsPage
{
    General, Appearance, Playback, Visualizer, Projector, Server, Library, Downloads,
    Sync, Shortcuts, Remote, Sharing, Advanced
}

public sealed record SettingsEntry(SettingsPage Page,string Title,string Keywords)
{
    public bool Matches(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        string search = Title + " " + Keywords;
        return query.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
            .All(word => search.Contains(word,StringComparison.OrdinalIgnoreCase));
    }
}

// Kept independent of WinUI so the sidebar and keyboard search share the same order.
public static class SettingsIndex
{
    public static readonly SettingsEntry[] Entries = [
        new(SettingsPage.General, "General", "tray notification area song title icon mini player minimize startup guide help"),
        new(SettingsPage.Appearance, "Appearance", "accent color theme light dark album covers grid density size sidebar now playing background static animated blurred music video start launch page song list rows compact columns"),
        new(SettingsPage.Playback, "Playback", "player audio output volume sound device equalizer eq bands crossfade transitions automix sound check replaygain gain gapless autoplay sleep timer streaming quality network bitrate bit rate speed queue metered resume continue save handoff automatic"),
        new(SettingsPage.Visualizer, "Visualizer", "milkdrop directx direct3d standalone microphone system audio input fullscreen spectrum oscilloscope presets .milk rotation shuffle import packs compile ahead shaders previews playback lyrics wrap long titles lines text font typeface size bold italic announce mood song parts changes interval analysis quality scale resolution graphics effect rate steps speed strength fps frames refresh rate metrics show frame pin controls visible hide blend limit flashing brightness monitor performance segmented peaks compatibility projectm butterchurn broken damaged"),
        new(SettingsPage.Projector, "Projector", "android remote screen receiver several multiple second projectors same picture separate pairing mdns zeroconf discovery pin code output script wake display quality resolution automatic auto priority rendering location render profile performance exact compute stream video bitrate mbit load network traffic cpu processor gpu usage temperature latency tcp port 8687 visualizer"),
        new(SettingsPage.Server, "Server", "account navidrome subsonic opensubsonic url address username password connection test credentials login sign in demo"),
        new(SettingsPage.Library, "Library", "refresh sync background progress interval reset rebuild thumbnails covers home shelves top picks made for you recent most played because you listened discover lyrics lrclib history scrobbling plays listening stats recommendations"),
        new(SettingsPage.Downloads, "Downloads", "offline cache storage quality smart download space limits"),
        new(SettingsPage.Sync, "iPod Sync", "device rockbox aac flac opus ipod firewire guid capacity format sync ffmpeg converter bitrate sound check gapless lyrics workers albums free space scrobble play counts"),
        new(SettingsPage.Shortcuts, "Shortcuts", "keyboard media keys hotkeys global hot keys commands"),
        new(SettingsPage.Remote, "Remote", "browser web control pairing address code disconnect port 49807"),
        new(SettingsPage.Sharing, "Sharing", "share links public copy delete expire"),
        new(SettingsPage.Advanced, "Advanced", "request network timeout cover limit cache artwork clear export diagnostics storage settings reset external services permissions access ask allow deny radio downloads preset archive lyrics lrclib")
    ];

    public static IEnumerable<SettingsEntry> Search(string? query,bool sharing) =>
        Entries.Where(entry => (sharing || entry.Page != SettingsPage.Sharing) && entry.Matches(query));
}
