using MusicSync;
using System.Buffers.Binary;
using System.Net;
using System.Net.WebSockets;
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
        await using var server = new Projector(root,cert);
        await server.Start(IPAddress.Loopback,0);
        using var timeout = new CancellationTokenSource(10000);
        var stop = timeout.Token;
        async Task<ClientWebSocket> Connect(string credential)
        {
            var client = new ClientWebSocket();
            client.Options.Proxy = null;
            client.Options.RemoteCertificateValidationCallback = (_,certificate,_,_) =>
                certificate?.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant().StartsWith(server.Pin) == true;
            await client.ConnectAsync(new Uri(server.Address),stop);
            await Send(client,new { type = "hello",v = 1,auth = credential,name = "Android" });
            return client;
        }
        async Task Send(ClientWebSocket client, object payload) =>
            await client.SendAsync(JsonSerializer.SerializeToUtf8Bytes(payload).AsMemory(),WebSocketMessageType.Text,true,stop);
        async Task<byte[]> Receive(ClientWebSocket client)
        {
            byte[] data = new byte[8192];
            int i = 0;
            while (true)
            {
                var response = await client.ReceiveAsync(data.AsMemory(i),stop);
                i += response.Count;
                if (response.EndOfMessage) return data[..i];
            }
        }
        async Task<JsonNode> Message(ClientWebSocket client,string type)
        {
            var result = JsonNode.Parse(await Receive(client))!;
            if (result.Str("type") != type) throw new Exception("Expected " + type);
            return result;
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
        using var rejected = await Connect("wrong");
        await Message(rejected,"denied");
        using var socket = await Connect(server.Pair());
        string token = (await Message(socket,"hello")).Str("token");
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
        if (pcm.Length != 3856 || BinaryPrimitives.ReadInt64BigEndian(pcm) != 960 ||
            BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(16)) != 16384) throw new Exception("PCM framing");
        using var reconnected = await Connect(token);
        await Message(reconnected,"hello");
        server.Revoke();
        using var revoked = await Connect(token);
        await Message(revoked,"denied");
        Console.WriteLine("Passed Android WSS pairing, clock, asset, PCM, reconnect and revocation.");
    }
}
