using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MusicSync;

/// A receiver for the tests, which keeps the sound, the video and the states that it gets.
sealed class FakeProjector : IDisposable
{
    public readonly string Id = Projector.NewIdentity();
    public readonly List<(long Stamp,long At,byte[] Sound)> Sound = [];
    public readonly List<(long At,byte[] Data)> Video = [];
    public volatile JsonNode? State;
    /// Text that came as a picture, by its identifier.
    public readonly System.Collections.Concurrent.ConcurrentDictionary<string,byte[]> Titles = [];
    /// Reported for the video.
    public volatile int Fps = 30, Late;
    readonly TcpListener listener;
    TcpClient? client;
    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    public FakeProjector(string address = "127.0.0.1",int port = 0)
    {
        listener = new(IPAddress.Parse(address),port);
        listener.Start();
        _ = Task.Run(Run);
    }
    public void Drop() => client?.Close();
    public void Dispose() { listener.Stop(); client?.Close(); }

    async Task Run()
    {
        try
        {
            while (true)
            {
                client = await listener.AcceptTcpClientAsync();
                try { await Serve(client.GetStream()); }
                catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException) { }
    }

    async Task Serve(NetworkStream stream)
    {
        int shown = 0;
        long reported = 0;
        async Task Send(object payload)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
            byte[] size = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(size,bytes.Length);
            await stream.WriteAsync(size);
            await stream.WriteAsync(bytes);
        }
        async Task<byte[]> Bytes(int count) { var data = new byte[count]; await stream.ReadExactlyAsync(data); return data; }
        while (true)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(await Bytes(4));
            if (length > 0)
            {
                var message = JsonNode.Parse(await Bytes(length))!;
                // The panel of the Rockchip projector: 60.38 Hz.
                if (message.Str("type") == "hello")
                {
                    await Send(new { type = "hello",v = 3,id = Id,sync = 1,prepare = 1,avc = 1,buffered = 1,scene = 0,overlap = 1,titles = 1,name = "Projector" });
                    await Send(new { type = "timing",rtt = 5,jitter = 1,lead = 100,buffer = 300,refresh = 16561 });
                }
                if (message.Str("type") == "title") Titles[message.Str("id")] = Convert.FromBase64String(message.Str("data"));
                if (message.Str("type") == "ping") await Send(new { type = "pong" });
                if (message.Str("type") == "state")
                {
                    State = message;
                    if (message.Num("videoWidth") == 0 && shown != 0) await Send(new { type = "picture",video = shown = 0 });
                }
            }
            else if (length < -2097152)
            {
                var times = await Bytes(16);
                var data = await Bytes(-2097152-length);
                lock (Video) Video.Add((BinaryPrimitives.ReadInt64BigEndian(times.AsSpan(8)),data));
                int width = State?.Num("videoWidth") ?? 0;
                if (width != 0 && width != shown) await Send(new { type = "picture",video = shown = width });
                if (width != 0 && Environment.TickCount64-reported > 1000)
                {
                    reported = Environment.TickCount64;
                    await Send(new { type = "avc",width,fps = Fps,late = Late,queued = 3,heat = 0 });
                }
            }
            else
            {
                var data = await Bytes(-length);
                lock (Sound) Sound.Add((BinaryPrimitives.ReadInt64BigEndian(data),BinaryPrimitives.ReadInt64BigEndian(data.AsSpan(16)),data[24..]));
            }
        }
    }
}
