namespace MusicSync;

// Each play has its own clock. A seek, mixer handoff or paused position
// cannot count as time listened. The scrobble threshold is independent of
// the final history entry, which includes short plays and the rest of a song.
public sealed class PlayRecorder
{
    readonly Song track;
    readonly long startedAt;
    readonly string source;
    double previous;
    bool submitted;
    public double Seconds { get; private set; }

    public PlayRecorder(Song song,double position,long start,string source = "other")
    {
        track = song;
        startedAt = start;
        this.source = source;
        previous = position;
    }

    public void Seek(double position) => previous = position;

    public void Observe(double position,double speed = 1)
    {
        if (!double.IsFinite(position) || position < 0) return;
        double step = position-previous;
        if (step > 0 && step < 2*Math.Max(1,speed)) Seconds += step;
        previous = position;
    }

    public Library.Listen? History => Seconds >= 1 ? new(track.Id,startedAt,Seconds,track.Duration,source) : null;

    public Library.Listen? TakeScrobble()
    {
        if (submitted || track.Duration <= 0 || Seconds < Math.Min(240,track.Duration/2d)) return null;
        submitted = true;
        return new(track.Id,startedAt,Seconds,track.Duration);
    }
}
