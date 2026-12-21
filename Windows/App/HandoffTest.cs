using Microsoft.UI.Xaml;

namespace MusicSync;

sealed partial class MainWindow
{
    async Task CheckQueueHandoff()
    {
        if (!Smoke.Enabled || demo == null) throw new InvalidOperationException();
        demo.RemoteQueue();
        await CheckHandoff();
        if (offered?.Track?.Id != "3" || resumeBanner.Visibility == Visibility.Collapsed) throw new Exception("Missing server queue offer");
        await LibraryScreenshot("Handoff");
        await ClickForTest(resumeBanner,"Dismiss server queue");
        await CheckHandoff();
        if (offered != null) throw new Exception("Repeated dismissed queue offer");
        demo.RemoteQueue();
        await CheckHandoff();
        await Task.Delay(130);
        await ClickForTest(resumeBanner,"Continue from server");
        for (int i=0;i<60 && (!Playing || player.PlaybackSession.Position.TotalSeconds < 7);i++) await Task.Delay(60);
        if (!Playing || position != 2 || queue.Count != 6 || NowTrack?.Id != "3" || player.PlaybackSession.Position.TotalSeconds < 7 ||
            resumeBanner.Visibility != Visibility.Collapsed) throw new Exception("Couldn’t continue remote playback");
        // A MediaPlayer seek may briefly re-enter buffering. Wait for the
        // regular playback clock to start the write, then verify the server.
        var sent = queueSent;
        QueueAutoSave(true);
        for (int i=0;i<80 && sent == queueSent;i++) await Task.Delay(50);
        await queueWrite;
        var state = await server!.LoadQueue();
        if (sent == queueSent || state.Client != "MusicSync" || state.Track?.Id != "3")
            throw new Exception($"Automatic queue update · sent {sent != queueSent} · supported {queueSupported} · "+
                $"state {player.PlaybackSession.PlaybackState} · client {state.Client} · track {state.Track?.Id} · {status.Text}");
        QueueAutoSave(false);
        Pause();
        player.Source = null;
        FinishHistory();
        StopMixer();
        playback.Reset();
        await CheckHandoff();
        if (offered != null || library!.HandoffSettings().AutoSave) throw new Exception("Echoed own queue");
        Smoke.Log("Server handoff · resume, dismiss, automatic save and echo suppression");
    }
}
