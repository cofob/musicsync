namespace MusicSync;

public record ServerQueue(Song[] Songs,int Index,double Seconds,DateTimeOffset? Changed,string Client)
{
    public Song? Track => Songs.ElementAtOrDefault(Index);
    public bool Offer(string? local,double elapsed,DateTimeOffset? handled,string? saved,double savedSeconds)
    {
        if (Track == null || Changed == null || Track.Id.Length == 0) return false;
        return Swift.Run("handoff",[],handoff:new {
            current = Track.Id, changedBy = Client, position = Seconds, changed = Changed?.ToUnixTimeMilliseconds()/1000d,
            local, elapsed, handled = handled?.ToUnixTimeMilliseconds()/1000d,lastSong = saved,lastPosition = savedSeconds
        }).Status == 1;
    }

    public static Song[] Window(List<Song> queue,int position)
    {
        int start = Math.Max(0,Math.Min(position-20,queue.Count-200));
        return queue.Skip(start).Take(200).ToArray();
    }
}

public sealed partial class Library
{
    string HandoffFile => Path.Combine(Folder,"queue-handoff.json");
    public record Handoff(bool AutoSave = false,DateTimeOffset? Handled = null);
    public Handoff HandoffSettings() => Cached<Handoff>(HandoffFile) ?? new();
    public void HandoffSettings(Handoff value) => UserPreferences.Write(HandoffFile,value);
}
