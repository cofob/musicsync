using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.UI;

namespace MusicSync;

sealed partial class MainWindow
{
    void ChangeBackground(int index)
    {
        if (prefs.PlayerBackground == index || (uint)index >= UserPreferences.Backgrounds.Length) return;
        prefs.PlayerBackground = index;
        SavePreferences();
        now?.UpdateBackground();
    }

    async Task TintPlayer(PlayerView view,Song? track)
    {
        var db = library;
        var account = server;
        System.Numerics.Vector3[]? colors = null;
        if (track is DeviceSong local)
        {
            var path = await DeviceCoverFile(local);
            if (path != null) colors = await Task.Run(() => CoverField.Sample(path));
        }
        else if (track?.Cover is { Length: >0 } && db != null && account != null)
        {
            try
            {
                await db.CacheCover(account,track);
                var uri = db.CoverUri(account,track.Cover,512);
                if (uri.IsFile) colors = await Task.Run(() => CoverField.Sample(uri.LocalPath));
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or OutOfMemoryException or
                UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException or HttpRequestException or TaskCanceledException)
            { Smoke.Trace("Cover colors · "+ex.Message); }
        }
        if (!closed && now == view && track == queue.ElementAtOrDefault(position) && db == library)
            view.Colors?.SetColors(colors);
    }

    sealed partial class PlayerView
    {
        public CoverField? Colors { get; private set; }
        public MilkDrop? Backdrop { get; private set; }
        readonly Grid background = new() { IsHitTestVisible = false };
        readonly Grid media = new() { IsHitTestVisible = false };
        MediaPlayer? video;
        MediaPlayerElement? screen;
        string? videoTrack;
        bool videoOpen, failedBackdrop;
        int previousBackground = -1;
        public bool VideoReady => videoOpen;

        public void AddBackground()
        {
            Colors = new CoverField();
            background.Children.Add(Colors);
            background.Children.Add(media);
            // Swap chains and MediaPlayerElement are independent compositor
            // surfaces. In-app acrylic cannot reliably sample them on all GPUs.
            media.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(120,4,4,9)) });
            media.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(750) };
            media.Opacity = 0;
            Root.Background = Paint(19,19,23);
            Root.Children.Add(background);
        }

        public void UpdateBackground()
        {
            if (Colors == null) return;
            int mode = host.prefs.PlayerBackground;
            if (mode != previousBackground)
            {
                previousBackground = mode;
                failedBackdrop = false;
            }
            bool active = host.now == this && !host.closed && Embedded == null && host.mini == null &&
                host.AppWindow.IsVisible && Root.XamlRoot?.IsHostVisible != false;
            bool live = active && host.Playing;
            if (!active || mode != 3) StopBackdrop();
            else if (!failedBackdrop && Backdrop == null) StartBackdrop();
            if (!active || mode != 4 || videoTrack != last?.Id) StopVideo();
            if (mode == 4 && active && host.station == null && last is { } song && song is not DeviceSong && videoTrack == null)
            {
                videoTrack = song.Id;
                _ = OpenBackgroundVideo(song);
            }
            bool useVideo = videoOpen && video != null;
            if (useVideo)
            {
                var clip = video!;
                var playback = clip.PlaybackSession;
                double time = host.mixer?.Position ?? host.player.PlaybackSession.Position.TotalSeconds;
                if (playback.CanSeek && time < playback.NaturalDuration.TotalSeconds &&
                    Math.Abs(time-playback.Position.TotalSeconds) > .85)
                    playback.Position = TimeSpan.FromSeconds(Math.Max(0,time));
                if (Math.Abs(playback.PlaybackRate-host.playbackSpeed) > .001)
                    playback.PlaybackRate = host.playbackSpeed;
                if (live && playback.PlaybackState == MediaPlaybackState.Paused && time < playback.NaturalDuration.TotalSeconds)
                    clip.Play();
                else if (!live && playback.PlaybackState == MediaPlaybackState.Playing) clip.Pause();
            }
            bool moving = Backdrop != null || useVideo;
            media.Opacity = moving && live ? 1 : 0;
            if (Backdrop != null) Backdrop.Suspended = !live;
            Colors.Show(active && !moving && mode != 2,mode == 0 || mode == 4);
        }

        void StartBackdrop()
        {
            try
            {
                var loop = Backdrop = new MilkDrop(host.ReadVisualStereo,message =>
                {
                    failedBackdrop = true;
                    host.status.Text = message;
                    Root.DispatcherQueue.TryEnqueue(StopBackdrop);
                },() => host.display?.State.Mode,() => host.preset,host.ChoosePreset) {
                    Settings = host.prefs, Background = true, Preferred = () => host.SongPreset, Rejected = host.SkipBrokenPreset };
                host.StartVisuals();
                media.Children.Insert(0,loop.Surface);
            }
            catch (Exception ex)
            {
                failedBackdrop = true;
                StopBackdrop();
                host.status.Text = ex.Message;
            }
        }

        void StopBackdrop()
        {
            if (Backdrop == null) return;
            var loop = Backdrop;
            Backdrop = null;
            loop.Dispose();
            media.Children.Remove(loop.Surface);
            host.StopVisuals();
        }

        async Task OpenBackgroundVideo(Song song)
        {
            try
            {
                var account = host.server;
                if (account == null) return;
                var match = await FindVideo(account,song);
                if (match == null || account != host.server || host.closed || host.now != this ||
                    videoTrack != song.Id || video != null || host.prefs.PlayerBackground != 4) return;
                var clip = video = new MediaPlayer { IsMuted = true, AutoPlay = false, Volume = 0 };
                clip.CommandManager.IsEnabled = false;
                clip.SystemMediaTransportControls.IsEnabled = false;
                clip.MediaOpened += (_,_) => Root.DispatcherQueue.TryEnqueue(() =>
                {
                    if (video != clip) return;
                    videoOpen = true;
                    UpdateBackground();
                });
                clip.MediaFailed += (_,_) => Root.DispatcherQueue.TryEnqueue(() =>
                {
                    if (video == clip) StopVideo(failed:true);
                });
                screen = new MediaPlayerElement { Stretch = Stretch.UniformToFill, AreTransportControlsEnabled = false };
                screen.SetMediaPlayer(clip);
                media.Children.Insert(0,screen);
                clip.Source = MediaSource.CreateFromUri(match.Value.Url);
            }
            catch (Exception ex)
            {
                if (videoTrack == song.Id) StopVideo(failed:true);
                Smoke.Trace("Background video · "+ex.Message);
            }
        }

        void StopVideo(bool failed = false)
        {
            if (!failed) videoTrack = null;
            videoOpen = false;
            if (screen != null)
            {
                screen.SetMediaPlayer(null);
                media.Children.Remove(screen);
                screen = null;
            }
            video?.Dispose();
            video = null;
        }

        public void CloseBackground()
        {
            StopVideo();
            StopBackdrop();
            Colors?.Show(false,false);
            Colors = null;
        }
    }
}
