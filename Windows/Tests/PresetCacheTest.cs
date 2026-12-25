using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MusicSync;

// Installs from a small preset cache, as scripts/preset-cache.sh lays it out.
static class PresetCacheTest
{
    sealed class Files(Dictionary<string,byte[]> files) : HttpMessageHandler
    {
        public readonly List<string> Requests = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add(path);
            return Task.FromResult(files.TryGetValue(path,out var data) ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) } :
                new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    sealed class Quiet : IProgress<double> { public void Report(double value) { } }

    static void Check(bool ok,string message) { if (!ok) throw new Exception(message); }
    static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
    static byte[] Deflate(byte[] data)
    {
        using var result = new MemoryStream();
        using (var stream = new DeflateStream(result,CompressionLevel.Optimal,true)) stream.Write(data);
        return result.ToArray();
    }

    public static async Task Run(string root)
    {
        root = Path.Combine(root,"preset-cache");
        byte[] good = Encoding.UTF8.GetBytes("[preset00]\nzoom=1\n"), own = Encoding.UTF8.GetBytes("[preset00]\nzoom=2\n"), code = Encoding.UTF8.GetBytes("compiled shader");
        string shader = new string('a',64)+".dxbc", other = "..\\outside.dxbc";
        var builtIn = Directory.CreateDirectory(Path.Combine(root,"BuiltIn")).FullName;
        File.WriteAllBytes(Path.Combine(builtIn,"Own.milk"),own);
        File.WriteAllText(Path.Combine(builtIn,"Changed.milk"),"edited");

        var chunk = new MemoryStream();
        int[] Put(byte[] data) { int at = (int)chunk.Length; chunk.Write(data); return [0,at,data.Length]; }
        double[] measure = [.1,.2,.3,1,0,0,1];
        int[] milk = Put(good), picture = Put([1,2,3]), compiled = Put(Deflate(code));
        var presets = new object[]
        {
            new { name = "Good",category = 0,sha256 = Hash(good),milk,picture,measure,shaders = new[] { new { name = shader,place = compiled },new { name = other,place = compiled } } },
            new { name = "..\\Bad",category = 0,sha256 = Hash(good),milk },
            new { name = "Fails",category = 0,sha256 = Hash(good),milk,error = "no" },
            new { name = "Elsewhere",category = 1,sha256 = Hash(good),milk },
            new { name = "Own",category = 2,sha256 = Hash(own),picture,measure },
            new { name = "Changed",category = 2,sha256 = Hash(own),picture,measure },
        };
        var bytes = chunk.ToArray();
        var json = JsonSerializer.SerializeToUtf8Bytes(new { format = 1,renderer = 6,categories = new[] { "Dancer","Fractal","Built-in" },chunks = new[] { Hash(bytes) },presets });
        var list = new MemoryStream();
        using (var gzip = new GZipStream(list,CompressionMode.Compress,true)) gzip.Write(json);
        byte[] Index(int renderer) => JsonSerializer.SerializeToUtf8Bytes(new { format = 1,datasets = new[] { new { id = "x",catalogs = new { windows = "datasets/x/windows.json.gz" } } },
            latest = new Dictionary<string,string> { [renderer.ToString()] = "x" } });
        var files = new Dictionary<string,byte[]> { ["/c/index.json"] = Index(6),["/c/datasets/x/windows.json.gz"] = list.ToArray(),[$"/c/chunks/{Hash(bytes)}.bin"] = bytes };
        var server = new Files(files);
        using var http = new HttpClient(server);
        var cache = new PresetCache(http,"https://cache.test/c/");
        string packs = Path.Combine(root,"Packs"), shaders = Path.Combine(root,"Shaders"), pictures = Path.Combine(root,"Pictures");
        var places = new PresetCache.Places(packs,shaders,builtIn,file => Path.Combine(pictures,Path.GetFileNameWithoutExtension(file)+".jpg"));

        var catalog = await cache.Read(default) ?? throw new Exception("No preset cache");
        var measures = await cache.Install(catalog,["Dancer"],places,new Quiet(),default);
        var installed = PresetPack.Files(packs,"Dancer").Single();
        Check(File.ReadAllBytes(installed).SequenceEqual(good) && Path.GetFileName(installed) == "00001 - Good.milk","Preset from the cache");
        Check(Directory.GetFileSystemEntries(packs).Length == 1 && !PresetPack.Files(packs,"Fractal").Any(),"Only the chosen category");
        Check(Directory.GetFiles(shaders).Single() == Path.Combine(shaders,shader) && File.ReadAllBytes(Path.Combine(shaders,shader)).SequenceEqual(code),"Compiled shader from the cache");
        Check(Directory.GetFiles(pictures).Select(Path.GetFileName).Order().SequenceEqual(["00001 - Good.jpg","Own.jpg"]),"Pictures, and none for a changed preset");
        Check(measures.Keys.Order().SequenceEqual(new[] { installed,Path.Combine(builtIn,"Own.milk") }.Order()) && measures[installed].SequenceEqual(measure),"Measurements from the cache");
        Check(server.Requests.Count == 3,"One request for each file");

        // A damaged file leaves nothing behind.
        files[$"/c/chunks/{Hash(bytes)}.bin"] = [..bytes[..^1],(byte)~bytes[^1]];
        Directory.Delete(packs,true);
        try { await cache.Install(catalog,["Dancer"],places,new Quiet(),default); throw new Exception("Installed a damaged file"); }
        catch (InvalidDataException) { }
        Check(Directory.GetFileSystemEntries(packs).Length == 0,"Nothing of a damaged download stays");
        files["/c/index.json"] = Index(5);
        Check(await cache.Read(default) == null,"A set for another renderer is not used");
        Console.WriteLine("Passed the preset cache checks.");
    }
}
