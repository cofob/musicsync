using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Net;
using System.Security.Cryptography;
using Windows.Security.Credentials;

namespace MusicSync;

sealed partial class MainWindow
{
    int displayOutput, modeIndex, quality, projectorPalette;
    static readonly string[] Modes = ["spectrum","scope","milkdrop"];

    // Decodes in the background. The deck can play before the whole track has arrived.
    Deck DecodeSong(Song song,string file,CancellationToken cancel)
    {
        if (File.Exists(file)) return Deck.Open(file,song.Duration,Gain(song),cancel);
        if (song is DeviceSong) throw new IOException("Reconnect the iPod to play this track.");
        string temporary = Path.Combine(library!.Folder,Guid.NewGuid() + ".tmp");
        var (account,source) = (server!,ConvertedStream(song));
        return Deck.Open(temporary,song.Duration,Gain(song),cancel,
            received => account.Download(song,temporary,cancel,source,received:received));
    }

    async Task StopDisplay()
    {
        while (projectors.Count > 0) await StopLink(projectors[^1]);
    }

    async Task StopLink(ProjectorLink link)
    {
        if (!projectors.Remove(link)) return;
        if (chosen == link) chosen = null;
        link.Stop();
        if (!projectors.Any(l => l.Stream == link.Stream)) link.Stream.Stop();
        SaveModels();
        if (projectors.Count == 0)
        {
            captionClock?.Stop();
            projectedSong = null;
            projectorPalette = 0;
        }
        ApplyProjectorSound();
        if (projectors.Count == 0 && mixer == null && !closed && player.Source != null && loading != null) StopMixer();
        await link.Display.DisposeAsync();
    }

    void UpdateDisplay()
    {
        if (projectors.Count == 0) return;
        bool playing = Playing && mixer != null;
        foreach (var link in projectors) PlaybackHook(link,playing);
        bool held = PlaybackVisuals().Any(v => v.Held);
        foreach (var rotation in Rotations)
        {
            bool due = playing && Environment.TickCount64 >= rotation.Next && !held &&
                (!following || !rotation.Manual && rotation.Preset != null && rotation.Slow.Contains(rotation.Preset));
            // Give late GPUs a bounded grace period on timed changes only.
            if (due && rotation.Next > 0 && Environment.TickCount64 - rotation.Next < 2000 && projectors.Any(l => l.Rotation == rotation &&
                l.Display is { Connected: true, Preload: {} next } && l.Display.PreparedId != next.Id)) due = false;
            if (modeIndex == 2 && (rotation.Next == 0 || due)) rotation.Asset = Rotate(rotation);
        }
        ShareStreams();
        foreach (var group in projectors.GroupBy(l => l.Stream).ToArray())
        {
            var members = group.ToArray();
            foreach (var link in members) ChoosePlace(link,modeIndex == 2 ? link.Rotation.Asset : null);
            int width = VideoWidth(group.Key,members,playing);
            foreach (var link in members) UpdateLink(link,playing,link.Place == RenderPlace.Video && link.Display.CanStream ? width : 0);
        }
        foreach (var rotation in Rotations) PlanRotation(rotation);
    }

    void UpdateLink(ProjectorLink link,bool playing,int width)
    {
        var display = link.Display;
        var asset = modeIndex == 2 ? link.Rotation.Asset : display.State.Asset;
        var mode = modeIndex == 2 && asset == null ? "spectrum" : Modes[modeIndex];
        var caption = Caption(display);
        var before = display.State;
        // Until the video hides it, the projector continues with the preset that it draws.
        var held = link.Place == RenderPlace.Video && playing && display is { Overlaps: true, CanStream: true, VideoShown: 0 } &&
            mode == "milkdrop" ? before.Held ?? before.Asset : null;
        display.State = new(playing,caption.Text,mode,quality-1,displayOutput != 0 && link.Saved?.Sound != false,asset, Idle:projection.Idle, Awake:projection.Awake,
            Floor:projection.Auto && link.Moves ? link.Auto.Floor : 0,Moves:link.Moves,Held:held,
            Start:!projection.Auto || quality != 0 ? -1 : held != null ? before.Start : link.Auto.Level,
            Limit:prefs.ReduceFlashing,Blend:prefs.BlendPresets ? prefs.BlendSeconds : 0,Effect:prefs.VisualEffectRate,
            Peaks:prefs.VisualPeaks,Segmented:prefs.VisualSegments,Falloff:prefs.VisualFalloff,
            CaptionSeconds:caption.Seconds,Line:caption.Line,Font:prefs.Font(caption.Line >= 0),Wrap:prefs.WrapTitles,Compat:prefs.MilkDropCompat,RenderProfile:ProjectorRenderProfile,Palette:projectorPalette,VideoWidth:width,
            Scene:Scene(link,mode,held ?? asset));
    }

    /// Connects one more projector. saved: a paired one, or null to look it up by its address or to pair a new one.
    void EnableDisplay(string address,PairedProjector? saved = null)
    {
        address = ProjectorPreferences.Plain(address);
        saved ??= projection.Receivers.FirstOrDefault(p => p.Host.Equals(address,StringComparison.OrdinalIgnoreCase));
        if (projectors.Any(l => saved != null && l.Saved == saved || l.Address.Equals(address,StringComparison.OrdinalIgnoreCase))) return;
        if (projection.Identity.Length != 64)
        {
            projection.Identity = Projector.NewIdentity();
            SaveProjection();
        }
        var instance = new Projector(projection.Identity);
        var link = new ProjectorLink(instance,address) { Saved = saved };
        instance.Connection += connected => DispatcherQueue.TryEnqueue(() => ConnectionChanged(link,connected));
        instance.PresetPerformance += report => DispatcherQueue.TryEnqueue(() => RecordPerformance(link,report));
        instance.VideoPerformance += (width,fps,late,heat) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!projectors.Contains(link) || link.Place != RenderPlace.Video || instance.State.VideoWidth != width) return;
            long now = Environment.TickCount64;
            Model(link).Rest(heat);
            var stream = link.Stream;
            bool poor = fps < 24 || late > 6;
            if (stream.Slowest != null && stream.Slowest != link && projectors.Contains(stream.Slowest)) return;
            stream.Slowest = poor ? link : null;
            bool changed = stream.Rate.Report(fps,late,heat,projection.Bitrate,now);
            // Fewer bits first, then a smaller picture.
            if (!changed && SamePicture)
            {
                if (stream.Rate.Exhausted && width > 640 && (projection.Auto || projection.VideoWidth == 0))
                {
                    (stream.Narrowest,stream.NarrowUntil) = (width == 1280 ? 854 : 640,now+300000);
                    stream.Rate.Reset();
                    changed = true;
                }
            }
            else if (!changed && projection.Auto && (stream.Rate.Exhausted || !poor) &&
                link.Auto.Video(width,fps,late,heat,instance.CanCompute && CanComputeMode,now))
            {
                stream.Rate.Reset();
                changed = true;
            }
            if (changed) UpdateDisplay();
        });
        instance.Start(address,saved?.Id ?? "");
        CheckPresets();
        if (SamePreset && projectors.Count > 0) link.Rotation = projectors[0].Rotation;
        projectors.Add(link);
        if (captionClock == null)
        {
            captionClock = new() { Interval = TimeSpan.FromMilliseconds(150) };
            captionClock.Tick += (_,_) => UpdateCaption();
        }
        captionClock.Start();
        modeIndex = Math.Clamp(projection.Mode,0,2);
        quality = Math.Clamp(projection.Quality,0,6);
        displayOutput = Math.Clamp(projection.Output,0,2);
        ApplyProjectorSound();
    }

    void ConnectionChanged(ProjectorLink link,bool connected)
    {
        if (!projectors.Contains(link)) return;
        link.Rotation.Slow.Clear();
        link.Auto.Reset();
        if (connected)
        {
            // The same device can have two addresses.
            if (projectors.Any(l => l != link && l.Saved?.Id == link.Display.Receiver))
            {
                status.Text = "This projector is already connected";
                _ = StopLink(link);
                return;
            }
            link.Saved = projection.Remember(link.Display.Receiver,link.Display.ReceiverHost,link.Display.ReceiverName);
            SaveProjection();
            _ = SwitchCurrentTrackToMixer();
        }
        string name = projectors.Count > 1 ? ProjectorTitle(link) : "Projector";
        status.Text = connected ? name+" connected" : "Waiting for "+(projectors.Count > 1 ? name : "projector");
    }
}
