namespace MusicSync;

sealed partial class MainWindow
{
    // One projector and everything that depends on this device: where presets are drawn, its video and its speed.
    sealed class ProjectorLink(Projector display,string address)
    {
        public readonly Projector Display = display;
        public readonly string Address = address;
        public PairedProjector? Saved;
        public readonly ProjectorAuto Auto = new();
        // Its video, or the one that all projectors get.
        public Stream Stream = new();
        // Playback of this projector's scripts. One that connects during a song gets its own start.
        public readonly ProjectorHooks Hooks = new();
        public Rotation Rotation = new();
        public RenderPlace Place;
        // The last place whose picture the projector draws itself. It continues until the video is ready.
        public RenderPlace Drawing;
        // Another place is left if this one is too slow.
        public bool Moves;
        public (long Sent,long At) Traffic;
        public long Reported;
        public int Screen = 1280;
        public string Metrics = "";
        public ProjectorScene? SceneSender;
        public bool Computes => Drawing == RenderPlace.Computer && Display.CanCompute;

        public void StartOver()
        {
            Auto.Reset();
            Stream.Rate.Reset();
        }
        public void Stop()
        {
            Auto.Reset();
            SceneSender?.Dispose();
            SceneSender = null;
        }
    }

    sealed class Stream
    {
        // Next builds up its picture while the present one stays on screen.
        public MilkDrop.Video? Sender, Next;
        public long Until, Hold;
        public readonly VideoRate Rate = new();
        // The projector that cannot keep up. The others do not cancel its reports.
        public ProjectorLink? Slowest;
        // The size that a common video had to go down to, for five minutes.
        public int Narrowest = 1280;
        public long NarrowUntil;

        public void Stop()
        {
            Sender?.Dispose();
            Next?.Dispose();
            Sender = Next = null;
            Hold = 0;
        }
    }

    // The preset now and next. All projectors have one together, or each one its own.
    sealed class Rotation
    {
        public string? Preset, ManualFile, QueuedFile, Before;
        public PresetAsset? Asset, Queued;
        public bool Manual;
        public long Next, ReplacementAfter;
        public double[]? Mood, QueuedMood;
        public Plan? Plan;
        public readonly HashSet<string> Slow = [];
    }

    readonly List<ProjectorLink> projectors = [];
    // For the preset buttons while each projector has its own preset. Null: all of them.
    ProjectorLink? chosen;
    Projector? display => projectors.Count == 0 ? null : projectors[0].Display;
    string? preset => (chosen ?? projectors.FirstOrDefault())?.Rotation.Preset;
    Rotation[] Rotations => projectors.Select(l => l.Rotation).Distinct().ToArray();

    /// The name that the settings show. Projectors of one model have the same name.
    string ProjectorTitle(PairedProjector p) => projection.Receivers.Count(o => o.Name == p.Name) > 1 || p.Name.Length == 0 ? $"{p.Name} ({p.Host})".Trim() : p.Name;
    string ProjectorTitle(ProjectorLink link) => link.Saved is { } saved ? ProjectorTitle(saved) : link.Address;

    void EachRotation(Action<Rotation> change) { foreach (var rotation in Rotations) change(rotation); }

    void RestartProjectorTimer()
    {
        if (display?.State.Asset != null) EachRotation(r => r.Next = NextChange());
    }
    long NextChange() => prefs.VisualSeconds > 0 ? Environment.TickCount64 + prefs.VisualSeconds*1000L : long.MaxValue;

    /// Forgets which presets were slow and where they worked, after another setting.
    void TryPresetsAgain()
    {
        EachRotation(r => r.Slow.Clear());
        foreach (var link in projectors) { link.Auto.Reset(); link.Stream.Narrowest = 1280; }
    }

    /// All projectors show the same video frames, which this PC draws once.
    bool SamePicture => projection.Group == ProjectorGroup.Picture && projectors.Count > 1;
    bool SamePreset => projection.Group != ProjectorGroup.Separate;
    bool? pictures;

    void GroupProjectors(ProjectorGroup group)
    {
        projection.Group = group;
        SaveProjection();
        chosen = null;
        for (int i = 1; i < projectors.Count; i++)
            if (!SamePreset) projectors[i].Rotation = projectors[i].Rotation == projectors[0].Rotation ? new() : projectors[i].Rotation;
            else projectors[i].Rotation = projectors[0].Rotation;
        UpdateDisplay();
    }

    // A common video belongs to all projectors, any other one to a single projector.
    void ShareStreams()
    {
        bool same = SamePicture;
        if (pictures != same)
        {
            // The first projector keeps its video, so that nothing goes dark.
            var first = projectors[0].Stream;
            foreach (var link in projectors)
            {
                link.Auto.Reset();
                if (link == projectors[0]) continue;
                if (link.Stream != first) link.Stream.Stop();
                link.Stream = same ? first : new();
            }
            first.Slowest = null;
            pictures = same;
        }
        if (same) foreach (var link in projectors.Skip(1))
        {
            if (link.Stream != projectors[0].Stream) link.Stream.Stop();
            link.Stream = projectors[0].Stream;
        }
    }

    void ApplyProjectorSound()
    {
        if (mixer == null) return;
        mixer.Displays = projectors.Select(l => l.Display).ToArray();
        mixer.ProjectorOnly = displayOutput == 2 && projectors.Count > 0;
    }
}
