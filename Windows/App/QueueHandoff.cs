using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace MusicSync;

sealed partial class MainWindow
{
    readonly Border resumeBanner = new() {
        Visibility = Visibility.Collapsed, Background = Palette.Card, CornerRadius = new(13),
        Margin = new(0,8,8,0), Padding = new(12,9,10,9) };
    Library.Handoff handoff = new();
    ServerQueue? offered;
    string? lastUploaded,previousTrack;
    double uploadedAt;
    bool queueSupported,playingHere,pendingQueue,previousPlaying;
    long inactive,queueSent;
    Task queueWrite = Task.CompletedTask;
    int queueRevision;

    void ConfigureHandoff()
    {
        HideOffer();
        queueRevision++;
        handoff = library!.HandoffSettings();
        lastUploaded = previousTrack = null;
        uploadedAt = queueSent = 0;
        playingHere = previousPlaying = pendingQueue = queueSupported = false;
        queueWrite = Task.CompletedTask;
        _ = CheckHandoff();
    }

    void ActiveWindow(bool active)
    {
        foreground = active;
        if (!active) inactive = Environment.TickCount64;
        else if (inactive > 0 && Environment.TickCount64-inactive >= 60000)
        {
            inactive = 0;
            _ = CheckHandoff();
        }
    }

    async Task CheckHandoff()
    {
        if (closed || privateSession || Playing || server is not { PublicDemo:false } account) return;
        int revision = ++queueRevision;
        try
        {
            var remote = await account.LoadQueue();
            if (closed || account != server || revision != queueRevision) return;
            queueSupported = true;
            if (privateSession || Playing || station != null) return;
            var point = mixer?.Position ?? (player.Source == null ? resume : player.PlaybackSession.Position.TotalSeconds);
            if (remote.Offer(NowTrack?.Id,point,handoff.Handled,lastUploaded,uploadedAt)) OfferQueue(remote);
            else HideOffer();
        }
        catch (Exception ex) { Smoke.Trace("Optional queue check · "+ex.Message); }
    }

    void OfferQueue(ServerQueue remote)
    {
        if (remote.Track is not { } song) return;
        offered = remote;
        var title = Label("Continue from "+(string.IsNullOrWhiteSpace(remote.Client) ? "another device" : remote.Client));
        title.FontWeight = FontWeights.SemiBold;
        var detail = Label(song.Title+"  ·  "+song.Artist+"  ·  "+ClockTime(remote.Seconds),13,true);
        var text = new StackPanel { Spacing = 2,VerticalAlignment = VerticalAlignment.Center,Children = { title,detail } };
        var start = CollectionButton("Continue","\uE768",() => AcceptQueue(remote));
        AutomationProperties.SetName(start,"Continue from server");
        var close = IconButton(Glyph("\uE711",13),"Dismiss server queue",() => Handled(remote));
        var row = Layout(false,(Mosaic(song.Cover == "" ? [] : [song.Cover],43),false),(text,true),(start,false),(close,false));
        resumeBanner.Child = row;
        resumeBanner.Visibility = Visibility.Visible;
    }

    void HideOffer()
    {
        offered = null;
        resumeBanner.Visibility = Visibility.Collapsed;
        resumeBanner.Child = null;
    }

    void Handled(ServerQueue state)
    {
        HideOffer();
        if (state.Changed == null || library == null) return;
        handoff = handoff with { Handled = state.Changed };
        try { library.HandoffSettings(handoff); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { status.Text = ex.Message; }
    }

    void AcceptQueue(ServerQueue state)
    {
        Handled(state);
        SetQueue(state.Songs,state.Index,state.Seconds,shuffle:false);
    }

    void QueueAutoSave(bool enabled)
    {
        if (library == null || server?.PublicDemo != false) return;
        var updated = handoff with { AutoSave = enabled };
        library.HandoffSettings(updated);
        handoff = updated;
        bool active = Playing;
        pendingQueue = playingHere = enabled && active;
        if (pendingQueue) HandoffTick();
        else if (enabled) _ = CheckHandoff();
    }

    void HandoffTick()
    {
        var song = queue.ElementAtOrDefault(position);
        if (privateSession || station != null || song is null or DeviceSong || server?.PublicDemo != false)
        {
            previousTrack = null;
            previousPlaying = pendingQueue = playingHere = false;
            return;
        }
        bool active = Playing;
        if (active && offered != null) HideOffer();
        if (!handoff.AutoSave || !queueSupported) return;
        var now = Environment.TickCount64;
        if (active) playingHere = true;
        if (playingHere && (song.Id != previousTrack || previousPlaying && !active || active && now-queueSent >= 30000))
            pendingQueue = true;
        previousTrack = song.Id;
        previousPlaying = active;
        if (!pendingQueue || !queueWrite.IsCompleted || queueSent > 0 && now-queueSent < 10000 ||
            queue.Any(s => s is DeviceSong)) return;
        pendingQueue = false;
        queueSent = now;
        var items = ServerQueue.Window(queue,position);
        var seconds = mixer?.Position ?? (player.Source == null ? resume : player.PlaybackSession.Position.TotalSeconds);
        queueWrite = UploadQueue(server,items,song,seconds);
    }

    async Task UploadQueue(Server account,Song[] items,Song song,double seconds)
    {
        try
        {
            await account.SaveQueue(items,song,seconds);
            if (server == account) (lastUploaded,uploadedAt) = (song.Id,seconds);
        }
        catch (Exception ex)
        {
            if (account == server && !closed) status.Text = "Couldn’t save the server queue · "+ex.Message;
        }
    }
}
