using System.Text.Json;

namespace MusicSync;

public enum ServiceRule { Ask,Allow,Deny }

// Property names are compatible with preferences.json from the first Windows build.
public sealed class UserPreferences
{
    public string[] Shelves { get; set; } = [];
    public string[] ShelfOrder { get; set; } = [];
    public int Sort { get; set; }
    public bool AutoPlay { get; set; }
    public Dictionary<string,KeyChord> Bindings { get; set; } = Shortcuts.Defaults();
    public bool GlobalKeys { get; set; }
    public int CoverSize { get; set; } = 1;
    public bool CompactRows { get; set; }
    public string[] SongColumns { get; set; } = [..TrackColumns.Defaults];
    public string SongSort { get; set; } = "title";
    public bool Descending { get; set; }
    // The old Windows profile stored just the plain/cover distinction.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PlainBackground { get; set; }
    public int PlayerBackground { get; set; }
    public static readonly string[] Backgrounds = [
        "Animated cover colors","Static cover colors","Plain","Blurred visualizer","Music video"];
    public string StartPage { get; set; } = "Home";
    public string LastPage { get; set; } = "Home";
    public string[] HiddenRows { get; set; } = [];
    public int Metered { get; set; }
    public int Bitrate { get; set; } = 128;
    public int Timeout { get; set; } = 100;
    public bool ShowTray { get; set; } = true;
    public bool TrayTitle { get; set; } = true;
    public bool NotifyTrack { get; set; }
    public bool PinMini { get; set; } = true;
    public bool MiniVisualizer { get; set; }
    public bool AutoHideMini { get; set; } = true;
    public bool Scrobble { get; set; } = true;
    public bool ServerStats { get; set; }
    public int Theme { get; set; }
    public static readonly string[] Themes = ["Use Windows setting","Light","Dark"];
    public int Accent { get; set; }
    public int StreamFormat { get; set; }
    public int StreamBitrate { get; set; } = 256;
    public int OfflineFormat { get; set; }
    public int OfflineBitrate { get; set; } = 256;
    public int OfflineLimitGB { get; set; }
    public int SyncFormat { get; set; }
    public SyncPolicy DevicePolicy { get; set; } = new(KeepFree:500_000_000);
    public bool SyncPlays { get; set; } = true;
    public int VisualMode { get; set; } = 2;
    public bool AnnounceSongs { get; set; } = true;
    public bool VisualLyrics { get; set; } = true;
    /// Break long MilkDrop titles into lines. MilkDrop itself cuts them.
    public bool WrapTitles { get; set; }
    public TitleFont LyricFont { get; set; } = TitleFont.Standard;
    public TitleFont AnnouncementFont { get; set; } = TitleFont.Standard;
    public TitleFont Font(bool lyric) => lyric ? LyricFont : AnnouncementFont;
    public bool KeepVisualControls { get; set; }
    public bool VisualMetrics { get; set; }
    public int FavoritesView { get; set; }
    public int StatsPeriod { get; set; }
    public bool VisualShuffle { get; set; } = true;
    public HashSet<string> FavoritePresets { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool RotateFavorites { get; set; }

    public string[] PresetRotation(string[] eligible)
    {
        if (!RotateFavorites || FavoritePresets.Count == 0) return eligible;
        var favorites = eligible.Where(path => FavoritePresets.Contains(Path.GetFileNameWithoutExtension(path))).ToArray();
        return favorites.Length > 0 ? favorites : eligible;
    }

    public bool VisualBuiltIn { get; set; } = true;
    public int VisualSeconds { get; set; } = 20;
    public bool VisualParts { get; set; }
    public bool VisualMood { get; set; }
    public bool FilterFlashing { get; set; }
    public bool ShowBrokenPresets { get; set; }
    public int MilkDropCompat { get; set; }
    public static readonly string[] CompatModes = ["MilkDrop Original","projectM","Butterchurn"];
    [System.Text.Json.Serialization.JsonIgnore]
    public int VisualChange => VisualParts ? VisualMood ? 3 : 2 : VisualSeconds == 0 ? 0 : 1;
    public static readonly string[] VisualChanges = ["Manually","On a timer","With song parts","Match the mood"];
    public bool BlendPresets { get; set; } = true;
    public double BlendSeconds { get; set; } = 2.7;
    public int VisualFrameRate { get; set; }
    // Steps of a MilkDrop effect per second, on every screen. More steps make it stronger.
    public int VisualEffectRate { get; set; } = 60;
    public int VisualScale { get; set; } = 100;
    public bool ReduceFlashing { get; set; } = true;
    public bool VisualPeaks { get; set; } = true;
    public bool VisualSegments { get; set; } = true;
    public double VisualFalloff { get; set; } = 1.6;
    public int RemotePort { get; set; } = 49807;
    public bool ArtistsAsGrid { get; set; }
    public int DownloadsView { get; set; }
    public bool RefreshOnLaunch { get; set; }
    public bool BackgroundSync { get; set; } = true;
    public bool SyncCovers { get; set; }
    public bool SyncLyrics { get; set; }
    public int CheckMinutes { get; set; } = 30;
    public int CoverCacheMB { get; set; } = 500;
    public static readonly int[] RefreshIntervals = [15,30,60,180,360];
    public static readonly int[] CoverLimits = [100,250,500,1000,2000,5000,0];
    public bool UseLyricsService { get; set; }
    public ServiceRule LyricAccess { get; set; }
    public ServiceRule RadioAccess { get; set; }
    public ServiceRule PresetAccess { get; set; }
    public bool EnableShortcuts { get; set; } = true;

    public static readonly int[] Bitrates = [64,96,128,192,256,320];
    public static readonly int[] Timeouts = [10,20,30,60,100];
    public static readonly int[] Limits = [0,1,2,5,10,20,50,100];
    public static readonly int[] VisualFrameRates = [0,30,60,90,120,144,165,240];
    public static readonly int[] VisualEffectRates = [30,60,120];
    public static readonly int[] VisualScales = [50,67,75,85,100];
    public static readonly double[] VisualBlendTimes = [.5,1,1.5,2,2.5,2.7,3,3.5,4,4.5,5,5.5,6,6.5,7,7.5,8,8.5,9,9.5,10];
    public static readonly int[] PresetIntervals = [0,10,15,20,30,45,60,90,120,180];
    public static readonly string[] Startup = ["Home","Albums","Songs","Last opened page"];

    public static UserPreferences Read(string path)
    {
        if (!File.Exists(path)) return new();
        var prefs = JsonSerializer.Deserialize<UserPreferences>(File.ReadAllText(path)) ?? new();
        var keys = prefs.Bindings ?? Shortcuts.Defaults();
        prefs.Bindings = [];
        foreach (var (name,chord) in keys)
            if (chord.Valid && Shortcuts.Titles.ContainsKey(name)) Shortcuts.Assign(prefs.Bindings,name,chord);
        prefs.HiddenRows ??= [];
        prefs.LyricFont = TitleFont.Normalize(prefs.LyricFont);
        prefs.AnnouncementFont = TitleFont.Normalize(prefs.AnnouncementFont);
        prefs.Shelves ??= [];
        prefs.ShelfOrder ??= [];
        prefs.FavoritePresets = new(prefs.FavoritePresets ?? [],StringComparer.OrdinalIgnoreCase);
        if (prefs.FavoritePresets.Count == 0) prefs.RotateFavorites = false;
        prefs.SongColumns = TrackColumns.Normalize(prefs.SongColumns);
        if (!prefs.SongColumns.Contains(prefs.SongSort)) prefs.SongSort = "title";
        prefs.Sort = Math.Clamp(prefs.Sort,0,3);
        if ((uint)prefs.Theme >= Themes.Length) prefs.Theme = 0;
        prefs.CoverSize = Math.Clamp(prefs.CoverSize,0,2);
        prefs.Metered = Math.Clamp(prefs.Metered,0,3);
        prefs.StreamFormat = Math.Clamp(prefs.StreamFormat,0,2);
        prefs.OfflineFormat = Math.Clamp(prefs.OfflineFormat,0,2);
        prefs.SyncFormat = Math.Clamp(prefs.SyncFormat,0,3);
        prefs.DevicePolicy = (prefs.DevicePolicy ?? new(KeepFree:500_000_000)).Normalize();
        if (!Startup.Contains(prefs.StartPage)) prefs.StartPage = "Home";
        if (!Bitrates.Contains(prefs.Bitrate)) prefs.Bitrate = 128;
        if (!Bitrates.Contains(prefs.StreamBitrate)) prefs.StreamBitrate = 256;
        if (!Bitrates.Contains(prefs.OfflineBitrate)) prefs.OfflineBitrate = 256;
        if (!Enum.IsDefined(prefs.LyricAccess)) prefs.LyricAccess = ServiceRule.Ask;
        if (!Enum.IsDefined(prefs.RadioAccess)) prefs.RadioAccess = ServiceRule.Ask;
        if (!Enum.IsDefined(prefs.PresetAccess)) prefs.PresetAccess = ServiceRule.Ask;
        if (prefs.UseLyricsService && prefs.LyricAccess == ServiceRule.Ask) prefs.LyricAccess = ServiceRule.Allow;
        if (prefs.LyricAccess == ServiceRule.Deny) prefs.UseLyricsService = false;
        if (!RefreshIntervals.Contains(prefs.CheckMinutes)) prefs.CheckMinutes = 30;
        if (!CoverLimits.Contains(prefs.CoverCacheMB)) prefs.CoverCacheMB = 500;
        if (!Timeouts.Contains(prefs.Timeout)) prefs.Timeout = 100;
        if (!Limits.Contains(prefs.OfflineLimitGB)) prefs.OfflineLimitGB = 0;
        if (!PresetIntervals.Contains(prefs.VisualSeconds)) prefs.VisualSeconds = 30;
        if (prefs.VisualParts && prefs.VisualSeconds == 0) prefs.VisualSeconds = 20;
        if (!prefs.VisualParts) prefs.VisualMood = false;
        if (prefs.PlainBackground) prefs.PlayerBackground = 2;
        prefs.PlainBackground = false;
        if ((uint)prefs.PlayerBackground >= Backgrounds.Length) prefs.PlayerBackground = 0;
        prefs.DownloadsView = Math.Clamp(prefs.DownloadsView,0,2);
        prefs.FavoritesView = Math.Clamp(prefs.FavoritesView,0,2);
        prefs.StatsPeriod = Math.Clamp(prefs.StatsPeriod,0,2);
        prefs.VisualMode = Math.Clamp(prefs.VisualMode,0,2);
        if ((uint)prefs.MilkDropCompat >= CompatModes.Length) prefs.MilkDropCompat = 0;
        if (!VisualFrameRates.Contains(prefs.VisualFrameRate)) prefs.VisualFrameRate = 0;
        if (!VisualEffectRates.Contains(prefs.VisualEffectRate)) prefs.VisualEffectRate = 60;
        if (!VisualScales.Contains(prefs.VisualScale)) prefs.VisualScale = 100;
        if (!VisualBlendTimes.Contains(prefs.BlendSeconds)) prefs.BlendSeconds = 1.5;
        prefs.VisualFalloff = Math.Clamp(prefs.VisualFalloff,.1,8);
        if (prefs.RemotePort is < 1024 or > 65535) prefs.RemotePort = 49807;
        return prefs;
    }

    public static void Write<T>(string path,T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary,JsonSerializer.Serialize(value));
            File.Move(temporary,path,true);
        }
        finally { File.Delete(temporary); }
    }
}
