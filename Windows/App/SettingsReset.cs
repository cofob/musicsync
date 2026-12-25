using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MusicSync;

sealed partial class MainWindow
{
    sealed partial class SettingsWindow
    {
        void ServicePermissions()
        {
            Grid Rule(string name,ServiceRule selected,Action<ServiceRule> change,string note) =>
                Options(name,["Ask","Allow","Deny"],(int)selected,i => change((ServiceRule)i),note,125);

            Section("External services",
                Rule("LRCLIB lyrics",Prefs.LyricAccess,setting =>
                {
                    Prefs.LyricAccess = setting;
                    if (setting != ServiceRule.Allow) Prefs.UseLyricsService = false;
                },"lrclib.net receives song details. Enable automatic searches in Library."),
                Rule("Internet radio",Prefs.RadioAccess,setting =>
                {
                    Prefs.RadioAccess = setting;
                    host.allowedRadioHosts.Clear();
                    if (setting == ServiceRule.Deny && host.station?.Url is { } url &&
                        !string.Equals(url.IdnHost,host.server?.HostName,StringComparison.OrdinalIgnoreCase))
                    {
                        host.player.Pause();
                        host.player.Source = null;
                        host.ClearRadio();
                        host.UpdateTimeline();
                    }
                },"Connect to station hosts outside your music server."),
                Rule("MilkDrop preset packs",Prefs.PresetAccess,setting => Prefs.PresetAccess = setting,
                    "Download selected preset categories from codeload.github.com."));
        }

        public async Task ConfirmReset()
        {
            if (!await Confirm("Reset MusicSync settings?",
                "Restore the default appearance, audio, shortcuts, library sync, permissions and visualizer settings. Keep your server, paired devices, downloads, offline rules, iPod settings and saved presets. Audio output changes on the next track.",
                "Reset")) return;
            if (disposed || host.closed) return;
            host.RestoreDefaults();
            Switch(SettingsPage.Advanced);
            Message("Settings restored.",InfoBarSeverity.Success);
        }
    }

    void RestoreDefaults()
    {
        var policy = prefs.DevicePolicy;
        int format = prefs.SyncFormat;
        bool plays = prefs.SyncPlays;
        prefs = new UserPreferences
        {
            Shelves = [..shelfNames], ShelfOrder = [..shelfNames],
            DevicePolicy = policy,SyncFormat = format,SyncPlays = plays
        };
        allowedRadioHosts.Clear();
        hiddenRows.Clear();
        SetKeys(false);
        SetTheme(prefs.Theme);
        sortBy.SelectedIndex = prefs.Sort;
        ApplyRows();
        ApplyTileSize();
        ApplyTemplates();
        SetMiniPin(prefs.PinMini);
        tray.Visible = prefs.ShowTray && !Smoke.Enabled;
        UpdateTray();
        if (server != null) server.RequestSeconds = prefs.Timeout;
        if (library != null) library.ArtworkLimit = prefs.CoverCacheMB*1_000_000L;
        MirrorSchedule();
        mixMode = 0;
        streamMixer = eqOn = albumGain = false;
        normalize = preventClipping = true;
        endpoint = null;
        eqPreamp = normalizePreamp = 0;
        crossfade = 6;
        Array.Clear(levels);
        SetPlaybackSpeed(1);
        ApplyEqualizer();
        SaveAudio();
        if (autoPlay) SetAutoPlay(false);
        UpdateMediaKeys();
        presetFiles = null;
        ApplyCompat();
        if (page == "Home") ShowHome();
        else if (library != null && page is "Songs" or "Albums" or "Artists" or "Favorites") Run(() => Browse(page));
        SavePreferences();
    }
}
