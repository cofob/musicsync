using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MusicSync;

public record Song(string Id, string Title, string Artist = "", string Album = "", string AlbumId = "",
    string Genre = "", int Duration = 0, int Track = 0, int Year = 0, int Rating = 0, int Plays = 0,
    bool Favorite = false, string Cover = "", string Suffix = "", string? Location = null, long? Size = null, double Gain = 0, string ArtistId = "", int Disc = 0, string AlbumArtist = "", string Created = "", string LastPlayed = "",
    double? AlbumGain = null,double? TrackPeak = null,double? AlbumPeak = null,int BitRate = 0,string ServerPath = "",string EpisodeId = "",string ChannelId = "",bool Compilation = false)
{
    public override string ToString() => $"{Title}, {Artist}, {Album}";
    public string TrackLabel => Track <= 0 ? "—" : Disc > 1 ? $"{Disc}.{Track}" : Track.ToString();
    public string Label => $"{Artist}   ·   {Album}";
    public string Length => MusicTime.Clock(Duration);
    public string Key => $"{Artist}\u001f{Title}\u001f{Album}";
    static double? ReplayGain(JsonNode n,string field) => double.TryParse(n["replayGain"]?[field]?.ToString(),
        System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out double v) && double.IsFinite(v) ? v : null;
    public static Song Parse(JsonNode n) => new(n.Str("id"), n.Str("title"), n.Str("artist"), n.Str("album"),
        n.Str("albumId"), n.Str("genre"), n.Num("duration"), n.Num("track"), n.Num("year"), n.Num("userRating"),
        n.Num("playCount"), n["starred"] != null, n.Str("coverArt"), n.Str("suffix"), Gain: ReplayGain(n,"trackGain") ?? 0, ArtistId: n.Str("artistId"),
        Size: long.TryParse(n.Str("size"),out long bytes) && bytes > 0 ? bytes : null,
        BitRate:n.Num("bitRate"),ServerPath:n.Str("path"),Disc: n.Num("discNumber"), AlbumArtist: n.Str("albumArtist"), Created: n.Str("created"), LastPlayed: n.Str("played"),
        AlbumGain: ReplayGain(n,"albumGain"),TrackPeak: ReplayGain(n,"trackPeak"),AlbumPeak: ReplayGain(n,"albumPeak"),
        Compilation: bool.TryParse(n.Str("isCompilation"),out var compilation) && compilation);
}

public static class Fields
{
    public static string Str(this JsonNode n, string key) => n[key]?.ToString() ?? "";
    public static int Num(this JsonNode n, string key) => int.TryParse(n.Str(key), out var x) ? x : 0;
    public static IEnumerable<JsonNode> Rows(this JsonNode? n) => n is JsonArray a ? a.OfType<JsonNode>() : [];
}

public sealed class Server
{
    readonly HttpClient http;
    readonly string root, user, password;
    public string Account { get; }
    public string Username => user;
    public string HostName => new Uri(root).Host;
    public bool PublicDemo => root.Equals("https://demo.navidrome.org",StringComparison.OrdinalIgnoreCase) && user == "demo";
    public static Server NavidromeDemo() => new("https://demo.navidrome.org","demo","demo");

    public Server(string address, string user, string password, HttpClient? client = null)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.UserInfo + uri.Query + uri.Fragment != "" ||
            string.IsNullOrWhiteSpace(user)) throw new ArgumentException("Enter a server URL and username.");
        root = uri.AbsoluteUri.TrimEnd('/');
        this.user = user;
        this.password = password;
        Account = Hash(root + "\n" + user);
        http = client ?? Shared;
    }

    static readonly HttpClient Shared = new(new HttpClientHandler { AllowAutoRedirect = false });
    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public Uri Url(string action, params (string Key, string Value)[] args)
    {
        string salt = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        string token = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(password + salt)));
        (string Key, string Value)[] auth = [("u",user),("s",salt),("t",token),("v","1.16.1"),("c","MusicSync"),("f","json")];
        return new($"{root}/rest/{action}.view?" + string.Join("&", auth.Concat(args).Select(p =>
            Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value))));
    }

    public int RequestSeconds { get; set; } = 100;
    public Uri Stream(Song song,string? format,int bitrate) => format is "aac" or "mp3"
        ? Url("stream",("id",song.Id),("format",format),("maxBitRate",bitrate.ToString()))
        : Url("stream",("id",song.Id));

    public Task<JsonNode> Call(string action, params (string,string)[] args) =>
        Request(action,TimeSpan.FromSeconds(Math.Clamp(RequestSeconds,5,100)),args);

    public Task<JsonNode> CallAsync(string action,CancellationToken cancel,params (string,string)[] args) =>
        Request(action,TimeSpan.FromSeconds(Math.Clamp(RequestSeconds,5,100)),args,cancel);

    public async Task<string[]> SimilarSongs(string id)
    {
        try
        {
            var response = await Request("getSimilarSongs2",TimeSpan.FromSeconds(3),[("id",id),("count","50")]);
            return response["similarSongs2"]?["song"].Rows().Select(s => s.Str("id"))
                .Where(s => s.Length > 0).Distinct().Take(50).ToArray() ?? [];
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidDataException or JsonException or InvalidOperationException)
        { return []; }
    }

    async Task<JsonNode> Request(string action,TimeSpan deadline,(string,string)[] args,CancellationToken cancel = default)
    {
        if (PublicDemo && !action.StartsWith("get",StringComparison.Ordinal) && action is not ("ping" or "search3"))
            throw new InvalidOperationException("The shared Navidrome demo is read-only in MusicSync.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(deadline);
        // Preserve the full order, including repeated song IDs, in a single
        // request even for playlists longer than the server's URL limit.
        bool form = action is "createShare" or "createPlaylist" or "updatePlaylist" or "savePlayQueue" or "star" or "unstar"
            && (args.Length > 24 || args.Sum(p => (long)p.Item1.Length + p.Item2.Length) > 1600);
        using var request = new HttpRequestMessage(form ? HttpMethod.Post : HttpMethod.Get,form ? Url(action) : Url(action,args));
        if (form) request.Content = new FormUrlEncodedContent(args.Select(p => KeyValuePair.Create(p.Item1,p.Item2)));
        using var response = await http.SendAsync(request,timeout.Token);
        response.EnsureSuccessStatusCode();
        var body = (await response.Content.ReadFromJsonAsync<JsonNode>(timeout.Token))?["subsonic-response"];
        if (body?["status"]?.ToString() != "ok")
            throw new InvalidDataException(body?["error"]?["message"]?.ToString() ?? "Invalid Subsonic response");
        return body;
    }

    public async Task<ServerQueue> LoadQueue()
    {
        var state = (await Call("getPlayQueue"))["playQueue"];
        var entries = state?["entry"].Rows().Select(Song.Parse).ToArray() ?? [];
        int index = Array.FindIndex(entries, s => s.Id == state?.Str("current"));
        var changed = index >= 0 && DateTimeOffset.TryParse(state?.Str("changed"),out var date) ? date : (DateTimeOffset?)null;
        long.TryParse(state?.Str("position"),out var ms);
        double seconds = index < 0 ? 0 : Math.Clamp(ms/1000d,0,Math.Max(0,entries[index].Duration > 0 ? entries[index].Duration : int.MaxValue));
        return new(entries,Math.Max(0,index),seconds,changed,state?.Str("changedBy") ?? "");
    }

    public Task SaveQueue(IEnumerable<Song> songs, Song current, double seconds) =>
        Call("savePlayQueue", songs.Select(s => ("id",s.Id)).Append(("current",current.Id))
            .Append(("position",((long)Math.Max(0,seconds*1000)).ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray());

    public async Task<List<Song>> Mirror(Action<int> progress,CancellationToken cancel = default)
    {
        var songs = new Dictionary<string, Song>();
        for (int offset = 0; ; )
        {
            var page = await CallAsync("search3",cancel, ("query",""), ("artistCount","0"), ("albumCount","0"),
                ("songCount","500"), ("songOffset",offset.ToString()));
            var rows = page["searchResult3"]?["song"].Rows().ToArray() ?? [];
            if (rows.Length == 0) break;
            int before = songs.Count;
            foreach (var row in rows)
            {
                var song = Song.Parse(row);
                if (song.Id == "") throw new InvalidDataException("Missing track ID");
                songs[song.Id] = song;
            }
            if (songs.Count == before) throw new InvalidDataException("Server repeated the same page.");
            offset += rows.Length;
            progress(songs.Count);
        }
        return [.. songs.Values];
    }

    public Task<byte[]> Cover(string id) => Cover(id, CancellationToken.None);

    public Task<byte[]> Cover(string id, CancellationToken token) =>
        http.GetByteArrayAsync(Url("getCoverArt",("id",id),("size","512")),token);

    public async Task Download(Song song, string path, CancellationToken token = default, Uri? playbackStream = null,long? maximumBytes = null,
        Action<long,long?>? progress = null,Func<ReadOnlyMemory<byte>,Task>? received = null)
    {
        using var response = await http.GetAsync(playbackStream ?? Url("download", ("id", song.Id)), HttpCompletionOption.ResponseHeadersRead,token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentType?.MediaType is "application/json" or "text/xml" or "text/html")
            throw new InvalidDataException("Server did not return audio.");
        string tmp = path + "." + Guid.NewGuid() + ".part";
        try
        {
            await using (var stream = File.Create(tmp))
            {
                if (maximumBytes != null || progress != null || received != null)
                {
                    long? total = response.Content.Headers.ContentLength;
                    if (total > maximumBytes) throw new InvalidDataException("Audio is too large for analysis.");
                    await using var body = await response.Content.ReadAsStreamAsync(token);
                    var block = new byte[65536];
                    int size;
                    while ((size = await body.ReadAsync(block,token)) > 0)
                    {
                        if (stream.Length + size > maximumBytes) throw new InvalidDataException("Audio is too large for analysis.");
                        await stream.WriteAsync(block.AsMemory(0,size),token);
                        progress?.Invoke(stream.Length,total);
                        if (received != null) await received(block.AsMemory(0,size));
                    }
                }
                else await response.Content.CopyToAsync(stream,token);
                if (stream.Length == 0) throw new InvalidDataException("Empty download.");
            }
            File.Move(tmp, path, true);
        }
        finally { File.Delete(tmp); }
    }
}
