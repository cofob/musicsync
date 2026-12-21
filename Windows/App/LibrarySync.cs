using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace MusicSync;

sealed partial class MainWindow
{
    Task mirrorJob = Task.CompletedTask;
    CancellationTokenSource? stopMirror;
    MirrorStep mirrorState = new("Ready");
    MirrorStamp? lastMirror;
    DateTimeOffset checkLibrary;
    long mirrorBytes;
    string? mirrorIssue;
    Button mirrorButton = null!;
    TextBlock mirrorCaption = null!;
    ProgressRing mirrorSpinner = null!;
    bool Syncing => stopMirror != null;

    void InitializeMirror(Library db)
    {
        db.ArtworkLimit = prefs.CoverCacheMB * 1_000_000L;
        lastMirror = db.LastMirror();
        mirrorBytes = db.DatabaseBytes;
        mirrorIssue = null;
        MirrorSchedule();
        ShowMirror(new(lastMirror == null ? "Ready" : "Up to date",Warnings:lastMirror?.Warnings ?? 0));
    }

    void MirrorSchedule()
    {
        checkLibrary = DateTimeOffset.Now.AddMinutes(prefs.CheckMinutes);
        if (prefs.BackgroundSync && lastMirror is { } stamp && stamp.Completed.AddMinutes(prefs.CheckMinutes) < DateTimeOffset.Now)
            checkLibrary = DateTimeOffset.Now.AddSeconds(12);
    }

    void MirrorTick()
    {
        if (!prefs.BackgroundSync || closed || busy || Syncing || server == null || Demo.Public || Smoke.Enabled ||
            DateTimeOffset.Now < checkLibrary) return;
        if (IsMetered() || !System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())
        {
            checkLibrary = DateTimeOffset.Now.AddMinutes(2);
            return;
        }
        _ = Refresh();
    }

    async Task StopMirror()
    {
        stopMirror?.Cancel();
        await mirrorJob;
    }

    void ShowMirror(MirrorStep value)
    {
        mirrorState = value;
        if (closed) return;
        var title = server?.PublicDemo == true ? "Demo · Read-only" : "Library";
        mirrorCaption.Text = Syncing ? value.Summary : mirrorIssue != null ? "Sync failed" : title;
        mirrorSpinner.IsActive = Syncing;
        mirrorButton.Content = Syncing ? mirrorSpinner : Glyph(mirrorIssue == null ? "\uE72C" : "\uE7BA",15);
        var label = Syncing ? "Stop library sync" : "Refresh library";
        Hint(mirrorButton,label);
        string info = mirrorIssue ?? value.Summary;
        if (value.Warnings > 0) info += $" · {value.Warnings:N0} skipped";
        if (lastMirror != null) info += " · Last sync "+lastMirror.Completed.LocalDateTime.ToString("g");
        Hint(mirrorCaption,info);
    }

    void ToggleMirror()
    {
        if (Syncing) { stopMirror?.Cancel(); return; }
        if (library == null) OpenPreferences(SettingsPage.Server);
        else _ = Refresh();
    }

    Task Refresh(bool rebuild = false)
    {
        if (closed || library == null || server == null) return Task.CompletedTask;
        if (stopMirror != null) return mirrorJob;
        stopMirror = new();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        mirrorJob = SyncLibrary(library,server,stopMirror,rebuild,ready);
        // Initial navigation waits for tracks only. Thumbnails, playlists and
        // lyrics continue without locking the main window.
        return ready.Task;
    }

    async Task SyncLibrary(Library db,Server account,CancellationTokenSource source,bool rebuild,TaskCompletionSource ready)
    {
        var cancel = source.Token;
        int warnings = 0;
        string final = "Up to date";
        void Report(MirrorStep value) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!closed && source == stopMirror && !cancel.IsCancellationRequested)
                ShowMirror(value with { Warnings = warnings+value.Warnings });
        });
        mirrorIssue = null;
        try
        {
            ShowMirror(new("Reading songs"));
            var existing = songs.ToArray();
            var fresh = await Task.Run(() => account.Mirror(n => Report(new("Songs",n)),cancel),cancel);
            cancel.ThrowIfCancellationRequested();
            if (existing.Length > 0 && fresh.Count == 0 && !rebuild)
                throw new InvalidDataException("This server returned an empty library. Rebuild the library in Settings to accept it.");
            if (rebuild || !fresh.SequenceEqual(existing))
            {
                ShowMirror(new("Saving library",fresh.Count));
                await Task.Run(() => db.Save(fresh,true),cancel);
                // Preserve ratings or stars changed while the server was loading.
                var edits = existing.Zip(songs).Where(pair => pair.First.Id == pair.Second.Id &&
                    (pair.First.Favorite != pair.Second.Favorite || pair.First.Rating != pair.Second.Rating))
                    .ToDictionary(pair => pair.First.Id,pair => pair.Second);
                if (edits.Count > 0)
                {
                    for (int i=0;i<fresh.Count;i++)
                        if (edits.TryGetValue(fresh[i].Id,out var edit))
                            fresh[i] = fresh[i] with { Favorite = edit.Favorite,Rating = edit.Rating };
                    db.Save(fresh.Where(s => edits.ContainsKey(s.Id)));
                }
                songs = fresh;
                if (closed || library != db) return;
                await RefreshVisibleLibrary();
            }
            cancel.ThrowIfCancellationRequested();
            await LoadSmartLinks();
            ready.TrySetResult();
            ShowMirror(new("Artists and favorites"));
            var libraryIndex = ReadCollections(true,false);
            try
            {
                await ReadPlaylists();
                if (savedPlaylists) warnings++;
            }
            catch (Exception ex) { warnings++; Smoke.Trace("Playlist sync · "+ex.Message); }
            await libraryIndex;
            cancel.ThrowIfCancellationRequested();
            var lists = playlists;
            if (!account.PublicDemo && !savedPlaylists)
            {
                ShowMirror(new("Playlists",0,lists.Length));
                warnings += await Task.Run(() => db.MirrorPlaylists(account,lists,rebuild,Report,cancel),cancel);
            }
            cancel.ThrowIfCancellationRequested();
            DownloadRules();
            var tracks = songs.ToArray();
            if (prefs.SyncCovers || prefs.SyncLyrics)
            {
                var (covers,lyrics,limit) = (prefs.SyncCovers,prefs.SyncLyrics,prefs.CoverCacheMB*1_000_000L);
                warnings += await Task.Run(() => db.MirrorExtras(account,tracks,covers,lyrics,limit,Report,cancel),cancel);
            }
            cancel.ThrowIfCancellationRequested();
            lastMirror = await Task.Run(() => db.SaveMirror(tracks,lists.Length,warnings),cancel);
            mirrorBytes = db.DatabaseBytes;
            if (warnings > 0) final = "Updated with warnings";
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { final = "Stopped"; }
        catch (Exception ex)
        {
            final = "Library sync failed";
            mirrorIssue = ex.Message;
            if (!closed) status.Text = final+" · "+ex.Message;
        }
        finally
        {
            checkLibrary = DateTimeOffset.Now.AddMinutes(prefs.CheckMinutes);
            stopMirror = null;
            source.Dispose();
            ready.TrySetResult();
            ShowMirror(new(final,Warnings:warnings));
        }
    }

    async Task RefreshVisibleLibrary()
    {
        if (page == "Home")
        {
            restoreOffset = home.VerticalOffset;
            ShowHome();
            return;
        }
        if (page == "Songs")
        {
            var selected = list.SelectedItem as Song;
            sections["Songs"] = songs;
            Filter();
            if (selected != null) list.SelectedItem = view.FirstOrDefault(song => song.Id == selected.Id);
            return;
        }
        if (page == "Search") { Filter(); return; }
        if (page is not ("Albums" or "Recently Added" or "Artists" or "Genres" or "Listening stats" or SmartPage or MixPage)) return;
        var detail = inDetail ? groups.SelectedItem as string : null;
        string query = search.Text;
        await Browse(page);
        if (detail != null && sections.ContainsKey(detail)) await OpenCategory(detail,false);
        search.Text = query;
    }
}
