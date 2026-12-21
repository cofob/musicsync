using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Buffers.Binary;
using System.Net;
using System.Net.WebSockets;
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
    bool Segmented = true, double Falloff = 1.6, double CaptionSeconds = 4, int Palette = 0)
{
    public string Type => "state";
    public string Id => Mode == "milkdrop" ? Asset?.Id ?? "" : "";
}

// Android Receiver v1. The display has no authority over the browser remote or music library.
public sealed class Projector : IAsyncDisposable
{
    readonly string tokenPath;
    readonly object gate = new();
    readonly X509Certificate2 certificate;
    WebApplication? host;
    WebSocket? peer;
    string code = "";
    int failures;
    long expiry, ready;
    volatile ProjectorState state = new();
    readonly Channel<byte[]> pcm = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(4) {
        FullMode = BoundedChannelFullMode.DropOldest });
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public string Pin => certificate.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant()[..12];
    public string Address { get; private set; } = "";
    public bool Connected => Volatile.Read(ref peer)?.State == WebSocketState.Open;
    public bool Audible => Connected && ready != 0 && Environment.TickCount64 - Interlocked.Read(ref ready) < 1500;
    public event Action<bool>? Connection;
    public string ReceiverHost { get; private set; } = "";
    public string ReceiverName { get; private set; } = "";
    public event Action<string,bool,string>? PresetPerformance;
    public ProjectorState State { get => state; set => state = value; }

    public Projector(string folder,X509Certificate2 identity)
    {
        certificate = identity;
        tokenPath = Path.Combine(folder,"projector-token.sha256");
    }

    public string Pair()
    {
        lock (gate)
        {
            code = RandomNumberGenerator.GetInt32(1000000).ToString("D6");
            expiry = Environment.TickCount64 + 300000;
            failures = 0;
            return code;
        }
    }

    public void Revoke()
    {
        lock (gate)
        {
            code = "";
            File.Delete(tokenPath);
            peer?.Abort();
        }
    }

    bool Authenticate(string auth,WebSocket socket,out string? issued)
    {
        lock (gate)
        {
            issued = null;
            if (auth.Length == 64 && File.Exists(tokenPath))
            {
                if (!CryptographicOperations.FixedTimeEquals(File.ReadAllBytes(tokenPath),
                    SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(auth)))) return false;
            }
            else
            {
                if (code.Length == 0 || failures >= 5 || Environment.TickCount64 >= expiry) return false;
                if (auth != code) { failures++; return false; }
                code = "";
                issued = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
                File.WriteAllBytes(tokenPath,SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(issued)));
            }
            peer?.Abort();
            peer = socket;
            ready = 0;
            while (pcm.Reader.TryRead(out _)) {}
            return true;
        }
    }

    public async Task Start(IPAddress ip, int port = 8687)
    {
        if (!Private(ip)) throw new ArgumentException("Select a local IPv4 address.");
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Limits.MaxConcurrentConnections = 8;
            options.Listen(ip,port,l => l.UseHttps(certificate));
        });
        host = builder.Build();
        host.UseWebSockets();
        host.Run(Serve);
        await host.StartAsync();
        Address = host.Urls.Single().Replace("https://","wss://");
    }

    static bool Private(IPAddress ip) => ip.GetAddressBytes() is
        [127,_,_,_] or [10,_,_,_] or [192,168,_,_] or [172,>=16 and <=31,_,_];

    static async Task<JsonNode> Read(WebSocket socket,CancellationToken cancel)
    {
        var buffer = new byte[4096];
        int used = 0;
        while (used < buffer.Length)
        {
            var frame = await socket.ReceiveAsync(buffer.AsMemory(used),cancel);
            if (frame.MessageType != WebSocketMessageType.Text) throw new InvalidDataException();
            used += frame.Count;
            if (frame.EndOfMessage) return JsonNode.Parse(buffer.AsSpan(0,used)) ?? throw new InvalidDataException();
        }
        throw new InvalidDataException();
    }

    async Task Serve(HttpContext context)
    {
        if (context.Request.Path != "/" || !context.WebSockets.IsWebSocketRequest ||
            context.Connection.RemoteIpAddress is not {} ip || !Private(ip))
        { context.Response.StatusCode = 403; return; }
        using var ws = await context.WebSockets.AcceptWebSocketAsync();
        using var session = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        var cancel = session.Token;
        session.CancelAfter(5000);
        async Task Send(object msg) => await ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(msg,Json).AsMemory(),
            WebSocketMessageType.Text,true,cancel);
        try
        {
            var hello = await Read(ws,cancel);
            if (hello.Str("type") != "hello" || hello.Num("v") != 1 || !Authenticate(hello.Str("auth"),ws,out var token))
            {
                await Send(new { type = "denied" });
                await ws.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation,"Pair again",cancel);
                return;
            }
            session.CancelAfter(Timeout.Infinite);
            if (token != null) await Send(new { type = "hello",token });
            else await Send(new { type = "hello" });
            ReceiverHost = ip.ToString();
            ReceiverName = new string(hello.Str("name").Where(c => !char.IsControl(c)).Take(80).ToArray());
            Connection?.Invoke(true);
            ProjectorState? previous = null;
            using var tick = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
            var receive = Read(ws,cancel);
            while (!cancel.IsCancellationRequested)
            {
                var current = state;
                if (current != previous)
                {
                    await Send(current);
                    previous = current;
                }
                if (receive.IsCompleted)
                {
                    var message = await receive;
                    switch (message.Str("type"))
                    {
                        case "clock" when long.TryParse(message.Str("sent"),out var sent):
                            await Send(new { type = "clock", sent, mac = Environment.TickCount64 });
                            break;
                        case "ready": Interlocked.Exchange(ref ready,Environment.TickCount64); break;
                        case "asset" when current.Id != "" && message.Str("id") == current.Id:
                            await Send(new { type = "asset",id = current.Id,data = current.Asset!.Bytes });
                            break;
                        case "performance" when current.Id != "" && message.Str("id") == current.Id:
                            PresetPerformance?.Invoke(current.Id, message["failed"]?.GetValue<bool>() == true || message["heavy"]?.GetValue<bool>() == true,
                                $"{message.Num("width")} px · {message.Num("fps")} FPS · {message.Num("memoryMiB")} MiB");
                            break;
                    }
                    receive = Read(ws,cancel);
                }
                if (current.Playing && pcm.Reader.TryRead(out var packet))
                {
                    BinaryPrimitives.WriteInt64BigEndian(packet.AsSpan(8),Environment.TickCount64);
                    await ws.SendAsync(packet.AsMemory(),WebSocketMessageType.Binary,true,cancel);
                }
                await tick.WaitForNextTickAsync(cancel);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or JsonException or InvalidOperationException) {}
        finally
        {
            session.Cancel();
            lock (gate)
            {
                if (peer == ws) { peer = null; Connection?.Invoke(false); }
            }
        }
    }

    // One stereo 44.1 kHz block becomes exactly 960 stereo frames at 48 kHz.
    public void Push(ReadOnlySpan<float> samples,long stamp)
    {
        if (!Connected || !state.Playing || samples.Length != 1764) return;
        byte[] packet = new byte[3856];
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
                BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(16+i*4+c*2),(short)Math.Round(value*32767));
            }
        }
        pcm.Writer.TryWrite(packet);
    }

    public async ValueTask DisposeAsync()
    {
        lock (gate) { code = ""; peer?.Abort(); }
        if (host != null)
        {
            await host.StopAsync();
            await host.DisposeAsync();
        }
        certificate.Dispose();
    }
}
