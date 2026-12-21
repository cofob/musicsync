using System.Text.Json;
using System.Text.Json.Nodes;

namespace MusicSync;

public record ServerPlaylist(string Id,string Name,string Cover,string Owner,string Comment,string Changed,
    int Count,int Duration,bool Public,bool ReadOnly)
{
    public static ServerPlaylist Parse(JsonNode node) => new(node.Str("id"),node.Str("name"),node.Str("coverArt"),
        node.Str("owner"),node.Str("comment"),node.Str("changed"),node.Num("songCount"),node.Num("duration"),
        bool.TryParse(node.Str("public"),out var shared) && shared,
        node["validUntil"] != null || bool.TryParse(node.Str("readonly"),out var locked) && locked);

    public bool CanEdit(Server account) => !account.PublicDemo && !ReadOnly && (Owner.Length == 0 || Owner == account.Username);

    public static async Task<ServerPlaylist[]> Read(Server account) =>
        (await account.Call("getPlaylists"))["playlists"]?["playlist"].Rows().Select(Parse)
            .Where(item => item.Id.Length != 0).DistinctBy(item => item.Id)
            .OrderBy(item => item.Name,StringComparer.CurrentCultureIgnoreCase).ToArray() ?? [];

    public async Task<Song[]> Tracks(Server account,CancellationToken cancel = default)
    {
        var node = (await account.CallAsync("getPlaylist",cancel,("id",Id)))["playlist"] ??
            throw new InvalidDataException("This playlist is no longer available.");
        if (node.Str("id") != "" && node.Str("id") != Id) throw new InvalidDataException("The server returned a different playlist.");
        var tracks = node["entry"].Rows().Select(Song.Parse).ToArray();
        if (node.Num("songCount") > tracks.Length || tracks.Any(s => s.Id.Length == 0))
            throw new InvalidDataException("The server returned an incomplete playlist.");
        return tracks;
    }

    // Reject a stale edit instead of replacing another client's new entries.
    public async Task ChangeOrder(Server account,Song[] before,int[] order)
    {
        if (!CanEdit(account)) throw new InvalidOperationException("This playlist is read-only.");
        if (order.Distinct().Count() != order.Length || order.Any(i => i < 0 || i >= before.Length))
            throw new InvalidDataException("Invalid playlist positions.");
        var current = await Tracks(account);
        if (!current.Select(s => s.Id).SequenceEqual(before.Select(s => s.Id)))
            throw new InvalidOperationException("This playlist changed on the server. Reopen it before editing.");
        if (order.Length < before.Length)
        {
            if (!order.SequenceEqual(order.Order())) throw new InvalidDataException("Remove songs separately from reordering.");
            var removed = Enumerable.Range(0,before.Length).Except(order).Reverse();
            await account.Call("updatePlaylist",[("playlistId",Id),..removed.Select(i => ("songIndexToRemove",i.ToString()))]);
        }
        else if (!order.SequenceEqual(Enumerable.Range(0,before.Length)))
            await account.Call("createPlaylist",[("playlistId",Id),..order.Select(i => ("songId",before[i].Id))]);
    }

    // Work in positions, not IDs. Two appearances of the same recording
    // are distinct entries. Drop targets refer to the unmodified playlist.
    public static int[] Move(int count,IEnumerable<int> positions,int before)
    {
        var moving = positions.Distinct().Order().ToArray();
        if (before < 0 || before > count || moving.Any(i => i < 0 || i >= count)) throw new ArgumentOutOfRangeException();
        var remaining = Enumerable.Range(0,count).Except(moving).ToList();
        remaining.InsertRange(before-moving.Count(i => i < before),moving);
        return remaining.ToArray();
    }
}

public sealed partial class Library
{
    string PlaylistFile(string? id = null) => Path.Combine(Folder,
        id == null ? "playlists.json" : "playlist-"+Server.Hash(id)+".json");

    static T[]? ReadPlaylistFile<T>(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T[]>(File.ReadAllText(file)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public ServerPlaylist[]? SavedPlaylists() => ReadPlaylistFile<ServerPlaylist>(PlaylistFile());
    public Song[]? SavedTracks(string id) => ReadPlaylistFile<Song>(PlaylistFile(id));
    public void SaveTracks(string id,Song[] entries) => UserPreferences.Write(PlaylistFile(id),entries);
    public void SavePlaylists(ServerPlaylist[] index) => UserPreferences.Write(PlaylistFile(),index);
}
