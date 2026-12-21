using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace MusicSync;

sealed partial class MainWindow
{
    async Task CheckDownloadsUI()
    {
        if (!Smoke.Enabled || demo == null) throw new InvalidOperationException();
        var active = transfers!;
        var target = songs[5];
        var key = AlbumId(target);
        await Browse("Albums");
        OpenGroup(key,false);
        await Task.Delay(150);
        await ClickForTest(libraryShell,"Download and pin "+target.Album);
        for (int i=0;i<80 && (active.HasWork || !active.Pinned("album:"+key));i++) await Task.Delay(80);
        if (!active.Pinned("album:"+key) || !File.Exists(SongFile(target))) throw new Exception("Album pin failed");
        var another = songs[14];
        try { await active.Fetch([another],null,new(null,0,1)); }
        catch (IOException) { }
        await Browse("Downloads");
        await LibraryScreenshot("Transfer");
        await ClickForTest(libraryShell,"Retry "+another.Title);
        for (int i=0;i<50 && active.HasWork;i++) await Task.Delay(80);
        if (!File.Exists(SongFile(another))) throw new Exception("UI download retry failed");
        OpenPreferences(SettingsPage.Downloads);
        var panel = preferences!;
        await Task.Delay(220);
        panel.ScrollTo(448);
        await Task.Delay(175);
        var toggle = TestControls<ToggleSwitch>(panel.Content).Single(c => AutomationProperties.GetName(c) == "Favorites");
        toggle.IsOn = true;
        DownloadRules();
        for (int i=0;i<100 && (plan != null || active.HasWork);i++) await Task.Delay(80);
        if (!active.Rules.Favorites.IsOn || active.HasWork || active.RuleCounts.GetValueOrDefault("favorites") < 1)
            throw new Exception("Favorites rule · "+downloadProblem+" "+active.Waiting);
        await Task.Delay(1050);
        await CaptureForTest((FrameworkElement)panel.Content,"Settings-OfflineRules");
        panel.Close();
        await Browse("Downloads");
        await Task.Delay(180);
        await LibraryScreenshot("Downloads");
        await ClickForTest(libraryShell,"Smart downloads");
        if (prefs.DownloadsView != 2 || view.Count != active.RuleCounts["favorites"]) throw new Exception("Smart download filter");
        await LibraryScreenshot("Smart");
        await ClickForTest(libraryShell,"Downloaded by you downloads");
        if (view.Count != 6 || !view.Any(s => s.Id == target.Id)) throw new Exception("Manual filter · "+view.Count);
        await ClickForTest(libraryShell,"All downloads");
        active.Configure(new());
        DownloadRules();
        for (int i=0;i<50 && plan != null;i++) await Task.Delay(80);
        if (active.Rows(songs).Length != 6) throw new Exception("User downloads changed with rules");
        Smoke.Log("Offline album pin, failed download retry, Settings switches, filter views and user ownership");
    }
}
