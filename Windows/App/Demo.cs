using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace MusicSync;

// Exercise the same HTTP, database, download and playback paths as a real account.
sealed partial class Demo
{
    public static bool Public => Environment.GetCommandLineArgs().Contains("--public-demo");
    public static bool Preview => Public && Environment.GetCommandLineArgs().Contains("--preview");
    public static string Profile => Preview ? "MusicSyncNavidromePreview" :
        Public ? "MusicSyncNavidromeDemo" : Enabled ? "MusicSyncDemo" : "MusicSync";
    public static bool Enabled => Environment.GetCommandLineArgs().Contains("--demo");
    public static string? TestVideo => Smoke.Enabled ? Environment.GetEnvironmentVariable("MUSICSYNC_TEST_VIDEO") : null;
    readonly WebApplication app;
    readonly Dictionary<string,object>[] tracks;
    sealed record DemoList(string Name,List<string> Ids,string Comment = "",bool Public = false);
    readonly Dictionary<string,DemoList> lists = new()
    {
        ["1"] = new("Late train", ["1","6","11","16","21"]),
        ["2"] = new("First light", ["4","13","18","24"])
    };
    readonly HashSet<string> favoriteAlbums = ["1","3"];
    readonly HashSet<string> favoriteArtists = ["Mira Vale"];
    readonly Dictionary<string,RadioStation> radio = [];
    sealed record DemoShare(string Id,string Url,string Description,DateTimeOffset Created,int VisitCount,object[] Entry,DateTimeOffset? Expires);
    readonly Dictionary<string,DemoShare> shares = [];
    readonly byte[][] covers;
    object? queue;
    string address = "";

    public Demo()
    {
        string[] artists = ["Low Atlas","Mira Vale","Paper Satellites","Low Atlas","Kite Avenue","Mira Vale"];
        string[] albums = ["Tidal Clock","Blue Hour","Orbit Maps","Headlands","Window Seat","Glass Garden"];
        string[] genres = ["Ambient","Downtempo","Electronic","Ambient","Electronic","Downtempo"];
        string[] titles = ["Sandbar","Intervals","Sea Glass","Undertow","After Rain","Platform Nine","Small Hours","Westbound",
            "Low Earth","Penumbra","Star Chart","Parallax","Salt Air","North Point","Overland","Ferry Lights",
            "Window Seat","Night Bus","Last Stop","Home Again","Iris","Winter Sun","Palm House","First Bloom"];
        SetupPodcasts();
        covers = Enumerable.Range(0,6).Select(Cover).ToArray();
        tracks = titles.Select((title,i) => new Dictionary<string,object> {
            ["id"] = (i+1).ToString(), ["title"] = title, ["album"] = albums[i/4], ["artist"] = artists[i/4],
            ["artistId"] = artists[i/4], ["albumId"] = (i/4+1).ToString(), ["coverArt"] = (i/4+1).ToString(),
            ["track"] = i >= 20 ? i%2+1 : i%4+1, ["discNumber"] = i >= 22 ? 2 : 1, ["genre"] = genres[i/4], ["duration"] = 32, ["year"] = 2020+i/4,
            ["playCount"] = i%7, ["userRating"] = i%6, ["suffix"] = "wav", ["bitRate"] = 1411,
            ["size"] = 5644844, ["path"] = artists[i/4]+"/"+albums[i/4]+"/"+title+".wav"
        }).ToArray();
        foreach (var t in tracks.Where((_,i) => i%5 == 0)) t["starred"] = DateTime.UtcNow;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(System.Net.IPAddress.Loopback,0));
        app = builder.Build();
        app.MapGet("/share/{id}",(string id) =>
        {
            lock (tracks)
            {
                if (!shares.TryGetValue(id,out var item) || item.Expires < DateTimeOffset.UtcNow) return Results.NotFound();
                shares[id] = item with { VisitCount = item.VisitCount+1 };
                var html = "<!doctype html><meta charset=utf-8><title>MusicSync</title><style>body{font:16px system-ui;max-width:640px;margin:6vh auto}audio{width:100%}</style><h1>"+
                    System.Net.WebUtility.HtmlEncode(item.Description)+"</h1><p>Local demo · This link works only on this computer.</p>";
                foreach (var song in item.Entry.OfType<Dictionary<string,object>>())
                    html += "<p>"+System.Net.WebUtility.HtmlEncode(song["title"].ToString())+"</p><audio controls preload=none src='/rest/stream.view?id="+
                        Uri.EscapeDataString(song["id"].ToString()!)+"'></audio>";
                return Results.Content(html,"text/html");
            }
        });
        app.MapGet("/rest/{action}.view", (string action, HttpContext h) => Handle(action,h.Request.Query));
        app.MapPost("/rest/{action}.view",async (string action,HttpContext context) =>
        {
            var form = await context.Request.ReadFormAsync();
            return Handle(action,new QueryCollection(form.ToDictionary(p => p.Key,p => p.Value)));
        });
    }

    public async Task<Server> Start()
    {
        await app.StartAsync();
        address = app.Urls.Single();
        foreach (var (title,index) in new[] { "Blue Hour FM","Tidal Radio","After Hours","The Listening Room" }.Select((s,i) => (s,i)))
        {
            string key = (index+1).ToString();
            radio[key] = new(key,title,address+"/rest/stream.view?id="+(index*4+1));
        }
        return new Server(address,"demo","demo");
    }

    public async Task Stop()
    {
        await app.StopAsync();
        await app.DisposeAsync();
    }

    public void RemoteQueue()
    {
        if (!Smoke.Enabled) throw new InvalidOperationException();
        lock (tracks) queue = new { entry = tracks.Take(6).ToArray(),current = "3",position = 7200,
            changed = DateTimeOffset.UtcNow,changedBy = "Studio laptop" };
    }

    IResult Handle(string action,IQueryCollection query)
    {
        string id = query["id"].FirstOrDefault() ?? "1";
        int i = int.TryParse(id,out int n) && n > 0 && n <= tracks.Length ? n-1 : 0;
        if (action == "stream" && id == "test-video" && TestVideo is { } path)
            return Results.File(path,"video/mp4",enableRangeProcessing:true);
        if (action is "stream" or "download") return Results.File(Audio(i),"audio/wav",enableRangeProcessing:true);
        if (action == "getCoverArt") return Results.File(covers[i%6],"image/png");
        lock (tracks)
        {
            var result = new Dictionary<string,object> { ["status"] = "ok", ["version"] = "1.16.1" };
            object[] Entries(IEnumerable<string?> ids) => ids.Select(key => tracks.FirstOrDefault(t => (string)t["id"] == key)).OfType<object>().ToArray();
            switch (action)
            {
                case "search3": result["searchResult3"] = new { song = query["songOffset"] == "0" ? tracks : [] }; break;
                case "getArtists":
                    result["artists"] = new { index = new[] { new { artist = tracks.DistinctBy(t => t["artistId"])
                        .Select(t => new { id = t["artistId"], name = t["artist"], coverArt = t["coverArt"] }) } } };
                    break;
                case "getArtistInfo2":
                    result["artistInfo2"] = new { biography = $"<b>{id}</b> blends layered percussion, tape loops &amp; field recordings. The music shifts between quiet ambient passages and propulsive electronic rhythms.",
                        similarArtist = new[] { new { name = "Mira Vale" },new { name = "Kite Avenue" } } };
                    break;
                case "getSimilarSongs2":
                    result["similarSongs2"] = new { song = tracks.Where(t => t["id"].ToString() != id && t["genre"].ToString() == tracks[i]["genre"].ToString()) };
                    break;
                case "getTopSongs": result["topSongs"] = new { song = tracks.Where(t => t["artist"].ToString() == query["artist"].ToString()).OrderByDescending(t => (int)t["playCount"]) }; break;
                case "getStarred2":
                    result["starred2"] = new { song = tracks.Where(t => t.ContainsKey("starred")),
                        album = favoriteAlbums.Select(id => new { id }),artist = favoriteArtists.Select(id => new { id }) };
                    break;
                case "star" or "unstar" when query.ContainsKey("artistId") || query.ContainsKey("albumId"):
                    bool artist = query.ContainsKey("artistId");
                    var set = artist ? favoriteArtists : favoriteAlbums;
                    var value = query[artist ? "artistId" : "albumId"].ToString();
                    if (action == "star") set.Add(value); else set.Remove(value);
                    break;
                case "getPlaylists":
                    result["playlists"] = new { playlist = lists.Select(l => new { id = l.Key, name = l.Value.Name,
                        owner = "demo", comment = l.Value.Comment, @public = l.Value.Public, songCount = l.Value.Ids.Count,
                        duration = l.Value.Ids.Count*32, coverArt = l.Value.Ids.FirstOrDefault() ?? "" }) };
                    break;
                case "getPlaylist" when lists.TryGetValue(id,out var list):
                    result["playlist"] = new { id, songCount = list.Ids.Count, entry = Entries(list.Ids) };
                    break;
                case "createPlaylist" when lists.TryGetValue(query["playlistId"].ToString(),out var prior):
                    prior.Ids.Clear();
                    prior.Ids.AddRange(query["songId"].OfType<string>());
                    break;
                case "createPlaylist":
                    var key = Guid.NewGuid().ToString();
                    lists[key] = new(query["name"].ToString(),query["songId"].OfType<string>().ToList());
                    result["playlist"] = new { id = key };
                    break;
                case "updatePlaylist" when lists.TryGetValue(query["playlistId"].ToString(),out var target):
                    foreach (var index in query["songIndexToRemove"].OfType<string>().Select(int.Parse).OrderDescending())
                        if (index >= 0 && index < target.Ids.Count) target.Ids.RemoveAt(index);
                    target.Ids.AddRange(query["songIdToAdd"].OfType<string>());
                    lists[query["playlistId"].ToString()] = target with {
                        Name = query.ContainsKey("name") ? query["name"].ToString() : target.Name,
                        Comment = query.ContainsKey("comment") ? query["comment"].ToString() : target.Comment,
                        Public = query.ContainsKey("public") ? query["public"] == "true" : target.Public };
                    break;
                case "deletePlaylist": lists.Remove(id); break;
                case "getVideos" when TestVideo != null:
                    result["videos"] = new { video = new[] { new { id = "test-video", title = "Sandbar", artist = "Low Atlas" } } };
                    break;
                case "getLyricsBySongId":
                    result["lyricsList"] = new { structuredLyrics = new[] { new Verses(true,0,[
                        new(0,tracks[i]["title"].ToString()!), new(4000,"Meet me at the water"), new(12000,"When the evening settles in"),
                        new(20000,"Watch the lights along the shore"), new(28000,"Fade into the blue")]) } }; break;
                case "getUser":
                    result["user"] = new { username = "demo",adminRole = true,podcastRole = true,shareRole = true,downloadRole = true }; break;
                case "getInternetRadioStations":
                    result["internetRadioStations"] = new { internetRadioStation = radio.Values.Select(s =>
                        new { id = s.Id,name = s.Name,streamUrl = s.Stream,homepageUrl = s.Home }) }; break;
                case "createInternetRadioStation": case "updateInternetRadioStation":
                    var stationKey = action == "createInternetRadioStation" ? Guid.NewGuid().ToString("N") : id;
                    radio[stationKey] = new(stationKey,query["name"].ToString(),query["streamUrl"].ToString(),query["homepageUrl"].ToString());
                    break;
                case "deleteInternetRadioStation": radio.Remove(id); break;
                case "getPodcasts" or "getNewestPodcasts" or "createPodcastChannel" or "deletePodcastChannel"
                    or "deletePodcastEpisode" or "downloadPodcastEpisode" or "createBookmark" or "getBookmarks" or "deleteBookmark":
                    PodcastRequest(action,query,result);
                    break;
                case "savePlayQueue": queue = new { entry = Entries(query["id"]), current = query["current"].ToString(), position = query["position"].ToString(), changed = DateTimeOffset.UtcNow, changedBy = "MusicSync" }; break;
                case "getPlayQueue" when queue != null: result["playQueue"] = queue; break;
                case "star": tracks[i]["starred"] = DateTime.UtcNow; break;
                case "unstar": tracks[i].Remove("starred"); break;
                case "setRating": tracks[i]["userRating"] = query["rating"].ToString(); break;
                case "getShares": result["shares"] = new { share = shares.Values.ToArray() }; break;
                case "deleteShare": shares.Remove(id); break;
                case "createShare":
                    string shareID = Guid.NewGuid().ToString("N");
                    var data = new DemoShare(shareID,address+"/share/"+shareID,query["description"].ToString(),
                        DateTimeOffset.UtcNow,0,Entries(query["id"]),
                        long.TryParse(query["expires"],out var expiry) ? DateTimeOffset.FromUnixTimeMilliseconds(expiry) : null);
                    shares.Add(shareID,data);
                    result["shares"] = new { share = new[] { data } };
                    break;
                case "jukeboxControl":
                    result["status"] = "failed"; result["error"] = new { message = "Unavailable on the demo server." }; break;
            }
            return Results.Bytes(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
                new Dictionary<string,object> { ["subsonic-response"] = result },System.Text.Json.JsonSerializerOptions.Web),"application/json");
        }
    }

    static byte[] Cover(int i)
    {
        using var bitmap = new Bitmap(400,400);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Color[] colors = [Color.Teal,Color.RoyalBlue,Color.Indigo,Color.DarkOliveGreen,Color.IndianRed,Color.DarkOrchid];
        using var gradient = new LinearGradientBrush(new Rectangle(0,0,400,400),colors[i],Color.MidnightBlue,45+i*34f);
        g.FillRectangle(gradient,0,0,400,400);
        g.FillEllipse(Brushes.PeachPuff,45+i*32,55+i%3*32,130,130);
        using var pen = new Pen(Color.FromArgb(170,Color.White),3);
        for (int j=0;j<20;j++) g.DrawBezier(pen,-10,170+j*11,130,65+i*58+j*10,240,380-i*40+j*10,410,180+j*13);
        using var data = new MemoryStream();
        bitmap.Save(data,ImageFormat.Png);
        return data.ToArray();
    }

    static byte[] Audio(int song)
    {
        const int rate = 22050, samples = rate*32;
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write("RIFF"u8); writer.Write(36+samples*2); writer.Write("WAVEfmt "u8);
        writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(rate);
        writer.Write(rate*2); writer.Write((short)2); writer.Write((short)16); writer.Write("data"u8); writer.Write(samples*2);
        int[] scale = [0,3,7,10,12,15,19,22];
        int[] chords = [0,-5,3,-2];
        for (int beat=0;beat<64;beat++)
        {
            double root = 130.81*Math.Pow(2,(song%12+chords[(beat/8+song)%4])/12d);
            double note = 2*root*Math.Pow(2,scale[(beat*(song%3+1)+beat/4+song)%8]/12d);
            for (int j=0;j<rate/2;j++)
            {
                double t = (double)j/rate;
                double env = Math.Min(1,t*100)*Math.Exp(-6*t)*Math.Min(1,(.5-t)*50);
                writer.Write((short)(env*(5000*Math.Sin(Math.Tau*note*t)+3500*Math.Sin(Math.Tau*root*t))));
            }
        }
        return output.ToArray();
    }
}
