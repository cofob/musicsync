using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using NAudio.Wave;
using NAudio.CoreAudioApi;

namespace MusicSync;

sealed partial class MainWindow
{
    Mixer? mixer;
    WasapiOut? output;
    CancellationTokenSource? loading;
    readonly float[] levels = new float[10];
    int mixMode;
    bool streamMixer;
    bool eqOn, albumGain, preventClipping = true;
    double eqPreamp, playbackSpeed = 1, crossfade = 6, normalizePreamp;
    List<Swift.EqualizerPreset> personalPresets = [];
    static readonly double[] speeds = [.5,.75,1,1.25,1.5,1.75,2];
    record AudioOptions(int Mode,bool ReplayGain,string? Endpoint,float[] Levels,bool Streams,
        double Crossfade = 6,double Speed = 1,bool? Equalizer = null,double Preamp = 0,Swift.EqualizerPreset[]? UserPresets = null,
        bool AlbumGain = false,double SoundCheckPreamp = 0,bool PreventClipping = true);
    static string AudioPath => System.IO.Path.Combine(Root,"audio.json");

    void RestoreAudio()
    {
        if (!File.Exists(AudioPath)) return;
        try
        {
            var saved = System.Text.Json.JsonSerializer.Deserialize<AudioOptions>(File.ReadAllText(AudioPath));
            if (saved?.Levels?.Length != levels.Length || saved.Mode is < 0 or > 3) return;
            (mixMode,normalize,endpoint,streamMixer) = (saved.Mode,saved.ReplayGain,saved.Endpoint,saved.Streams);
            for (int i = 0; i < levels.Length; i++) levels[i] = Math.Clamp(saved.Levels[i],-12,12);
            crossfade = Math.Clamp(saved.Crossfade,1,12);
            playbackSpeed = speeds.Contains(saved.Speed) ? saved.Speed : 1;
            eqOn = saved.Equalizer ?? levels.Any(v => v != 0);
            eqPreamp = Math.Clamp(saved.Preamp,-12,12);
            personalPresets = (saved.UserPresets ?? []).Where(p => p?.Bands?.Length == levels.Length && !string.IsNullOrWhiteSpace(p.Name)).ToList();
            albumGain = saved.AlbumGain;
            normalizePreamp = Math.Clamp(saved.SoundCheckPreamp,-12,12);
            preventClipping = saved.PreventClipping;
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        { status.Text = "Could not load audio settings."; }
    }
    bool normalize = true;
    string? endpoint;
    bool Playing => output?.PlaybackState == PlaybackState.Playing ||
        player.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing;

    void PlayMixer()
    {
        // Publish the playing state before the first WASAPI read, including
        // resume. Otherwise the UI timer can miss the entire prefilled buffer.
        foreach (var link in projectors) link.Display.State = link.Display.State with { Playing = true };
        output?.Play();
    }

    void Pause()
    {
        player.Pause();
        output?.Pause();
        foreach (var link in projectors) link.Display.State = link.Display.State with { Playing = false };
        SaveBookmark();
    }

    void StopMixer()
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
        var previous = output;
        output = null;
        mixer = null;
        previous?.Dispose();
    }

    float Gain(Song song)
    {
        if (!normalize) return 1;
        double db = (albumGain ? song.AlbumGain ?? song.Gain : song.Gain) + normalizePreamp;
        double peak = (albumGain ? song.AlbumPeak ?? song.TrackPeak : song.TrackPeak) ?? 1;
        double factor = Math.Pow(10,Math.Clamp(db,-60,18)/20);
        return (float)(preventClipping && peak > 0 ? Math.Min(factor,1/peak) : factor);
    }

    void SaveAudio()
    {
        try
        {
            UserPreferences.Write(AudioPath,new AudioOptions(mixMode,normalize,endpoint,levels,streamMixer,crossfade,
                playbackSpeed,eqOn,eqPreamp,[..personalPresets],albumGain,normalizePreamp,preventClipping));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { status.Text = "Could not save audio · "+ex.Message; preferences?.Error(ex); }
    }

    void ApplyEqualizer() => mixer?.Equalize(eqOn ? levels : [],eqOn ? eqPreamp : 0);

    void SetPlaybackSpeed(double speed)
    {
        playbackSpeed = speed;
        if (mixer != null) mixer.Speed = speed;
        else if (player.Source != null) player.PlaybackSession.PlaybackRate = speed;
    }

    // Prepare the song while MediaPlayer keeps playing. Read the position
    // and pause state after decoding, including any user seek in the interim.
    Task SwitchCurrentTrackToMixer()
    {
        if (closed || player.Source == null || mixer != null || loading != null ||
            queue.ElementAtOrDefault(position) is not { } current) return Task.CompletedTask;
        return StartMixer(current,SongFile(current),true);
    }

    async Task StartMixer(Song song,string file,bool switching = false)
    {
        if (!switching) player.Source = null;
        loading = new CancellationTokenSource();
        var token = loading.Token;
        try
        {
            status.Text = "Loading " + song.Title;
            var deck = DecodeSong(song,file,token);
            double Target() => switching ? player.PlaybackSession.Position.TotalSeconds : resume;
            // Windows playback goes on during a switch, so its position can move past the decoded part.
            double from;
            do
            {
                from = Target();
                await deck.Buffered(from+1,token);
                if (token.IsCancellationRequested) return;
            }
            while (switching && !deck.Completed.IsCompleted && Target() > from+.5);
            mixer = new Mixer(deck) { Speed = playbackSpeed, Volume = (float)player.Volume, Displays = projectors.Select(l => l.Display).ToArray(),
                ProjectorOnly = display != null && displayOutput == 2 };
            ApplyEqualizer();
            if (endpoint == null) output = new WasapiOut(AudioClientShareMode.Shared,true,100);
            else
            {
                using var devices = new MMDeviceEnumerator();
                output = new WasapiOut(devices.GetDevice(endpoint),AudioClientShareMode.Shared,true,100);
            }
            output.Init(mixer.ToWaveProvider());
            var deviceClock = output;
            mixer.OutputMilliseconds = () => deviceClock.GetPosition()*1000.0/deviceClock.OutputWaveFormat.AverageBytesPerSecond;
            output.PlaybackStopped += (_, e) => DispatcherQueue.TryEnqueue(() =>
            {
                if (token.IsCancellationRequested) return;
                if (e.Exception == null && mixer?.Active is { Failure: { } lost } cut)
                {
                    resume = cut.Time;
                    PlayDirectly(queue[position],lost);
                }
                else if (e.Exception == null) FinishTrack();
                else { StopMixer(); status.Text = "Output error: " + e.Exception.Message; }
            });
            mixer.Advanced += () => DispatcherQueue.TryEnqueue(() =>
            {
                if (token.IsCancellationRequested) return;
                if (stopAfterSong) { FinishTrack(); return; }
                if (position + 1 >= queue.Count || queue[position+1].Id != preparedId)
                {
                    Play(position+1);
                    return;
                }
                SaveBookmark(true);
                position++;
                StartHistory(queue[position],mixer?.Position ?? 0);
                ShowTrack(queue[position]);
                Preload(token);
            });
            bool start = !switching || player.PlaybackSession.PlaybackState is
                Windows.Media.Playback.MediaPlaybackState.Playing or Windows.Media.Playback.MediaPlaybackState.Buffering;
            mixer.Position = Target();
            if (start) PlayMixer();
            if (switching) { player.Pause(); player.Source = null; }
            resume = 0;
            status.Text = switching ? "Projector ready · " + song.Title : "WASAPI · " + song.Title;
            Preload(token);
        }
        catch (Exception e)
        {
            if (token.IsCancellationRequested) return;
            if (!switching) { PlayDirectly(song,e); return; }
            StopMixer();
            status.Text = "Using Windows playback · " + e.Message;
        }
    }

    // Goes on from the resume position without the mixer.
    void PlayDirectly(Song song,Exception reason)
    {
        StopMixer();
        var file = SongFile(song);
        if (song is DeviceSong && !File.Exists(file)) { status.Text = "Reconnect the iPod to play "+song.Title+"."; return; }
        status.Text = "Using Windows playback · " + reason.Message;
        player.Source = Windows.Media.Core.MediaSource.CreateFromUri(File.Exists(file) ? new Uri(file) : PlaybackStream(song));
        player.Play();
    }

    int preloadVersion;
    string? preparedId;

    void QueueEdited()
    {
        UpdateShuffle();
        now?.RefreshQueue();
        small?.RefreshQueue();
        if (page == "Up Next") Filter();
        if (mixer == null || loading == null) return;
        mixer.ClearPrepared();
        Preload(loading.Token);
    }

    async void Preload(CancellationToken token)
    {
        int version = ++preloadVersion;
        preparedId = null;
        if (stopAfterSong || repeat.SelectedIndex == 2 || position < 0 || position+1 >= queue.Count) return;
        var from = queue[position];
        var to = queue[position+1];
        if (from.EpisodeId != "" || to.EpisodeId != "" || bookmarks?.Resume(to) > 0) return;
        var file = SongFile(to);
        if (!File.Exists(file) && display == null && !streamMixer) return;
        try
        {
            // The transition needs the exact end of this song. The connection is free for the next one then.
            if (mixer is not { } playing) return;
            await playing.Active.Completed.WaitAsync(token);
            if (token.IsCancellationRequested || version != preloadVersion) return;
            var deck = DecodeSong(to,file,token);
            await deck.Completed.WaitAsync(token);
            if (token.IsCancellationRequested || version != preloadVersion) return;
            bool album = from.AlbumId != "" && from.AlbumId == to.AlbumId && to.Track > from.Track;
            if (!album && mixMode == 3 && mixer is { } graph && library is { } db)
            {
                var outgoing = graph.Active;
                try
                {
                    await Task.Run(() =>
                    {
                        AnalyzeDeck(ReportFile(db,from),outgoing);
                        token.ThrowIfCancellationRequested();
                        AnalyzeDeck(ReportFile(db,to),deck);
                    },token);
                }
                catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or System.Text.Json.JsonException)
                { Smoke.Trace("AutoMix analysis · "+ex.Message); }
                if (token.IsCancellationRequested || version != preloadVersion || mixer != graph) return;
            }
            preparedId = to.Id;
            mixer!.Prepare(deck,album || mixMode <= 1 ? 0 : crossfade,!album && mixMode == 3);
        }
        catch (Exception e) { if (!token.IsCancellationRequested) status.Text = "Preload failed: " + e.Message; }
    }

    Task Visualizer()
    {
        VisualStyle(prefs.VisualMode == 2 ? 0 : prefs.VisualMode);
        OpenMilkDrop();
        return Task.CompletedTask;
    }
}
