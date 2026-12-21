using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MusicSync;

sealed partial class MainWindow
{
    async Task CheckMirror()
    {
        if (!Smoke.Enabled || demo == null || library == null) throw new InvalidOperationException();
        await mirrorJob;
        if (Syncing || library.LastMirror() is not { Tracks:24,Albums:6,Playlists:2,Warnings:0 } ||
            library.Suggestions().Playlists.Length != 2) throw new Exception("Mirror counts · "+mirrorIssue);
        await Browse("Songs");
        search.Text = songs[1].Title;
        OpenPreferences(SettingsPage.Library);
        var panel = preferences!;
        await Task.Delay(250);
        await ClickForTest(panel.Content,"Sync now");
        await mirrorJob;
        if (list.Items.Count != 1 || search.Text != songs[1].Title || mirrorIssue != null) throw new Exception("Refresh lost current search");
        prefs.SyncLyrics = prefs.SyncCovers = true;
        await Refresh(true);
        await StopMirror();
        if (Syncing || mirrorState.Phase != "Stopped") throw new Exception("Library cancellation");
        await Refresh(true);
        await mirrorJob;
        prefs.SyncLyrics = prefs.SyncCovers = false;
        if (library.Measure() is not { ArtworkBytes:>0,LyricBytes:>0 } || library.SavedLyrics(songs[5].Id) is not { Synced:true } ||
            lastMirror?.Warnings != 0 || mirrorIssue != null)
            throw new Exception("Library artwork or lyrics · "+mirrorIssue+" · "+lastMirror?.Warnings);
        await Task.Delay(120);
        panel.Close();
        await Task.Delay(120);
        Smoke.Log("Library failure recovery, saved memberships, cancel, rebuild, lyrics, thumbnails and search persistence");
    }
}
