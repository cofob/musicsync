using System.Text.Json.Nodes;

namespace MusicSync;

public record PodcastEpisode(string Id,string Channel,string Title,string Description,string Status,DateTimeOffset? Published,
    string Cover,Song? Song)
{
    public static PodcastEpisode Parse(JsonNode row,string channel = "",string name = "",string cover = "")
    {
        string id = row.Str("id"), stream = row.Str("streamId"), title = row.Str("title");
        if (row.Str("channelId").Length > 0) channel = row.Str("channelId");
        if (title == "") title = "Episode";
        if (row.Str("coverArt") != "") cover = row.Str("coverArt");
        var metadata = MusicSync.Song.Parse(row);
        Song? song = stream == "" ? null : metadata with {
            Id = stream, Title = title, Cover = cover, EpisodeId = id, ChannelId = channel,
            Album = metadata.Album.Length > 0 ? metadata.Album : name,
            Artist = metadata.Artist.Length > 0 ? metadata.Artist : "Podcast",
            Genre = metadata.Genre.Length > 0 ? metadata.Genre : "Podcast", Created = row.Str("publishDate")
        };
        return new(id,channel,title,ArtistDetail.Text(row.Str("description")),row.Str("status"),
            DateTimeOffset.TryParse(row.Str("publishDate"),out var date) ? date : null,cover,song);
    }
}

public record PodcastChannel(string Id,string Name,string Description,string Cover,string Error,PodcastEpisode[] Episodes)
{
    public static PodcastChannel Parse(JsonNode node)
    {
        string id = node.Str("id"), name = node.Str("title"),cover = node.Str("coverArt");
        if (name == "") name = RadioStation.Web(node.Str("url"))?.IdnHost ?? "Podcast";
        var entries = node["episode"].Rows().Select(e => PodcastEpisode.Parse(e,id,name,cover))
            .OrderByDescending(e => e.Published).ToArray();
        return new(id,name,ArtistDetail.Text(node.Str("description")),cover,ArtistDetail.Text(node.Str("errorMessage")),entries);
    }
}

public record PodcastLibrary(PodcastChannel[] Channels,PodcastEpisode[] Latest)
{
    public static async Task<PodcastLibrary> Read(Server account)
    {
        var list = (await account.Call("getPodcasts",("includeEpisodes","false")))["podcasts"] ??
            throw new InvalidDataException("This server doesn’t provide podcasts.");
        var channels = list["channel"].Rows().Select(PodcastChannel.Parse).OrderBy(c => c.Name).ToArray();
        var byId = channels.DistinctBy(c => c.Id).ToDictionary(c => c.Id);
        PodcastEpisode[] newest = [];
        if (channels.Length > 0)
        {
            try
            {
                var response = await account.Call("getNewestPodcasts",("count","20"));
                newest = response["newestPodcasts"]?["episode"].Rows().Select(e =>
                {
                    var channel = byId.GetValueOrDefault(e.Str("channelId"));
                    return PodcastEpisode.Parse(e,channel?.Id ?? "",channel?.Name ?? "",channel?.Cover ?? "");
                }).OrderByDescending(e => e.Published).Take(20).ToArray() ?? [];
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or TaskCanceledException)
            { /* Some servers implement only getPodcasts. */ }
        }
        if (newest.Length == 0) newest = channels.SelectMany(c => c.Episodes).OrderByDescending(e => e.Published).Take(20).ToArray();
        return new(channels,newest);
    }

    public static async Task<PodcastChannel> Open(Server account,string id)
    {
        var response = await account.Call("getPodcasts",("includeEpisodes","true"),("id",id));
        return response["podcasts"]?["channel"].Rows().Where(c => c.Str("id") == id)
            .Select(PodcastChannel.Parse).FirstOrDefault() ?? throw new InvalidDataException("This podcast is no longer available.");
    }

    public static Task Subscribe(Server account,string feed)
    {
        if (RadioStation.Web(feed) == null) throw new InvalidDataException("Enter a valid HTTP or HTTPS feed address.");
        return account.Call("createPodcastChannel",("url",feed));
    }
}

// Save requests for one account run in order, even during rapid track changes.
// Local checkpoints survive unsupported endpoints and offline playback.
public sealed class Bookmarks
{
    readonly Server account;
    readonly string file;
    readonly Dictionary<string,long> positions;
    readonly HashSet<string> touched = [];
    Task pending = Task.CompletedTask;
    bool supported;
    public Task Pending => pending;

    public Bookmarks(Server server,Library db)
    {
        account = server;
        file = Path.Combine(db.Folder,"bookmarks.json");
        try { positions = File.Exists(file) ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,long>>(File.ReadAllText(file)) ?? [] : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { positions = []; }
    }

    public async Task Load()
    {
        if (account.PublicDemo) return;
        try
        {
            var data = (await account.Call("getBookmarks"))["bookmarks"];
            if (data == null) return;
            foreach (var key in positions.Keys.Where(k => !touched.Contains(k)).ToArray()) positions.Remove(key);
            foreach (var row in data["bookmark"].Rows())
                if (row["entry"]?.Str("id") is { Length: >0 } id && !touched.Contains(id) &&
                    long.TryParse(row.Str("position"),out var value) && value > 0) positions[id] = value;
            supported = true;
            SaveFile();
        }
        catch (Exception ex) when (ex is InvalidDataException or HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        { supported = false; }
    }

    public double Resume(Song song) => song is DeviceSong || !positions.TryGetValue(song.Id,out var ms) ? 0 : Swift.Resume(ms,song.Duration);

    public void Observe(Song song,double seconds)
    {
        if (song is DeviceSong || string.IsNullOrEmpty(song.Id)) return;
        var point = Swift.Bookmark(seconds,song.Duration);
        if (point >= 0) Set(song.Id,point);
    }

    public void Clear(string id) => Set(id,0);

    void Set(string id,long ms)
    {
        if (ms == positions.GetValueOrDefault(id)) return;
        if (ms == 0) positions.Remove(id);
        else positions[id] = ms;
        touched.Add(id);
        SaveFile();
        if (supported) pending = Upload(pending,id,ms);
    }

    void SaveFile()
    {
        try { UserPreferences.Write(file,positions); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    async Task Upload(Task previous,string song,long ms)
    {
        await previous.ConfigureAwait(false);
        try
        {
            if (ms == 0) await account.Call("deleteBookmark",("id",song)).ConfigureAwait(false);
            else await account.Call("createBookmark",("id",song),("position",ms.ToString())).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or TaskCanceledException or System.Text.Json.JsonException) { }
    }
}
