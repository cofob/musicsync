using NAudio.Wave;
using MusicSync;
using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;

static class ProjectorTest
{
    public static async Task Run(string root)
    {
        var hooks = new ProjectorHooks();
        if (hooks.Transition(true,"first",false) != ProjectorHooks.Start ||
            hooks.Transition(false,null,true) != null || hooks.Transition(true,"second",false) != null ||
            hooks.Transition(false,"second",false) != ProjectorHooks.Pause ||
            hooks.Transition(true,"second",false) != ProjectorHooks.Resume ||
            hooks.Transition(false,null,false) != ProjectorHooks.Stop || hooks.Transition(false,null,false) != null)
            throw new Exception("Playback transition hook fired incorrectly");
        var settings = new ProjectorPreferences { Host = "192.168.1.1", Paths = { [ProjectorHooks.Start] = "wake.exe" } };
        settings.Save(root);
        if (ProjectorPreferences.Read(root).Paths[ProjectorHooks.Start] != "wake.exe") throw new Exception("Hook settings lost");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var csr = new CertificateRequest("CN=MusicSync Projector",key,HashAlgorithmName.SHA256);
        using var created = csr.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddYears(1));
        var cert = X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx),null,X509KeyStorageFlags.UserKeySet);
        await using var server = new Projector(cert);
        using var listener = new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        using var timeout = new CancellationTokenSource(15000);
        var stop = timeout.Token;
        async Task Send(SslStream client,object payload)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
            byte[] header = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(header,bytes.Length);
            await client.WriteAsync(header,stop);
            await client.WriteAsync(bytes,stop);
        }
        async Task<byte[]> Receive(SslStream client)
        {
            byte[] header = new byte[4];
            await client.ReadExactlyAsync(header,stop);
            int length = BinaryPrimitives.ReadInt32BigEndian(header);
            if (length is < -3864 or 0 or > 3 * 1024 * 1024 || (length < 0 && length != -3864)) throw new Exception("Invalid length");
            byte[] data = new byte[Math.Abs(length)];
            await client.ReadExactlyAsync(data,stop);
            return data;
        }
        async Task<JsonNode> Message(SslStream client,string type)
        {
            while (true)
            {
                var result = JsonNode.Parse(await Receive(client))!;
                if (result.Str("type") == "ping") { await Send(client,new {type = "pong"}); continue; }
                if (result.Str("type") != type) throw new Exception("Expected " + type);
                return result;
            }
        }
        async Task<SslStream> Accept(bool pairing,int buffered = 0)
        {
            var tcp = await listener.AcceptTcpClientAsync(stop);
            var stream = new SslStream(tcp.GetStream(),false,(_,remote,_,_) =>
                remote?.GetCertHashString() == cert.GetCertHashString());
            await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions {
                ServerCertificate = cert, ClientCertificateRequired = true
            },stop);
            if ((await Message(stream,"hello")).Num("v") != 2) throw new Exception("TLS negotiation");
            await Send(stream,new {type = "hello",v = 2,sync = 1,prepare = pairing ? 0 : 1,avc = buffered,buffered,name = "Android"});
            if (pairing)
            {
                while (!server.CanConfirm) await Task.Delay(10,stop);
                if (server.Code != Projector.PairingCode(cert.RawData,cert.RawData) || server.Connected)
                    throw new Exception("Confirmation gate");
                server.Confirm();
            }
            return stream;
        }
        var preset = Path.Combine(root,"test.milk");
        File.WriteAllText(preset,"[preset00]");
        var asset = PresetAsset.Load(preset);
        var textures = Directory.CreateDirectory(Path.Combine(root,"textures"));
        foreach (var name in new[] {"Moon.JPG","moonlight.png","unrelated.jpg","private.txt","bad-name.bmp"})
            File.WriteAllBytes(Path.Combine(textures.FullName,name),[1,2,3]);
        File.WriteAllText(preset,"[preset00]\nsampler_fc_moon sampler_private sampler_bad-name");
        var referenced = new List<string>();
        var custom = PresetAsset.Load(preset,textures.FullName,path => { referenced.Add(Path.GetFileName(path)); return [1,2,3]; });
        if (referenced is not ["Moon.JPG"] || !System.Text.Encoding.ASCII.GetString(custom.Bytes).Contains("moon.png") ||
            custom.Bytes.Length > 2*1024*1024 || custom.Id == PresetAsset.Load(preset).Id)
            throw new Exception("Texture filtering or digest failed");
        if (PresetAsset.Load(preset,textures.FullName,_ => new byte[2097152]).Id != PresetAsset.Load(preset).Id)
            throw new Exception("Exceeded Android asset size budget");
        server.State = new(true,"Björk","milkdrop",Audio:true,Asset:asset,CaptionSeconds:6.25,Palette:4);
        server.Start("127.0.0.1",port:((IPEndPoint)listener.LocalEndpoint).Port);
        using var socket = await Accept(true);
        var state = await Message(socket,"state");
        if (state["captionSeconds"]?.GetValue<double>() != 6.25 || state.Num("palette") != 4) throw new Exception("Caption timing or palette lost");
        var performance = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.PresetPerformance += (id,heavy,_) => performance.TrySetResult(id == asset.Id && heavy);
        await Send(socket,new { type = "performance",id = "stale",heavy = true });
        await Send(socket,new { type = "performance",id = asset.Id,heavy = true,fps = 12,width = 426,memoryMiB = 35 });
        if (!await performance.Task.WaitAsync(stop)) throw new Exception("Stale performance report");
        if (state.Str("id") != asset.Id || state["asset"] != null) throw new Exception("Unexpected asset id");
        await Send(socket,new { type = "clock",sent = 42L });
        if ((await Message(socket,"clock")).Num("sent") != 42) throw new Exception("Clock echo");
        await Send(socket,new { type = "asset",id = asset.Id });
        var packet = Convert.FromBase64String((await Message(socket,"asset")).Str("data"));
        if (BinaryPrimitives.ReadInt32BigEndian(packet) != 10 ||
            Convert.ToHexStringLower(SHA256.HashData(packet)) != asset.Id) throw new Exception("Invalid asset");
        server.Push(Enumerable.Repeat(.5f,1764).ToArray(),960);
        var pcm = await Receive(socket);
        if (pcm.Length != 3864 || BinaryPrimitives.ReadInt64BigEndian(pcm) != 960 ||
            BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(24)) != 16384) throw new Exception("PCM framing");
        socket.Close();
        using var reconnected = await Accept(false);
        var initial = await Message(reconnected,"state");
        if (!server.CanPrepare) throw new Exception("Missing prepare negotiation");
        server.Preload = custom;
        var offered = (await Message(reconnected,"prepare")).Str("id");
        if (offered == initial.Str("id") || offered.Length != 64) throw new Exception("Incorrect preload");
        await Send(reconnected,new { type = "asset",id = offered });
        var ahead = Convert.FromBase64String((await Message(reconnected,"asset")).Str("data"));
        if (Convert.ToHexStringLower(SHA256.HashData(ahead)) != offered) throw new Exception("Invalid upcoming package");
        if (Environment.GetEnvironmentVariable("MUSICSYNC_TEST_GLES") == "1" &&
            (!ahead.AsSpan(4,4).SequenceEqual("MSG1"u8) || offered == custom.Id))
            throw new Exception("Desktop GLES compilation missing");
        await Send(reconnected,new {type = "prepared", id = "unrelated", ok = 1});
        await Send(reconnected,new {type = "prepared", id = offered, ok = 1});
        while (server.PreparedId != custom.Id) await Task.Delay(10,stop);
        if (server.State.Asset != asset) throw new Exception("Premature switch");
        server.State = server.State with { Asset = custom };
        if ((await Message(reconnected,"state")).Str("id") != offered) throw new Exception("Prepared asset not used");
        Console.WriteLine($"Passed preparation and activation ({ahead.Length} bytes, desktop GLES: {offered != custom.Id}).");
        await Send(reconnected,new { type = "timing", lead = 9999, rtt = 64, jitter = 8 });
        await Send(reconnected,new { type = "clock",sent = 59 });
        await Message(reconnected,"clock");
        if (server.LeadMs != 240) throw new Exception("Unsafe timing report");
        long first = Projector.Clock+160;
        for (int i=0;i<5;i++) server.Push(new float[1764],960*i,first+20*i);
        for (int i=0;i<5;i++) {
            await Task.Delay(7+i*2,stop);
            var frame = await Receive(reconnected);
            if (frame.Length != 3864 || BinaryPrimitives.ReadInt64BigEndian(frame.AsSpan(16)) != first+20*i)
                throw new Exception("Arrival jitter changed the playout deadline");
        }
        var input = Enumerable.Range(0,44100).Select(i => i%71/100f).ToArray();
        var mixer = new Mixer(new Deck(input,1)) { Display = server, OutputMilliseconds = () => 0 };
        var local = new float[input.Length];
        for (int i=0;i<input.Length;i+=1764)
            if (mixer.Read(local,i,1764) != 1764) throw new Exception("Read-ahead lost the tail");
        if (!local.SequenceEqual(input) || mixer.Read(local,0,20) != 0) throw new Exception("Local frames changed");
        mixer.Position = .1;
        mixer.Read(local,0,1764);
        if (local[0] != input[8820]) throw new Exception("Stale frames after seek");
        var future = new float[4096];
        mixer.ReadFuture(future,Projector.Clock+160);
        if (input.AsSpan(10584).IndexOf(future) < 0)
            throw new Exception("Invalid future stereo window");
        // WASAPI passes byte-backed WaveBuffers through the NAudio adapter.
        var adapter = mixer.ToWaveProvider();
        var bytes = new byte[1764 * sizeof(float) + 8];
        if (adapter.Read(bytes,8,bytes.Length-8) != bytes.Length-8 ||
            !System.Runtime.InteropServices.MemoryMarshal.Cast<byte,float>(bytes.AsSpan(8)).SequenceEqual(input.AsSpan(10584,1764)))
            throw new Exception("WASAPI read-ahead changed local samples");
        mixer.Position = .1;
        mixer.Read(local,0,1764);
        server.State = server.State with { Playing = false };
        server.State = server.State with { Playing = true };
        mixer.Read(local,0,1764);
        if (local[0] != input[10584]) throw new Exception("Lost buffered samples after pause");
        reconnected.Close();
        server.State = new(true,"Test","spectrum",VideoWidth:640);
        using var video = await Accept(false,1);
        if ((await Message(video,"state")).Num("videoWidth") != 640 || server.LeadMs != 460)
            throw new Exception("Timed AVC negotiation");
        await Send(video,new { type = "timing", buffer = 9999 });
        await Send(video,new { type = "clock", sent = 99 });
        await Message(video,"clock");
        if (server.LeadMs != 640) throw new Exception("Video lead exceeded its bound");
        long deadline = Projector.Clock+server.LeadMs;
        byte[] idr = [0,0,0,1,0x65];
        if (!server.VideoFrame(640,idr,deadline)) throw new Exception("Rejected frame");
        var wire = new byte[20+idr.Length];
        await video.ReadExactlyAsync(wire,stop);
        if (BinaryPrimitives.ReadInt32BigEndian(wire) != -2097152-idr.Length ||
            BinaryPrimitives.ReadInt64BigEndian(wire.AsSpan(4)) <= 0 ||
            BinaryPrimitives.ReadInt64BigEndian(wire.AsSpan(12)) != deadline ||
            !wire.AsSpan(20).SequenceEqual(idr)) throw new Exception("Timed AVC framing");
        Console.WriteLine("Passed projector TLS, confirmation, clock, asset, PCM, reconnect and timed AVC.");
    }
}
