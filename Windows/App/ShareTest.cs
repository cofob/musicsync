using Windows.ApplicationModel.DataTransfer;

namespace MusicSync;

sealed partial class MainWindow
{
    async Task CheckSharing()
    {
        if (!Smoke.Enabled || demo == null || server == null || !Uri.TryCreate("http://"+server.HostName,UriKind.Absolute,out var host) || !host.IsLoopback)
            throw new InvalidOperationException();
        var fixture = server!;
        var chosen = songs.Take(3).ToArray();
        var share = ShareMusic(chosen);
        await Task.Delay(320);
        await PressDialog("Create link");
        await PressDialog("Close");
        await share;
        var link = (await ShareLink.Read(fixture)).Single();
        if (link.Count != 3 || link.Expires == null || link.Expires < DateTimeOffset.UtcNow.AddDays(6) || !new Uri(link.Url).IsLoopback)
            throw new Exception("Share creation");
        using var client = new HttpClient();
        var page = await client.GetStringAsync(link.Url);
        if (!page.Contains(chosen[1].Title)) throw new Exception("Local share missing entry");
        OpenPreferences(SettingsPage.Sharing);
        await Task.Delay(440);
        await CaptureForTest((Microsoft.UI.Xaml.FrameworkElement)preferences!.Content,"Settings-Links");
        preferences.Close();
        await link.Revoke(fixture);
        using var gone = await client.GetAsync(link.Url);
        if ((await ShareLink.Read(fixture)).Length != 0 || gone.StatusCode != System.Net.HttpStatusCode.NotFound)
            throw new Exception("Revocation");
        var folder = Directory.CreateDirectory(Path.Combine(Smoke.Folder,"Export")).FullName;
        var original = SongFiles.FileName(chosen[0],ExportFormat.Original);
        File.WriteAllText(Path.Combine(folder,original),"existing");
        if (SongFiles.FileName(new("1","CON",Suffix:"exe"),ExportFormat.Original) != "_CON.audio" ||
            SongFiles.FileName(new("1","../track?",Suffix:"mp3"),ExportFormat.Original).Contains('/')) throw new Exception("Export file name");
        var files = await ExportTracks(chosen,library!,fixture,folder,ExportFormat.Original);
        if (File.ReadAllText(Path.Combine(folder,original)) != "existing" || !files[0].EndsWith(" 2.wav") || files.Length != 3 ||
            files.Any(file => new FileInfo(file).Length < 1000)) throw new Exception("Batch export collision or missing audio");
        if (File.Exists(Path.Combine(AppContext.BaseDirectory,"ffmpeg.exe")))
        {
            foreach (var format in new[] { ExportFormat.AAC,ExportFormat.MP3,ExportFormat.FLAC,ExportFormat.Opus })
            {
                var converted = await SongFiles.Save([chosen[0]],library!,fixture,folder,format,null,CancellationToken.None);
                if (new FileInfo(converted[0]).Length < 8000) throw new Exception("Export "+format);
            }
        }
        Smoke.Log("Loopback share, expiry, visits, revocation and collision-safe batch export");
        _ = ShareSheet;
        var data = await WindowsShare.Files("Tracks",files);
        var links = WindowsShare.Link("Song",ItemLink("song","a/b +"));
        if ((await data.GetView().GetStorageItemsAsync()).Count != 3 ||
            !(await links.GetView().GetTextAsync()).Contains("a%2Fb%20%2B")) throw new Exception("Windows share payload");
        Smoke.Log("Window-bound share manager, file package and MusicSync link without opening the share sheet");
    }
}
