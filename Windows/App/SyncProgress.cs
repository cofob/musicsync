using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MusicSync;

sealed partial class MainWindow
{
    async Task TransferDevice(MusicDisk disk,DevicePlan plan,string guid,string format,Dictionary<string,string[]> playlists,
        SyncPolicy policy,bool sendPlays,string? fixtureAudio = null)
    {
        if (Smoke.Enabled && (testDisk != disk || fixtureAudio == null)) throw new InvalidOperationException();
        var account = server!;
        var db = library!;
        using var stop = new CancellationTokenSource();
        var name = Label("Starting…",16);
        var detail = Label("",13,true);
        var track = Label("");
        var progress = new ProgressBar { Maximum = 1 };
        var note = Label("Keep your device connected until the transfer has finished.",13,true);
        note.TextWrapping = TextWrapping.Wrap;
        var panel = new StackPanel { Width = 400, Spacing = 11, Children = { name,progress,detail,track,note } };
        var dialog = Dialog("Syncing "+disk.Label,panel,"");
        dialog.CloseButtonText = "Stop sync";
        bool done = false,finishing = false;
        void Halt()
        {
            if (finishing || stop.IsCancellationRequested) return;
            name.Text = "Stopping…";
            note.Text = "Removing unfinished transfers. Keep your device connected.";
            stop.Cancel();
        }
        void Closing(AppWindow _,AppWindowClosingEventArgs args)
        {
            if (!done)
            {
                args.Cancel = true;
                Halt();
            }
        }
        dialog.Closing += (_,args) =>
        {
            if (done) return;
            args.Cancel = true;
            Halt();
        };
        var visible = dialog.ShowAsync();
        AppWindow.Closing += Closing;
        async Task<string> Source(Song song)
        {
            if (Smoke.Enabled) return fixtureAudio!;
            return await db.Download(account,song,Offline,stop.Token,originalOnly:true);
        }
        async Task<byte[]> CoverFile(string id)
        {
            var uri = db.CoverUri(account,id,512);
            return uri.IsFile ? await File.ReadAllBytesAsync(uri.LocalPath,stop.Token) : await account.Cover(id,stop.Token);
        }
        async Task<string?> FetchWords(Song song)
        {
            try
            {
                var response = await Verses.Fetch(account,song);
                return response == null ? null : string.Join("\n",response.Line.Select(l => l.Value));
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or System.Text.Json.JsonException)
            { return null; }
        }
        void Update(SyncStatus state)
        {
            if (stop.IsCancellationRequested) return;
            finishing = state.Stage is "Writing iPod database" or "Writing playlists" or "Complete";
            track.Text = state.Title;
            name.Text = state.Stage;
            detail.Text = $"{state.Completed:N0} of {SongCount(state.Total)}   ·   {TrackColumns.Size(state.Bytes)}";
            progress.Value = state.Completed/(double)Math.Max(1,state.Total);
            status.Text = state.Stage+" · "+detail.Text;
            if (finishing) dialog.CloseButtonText = "Finishing…";
        }
        try
        {
            var count = await Device.Sync(disk.Root,guid,format,plan.Chosen,Source,_ => {},CoverFile,
                options:policy,lyrics:FetchWords,report:Update,cancel:stop.Token,playlists:playlists);
            progress.Value = 1;
            var summary = "Added "+SongCount(count);
            if (format == "m4a" && sendPlays && !account.PublicDemo && !Smoke.Enabled)
            {
                name.Text = "Sending play counts…";
                try
                {
                    int sent = await Device.Scrobble(disk.Root,guid,songs,db,account);
                    summary += $"  ·  {sent:N0} plays sent";
                }
                catch (Exception ex) { summary += "\nCouldn’t send all play counts. "+ex.Message; }
            }
            dialog.Title = "Sync complete";
            note.Text = summary;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            dialog.Title = "Sync stopped";
            note.Text = "Cancelled the transfer. No new music was added.";
        }
        catch (Exception ex)
        {
            dialog.Title = "Sync failed";
            note.Text = ex.Message;
        }
        finally
        {
            done = true;
            AppWindow.Closing -= Closing;
            name.Visibility = track.Visibility = Visibility.Collapsed;
            dialog.CloseButtonText = "Done";
            status.Text = note.Text;
        }
        if (Smoke.Enabled)
        {
            panel.Background = Palette.Group;
            await Task.Delay(180);
            await CaptureForTest(panel,"Device-SyncComplete");
            dialog.Hide();
            if ((string)dialog.Title != "Sync complete") throw new Exception(note.Text);
        }
        await visible;
    }
}
