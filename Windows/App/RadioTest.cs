using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MusicSync;

sealed partial class MainWindow
{
    async Task CheckRadio()
    {
        if (!Smoke.Enabled || demo == null) throw new InvalidOperationException();
        await Browse("Internet radio");
        if (!manageRadio || stations.Length != 4) throw new Exception("Radio listing or roles");
        var first = stations[0];
        await new RadioStation("","Test station",first.Stream).Save(server!);
        var created = (await RadioStation.Read(server!)).Single(s => s.Name == "Test station");
        await (created with { Name = "Renamed" }).Save(server!);
        if (!(await RadioStation.Read(server!)).Any(s => s.Name == "Renamed")) throw new Exception("Radio editing");
        await created.Delete(server!);
        if ((await RadioStation.Read(server!)).Length != 4) throw new Exception("Radio removal");
        search.Text = "Tidal";
        await Task.Delay(150);
        if (status.Text != "1 station") throw new Exception("Station search");
        search.Text = "";
        await Task.Delay(150);
        await ClickForTest(specialPage,"Play "+first.Name);
        for (int i=0;i<60 && !Playing;i++) await Task.Delay(50);
        if (!Playing || station != first || NowTrack?.Title != first.Name || live.Visibility != Visibility.Visible ||
            progressBar.Visibility != Visibility.Collapsed || queue.Count != 0) throw new Exception("Direct radio playback · "+status.Text);
        await LibraryScreenshot("Radio");
        OpenNow();
        await Task.Delay(200);
        if (now?.Scrub.Visibility != Visibility.Collapsed) throw new Exception("Radio seek bar");
        HideNow();
        Pause();
        player.Source = null;
        ClearRadio();
        await Browse("Songs");
        Smoke.Log("Radio station search, create, update, deletion and live playback");
    }
}
