using System.Text.Json;

namespace MusicSync;

public record DownloadRule(bool IsOn = false,double BudgetGB = 2);

public sealed record OfflineRules
{
    public DownloadRule Favorites { get; init; } = new();
    public DownloadRule Mixes { get; init; } = new();
    public DownloadRule MostPlayed { get; init; } = new();
    public DownloadRule RecentAlbums { get; init; } = new();
    public DownloadRule Playlists { get; init; } = new();
    public int MostPlayedCount { get; init; } = 100;
    public int RecentDays { get; init; } = 30;
    public string[] PlaylistIDs { get; init; } = [];
    public double BudgetGB { get; init; } = 10;
    public bool UnmeteredOnly { get; init; } = true;
    public bool PowerOnly { get; init; }
    public bool PauseWhileStreaming { get; init; } = true;

    public static readonly Dictionary<string,string> Labels = new()
    {
        ["favorites"] = "Favorites", ["mixes"] = "Made for You", ["mostPlayed"] = "Most played",
        ["recentAlbums"] = "Recently added albums", ["playlists"] = "Selected playlists"
    };

    public DownloadRule Get(string key) => key switch
    {
        "favorites" => Favorites, "mixes" => Mixes, "mostPlayed" => MostPlayed,
        "recentAlbums" => RecentAlbums, "playlists" => Playlists, _ => throw new ArgumentOutOfRangeException(nameof(key))
    };

    public OfflineRules With(string key,DownloadRule rule) => key switch
    {
        "favorites" => this with { Favorites = rule }, "mixes" => this with { Mixes = rule },
        "mostPlayed" => this with { MostPlayed = rule }, "recentAlbums" => this with { RecentAlbums = rule },
        "playlists" => this with { Playlists = rule }, _ => throw new ArgumentOutOfRangeException(nameof(key))
    };

    public bool Enabled => Labels.Keys.Any(k => Get(k).IsOn);

    public string? Wait(bool connected,bool metered,bool onPower,bool streaming)
    {
        if (!connected) return "Waiting for a network";
        if (UnmeteredOnly && metered) return "Waiting for an unmetered network";
        if (PowerOnly && !onPower) return "Waiting for AC power";
        return PauseWhileStreaming && streaming ? "Paused during streaming" : null;
    }

    public Dictionary<string,string[]> Candidates(Song[] tracks,Library.Listen[] history,HashSet<string> favoriteAlbums,
        Dictionary<string,Song[]> playlists,DateTimeOffset now,Suggestions? suggestions = null)
    {
        var groups = new Dictionary<string,string[]>();
        if (Favorites.IsOn)
            groups["favorites"] = tracks.Where(s => s.Favorite).Concat(tracks.Where(s => favoriteAlbums.Contains(s.AlbumId)))
                .Select(s => s.Id).Distinct().ToArray();
        if (RecentAlbums.IsOn)
        {
            var cutoff = now.AddDays(-Math.Clamp(RecentDays,1,3650));
            groups["recentAlbums"] = tracks.GroupBy(s => s.AlbumId.Length > 0 ? s.AlbumId : s.AlbumArtist+"\t"+s.Album)
                .Select(g => (Songs:g, Added:g.Max(s => DateTimeOffset.TryParse(s.Created,out var date) ? date : DateTimeOffset.MinValue)))
                .Where(g => g.Added >= cutoff).OrderByDescending(g => g.Added).Take(500)
                .SelectMany(g => g.Songs.OrderBy(s => s.Disc).ThenBy(s => s.Track)).Select(s => s.Id).ToArray();
        }
        if (MostPlayed.IsOn)
        {
            var stats = history.GroupBy(e => e.Id).ToDictionary(g => g.Key,g => (Count:g.Count(),Last:g.Max(e => e.Time)));
            groups["mostPlayed"] = tracks.Select(s => (s.Id,Count:Math.Max(s.Plays,stats.GetValueOrDefault(s.Id).Count),
                Last:stats.GetValueOrDefault(s.Id).Last)).Where(s => s.Count > 0).OrderByDescending(s => s.Count)
                .ThenByDescending(s => s.Last).ThenBy(s => s.Id,StringComparer.Ordinal)
                .Take(Math.Clamp(MostPlayedCount,1,10000)).Select(s => s.Id).ToArray();
        }
        if (Playlists.IsOn) groups["playlists"] = PlaylistIDs.SelectMany(id => playlists.GetValueOrDefault(id) ?? [])
            .Select(s => s.Id).ToArray();
        if (Mixes.IsOn)
        {
            var mixes = Swift.Run("mixes",tracks,history:history,suggestions:suggestions);
            var lists = (mixes.Made ?? []).Select(key => mixes.Groups![key]).ToArray();
            groups["mixes"] = Enumerable.Range(0,lists.Select(l => l.Length).DefaultIfEmpty().Max())
                .SelectMany(i => lists.Where(l => i < l.Length).Select(l => l[i])).ToArray();
        }
        return groups;
    }

    public Dictionary<string,string[]> Select(Dictionary<string,string[]> candidates,Dictionary<string,long> costs,
        Dictionary<string,long> last,long? freeDisk,long onDisk) =>
        Swift.Run("downloads",[],offline:new { settings = this, candidates, costs, last, freeDisk, onDisk }).Groups
            ?? throw new InvalidDataException("Smart downloads require the MusicSync Swift library.");

    public static long Estimate(Song song,OfflineOptions options)
    {
        if (options.Format == null && song.Size > 0) return song.Size.Value;
        int rate = options.Format != null ? options.Bitrate : song.BitRate > 0 ? song.BitRate : 320;
        return (long)Math.Clamp(rate,8,100000) * (song.Duration > 0 ? song.Duration : 240) * 125;
    }
}

public record OfflinePin(string Id,string Title,string[] SongIds);
public record OfflineRow(Song Song,long Bytes,bool Manual,string[] Rules,string[] Pins)
{
    public bool ByUser => Manual || Pins.Length > 0;
}

sealed class OfflineIndex
{
    public OfflineRules Rules { get; set; } = new();
    public Dictionary<string,Song> Known { get; set; } = [];
    public Dictionary<string,string[]> Matches { get; set; } = [];
    public Dictionary<string,OfflinePin> Pins { get; set; } = [];
    // Only IDs created exclusively by a smart rule may be retired by that rule.
    // Unknown files and music kept explicitly always belong to the listener.
    public HashSet<string> Managed { get; set; } = [];
    public DateTimeOffset? LastUpdate { get; set; }

    public static OfflineIndex Load(string path)
    {
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<OfflineIndex>(File.ReadAllText(path)) is
                { Rules: { PlaylistIDs: not null } rules, Known: not null, Pins: not null, Matches: not null, Managed: not null } index &&
                OfflineRules.Labels.Keys.All(k => rules.Get(k) != null)) return index;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }
}
