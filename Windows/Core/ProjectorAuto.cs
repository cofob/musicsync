namespace MusicSync;

public enum RenderPlace { Projector, Computer, Video }
public enum RenderPriority { Balanced, Picture, Network, Computer }

/// What the receiver measured for the preset on its screen. Target: the frames per second that it aims at.
/// Heat: 0 to 3, the stage in which the receiver lowers its own work.
public sealed record PresetReport(string Id,bool Failed,bool Heavy,int Fps,int Target,int Width,int Heat,string Text,
    ProjectorSample? Sample = null,int Screen = 0);

/// Chooses where a preset is drawn. Starts on the projector and moves on when that is too slow: the computer computes
/// it, then the computer also draws it and streams video. One preset only moves in this direction, apart from the
/// retry after a cause that passes, such as heat. UI thread only.
public sealed class ProjectorAuto
{
    static readonly int[] Widths = [640,854,1280];
    /// Resolution setting: 0 automatic, 1 to 6 fixed.
    public int Resolution { get; private set; }
    public RenderPriority Priority { get; private set; }
    public RenderPlace Place { get; private set; }
    public int Width { get; private set; } = 854;
    public string Reason { get; private set; } = "";
    string id = "";
    long placed, retry, videoAgain, narrowUntil;
    int missing, narrowest = 1280;
    bool learned, planned;
    /// The quality level with which the preset starts, or -1 to let the receiver find it.
    public int Level { get; private set; } = -1;
    /// Milliseconds that this preset has been at its place.
    public long Age(long now) => now-placed;

    /// The lowest automatic resolution of the projector, as its quality level.
    public int Floor => Priority == RenderPriority.Picture && Resolution == 0 ? 2 : 0;

    int Preferred => VideoSize(Resolution,Priority);
    public static int VideoSize(int resolution,RenderPriority priority) => resolution switch {
        0 => priority switch { RenderPriority.Picture => 1280, RenderPriority.Balanced => 854, _ => 640 },
        1 or 2 => 640,
        3 => 854,
        _ => 1280
    };

    /// Different settings start over. Returns whether they differ.
    public bool Configure(int resolution,RenderPriority priority)
    {
        if (resolution == Resolution && priority == Priority) return false;
        (Resolution,Priority) = (resolution,priority);
        Reset();
        return true;
    }

    public void Reset()
    {
        (id,Place,Reason,retry,videoAgain,narrowUntil,narrowest,missing) = ("",RenderPlace.Projector,"",0,0,0,1280,0);
        (Level,planned) = (-1,false);
    }

    /// Every second, and after a change of the preset. known: where this preset worked last time. plan: the prediction,
    /// which knows more than that. It can come later than the preset.
    public void Update(string preset,RenderPlace? known,bool compute,bool stream,long now,PresetPlan? plan = null)
    {
        if (plan != null) known = plan.Place;
        if (now >= narrowUntil) narrowest = 1280;
        Width = Math.Min(Preferred,narrowest);
        bool video = stream && now >= videoAgain;
        if (preset != id)
        {
            id = preset;
            retry = 0;
            learned = known != null;
            Begin();
        }
        else if (plan != null && !planned && Place == RenderPlace.Projector) Begin();
        else if (retry != 0 && now >= retry)
        {
            retry = 0;
            if (plan == null) known = null;
            Begin();
        }
        void Begin()
        {
            planned = plan != null;
            Level = plan?.Level ?? -1;
            Set(known ?? RenderPlace.Projector,plan?.Reason ?? (known == null ? "" : "as last time"),now);
        }
        // The receiver or the network cannot do it at present.
        if (Place == RenderPlace.Video && !video) Set(compute ? RenderPlace.Computer : RenderPlace.Projector,"video is not available",now);
        if (Place == RenderPlace.Computer && !compute)
            Set(video && learned ? RenderPlace.Video : RenderPlace.Projector,"computing here is not available",now);
    }

    /// Whether another place is left when the present one is too slow.
    public bool CanMove(bool compute,bool stream,long now) =>
        Place == RenderPlace.Projector && compute || Place != RenderPlace.Video && stream && now >= videoAgain;

    /// The present place is too slow. passing: the cause is not the preset, so try the projector again later.
    /// Returns whether the preset moved.
    public bool Slow(bool compute,bool stream,bool passing,string reason,long now)
    {
        if (!CanMove(compute,stream,now)) return false;
        Set(Place == RenderPlace.Projector && compute ? RenderPlace.Computer : RenderPlace.Video,reason,now);
        if (passing) retry = now+120000;
        else if (retry == 0) learned = true;
        return true;
    }
    /// Whether the place says something about the preset, for the next time.
    public bool Learned => learned && retry == 0;

    /// One report of the receiver about two seconds of drawing. Returns whether the preset moved.
    public bool Report(PresetReport report,bool compute,bool stream,long now)
    {
        // A move takes a moment, and the first seconds load shaders.
        if (report.Id != id || Place == RenderPlace.Video) return false;
        if (report.Failed)
        {
            // Its graphics driver rejects the preset. This computer can still draw it.
            if (!stream || now < videoAgain) return false;
            if (retry == 0) learned = true;
            Set(RenderPlace.Video,"the projector cannot draw this preset",now);
            return true;
        }
        if (now-placed < 1000) return false;
        // Far below the target the graphics unit is too slow, so that computing here cannot help.
        if (report.Heavy && report.Heat == 0 && report.Target > 0 && report.Fps*3 < report.Target && stream && now >= videoAgain)
        {
            if (retry == 0) learned = true;
            Set(RenderPlace.Video,"much too slow for the projector",now);
            return true;
        }
        if (now-placed < 2000) return false;
        if (report.Heat > 0) return Slow(compute,stream,true,"the projector is hot",now);
        if (report.Heavy) return Slow(compute,stream,false,"too slow for the projector",now);
        // Here the projector has time left, but the frames do not arrive.
        missing = Place == RenderPlace.Computer && report.Target > 0 && report.Fps < report.Target*4/5 ? missing+1 : 0;
        return missing >= 3 && Slow(compute,stream,true,"frames arrive late",now);
    }

    /// The traffic of the picture to the receiver in kbit/s, every second.
    public bool Traffic(double rate,bool compute,bool stream,long now)
    {
        if (Priority != RenderPriority.Network || Place != RenderPlace.Computer || now-placed < 5000) return false;
        return rate > 2800 && Slow(compute,stream,false,"video needs less network",now);
    }

    /// The receiver's report about two seconds of video.
    public bool Video(int width,int fps,int late,int heat,bool compute,long now)
    {
        if (Place != RenderPlace.Video || width != Width || now-placed < 5000) return false;
        missing = heat < 2 && (fps < 24 || late > 6) ? missing+1 : 0;
        if (missing < 3) return false;
        missing = 0;
        placed = now;
        int index = Array.IndexOf(Widths,Width);
        if (index > 0)
        {
            narrowUntil = now+300000;
            Width = narrowest = Widths[index-1];
            Reason = "smaller video for this network";
            return true;
        }
        videoAgain = now+300000;
        Set(compute ? RenderPlace.Computer : RenderPlace.Projector,"the network is too slow for video",now);
        return true;
    }

    void Set(RenderPlace place,string reason,long now)
    {
        missing = 0;
        placed = now;
        (Place,Reason) = (place,reason);
    }
}
