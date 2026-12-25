namespace MusicSync;

/// One encoded video for one or several projectors, which all get the same frames for the same moment.
public sealed class VideoGroup(Projector[] receivers)
{
    volatile Projector[] receivers = receivers;
    // These have every frame since a key frame. The others wait for the next one.
    readonly HashSet<Projector> flowing = [];
    /// Can change while frames are on their way.
    public Projector[] Receivers { get => receivers; set => receivers = value; }

    /// Returns whether somebody took the frame. For one thread.
    public bool Send(int width,byte[] frame,long at,bool key)
    {
        var all = receivers;
        bool sent = false;
        flowing.IntersectWith(all);
        foreach (var receiver in all)
        {
            // One that joins or has lost a frame cannot use the frames that depend on it.
            if (!key && !flowing.Contains(receiver)) continue;
            if (receiver.VideoFrame(width,frame,at)) { flowing.Add(receiver); sent = true; }
            else flowing.Remove(receiver);
        }
        return sent;
    }
}
