namespace MusicSync;

/// The bitrate of the video. A fixed one stays. The automatic one follows the size and the priority, and gives way first
/// when the network or the receiver cannot keep up.
public sealed class VideoRate
{
    /// The settings in kbit/s. 0: automatic.
    public static readonly int[] Choices = [0,1000,1500,2500,4000,6000,8000,12000,16000,20000];
    double share = 1;
    int bad;
    long changed;

    public static int Automatic(int width,RenderPriority priority)
    {
        int size = width >= 1280 ? 2 : width >= 854 ? 1 : 0;
        int[] rates = priority switch {
            RenderPriority.Picture => [4000,8000,14000],
            RenderPriority.Network => [1200,2000,3500],
            _ => [2500,4000,7000]
        };
        return rates[size];
    }
    public int Kilobits(int setting,int width,RenderPriority priority) =>
        setting > 0 ? Math.Clamp(setting,500,50000) : (int)(Automatic(width,priority)*share);
    /// The x264 quality at which more bits do not show. The bitrate stays the limit.
    public static int Quality(RenderPriority priority) => priority switch { RenderPriority.Picture => 16, RenderPriority.Network => 23, _ => 19 };

    /// About two seconds of video. Returns whether the bitrate changed. Exhausted: a lower one would not help.
    public bool Report(int fps,int late,int heat,int setting,long now)
    {
        bool poor = heat < 2 && (fps < 24 || late > 6);
        bad = poor ? bad+1 : 0;
        if (setting > 0) { Exhausted = bad >= 3; return false; }
        if (poor && bad >= 2 && now-changed > 5000)
        {
            if (share < .5) { Exhausted = bad >= 3; return false; }
            share *= .7;
            changed = now;
            bad = 0;
            return true;
        }
        // Try more after two good minutes.
        if (!poor && share < 1 && now-changed > 120000)
        {
            share = Math.Min(1,share/.7);
            changed = now;
            return true;
        }
        return false;
    }
    public bool Exhausted { get; private set; }
    public void Reset() { (share,bad,changed,Exhausted) = (1,0,0,false); }
}
