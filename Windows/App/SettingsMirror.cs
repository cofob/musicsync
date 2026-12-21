using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MusicSync;

sealed partial class MainWindow
{
    sealed partial class SettingsWindow
    {
        void LibraryProgress()
        {
            var title = Paragraph("",false,15);
            title.FontWeight = FontWeights.SemiBold;
            var latest = Paragraph("");
            var detail = Paragraph("");
            var phase = Paragraph("");
            var bar = new ProgressBar { Height = 4,Maximum = 1,Foreground = AccentFill };
            var refresh = Button("Sync now",host.ToggleMirror);
            var rebuild = Command("Rebuild…",async () =>
            {
                if (!await Confirm("Rebuild local library?",
                    "Download a fresh index and replace local song and playlist listings, even if the server is empty. Your downloads, history, server and iPod stay untouched.",
                    "Rebuild")) return;
                _ = host.Refresh(true);
            });
            var caption = Layout(false,(title,true),(refresh,false),(rebuild,false));
            var stats = new StackPanel { Spacing = 6,Children = { caption,bar,phase,detail,latest } };
            void Update()
            {
                bool active = host.Syncing;
                var step = host.mirrorState;
                var stamp = host.lastMirror;
                title.Text = step.Phase;
                refresh.Content = active ? "Stop" : "Sync now";
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(refresh,active ? "Stop library sync" : "Sync now");
                rebuild.IsEnabled = !active;
                bar.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                bar.IsIndeterminate = active && step.Total <= 0;
                bar.Maximum = Math.Max(1,step.Total);
                bar.Value = Math.Min(bar.Maximum,step.Count);
                string count = step.Total > 0 ? $"{step.Count:N0} of {step.Total:N0}" : step.Count > 0 ? $"{step.Count:N0}" : "";
                phase.Text = host.mirrorIssue ?? string.Join(" · ",new[] { count,
                    step.Warnings > 0 ? $"{step.Warnings:N0} skipped" : "" }.Where(s => s != ""));
                phase.Visibility = phase.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                detail.Text = stamp == null ? SongCount(host.songs.Count) :
                    $"{SongCount(stamp.Tracks)}  ·  {stamp.Albums:N0} albums  ·  {stamp.Artists:N0} artists  ·  {stamp.Playlists:N0} playlists";
                string time = stamp?.Completed.LocalDateTime.ToString("g") ?? "Never";
                latest.Text = $"Last sync  ·  {time}      Local database  ·  {Size(host.mirrorBytes)}";
            }
            update += Update;
            Update();
            var interval = Options("Check for changes",["Every 15 minutes","Every 30 minutes","Every hour","Every 3 hours","Every 6 hours"],
                Array.IndexOf(UserPreferences.RefreshIntervals,Prefs.CheckMinutes),i =>
                {
                    Prefs.CheckMinutes = UserPreferences.RefreshIntervals[i];
                    host.MirrorSchedule();
                });
            Enable(interval,Prefs.BackgroundSync && !Demo.Public);
            var background = ToggleRow("Sync library in the background",Prefs.BackgroundSync && !Demo.Public,on =>
            {
                Prefs.BackgroundSync = on;
                Enable(interval,on);
                host.MirrorSchedule();
            },Demo.Public ? "The demo refreshes when opened." : "While MusicSync is open and the connection is unmetered.");
            Enable(background,!Demo.Public);
            Section("Music library",Inset(stats),background,interval,
                ToggleRow("Refresh when MusicSync opens",Prefs.RefreshOnLaunch,on => Prefs.RefreshOnLaunch = on,
                    "Use the last local copy while checking for changes."),
                ToggleRow("Download cover thumbnails",Prefs.SyncCovers,on => Prefs.SyncCovers = on,
                    "The artwork cache limit in Advanced applies."),
                ToggleRow("Download lyrics",Prefs.SyncLyrics,on => Prefs.SyncLyrics = on,
                    "During sync, request lyrics from your music server only."));
        }
    }
}
