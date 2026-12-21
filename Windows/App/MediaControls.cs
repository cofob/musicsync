using Windows.Media;
using Windows.Storage.Streams;

namespace MusicSync;

sealed partial class MainWindow
{
    SystemMediaTransportControls? transport;
    bool closed;

    void EnableMediaKeys()
    {
        var controls = player.SystemMediaTransportControls;
        player.CommandManager.IsEnabled = false;
        controls.IsPlayEnabled = controls.IsPauseEnabled = true;
        controls.ButtonPressed += (_, args) => DispatcherQueue.TryEnqueue(() =>
        {
            if (closed) return;
            switch (args.Button)
            {
                case SystemMediaTransportControlsButton.Play: if (!Playing) Toggle(); break;
                case SystemMediaTransportControlsButton.Pause: Pause(); break;
                case SystemMediaTransportControlsButton.Next: Play(position+1); break;
                case SystemMediaTransportControlsButton.Previous: Play(position-1); break;
            }
        });
        controls.PlaybackPositionChangeRequested += (_, args) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!closed) seek.Value = Math.Clamp(args.RequestedPlaybackPosition.TotalSeconds,0,seek.Maximum);
        });
        transport = controls;
    }

    void PublishTrack(Song song)
    {
        if (transport == null) return;
        var info = transport.DisplayUpdater;
        info.ClearAll();
        info.Type = MediaPlaybackType.Music;
        info.MusicProperties.Title = song.Title;
        info.MusicProperties.Artist = song.Artist;
        info.MusicProperties.AlbumTitle = song.Album;
        if (song.Cover != "")
        {
            var uri = library!.CoverUri(server!,song.Cover,160);
            if (uri.IsFile) info.Thumbnail = RandomAccessStreamReference.CreateFromUri(uri);
        }
        info.Update();
        transport.IsEnabled = prefs.EnableShortcuts;
    }

    void UpdateMediaKeys()
    {
        if (transport == null || !transport.IsEnabled) return;
        transport.IsPreviousEnabled = position > 0;
        transport.IsNextEnabled = position >= 0 && (position+1 < queue.Count || Repeating);
        transport.PlaybackStatus = Playing ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
        if (position < 0 || seek.Maximum <= 1) return;
        var end = TimeSpan.FromSeconds(seek.Maximum);
        transport.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties {
            StartTime = TimeSpan.Zero, EndTime = end, MinSeekTime = TimeSpan.Zero, MaxSeekTime = end,
            Position = TimeSpan.FromSeconds(seek.Value)
        });
    }
}
