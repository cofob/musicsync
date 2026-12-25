using System.Net.Sockets;
using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace MusicSync;

public record PresetAsset(string Id,byte[] Bytes)
{
    public static PresetAsset Load(string path,string? textureFolder = null,Func<string,byte[]?>? thumbnail = null)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is < 1 or > 1048576) throw new InvalidDataException("Preset exceeds receiver limits.");
        var payload = new byte[stream.Length+4];
        BinaryPrimitives.WriteInt32BigEndian(payload,(int)stream.Length);
        stream.ReadExactly(payload.AsSpan(4));
        if (textureFolder != null && thumbnail != null && Directory.Exists(textureFolder) &&
            !File.GetAttributes(textureFolder).HasFlag(FileAttributes.ReparsePoint))
            payload = WithTextures(payload,textureFolder,thumbnail);
        return new(Convert.ToHexStringLower(SHA256.HashData(payload)),payload);
    }

    // Only the configured import folder supplies files. The preset can
    // reference an enumerated name, but cannot specify a filesystem path.
    static byte[] WithTextures(byte[] payload,string folder,Func<string,byte[]?> thumbnail)
    {
        var text = System.Text.Encoding.UTF8.GetString(payload.AsSpan(4));
        var names = System.Text.RegularExpressions.Regex.Matches(text,
            @"(?i)\bsampler_(?:(?:fc|fw|pc|pw)_)?([a-z0-9_]{1,80})\b",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.NonBacktracking)
            .Select(m => m.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (names.Count == 0) return payload;
        using var packet = new MemoryStream();
        void Append(byte[] bytes)
        {
            Span<byte> size = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(size,bytes.Length);
            packet.Write(size);
            packet.Write(bytes);
        }
        packet.Write(payload);
        int count = 0;
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles().OrderBy(f => f.Name,StringComparer.Ordinal))
        {
            string key = Path.GetFileNameWithoutExtension(file.Name).ToLowerInvariant();
            if (!names.Contains(key) || key.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_') ||
                file.Extension.ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".bmp") ||
                (file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0 ||
                file.Length is < 1 or > 16777216) continue;
            var image = thumbnail(file.FullName);
            if (image == null || image.Length == 0 || packet.Length+image.Length+100 > 2097152) continue;
            Append(System.Text.Encoding.ASCII.GetBytes(key+".png"));
            Append(image);
            names.Remove(key);
            if (++count == 8 || names.Count == 0) break;
        }
        return packet.ToArray();
    }
}

public record ProjectorState(bool Playing = false, string Caption = "", string Mode = "spectrum",
    int Profile = -1, bool Audio = false, [property:System.Text.Json.Serialization.JsonIgnore] PresetAsset? Asset = null,
    int Idle = 60, bool Awake = true, bool Limit = true, double Blend = 1.5, bool Peaks = true,
    bool Segmented = true, double Falloff = 1.6, double CaptionSeconds = 4, int Palette = 0, double Volume = 1, int VideoWidth = 0, int Scene = 0,
    int Effect = 60, int Floor = 0, bool Moves = false, int Line = -1, int Start = -1, bool Wrap = false, int Compat = 0, int RenderProfile = 0,
    [property:System.Text.Json.Serialization.JsonIgnore] PresetAsset? Held = null,
    [property:System.Text.Json.Serialization.JsonIgnore] TitleFont? Font = null, string Title = "")
{
    // Compat: the engine whose pictures presets give, see UserPreferences.CompatModes. RenderProfile: see ProjectorPreferences. Start: the quality level that the prediction gives for this preset, or -1.
    // Wrap: break a long caption into lines. Line: the lyric line of the caption, because two lines can have the same text. Floor: the lowest automatic resolution. Moves: another place can draw a preset that is too slow for the receiver.
    // Held: the preset that the receiver keeps on screen until the video of the next one is ready.
    // Font: null is the receiver's own font. Any other one comes as a picture of the text with the identifier Title.
    public string Type => "state";
    /// For receivers that do not know RenderProfile.
    public bool Exact => RenderProfile == ProjectorPreferences.ExactProfile;
    public string Id => Mode == "milkdrop" ? Asset?.Id ?? "" : "";
}

// Percent of all processor cores and of the time, for the receiver app. Graphics is -1 when the device cannot measure it
// or a video decoder draws. Thermal is the Android status, 0 to 6.
public sealed record ProjectorUsage(int Processor,int Graphics,int Thermal);

// Outbound only, plain TCP without encryption. `id` is this computer's random identifier. It only tells
// paired devices apart, so use a trusted network.
public sealed class Projector(string id) : IAsyncDisposable
{
    readonly CancellationTokenSource lifetime = new();
    Task? worker;
    TaskCompletionSource<bool>? decision;
    long ready;
    volatile bool connected;
    volatile string status = "Connecting…";
    public string Status => status;
    public string Code { get; private set; } = "";
    /// The identifier of the paired projector, empty before pairing.
    public string Receiver { get; private set; } = "";
    /// 3: plain TCP and random identifiers. 2 used TLS certificates.
    const int Version = 3;
    public static string NewIdentity() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    public bool CanConfirm => Volatile.Read(ref decision) != null;
    public void Confirm() => Volatile.Read(ref decision)?.TrySetResult(true);
    public bool Connected => connected;
    readonly Channel<(int width,byte[] frame,long at)> video = Channel.CreateBounded<(int,byte[],long)>(15);
    /// Draws a caption with a font that only this PC has, as a PNG of white text.
    public static Func<ProjectorState,byte[]>? DrawTitle { get; set; }
    volatile bool buffered;
    volatile bool avc;
    public bool CanStream => connected && avc;
    public string VideoReport { get; private set; } = "";
    volatile bool overlaps;
    volatile int videoShown;
    /// The receiver keeps its last picture until the next kind of picture is on screen.
    public bool Overlaps => overlaps;
    /// The width of the video that hides the receiver's own picture, or 0.
    public int VideoShown => connected ? videoShown : 0;
    // The receiver draws frames from here and says at once when they stop, so that it needs no sound for its picture.
    // One without `overlap` stops playback when no sound arrives.
    bool Silent(ProjectorState s) => !s.Audio && (Hidden(s) || overlaps && s.Scene != 0 && s.Mode == "milkdrop" && Scene?.Live == true);
    bool Hidden(ProjectorState s) => s.VideoWidth != 0 && (!overlaps || videoShown != 0);
    bool Streams(int width,int wanted) => width == (wanted != 0 ? wanted : overlaps ? videoShown : 0) && width != 0;
    public void VideoFailed()
    {
        avc = false;
        VideoReport = "Video unavailable · using projector renderer";
    }
    public bool VideoFrame(int width,byte[] frame,long at = 0) =>
        CanStream && Streams(width,state.VideoWidth) && frame.Length is > 0 and <= 1048576 && video.Writer.TryWrite((width,frame,at));
    // Frames computed here. Each one is complete, so that a slow network costs only the oldest.
    readonly Channel<(byte[] frame,long at)> scenes = Channel.CreateBounded<(byte[],long)>(new BoundedChannelOptions(16) {
        FullMode = BoundedChannelFullMode.DropOldest });
    volatile bool computed;
    public bool CanCompute => connected && computed;
    public volatile SceneTarget? Scene;
    public string SceneReport { get; private set; } = "";
    public void SceneFrame(byte[] frame,long at)
    {
        if (CanCompute && frame.Length is > 0 and <= ProjectorScene.Largest) scenes.Writer.TryWrite((frame,at));
    }
    public volatile PresetAsset? Preload;
    volatile bool advanced;
    public bool CanPrepare => connected && advanced;
    volatile string preparedId = "";
    public string PreparedId => preparedId;
    public string Preparation { get; private set; } = "";
    volatile int lead = 100;
    // Microseconds between two refreshes of the receiver's panel, or 0 when it does not say.
    volatile int refresh;
    /// Milliseconds between two pictures. A whole number of the receiver's refreshes if that is near the wanted rate, because
    /// a panel with 60.38 Hz has to show one of 80 pictures longer at exactly 30 per second.
    public double FrameMs(double fps) => FrameMs(refresh,fps);
    public static double FrameMs(int refresh,double fps)
    {
        double wanted = 1000/fps, one = refresh/1000d;
        if (one is < 4 or > 50) return wanted;
        double whole = Math.Max(1,Math.Round(wanted/one))*one;
        return Math.Abs(whole-wanted) <= wanted*.03 ? whole : wanted;
    }
    /// A video for this receiver runs or builds up, so that the mixer reads far enough ahead before the first frame.
    public volatile bool Streaming;
    int generation;
    internal int Generation => Volatile.Read(ref generation);
    public bool Synchronized => Connected;
    public int VideoLead => buffered ? Math.Clamp(lead+160,460,640) : 0;
    public int LeadMs => !Synchronized ? 0 : buffered && (state.VideoWidth != 0 || Streaming) && !state.Audio ? VideoLead : lead;
    public string Timing { get; private set; } = "";
    long sent, received;
    // Bytes since the start, without the TCP and IP headers.
    public (long Sent,long Received) Traffic => (Interlocked.Read(ref sent),Interlocked.Read(ref received));
    public ProjectorUsage? Usage { get; private set; }
    // Monotonic milliseconds in the same domain for ping replies and audio deadlines.
    public static double Moment => System.Diagnostics.Stopwatch.GetElapsedTime(0).TotalMilliseconds;
    public static long Clock => (long)Moment;
    volatile ProjectorState state = new();
    readonly Channel<byte[]> pcm = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(32) {
        FullMode = BoundedChannelFullMode.DropOldest });
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public bool Audible => Connected && ready != 0 && Environment.TickCount64 - Interlocked.Read(ref ready) < 1500;
    public event Action<bool>? Connection;
    public string ReceiverHost { get; private set; } = "";
    public string ReceiverName { get; private set; } = "";
    public event Action<PresetReport>? PresetPerformance;
    /// Width, frames per second, late frames and heat stage, about every two seconds.
    public event Action<int,int,int,int>? VideoPerformance;
    public ProjectorState State
    {
        get => state;
        set
        {
            var previous = state;
            state = value;
            if (previous.Playing != value.Playing || previous.Audio != value.Audio)
            {
                Interlocked.Exchange(ref ready,0);
                Interlocked.Increment(ref generation);
                while (pcm.Reader.TryRead(out _)) {}
            }
        }
    }


    public void Start(string host, string receiver = "", int port = 8687)
    {
        if (worker != null) throw new InvalidOperationException("Already started.");
        if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("Enter a projector address.");
        Receiver = receiver;
        worker = Task.Run(() => Run(host,port,lifetime.Token));
    }

    // Milliseconds: between two attempts, and for one of them.
    const int Pause = 1000, Attempt = 2000;

    async Task Run(string host,int port,CancellationToken cancel)
    {
        status = "Connecting to "+host+"…";
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                await Connect(host,port,cancel);
            }
            catch (Exception ex) when (ex is IOException or SocketException
                or OperationCanceledException or InvalidOperationException or JsonException or ArgumentException or InvalidDataException)
            {
                status = ex switch {
                    OperationCanceledException => "Connection timed out.",
                    InvalidDataException => ex.Message,
                    _ => "Projector unavailable."
                };
                if (ex is InvalidDataException) return;
            }
            finally
            {
                decision = null;
                Code = "";
                if (connected)
                {
                    connected = false;
                    Interlocked.Exchange(ref ready,0);
                    Connection?.Invoke(false);
                }
            }
            if (Receiver.Length == 0 || cancel.IsCancellationRequested) return;
            status += " Retrying…";
            // A projector that wakes up answers soon after its app opens.
            await Task.Delay(Pause,cancel);
        }
    }

    public static bool Local(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        return IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal ||
            ip.GetAddressBytes() is [10,_,_,_] or [192,168,_,_] or [172,>=16 and <=31,_,_] or [169,254,_,_];
    }

    async Task<JsonNode> Read(Stream stream,CancellationToken cancel)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header,cancel);
        int length = BinaryPrimitives.ReadInt32BigEndian(header);
        // The TLS alert of a receiver before protocol 3.
        if (header[0] == 0x15) throw new InvalidDataException("Update MusicSync on the projector.");
        if (length is < 1 or > 4096) throw new InvalidDataException("Invalid control message.");
        var data = new byte[length];
        await stream.ReadExactlyAsync(data,cancel);
        Interlocked.Add(ref received,length+4);
        return JsonNode.Parse(data) as JsonObject ?? throw new InvalidDataException("Expected a control object.");
    }

    async Task Connect(string host,int port,CancellationToken stop)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(stop);
        session.CancelAfter(9000);
        var cancel = session.Token;
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        attempt.CancelAfter(Attempt);
        var addresses = (await Dns.GetHostAddressesAsync(host,attempt.Token)).Where(Local).ToArray();
        if (addresses.Length == 0) throw new InvalidDataException("Select a local projector address.");
        using var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(addresses,port,attempt.Token);
        using var stream = tcp.GetStream();
        bool pairing = Receiver.Length == 0;
        string code = RandomNumberGenerator.GetInt32(1000000).ToString("D6");
        if (pairing) Code = code;
        status = "Compare the code and select Allow on the projector.";
        async Task Write(byte[] data,bool binary,bool picture = false,long at = 0)
        {
            bool timed = picture && buffered && at > 0;
            byte[] frame = new byte[data.Length+(timed ? 20 : 4)];
            BinaryPrimitives.WriteInt32BigEndian(frame,picture ? (timed ? -2097152 : -65536)-data.Length : binary ? -data.Length : data.Length);
            if (timed) {
                BinaryPrimitives.WriteInt64BigEndian(frame.AsSpan(4),Clock);
                BinaryPrimitives.WriteInt64BigEndian(frame.AsSpan(12),at);
            }
            data.CopyTo(frame,timed ? 20 : 4);
            await stream.WriteAsync(frame,cancel);
            Interlocked.Add(ref sent,frame.Length);
        }
        async Task WriteScene(byte[] data,long at)
        {
            byte[] frame = new byte[data.Length+20];
            BinaryPrimitives.WriteInt32BigEndian(frame,-4194304-data.Length);
            BinaryPrimitives.WriteInt64BigEndian(frame.AsSpan(4),Clock);
            BinaryPrimitives.WriteInt64BigEndian(frame.AsSpan(12),at);
            data.CopyTo(frame,20);
            await stream.WriteAsync(frame,cancel);
            Interlocked.Add(ref sent,frame.Length);
        }
        Task Send(object msg) => Write(JsonSerializer.SerializeToUtf8Bytes(msg,Json),false);
        session.CancelAfter(50000);
        await Send(new { type = "hello",v = Version,sync = 1,id,code,name = Environment.MachineName });
        var hello = await Read(stream,cancel);
        if (hello.Str("type") == "denied")
            throw new InvalidDataException("Connection declined. To change computers, choose Forget computer on Android.");
        if (hello.Str("type") != "hello" || hello.Num("v") != Version || hello.Num("sync") != 1)
            throw new InvalidDataException("Update the Android receiver.");
        string receiver = hello.Str("id");
        if (receiver.Length != 64 || !pairing && receiver != Receiver)
            throw new InvalidDataException("Another projector answers at this address. Forget the saved projector to pair it.");
        if (pairing)
        {
            status = "Confirm here if both codes match.";
            var check = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref decision,check);
            session.CancelAfter(45000);
            while (!check.Task.IsCompleted)
            {
                await Send(new { type = "ping" });
                await Task.WhenAny(check.Task,Task.Delay(5000,cancel));
                cancel.ThrowIfCancellationRequested();
            }
            decision = null;
            Receiver = receiver;
        }
        Code = "";
        buffered = hello.Num("buffered") == 1;
        lead = buffered ? 300 : 100;
        refresh = 0;
        Timing = "";
        Usage = null;
        while (pcm.Reader.TryRead(out _)) {}
        ReceiverHost = ProjectorPreferences.Plain(((IPEndPoint)tcp.Client.RemoteEndPoint!).Address.ToString());
        ReceiverName = new string(hello.Str("name").Where(c => !char.IsControl(c)).Take(80).ToArray());
        Interlocked.Increment(ref generation);
        advanced = hello.Num("prepare") == 1;
        avc = hello.Num("avc") == 1;
        overlaps = hello.Num("overlap") == 1;
        videoShown = 0;
        VideoReport = avc ? "" : "Update the Android receiver for video";
        while (video.Reader.TryRead(out _)) {}
        computed = ProjectorScene.Version != 0 && hello.Num("scene") == ProjectorScene.Version;
        Scene = null;
        SceneReport = computed ? "" : "Update MusicSync on the projector and this PC to the same release to compute presets here.";
        while (scenes.Reader.TryRead(out _)) {}
        preparedId = Preparation = "";
        PresetAsset? raw = null, active = null, planned = null, announced = null;
        Task<PresetAsset>? work = null;
        connected = true;
        status = "Connected";
        Connection?.Invoke(true);
        session.CancelAfter(20000);
        long ping = Clock;
        ProjectorState? previous = null;
        bool titles = hello.Num("titles") == 1;
        string title = "";
        using var tick = new PeriodicTimer(TimeSpan.FromMilliseconds(5));
        var pulse = tick.WaitForNextTickAsync(cancel).AsTask();
        var receive = Read(stream,cancel);
        while (!cancel.IsCancellationRequested)
        {
            var current = state;
            if (current.Held != null) current = current with { Asset = current.Held, Held = null };
            if (current.VideoWidth != 0 && !avc) current = current with { VideoWidth = 0 };
            bool hidden = Hidden(current);
            if (hidden) current = current with { Asset = null };
            if (current.Scene != 0 && (!computed || hidden)) current = current with { Scene = 0 };
            var target = advanced && current.VideoWidth == 0 && current.Mode == "milkdrop" ? Preload : null;
            if (raw != current.Asset)
            {
                raw = current.Asset;
                active = raw == null || !advanced ? raw :
                    raw == planned && work != null ? await work : await Task.Run(() => GlesPreset.Prepare(raw),cancel);
            }
            if (planned != target)
            {
                planned = target;
                preparedId = Preparation = "";
                announced = null;
                work = target == null ? null : Task.Run(() => GlesPreset.Prepare(target),cancel);
            }
            if (active != null) current = current with { Asset = active };
            if (current != previous)
            {
                previous = current;
                // Video already has the text of a preset in its picture.
                if (titles && current is { Font.Custom: true, Caption.Length: > 0 } && !(hidden && current.Mode == "milkdrop"))
                    try
                    {
                        var named = System.Text.Encoding.UTF8.GetBytes($"{current.Font}|{current.Mode == "milkdrop"}|{current.Wrap}|{current.Caption}");
                        string next = Convert.ToHexStringLower(SHA256.HashData(named))[..32];
                        if (next != title && DrawTitle is { } draw)
                        {
                            var data = await Task.Run(() => draw(current),cancel);
                            await Send(new { type = "title",id = next,data });
                            title = next;
                        }
                        if (next == title) current = current with { Title = title };
                    }
                    // A font can disappear. The receiver then uses its own.
                    catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.ExternalException) {}
                await Send(current);
                if (computed && current.Scene == 0)
                {
                    SceneReport = "The projector computes this preset.";
                    if (Scene is { Live: true } stale) Scene = stale with { Live = false };
                }
            }
            if (announced == null && work is { IsCompletedSuccessfully:true } && planned != null)
            {
                announced = work.Result;
                if (announced.Id != current.Id)
                {
                    Preparation = announced == planned ? "Preparing preset" : "Preparing desktop GLES shaders";
                    await Send(new { type = "prepare", id = announced.Id });
                }
            }
            if (Clock - ping >= 5000)
            {
                ping = Clock;
                await Send(new { type = "ping" });
            }
            if (receive.IsCompleted)
            {
                var message = await receive;
                session.CancelAfter(20000);
                switch (message.Str("type"))
                {
                    case "clock" when long.TryParse(message.Str("sent"),out var sent):
                        await Send(new { type = "clock", sent, mac = Clock });
                        break;
                    case "timing":
                        int requested = Math.Clamp(message.Num("lead"),40,240);
                        if (buffered) requested = Math.Clamp(message.Num("buffer"),300,480);
                        lead = requested;
                        refresh = message.Num("refresh");
                        Timing = $"RTT {Math.Clamp(message.Num("rtt"),0,999)} ms · jitter {Math.Clamp(message.Num("jitter"),0,200)} ms · lead {requested} ms";
                        if (message["skew"] != null)
                            Timing += $" · est. skew {Math.Clamp(message.Num("skew"),-500,500)} ms";
                        break;
                    case "usage":
                        Usage = new(Math.Clamp(message.Num("cpu"),0,100),message["gpu"] == null ? -1 : Math.Clamp(message.Num("gpu"),0,100),
                            Math.Clamp(message.Num("thermal"),0,6));
                        break;
                    case "ready" when current.Playing && current.Audio:
                        Interlocked.Exchange(ref ready,Environment.TickCount64);
                        break;
                    case "avc" when current.VideoWidth != 0 && message.Num("width") == current.VideoWidth:
                        if (message.Num("fps") < 0) VideoFailed();
                        else VideoReport = $"H.264 · {current.VideoWidth} px · {message.Num("fps")} FPS" +
                            (buffered ? $" · {message.Num("queued")} queued · {message.Num("late")} late" : "");
                        if (message.Num("fps") >= 0)
                            VideoPerformance?.Invoke(current.VideoWidth,message.Num("fps"),message.Num("late"),Math.Clamp(message.Num("heat"),0,3));
                        break;
                    case "picture" when overlaps:
                        int shownWidth = message.Num("video");
                        videoShown = shownWidth is 640 or 854 or 1280 ? shownWidth : 0;
                        break;
                    case "scene" when current.Scene != 0:
                        int width = Math.Clamp(message.Num("width"),16,4096), height = Math.Clamp(message.Num("height"),16,4096);
                        int fps = Math.Clamp(message.Num("fps"),5,60);
                        bool live = message.Num("live") == 1;
                        // Until the shaders of the next preset are ready, continue with the last one.
                        var shown = current.Id != "" && message.Str("id") == current.Id
                            ? (raw,Convert.ToUInt64(current.Id[..16],16)) : (Scene?.Asset,Scene?.Id ?? 0);
                        Scene = new(shown.Item1,shown.Item2,width,height,fps,live,message.Num("steps") is > 0 and var steps ? Math.Min(steps,4) : 4);
                        SceneReport = live ? $"Computed on this PC · {width} × {height} · {fps} FPS · {message.Num("queued")} queued · {message.Num("late")} late"
                            : "The projector computes this preset.";
                        break;
                    case "asset" when current.Id != "" && message.Str("id") == current.Id:
                        await Send(new { type = "asset",id = current.Id,data = current.Asset!.Bytes });
                        break;
                    case "asset" when announced != null && message.Str("id") == announced.Id:
                        await Send(new { type = "asset",id = announced.Id,data = announced.Bytes });
                        break;
                    case "prepared" when announced != null && planned != null && message.Str("id") == announced.Id:
                        bool ok = message.Num("ok") == 1;
                        preparedId = ok ? planned.Id : "";
                        Preparation = !ok ? "On-demand loading" : announced == planned ? "Next preset ready" : "Next preset ready · desktop GLES";
                        break;
                    case "performance" when current.Id != "" && message.Str("id") == current.Id:
                        PresetPerformance?.Invoke(new(raw!.Id,message["failed"]?.GetValue<bool>() == true,message["heavy"]?.GetValue<bool>() == true,
                            message.Num("fps"),message.Num("target"),message.Num("width"),Math.Clamp(message.Num("heat"),0,3),
                            $"{message.Num("width")} px · {message.Num("fps")} FPS · {message.Num("memoryMiB")} MiB",
                            message["cpuUs"] == null ? null : new(Math.Clamp(message.Num("gpuUs"),0,5000000)/1000d,Math.Clamp(message.Num("cpuUs"),0,5000000)/1000d,
                                message.Num("fps"),message.Num("target"),message.Num("width"),Math.Clamp(message.Num("steps"),1,4),
                                Math.Clamp(message.Num("heat"),0,3),Math.Clamp(message["headroom"] == null ? -1 : message.Num("headroom"),-1,200),
                                current.Scene != 0 && Scene?.Live == true),Math.Clamp(message.Num("screen"),0,8192)));
                        break;
                }
                receive = Read(stream,cancel);
            }
            int budget = 16;
            while (budget-- > 0 && pcm.Reader.TryRead(out var packet))
            {
                long now = Clock;
                if (!current.Playing || BinaryPrimitives.ReadInt64BigEndian(packet.AsSpan(16)) < now-100) continue;
                BinaryPrimitives.WriteInt64BigEndian(packet.AsSpan(8),now);
                await Write(packet,true);
            }
            if (video.Reader.TryRead(out var picture) && Streams(picture.width,current.VideoWidth) && avc)
                await Write(picture.frame,true,true,picture.at);
            for (int i = 0; i < 4 && scenes.Reader.TryRead(out var scene); i++)
                if (current.Scene != 0 && scene.at > Clock) await WriteScene(scene.frame,scene.at);
            if (pulse.IsCompleted) pulse = tick.WaitForNextTickAsync(cancel).AsTask();
            await Task.WhenAny(receive,pulse);
        }
        cancel.ThrowIfCancellationRequested();
    }

    // One stereo 44.1 kHz block becomes exactly 960 stereo frames at 48 kHz.
    public void Push(ReadOnlySpan<float> samples,long stamp,long? playAt = null)
    {
        if (!Connected || !state.Playing || Silent(state) || samples.Length != 1764) return;
        const int header = 24;
        byte[] packet = new byte[header+3840];
        BinaryPrimitives.WriteInt64BigEndian(packet.AsSpan(16),playAt ?? Clock+lead);
        BinaryPrimitives.WriteInt64BigEndian(packet,stamp);
        for (int i = 0; i < 960; i++)
        {
            double pos = i * 882.0 / 960;
            int index = (int)pos;
            for (int c = 0; c < 2; c++)
            {
                var a = samples[index*2+c];
                var b = samples[Math.Min(index+1,881)*2+c];
                var value = Math.Clamp(a+(b-a)*(pos-index),-1,1);
                BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(header+i*4+c*2),(short)Math.Round(value*32767));
            }
        }
        pcm.Writer.TryWrite(packet);
    }

    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel();
        try { if (worker != null) await worker; }
        catch (OperationCanceledException) { }
        finally { lifetime.Dispose(); }
    }
}
