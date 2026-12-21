using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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
    bool Segmented = true, double Falloff = 1.6, double CaptionSeconds = 4, int Palette = 0, double Volume = 1, int VideoWidth = 0)
{
    public string Type => "state";
    public string Id => Mode == "milkdrop" ? Asset?.Id ?? "" : "";
}

// Outbound only. Discovery proposes an address, never an identity.
public sealed class Projector(X509Certificate2 certificate) : IAsyncDisposable
{
    readonly CancellationTokenSource lifetime = new();
    Task? worker;
    TaskCompletionSource<bool>? decision;
    long ready;
    volatile bool connected;
    volatile string status = "Connecting…";
    public string Status => status;
    public string Code { get; private set; } = "";
    public string Fingerprint { get; private set; } = "";
    public bool CanConfirm => Volatile.Read(ref decision) != null;
    public void Confirm() => Volatile.Read(ref decision)?.TrySetResult(true);
    public bool Connected => connected;
    readonly Channel<(int width,byte[] frame,long at)> video = Channel.CreateBounded<(int,byte[],long)>(15);
    volatile bool buffered;
    volatile bool avc;
    public bool CanStream => connected && avc;
    public string VideoReport { get; private set; } = "";
    public void VideoFailed()
    {
        avc = false;
        VideoReport = "Video unavailable · using projector renderer";
    }
    public bool VideoFrame(int width,byte[] frame,long at = 0) =>
        CanStream && frame.Length is > 0 and <= 1048576 && video.Writer.TryWrite((width,frame,at));
    public volatile PresetAsset? Preload;
    volatile bool advanced;
    public bool CanPrepare => connected && advanced;
    volatile string preparedId = "";
    public string PreparedId => preparedId;
    public string Preparation { get; private set; } = "";
    volatile int lead = 100;
    int generation;
    internal int Generation => Volatile.Read(ref generation);
    public bool Synchronized => Connected;
    public int VideoLead => buffered ? Math.Clamp(lead+160,460,640) : 0;
    public int LeadMs => !Synchronized ? 0 : buffered && state.VideoWidth != 0 && !state.Audio ? VideoLead : lead;
    public string Timing { get; private set; } = "";
    // Monotonic milliseconds in the same domain for ping replies and audio deadlines.
    public static long Clock => (long)System.Diagnostics.Stopwatch.GetElapsedTime(0).TotalMilliseconds;
    volatile ProjectorState state = new();
    readonly Channel<byte[]> pcm = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(32) {
        FullMode = BoundedChannelFullMode.DropOldest });
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public bool Audible => Connected && ready != 0 && Environment.TickCount64 - Interlocked.Read(ref ready) < 1500;
    public event Action<bool>? Connection;
    public string ReceiverHost { get; private set; } = "";
    public string ReceiverName { get; private set; } = "";
    public event Action<string,bool,string>? PresetPerformance;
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


    public void Start(string host, string fingerprint = "", int port = 8687)
    {
        if (worker != null) throw new InvalidOperationException("Already started.");
        if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("Enter a projector address.");
        Fingerprint = fingerprint;
        worker = Task.Run(() => Run(host,port,lifetime.Token));
    }

    async Task Run(string host,int port,CancellationToken cancel)
    {
        int delay = 1;
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                status = "Connecting to "+host+"…";
                await Connect(host,port,cancel);
            }
            catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException
                or OperationCanceledException or InvalidOperationException or JsonException or ArgumentException or InvalidDataException)
            {
                status = ex switch {
                    AuthenticationException => "Could not verify the projector identity. Check the address and pairing.",
                    OperationCanceledException => "Connection timed out.",
                    InvalidDataException => ex.Message,
                    _ => "Projector unavailable."
                };
                if (ex is AuthenticationException or InvalidDataException) return;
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
                    delay = 1;
                }
            }
            if (Fingerprint.Length == 0 || cancel.IsCancellationRequested) return;
            status += " Retrying…";
            await Task.Delay(delay*1000,cancel);
            delay = Math.Min(15,delay*2);
        }
    }

    public static bool Local(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        return IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal ||
            ip.GetAddressBytes() is [10,_,_,_] or [192,168,_,_] or [172,>=16 and <=31,_,_] or [169,254,_,_];
    }

    public static string PairingCode(byte[] computer,byte[] receiver)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(computer);
        hash.AppendData(receiver);
        return Convert.ToHexString(hash.GetHashAndReset().AsSpan(0,6));
    }

    static async Task<JsonNode> Read(Stream stream,CancellationToken cancel)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header,cancel);
        int length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length is < 1 or > 4096) throw new InvalidDataException("Invalid control message.");
        var data = new byte[length];
        await stream.ReadExactlyAsync(data,cancel);
        return JsonNode.Parse(data) as JsonObject ?? throw new InvalidDataException("Expected a control object.");
    }

    async Task Connect(string host,int port,CancellationToken stop)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(stop);
        session.CancelAfter(9000);
        var cancel = session.Token;
        var addresses = (await Dns.GetHostAddressesAsync(host,cancel)).Where(Local).ToArray();
        if (addresses.Length == 0) throw new InvalidDataException("Select a local projector address.");
        using var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(addresses,port,cancel);
        using var stream = new SslStream(tcp.GetStream(),false,(_,remote,_,_) =>
            remote != null && (Fingerprint.Length == 0 ||
            remote.GetCertHashString(HashAlgorithmName.SHA256).Equals(Fingerprint,StringComparison.OrdinalIgnoreCase)));
        await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
            TargetHost = host, ClientCertificates = new X509CertificateCollection { certificate },
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            AllowRenegotiation = false
        },cancel);
        if (!stream.IsMutuallyAuthenticated || stream.RemoteCertificate is not {} remote)
            throw new AuthenticationException();
        string pin = remote.GetCertHashString(HashAlgorithmName.SHA256);
        bool pairing = Fingerprint.Length == 0;
        if (pairing) Code = PairingCode(certificate.RawData,remote.GetRawCertData());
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
        }
        Task Send(object msg) => Write(JsonSerializer.SerializeToUtf8Bytes(msg,Json),false);
        session.CancelAfter(50000);
        await Send(new { type = "hello",v = 2,sync = 1,name = Environment.MachineName });
        var hello = await Read(stream,cancel);
        if (hello.Str("type") == "denied")
            throw new InvalidDataException("Connection declined. To change computers, choose Forget computer on Android.");
        if (hello.Str("type") != "hello" || hello.Num("v") != 2 || hello.Num("sync") != 1)
            throw new InvalidDataException("Update the Android receiver.");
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
            Fingerprint = pin;
        }
        Code = "";
        buffered = hello.Num("buffered") == 1;
        lead = buffered ? 300 : 100;
        Timing = "";
        while (pcm.Reader.TryRead(out _)) {}
        ReceiverHost = ((IPEndPoint)tcp.Client.RemoteEndPoint!).Address.ToString();
        ReceiverName = new string(hello.Str("name").Where(c => !char.IsControl(c)).Take(80).ToArray());
        Interlocked.Increment(ref generation);
        advanced = hello.Num("prepare") == 1;
        avc = hello.Num("avc") == 1;
        VideoReport = avc ? "" : "Update the Android receiver for video";
        while (video.Reader.TryRead(out _)) {}
        preparedId = Preparation = "";
        PresetAsset? raw = null, active = null, planned = null, announced = null;
        Task<PresetAsset>? work = null;
        connected = true;
        status = "Connected";
        Connection?.Invoke(true);
        session.CancelAfter(20000);
        long ping = Clock;
        ProjectorState? previous = null;
        using var tick = new PeriodicTimer(TimeSpan.FromMilliseconds(5));
        var pulse = tick.WaitForNextTickAsync(cancel).AsTask();
        var receive = Read(stream,cancel);
        while (!cancel.IsCancellationRequested)
        {
            var current = state;
            if (current.VideoWidth != 0 && avc) current = current with { Asset = null };
            else if (current.VideoWidth != 0) current = current with { VideoWidth = 0 };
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
                await Send(current);
                previous = current;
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
                        Timing = $"RTT {Math.Clamp(message.Num("rtt"),0,999)} ms · jitter {Math.Clamp(message.Num("jitter"),0,200)} ms · lead {requested} ms";
                        if (message["skew"] != null)
                            Timing += $" · est. skew {Math.Clamp(message.Num("skew"),-500,500)} ms";
                        break;
                    case "ready" when current.Playing && current.Audio:
                        Interlocked.Exchange(ref ready,Environment.TickCount64);
                        break;
                    case "avc" when current.VideoWidth != 0 && message.Num("width") == current.VideoWidth:
                        if (message.Num("fps") < 0) VideoFailed();
                        else VideoReport = $"H.264 · {current.VideoWidth} px · {message.Num("fps")} FPS" +
                            (buffered ? $" · {message.Num("queued")} queued · {message.Num("late")} late" : "");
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
                        PresetPerformance?.Invoke(raw!.Id, message["failed"]?.GetValue<bool>() == true || message["heavy"]?.GetValue<bool>() == true,
                            $"{message.Num("width")} px · {message.Num("fps")} FPS · {message.Num("memoryMiB")} MiB");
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
            if (video.Reader.TryRead(out var picture) && picture.width == current.VideoWidth && avc)
                await Write(picture.frame,true,true,picture.at);
            if (pulse.IsCompleted) pulse = tick.WaitForNextTickAsync(cancel).AsTask();
            await Task.WhenAny(receive,pulse);
        }
        cancel.ThrowIfCancellationRequested();
    }

    // One stereo 44.1 kHz block becomes exactly 960 stereo frames at 48 kHz.
    public void Push(ReadOnlySpan<float> samples,long stamp,long? playAt = null)
    {
        if (!Connected || !state.Playing || (state.VideoWidth != 0 && !state.Audio) || samples.Length != 1764) return;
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
        finally { lifetime.Dispose(); certificate.Dispose(); }
    }
}
