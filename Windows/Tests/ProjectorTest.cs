using NAudio.Wave;
using MusicSync;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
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
        string desktop = Projector.NewIdentity(), receiver = Projector.NewIdentity(), code = "";
        await using var server = new Projector(desktop);
        using var listener = new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        using var timeout = new CancellationTokenSource(15000);
        var stop = timeout.Token;
        async Task Send(NetworkStream client,object payload)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
            byte[] header = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(header,bytes.Length);
            await client.WriteAsync(header,stop);
            await client.WriteAsync(bytes,stop);
        }
        async Task<byte[]> Receive(NetworkStream client)
        {
            byte[] header = new byte[4];
            await client.ReadExactlyAsync(header,stop);
            int length = BinaryPrimitives.ReadInt32BigEndian(header);
            if (length is < -3864 or 0 or > 3 * 1024 * 1024 || (length < 0 && length != -3864)) throw new Exception("Invalid length");
            byte[] data = new byte[Math.Abs(length)];
            await client.ReadExactlyAsync(data,stop);
            return data;
        }
        async Task<JsonNode> Message(NetworkStream client,string type)
        {
            while (true)
            {
                var result = JsonNode.Parse(await Receive(client))!;
                if (result.Str("type") == "ping") { await Send(client,new {type = "pong"}); continue; }
                if (result.Str("type") != type) throw new Exception("Expected " + type);
                return result;
            }
        }
        async Task<NetworkStream> Accept(bool pairing,int buffered = 0,int scene = 0,int overlap = 0)
        {
            var tcp = await listener.AcceptTcpClientAsync(stop);
            var stream = tcp.GetStream();
            var hello = await Message(stream,"hello");
            if (hello.Num("v") != 3 || hello.Str("id") != desktop) throw new Exception("Hello");
            code = hello.Str("code");
            await Send(stream,new {type = "hello",v = 3,id = receiver,sync = 1,prepare = pairing ? 0 : 1,avc = buffered,buffered,scene,overlap,name = "Android"});
            if (pairing)
            {
                while (!server.CanConfirm) await Task.Delay(10,stop);
                if (code.Length != 6 || server.Code != code || server.Connected)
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
        server.State = new(true,"Björk","milkdrop",Audio:true,Asset:asset,CaptionSeconds:6.25,Palette:4,Compat:1,RenderProfile:2);
        server.Start("127.0.0.1",port:((IPEndPoint)listener.LocalEndpoint).Port);
        using var socket = await Accept(true);
        var state = await Message(socket,"state");
        if (state["captionSeconds"]?.GetValue<double>() != 6.25 || state.Num("palette") != 4 || state.Num("compat") != 1 ||
            state.Num("renderProfile") != 2 || state["exact"]?.GetValue<bool>() != true || new ProjectorState(RenderProfile:1).Exact) throw new Exception("Caption timing, palette, mode or render profile lost");
        var performance = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.PresetPerformance += report => performance.TrySetResult(report.Id == asset.Id && report.Heavy);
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
        var pause = System.Diagnostics.Stopwatch.StartNew();
        using var reconnected = await Accept(false);
        if (pause.ElapsedMilliseconds > 1900) throw new Exception("Slow reconnection");
        if (server.Traffic.Sent < 4+pcm.Length || server.Traffic.Received < 100) throw new Exception("Traffic");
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
        await Send(reconnected,new { type = "usage",cpu = 12,gpu = 140,thermal = 1 });
        await Send(reconnected,new { type = "clock",sent = 60 });
        await Message(reconnected,"clock");
        if (server.Usage != new ProjectorUsage(12,100,1)) throw new Exception("Usage report");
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
        var mixer = new Mixer(new Deck(input,1)) { Displays = [server], OutputMilliseconds = () => 0 };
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
        video.Close();

        // The receiver draws its own preset until the video hides it, and shows the video until its own picture is ready.
        server.State = new(true,"","milkdrop",Asset:asset,VideoWidth:640);
        using (var overlap = await Accept(false,1,0,1))
        {
            var both = await Message(overlap,"state");
            if (both.Num("videoWidth") != 640 || both.Str("id") == "" || server.VideoShown != 0) throw new Exception("Picture dropped before the video");
            await Send(overlap,new { type = "picture",video = 640 });
            if ((await Message(overlap,"state")).Str("id") != "" || server.VideoShown != 640) throw new Exception("Hidden picture still drawn");
            server.State = server.State with { VideoWidth = 0 };
            if ((await Message(overlap,"state")).Str("id") == "") throw new Exception("No preset after the video");
            if (server.VideoFrame(854,idr,deadline) || !server.VideoFrame(640,idr,deadline)) throw new Exception("Video stopped too early");
            await Send(overlap,new { type = "picture",video = 0 });
            await Send(overlap,new { type = "clock",sent = 5 });
            await Message(overlap,"clock");
            if (server.VideoShown != 0 || server.VideoFrame(640,idr,deadline)) throw new Exception("Video after the change");
            var other = new PresetAsset(new string('a',64),asset.Bytes);
            server.State = server.State with { Asset = other,Held = asset };
            await Send(overlap,new { type = "clock",sent = 6 });
            await Message(overlap,"clock");
            server.State = server.State with { Caption = "Held" };
            if ((await Message(overlap,"state")).Str("id") != both.Str("id")) throw new Exception("Held preset");
        }

        server.Preload = null;
        // An old receiver never gets the mode.
        server.State = new(true,"","milkdrop",Asset:asset,Scene:1);
        using (var old = await Accept(false))
            if ((await Message(old,"state")).Num("scene") != 0 || server.CanCompute) throw new Exception("Scene sent to an old receiver");
        using (var other = await Accept(false,1,ProjectorScene.Version+1))
            if ((await Message(other,"state")).Num("scene") != 0 || server.CanCompute) throw new Exception("Scene sent to another version");
        // No sound for the picture while the computed frames arrive.
        using (var quiet = await Accept(false,1,ProjectorScene.Version,1))
        {
            string shown = (await Message(quiet,"state")).Str("id");
            var block = new float[1764];
            async Task<long> Sound(int live)
            {
                await Send(quiet,new { type = "scene",id = shown,width = 426,height = 240,fps = 30,live });
                await Send(quiet,new { type = "clock",sent = 8 });
                byte[] header = new byte[4];
                while (true) // Skip the sound of the last call.
                {
                    await quiet.ReadExactlyAsync(header,stop);
                    int length = BinaryPrimitives.ReadInt32BigEndian(header);
                    var data = new byte[Math.Abs(length)];
                    await quiet.ReadExactlyAsync(data,stop);
                    if (length > 0 && System.Text.Encoding.UTF8.GetString(data).Contains("\"clock\"")) break;
                }
                long bytes = server.Traffic.Sent;
                server.Push(block,0);
                await Task.Delay(100,stop);
                return server.Traffic.Sent-bytes;
            }
            if (await Sound(0) < 3840 || await Sound(1) >= 3840 || await Sound(0) < 3840) throw new Exception("Sound with computed frames");
            server.State = server.State with { Audio = true };
            if (await Sound(1) < 3840) throw new Exception("Sound for the projector's speaker");
            server.State = server.State with { Audio = false };
        }
        using var scenes = await Accept(false,1,ProjectorScene.Version);
        var advertised = await Message(scenes,"state");
        if (advertised.Num("scene") != 1 || !server.CanCompute) throw new Exception("Scene negotiation");
        async Task Settle() { await Send(scenes,new { type = "clock",sent = 7 }); await Message(scenes,"clock"); }
        await Send(scenes,new { type = "scene",id = "",width = 426,height = 240,fps = 30 });
        await Settle();
        if (server.Scene is not { Asset: null, Width: 426, Fps: 30 }) throw new Exception("Scene target without shaders");
        string id = advertised.Str("id");
        await Send(scenes,new { type = "scene",id,width = 426,height = 240,fps = 30,live = 1 });
        await Settle();
        if (server.Scene is not { Live: true } ready || ready.Asset != asset || ready.Id != Convert.ToUInt64(id[..16],16)) throw new Exception("Scene target");
        async Task<(long at,byte[] data)> Scene()
        {
            byte[] header = new byte[20];
            while (true)
            {
                await scenes.ReadExactlyAsync(header.AsMemory(0,4),stop);
                int length = BinaryPrimitives.ReadInt32BigEndian(header);
                if (length > 0) { await scenes.ReadExactlyAsync(new byte[length],stop); continue; }
                if (length >= -4194304 || length < -4194304-ProjectorScene.Largest) throw new Exception("Scene length");
                await scenes.ReadExactlyAsync(header.AsMemory(4),stop);
                byte[] data = new byte[-4194304-length];
                await scenes.ReadExactlyAsync(data,stop);
                return (BinaryPrimitives.ReadInt64BigEndian(header.AsSpan(12)),data);
            }
        }
        long due = Projector.Clock+200;
        server.SceneFrame([9,9],Projector.Clock-1000);
        server.SceneFrame([1,2,3],due);
        var first3 = await Scene();
        if (first3.at != due || first3.data is not [1,2,3]) throw new Exception("Scene framing");
        if (ProjectorScene.Name("a") != 0xE40C292C) throw new Exception("Caption name");
        if (Environment.GetEnvironmentVariable("MUSICSYNC_TEST_GLES") == "1")
        {
            using var sender = new ProjectorScene(server,(samples,at) => { for (int i=0;i<4096;i++) samples[i] = MathF.Sin(i*.1f)*.5f; return at; });
            var times = new List<long>();
            for (int i=0;i<30;i++)
            {
                var (at,data) = await Scene();
                if (!data.AsSpan(0,3).SequenceEqual("MSC"u8) || BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(12)) != ready.Id) throw new Exception("Scene packet");
                times.Add(at);
            }
            if (sender.Failed || sender.Blocks(asset) || times.Zip(times.Skip(1),(a,b) => b-a).Any(d => d is < 33 or > 34))
                throw new Exception("Scene pacing: "+string.Join(' ',times.Zip(times.Skip(1),(a,b) => b-a)));
            Console.WriteLine("Passed frames computed by MilkDropCore.");
        }
        // Another projector at the saved address, then one that still expects TLS.
        foreach (bool tls in new[] { false,true })
        {
            await using var client = new Projector(desktop);
            client.Start("127.0.0.1",Projector.NewIdentity(),((IPEndPoint)listener.LocalEndpoint).Port);
            using var tcp = await listener.AcceptTcpClientAsync(stop);
            var stream = tcp.GetStream();
            await Message(stream,"hello");
            if (tls) await stream.WriteAsync(new byte[] { 0x15,3,1,0,2,2,10 },stop);
            else await Send(stream,new {type = "hello",v = 3,id = receiver,sync = 1,name = "Other"});
            while (client.Status.StartsWith("Conn") || client.Status.StartsWith("Compare")) await Task.Delay(10,stop);
            if (client.Connected || !client.Status.StartsWith(tls ? "Update MusicSync" : "Another projector"))
                throw new Exception("Accepted a wrong receiver: "+client.Status);
        }
        Console.WriteLine("Passed projector hello, confirmation, identity, clock, asset, PCM, reconnect, timed AVC and scenes.");
    }
}
