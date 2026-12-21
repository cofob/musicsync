using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace MusicSync;

sealed partial class MainWindow
{
    async Task CheckDeviceBrowser(string tone)
    {
        if (!Smoke.Enabled || demo == null) throw new InvalidOperationException();
        await DeviceOverview();
        if (page != "iPod" || status.Text != "No device connected") throw new Exception("iPod empty state");
        await LibraryScreenshot("Device-Empty");
        string root = Directory.CreateDirectory(Path.Combine(Smoke.Folder,"Fixture")).FullName;
        var path = Device.Database(root);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path,Swift.Run("fixture",[]).Database!);
        const string guid = "000A27001234ABCD";
        var sample = songs.GroupBy(s => s.Album).SelectMany(a => a.Take(2)).ToArray();
        testDisk = new(root,"MusicSync","FAT32",80_000_000_000,61_200_000_000,true,false,guid,false);
        await new SyncReview(this,[testDisk],sample,"Late train").CheckPreview(sample.Length);
        var policy = new SyncPolicy(Workers:2);
        var plan = DevicePlan.Create(sample,songs,[],"m4a",policy,new(),testDisk.Free);
        var playlists = new Dictionary<string,string[]> { ["Late train"] = sample.Select(s => s.Key).ToArray() };
        await TransferDevice(testDisk,plan,guid,"m4a",playlists,policy,false,tone);
        await devicePane!.Scan();
        await LibraryScreenshot("Device");
        await ClickForTest(libraryShell,"iPod Albums");
        var cards = TestControls<GridView>(specialPage).Single();
        if (cards.Items.Count != 6) throw new Exception("iPod album grid");
        await LibraryScreenshot("Device-Albums");
        await ClickForTest(libraryShell,"iPod Playlists");
        if (cards.Items.Count != 1) throw new Exception("iPod playlist grid");
        devicePane.OpenTestPlaylist();
        await LibraryScreenshot("Device-Playlist");
        var rows = TestControls<ListView>(specialPage).Single();
        if (!rows.Items.OfType<DeviceSong>().Select(s => s.Key).SequenceEqual(sample.Select(s => s.Key)))
            throw new Exception("iPod playlist order");
        if (!devicePane.Back()) throw new Exception("iPod detail back button");
        await ClickForTest(libraryShell,"iPod Songs");
        await LibraryScreenshot("Device-Songs");
        search.Text = sample[0].Title;
        for (int i=0;i<20 && rows.Items.Count != 1;i++) await Task.Delay(40);
        if (rows.Items.Count != 1) throw new Exception($"iPod search · {rows.Items.Count} for {search.Text}");
        await ClickForTest(libraryShell,"Play iPod songs");
        for (int i=0;i<60 && (!Playing || art.Source is not BitmapImage { PixelWidth: >0 });i++) await Task.Delay(60);
        if (!Playing || queue.Count != 1 || queue[0] is not DeviceSong || art.Source is not BitmapImage { PixelWidth: >0 })
            throw new Exception("iPod local playback or cover unavailable · "+status.Text);
        await LibraryScreenshot("Device-Playback");
        Pause();
        player.Source = null;
        StopMixer();
        playback.Reset();
        await CheckSearch(true);
        await Browse("iPod");
        testDisk = null;
        await devicePane!.Scan();
        if (status.Text != "No device connected") throw new Exception("iPod removal");
        await Browse("Songs");
        if (devicePane != null || specialPage.Visibility != Visibility.Collapsed) throw new Exception("Device pane cleanup");
        Smoke.Log("iPod fixture · AAC transfer, device artwork, albums, playlist order, search, local playback, removal");
    }

    sealed partial class DevicePane
    {
        public void OpenTestPlaylist()
        {
            if (!Smoke.Enabled) throw new InvalidOperationException();
            Select(3,device!.Playlists[0]);
        }
    }
}
