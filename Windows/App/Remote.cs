using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Globalization;
using System.Net;
using System.Text.Json;

namespace MusicSync;

sealed partial class MainWindow
{
    WebApplication? remote;
    string? address;
    readonly JsonSerializerOptions webJson = new(JsonSerializerDefaults.Web);

    async Task DisconnectRemote()
    {
        if (remote == null) return;
        var app = remote;
        remote = null;
        Swift.Run("disconnect",[]);
        await app.StopAsync(TimeSpan.FromSeconds(2));
        await app.DisposeAsync();
    }

    async Task StartRemote(IPAddress ip, int port)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Limits.MaxRequestBodySize = 65536;
            options.Limits.MaxRequestHeadersTotalSize = 8192;
            options.Limits.MaxConcurrentConnections = 32;
            options.Listen(ip,port);
        });
        var app = builder.Build();
        app.Run(Handle);
        try { await app.StartAsync(); remote = app; }
        catch { await app.DisposeAsync(); throw; }
        address = app.Urls.Single();
    }

    Task<T> OnUI<T>(Func<Task<T>> work)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!DispatcherQueue.TryEnqueue(async () =>
        {
            try { result.SetResult(await work()); }
            catch (Exception ex) { result.SetException(ex); }
        })) result.SetCanceled();
        return result.Task;
    }

    async Task Handle(HttpContext context)
    {
        var request = context.Request;
        var response = context.Response;
        response.Headers.CacheControl = "no-store";
        var token = context.RequestAborted;
        var path = request.Path.Value!.Split('/',StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Replace("%2F","/",StringComparison.OrdinalIgnoreCase)).ToArray();
        using var buffer = new MemoryStream();
        await request.Body.CopyToAsync(buffer,token);
        var decision = Swift.Run("authorize",[],web:new {
            request.Method, path, body = buffer.ToArray(), peer = context.Connection.RemoteIpAddress!.GetAddressBytes(),
            headers = request.Headers.ToDictionary(p => p.Key.ToLowerInvariant(),p => p.Value.ToString()),
            query = request.Query.ToDictionary(p => p.Key,p => p.Value.ToString())
        });
        if (decision.Status is int statusCode)
        {
            response.StatusCode = statusCode;
            if (decision.Cookie != null) response.Headers.SetCookie = decision.Cookie;
            response.ContentType = "application/json";
            await response.Body.WriteAsync(decision.Database ?? [],token);
            return;
        }
        switch (path)
        {
            case [] or ["pair"]:
                await Results.Bytes(Swift.Run("page",[]).Database!,"text/html; charset=utf-8").ExecuteAsync(context);
                return;
            case ["manifest.webmanifest"]:
                await Results.Bytes(Swift.Run("manifest",[]).Database!,"application/manifest+json").ExecuteAsync(context);
                return;
            case ["icon.png"] or ["apple-touch-icon.png"]:
                await Results.File(Path.Combine(AppContext.BaseDirectory,"icon.png"),"image/png").ExecuteAsync(context);
                return;
            case ["silence.wav"]:
                await Results.File(Swift.Run("silence",[]).Database!,"audio/wav",enableRangeProcessing:true).ExecuteAsync(context);
                return;
            case ["cover",var id]:
                await Results.Bytes(await server!.Cover(id),"image/jpeg").ExecuteAsync(context);
                return;
            case ["api","events"]:
                response.ContentType = "text/event-stream";
                while (!token.IsCancellationRequested && remote != null)
                {
                    var json = await OnUI(() => Task.FromResult(JsonSerializer.Serialize(State(),webJson)));
                    await response.WriteAsync($"event: state\ndata: {json}\n\n",token);
                    await response.Body.FlushAsync(token);
                    await Task.Delay(1000,token);
                }
                return;
            default:
                var result = await OnUI(() => ExecuteRemote(path,decision.Parameters!));
                await response.WriteAsJsonAsync(result,token);
                return;
        }
    }

    static string? CoverPath(Song s) => s.Cover == "" ? null : "/cover/" + Uri.EscapeDataString(s.Cover);
    static object Item(Song s) => new { s.Id,s.Title,s.Artist,s.Album, cover = CoverPath(s) };
    object State()
    {
        var now = NowTrack;
        return new { song = now == null ? null : Item(now), elapsed = mixer?.Position ?? player.PlaybackSession.Position.TotalSeconds,
            duration = now?.Duration ?? 0, playing = Playing, volume = player.Volume, shuffle = playback.Shuffled,
            repeat = repeat.SelectedIndex switch { 2 => "one", 1 => "all", _ => "off" }, starred = now?.Favorite == true, output = Environment.MachineName,
            queue = queue.Skip(position+1).Take(100).Select(Item).ToArray() };
    }

    async Task<object> ExecuteRemote(string[] path, Dictionary<string,string> parameters)
    {
        string Get(string key) => parameters.GetValueOrDefault(key,"");
        int Index(string key) => int.TryParse(Get(key),out var n) && n >= 0 ? n : 0;
        double Number(string key) => double.TryParse(Get(key),CultureInfo.InvariantCulture,out var n) && double.IsFinite(n) ? n : 0;
        var now = NowTrack;
        switch (path)
        {
            case ["api","state"]: return State();
            case ["api","lyrics"]:
                var lyrics = now == null ? null : await CaptionLines(now);
                return new { id = now?.Id, lines = lyrics?.Line.Select(l => new { text = l.Value, start = lyrics.Seconds(l) }).ToArray() ?? [] };
            case ["api","command",var command]:
                int from = position+1+Index(command == "move" ? "from" : "offset");
                int to = position+1+Index("to");
                if (command is "queue" or "remove" or "move" &&
                    (from >= queue.Count || from <= position || Get("id") != queue[from].Id)) return State();
                switch (command)
                {
                    case "toggle": Toggle(); break;
                    case "play": if (!Playing) Toggle(); break;
                    case "pause": Pause(); break;
                    case "next": Play(position+1); break;
                    case "previous": Play(position-1); break;
                    case "volume": player.Volume = Math.Clamp(Number("value"),0,1);
                        if (mixer != null) mixer.Volume = (float)player.Volume;
                        break;
                    case "seek" when station == null: seek.Value = Math.Clamp(Number("time"),0,seek.Maximum); break;
                    case "repeat":
                        repeat.SelectedIndex = Get("mode") switch {
                            "off" => 0, "all" => 1, "one" => 2, _ => (repeat.SelectedIndex+1)%3 };
                        break;
                    case "shuffle":
                        playback.Shuffle(Get("on").ToLowerInvariant() switch {
                            "1" or "true" or "on" => true, "0" or "false" or "off" => false, _ => !playback.Shuffled
                        });
                        break;
                    case "queue": Play(from); break;
                    case "remove": playback.Remove(from); break;
                    case "move" when to > position && to < queue.Count:
                        playback.Move(from,to); break;
                    case "star" when now != null: await SetFavorite(now); break;
                }
                if (command is "shuffle" or "remove" or "move") QueueEdited();
                return State();
        }
        var kind = path.ElementAtOrDefault(2) ?? "song";
        var id = path.ElementAtOrDefault(3);
        var groups = new Dictionary<string,List<Song>>();
        switch (kind)
        {
            case "mix":
                var map = songs.ToDictionary(s => s.Id);
                var mixes = await MakeMixes(library!,songs.ToArray());
                foreach (var (title,ids) in mixes.Groups!) groups[title] = ids.Select(i => map[i]).ToList();
                break;
            case "playlist":
                var lists = (await server!.Call("getPlaylists"))["playlists"]?["playlist"];
                foreach (var item in lists.Rows())
                {
                    var playlist = (await server.Call("getPlaylist",("id",item.Str("id"))))["playlist"];
                    groups[item.Str("name")] = playlist?["entry"].Rows().Select(Song.Parse).ToList() ?? [];
                }
                break;
            case "artist": case "album":
                groups = songs.GroupBy(s => kind == "artist" ? s.Artist : s.Album).ToDictionary(g => g.Key,g => g.ToList());
                break;
        }
        var selection = kind == "song" ? songs.Where(s => id != null ? s.Id == id :
            s.Key.Contains(Get("q"),StringComparison.OrdinalIgnoreCase)).ToList() : groups.GetValueOrDefault(id ?? "") ?? [];
        if (path[1] == "play")
        {
            if (Get("mode") is "next" or "last") QueueGroup(selection,Get("mode") == "next");
            else if (Index("start") < selection.Count) SetQueue(selection,Index("start"));
            return State();
        }
        int offset = Index("offset");
        IEnumerable<object> rows = kind != "song" && id == null ?
            groups.Keys.Select(name => new { kind,id = name,name }) :
            selection.Select(s => new { kind = "song",s.Id,name = s.Title,detail = s.Artist,cover = CoverPath(s) });
        var items = rows.Skip(offset).Take(101).ToArray();
        return new { title = id ?? kind, items = items.Take(100), next = items.Length > 100 ? (int?)(offset+100) : null };
    }
}
