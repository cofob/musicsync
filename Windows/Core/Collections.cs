using System.Text.Json;
using System.Text.Json.Nodes;

namespace MusicSync;

public record ArtistDetail(string Biography,string[] Top,string[] Similar)
{
    public static string Text(string value)
    {
        if (value.Length > 65536) value = value[..65536];
        var text = System.Text.RegularExpressions.Regex.Replace(value,"<[^>]*>"," ",
            System.Text.RegularExpressions.RegexOptions.NonBacktracking);
        return string.Join(" ",System.Net.WebUtility.HtmlDecode(text).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
    }
}

public record CollectionIndex(Dictionary<string,string> Portraits,HashSet<string> Albums,HashSet<string> Artists)
{
    public static CollectionIndex Empty => new([],[],[]);

    public static async Task<Dictionary<string,string>> ReadPortraits(Server server)
    {
        var index = (await server.Call("getArtists"))["artists"]?["index"];
        var result = new Dictionary<string,string>();
        foreach (var artist in index.Rows().SelectMany(group => group["artist"].Rows()))
            if (artist.Str("coverArt") is { Length: >0 } image)
            {
                if (artist.Str("id") is { Length: >0 } id) result[id] = image;
                if (artist.Str("name") is { Length: >0 } name) result.TryAdd("name:"+name,image);
            }
        return result;
    }

    public static async Task<(HashSet<string> Songs,HashSet<string> Albums,HashSet<string> Artists)> Starred(Server server)
    {
        var rows = (await server.Call("getStarred2"))["starred2"] ?? throw new InvalidDataException("This server did not return favorites.");
        HashSet<string> Ids(string type) => rows[type].Rows().Select(r => r.Str("id")).Where(id => id != "").ToHashSet();
        return (Ids("song"),Ids("album"),Ids("artist"));
    }
}

public sealed partial class Library
{
    string CollectionsFile => Path.Combine(Folder,"collections.json");
    string ArtistFile(string id) => Path.Combine(Folder,"artist-"+Server.Hash(id)+".json");

    static T? Cached<T>(string file) where T:class
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public CollectionIndex Collections() => Cached<CollectionIndex>(CollectionsFile) is
        { Portraits:not null,Albums:not null,Artists:not null } value ? value : CollectionIndex.Empty;
    public void SaveCollections(CollectionIndex index) => UserPreferences.Write(CollectionsFile,index);

    public async Task<ArtistDetail> Artist(Server account,string id,string name)
    {
        string file = ArtistFile(id.Length > 0 ? id : name);
        var cached = Cached<ArtistDetail>(file) ?? new("",[],[]);
        async Task<JsonNode?> Request(string method,string field,params (string,string)[] args)
        {
            try { return (await account.Call(method,args))[field]; }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException) { return null; }
        }
        var topTask = Request("getTopSongs","topSongs",("artist",name),("count","9"));
        var info = id.Length == 0 ? null : await Request("getArtistInfo2","artistInfo2",("id",id),("count","16"));
        var top = await topTask;
        string[] Values(JsonNode? entries,string key) =>
            entries.Rows().Select(entry => entry.Str(key)).Where(s => s != "").Distinct().ToArray();
        var result = new ArtistDetail(info == null ? cached.Biography : ArtistDetail.Text(info.Str("biography")),
            top == null ? cached.Top : Values(top["song"],"id"),
            info == null ? cached.Similar : Values(info["similarArtist"],"name"));
        try { if (info != null || top != null) UserPreferences.Write(file,result); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return result;
    }
}
