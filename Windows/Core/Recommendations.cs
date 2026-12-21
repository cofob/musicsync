using System.Text.Json;

namespace MusicSync;

public record Suggestions(string[][] Playlists,Dictionary<string,string[]> Similar,string[] Dislikes,string Salt);

public sealed partial class Library
{
    readonly object feedbackLock = new();
    HashSet<string>? rejected;
    string Rejections => Path.Combine(Folder,"rejected.json");

    HashSet<string> ReadFeedback()
    {
        if (rejected != null) return rejected;
        try { return rejected = File.Exists(Rejections) ? JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(Rejections)) ?? [] : []; }
        catch (JsonException) { return rejected = []; }
    }

    public bool Rejected(string id)
    {
        lock (feedbackLock) return ReadFeedback().Contains(id);
    }

    public void SetRejected(string id,bool value)
    {
        lock (feedbackLock)
        {
            var next = new HashSet<string>(ReadFeedback());
            if (value) next.Add(id);
            else next.Remove(id);
            UserPreferences.Write(Rejections,next);
            rejected = next;
        }
    }

    public Suggestions Suggestions(string salt = "",Dictionary<string,string[]>? similar = null)
    {
        string[] dislikes;
        lock (feedbackLock) dislikes = ReadFeedback().ToArray();
        // Keep listening offline. Only memberships already mirrored on this PC are used.
        var lists = (SavedPlaylists() ?? []).Select(p => SavedTracks(p.Id))
            .OfType<Song[]>().Select(tracks => tracks.Select(t => t.Id).ToArray()).ToArray();
        return new(lists,similar ?? [],dislikes,salt);
    }
}
