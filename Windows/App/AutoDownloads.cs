using System.Net.NetworkInformation;
using Forms = System.Windows.Forms;

namespace MusicSync;

sealed partial class MainWindow
{
    CancellationTokenSource? plan;
    DateTimeOffset checkAfter;
    long checkedPlay;
    string? downloadProblem;

    void StopDownloads()
    {
        plan?.Cancel();
        plan = null;
        transfers?.Cancel();
        downloadProblem = null;
        checkedPlay = 0;
    }

    void Conditions(Transfers active)
    {
        bool streaming = Playing && (station != null || NowTrack is { } song && !File.Exists(SongFile(song)));
        bool powered = Forms.SystemInformation.PowerStatus.PowerLineStatus != Forms.PowerLineStatus.Offline;
        var wait = active.Rules.Wait(NetworkInterface.GetIsNetworkAvailable(),IsMetered(),powered,streaming);
        active.SetWait(wait);
    }

    void DownloadTick()
    {
        if (closed || transfers is not { } active) return;
        if (active.HasWork || plan != null) Conditions(active);
        if (page == "Downloads")
        {
            if (downloadRevision != active.Revision) _ = ReloadDownloads();
            else if (active.HasWork) UpdateTransfers(active);
        }
        if (plan == null && active.HasRules && checkAfter <= DateTimeOffset.Now)
        {
            checkAfter = DateTimeOffset.Now.AddMinutes(30);
            try
            {
                if (File.GetLastWriteTimeUtc(Path.Combine(library!.Folder,"plays.jsonl")).Ticks != checkedPlay) DownloadRules();
            }
            catch (IOException) { }
        }
    }

    void DownloadRules(int delay = 0)
    {
        plan?.Cancel();
        if (transfers is not { } active || library is not { } db || songs.Count == 0) return;
        if (!active.HasRules && !File.Exists(Path.Combine(db.Folder,"rules.json"))) return;
        var source = plan = new CancellationTokenSource();
        _ = CheckDownloads(active,db,source,delay);
    }

    async Task CheckDownloads(Transfers active,Library db,CancellationTokenSource source,int delay)
    {
        var cancel = source.Token;
        try
        {
            if (delay > 0) await Task.Delay(delay,cancel);
            downloadProblem = null;
            var snapshot = songs.ToArray();
            var settings = active.Rules;
            var options = Offline;
            var account = server!;
            var selected = new Dictionary<string,Song[]>();
            Conditions(active);
            if (settings.Playlists.IsOn)
            {
                foreach (var id in settings.PlaylistIDs)
                {
                    cancel.ThrowIfCancellationRequested();
                    var playlist = playlists.FirstOrDefault(p => p.Id == id);
                    Song[]? entries = null;
                    if (playlist != null && active.Waiting == null)
                    {
                        try
                        {
                            entries = await playlist.Tracks(account);
                            cancel.ThrowIfCancellationRequested();
                            await Task.Run(() => db.SaveTracks(id,entries),cancel);
                        }
                        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException)
                        { Smoke.Trace("Playlist for offline playback · "+ex.Message); }
                    }
                    entries ??= await Task.Run(() => db.SavedTracks(id),cancel);
                    if (entries == null) throw new InvalidOperationException("Waiting for playlist data. Open the selected playlist while online.");
                    selected.Add(id,entries);
                }
            }
            var starred = new HashSet<string>(collections.Albums);
            var protectedId = NowTrack?.Id;
            var serverStats = prefs.ServerStats;
            var stamp = File.GetLastWriteTimeUtc(Path.Combine(db.Folder,"plays.jsonl")).Ticks;
            await Task.Run(() =>
            {
                var history = serverStats ? [] : db.History().ToArray();
                active.Refresh(snapshot,history,starred,selected,options,protectedId,cancel);
            },cancel);
            cancel.ThrowIfCancellationRequested();
            checkedPlay = stamp;
            checkAfter = DateTimeOffset.Now.AddMinutes(30);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (source == plan && !closed)
            {
                downloadProblem = ex.Message;
                status.Text = "Smart downloads · "+ex.Message;
                checkAfter = DateTimeOffset.Now.AddMinutes(5);
            }
        }
        finally
        {
            if (plan == source) plan = null;
            source.Dispose();
        }
    }
}
