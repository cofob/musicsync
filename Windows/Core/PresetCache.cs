using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace MusicSync;

// Presets of the Cream of the Crop pack and the bundled ones, made ready on another computer: compiled shaders, a picture and the
// measurements of each. PresetCatalog.swift describes the list. scripts/preset-cache.sh makes the files.
public sealed class PresetCache(HttpClient http,string address = PresetCache.Address)
{
    public const string Address = "https://musicsync-cache.cfb.wtf/milkdrop/";
    // Keep both aligned with MilkDropKit/CacheVersion.swift. A set for another renderer has other shaders and pictures.
    const int Format = 1, Renderer = 6;
    const string Bundled = "Built-in";
    const int Largest = 64<<20;

    public sealed record Shader(string Name,int[] Place);
    public sealed record Preset(string Name,int Category,string? Error,int[]? Picture,double[]? Measure,string? Sha256,int[]? Milk,Shader[]? Shaders);
    public sealed record Catalog(int Format,int Renderer,string[] Categories,string[] Chunks,Preset[] Presets);
    sealed record Dataset(string Id,Dictionary<string,string>? Catalogs);
    sealed record Index(int Format,Dataset[] Datasets,Dictionary<string,string> Latest);

    /// Folder gets a folder for each category, Shaders the compiled shaders. BuiltIn has the bundled presets. Picture gives the
    /// place for the picture of an installed file.
    public sealed record Places(string Folder,string Shaders,string BuiltIn,Func<string,string> Picture);

    async Task<byte[]> Get(string path,CancellationToken cancel)
    {
        using var response = await http.GetAsync(address+path,HttpCompletionOption.ResponseHeadersRead,cancel);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > Largest) throw new InvalidDataException("A file of the preset cache is too large.");
        return await response.Content.ReadAsByteArrayAsync(cancel);
    }

    /// Null when the cache has no set for this version of the app.
    public async Task<Catalog?> Read(CancellationToken cancel)
    {
        var index = JsonSerializer.Deserialize<Index>(await Get("index.json",cancel),JsonSerializerOptions.Web);
        if (index?.Format != Format || !index.Latest.TryGetValue(Renderer.ToString(),out var id) ||
            index.Datasets.FirstOrDefault(d => d.Id == id)?.Catalogs?.GetValueOrDefault("windows") is not { } path) return null;
        using var gzip = new GZipStream(new MemoryStream(await Get(path,cancel)),CompressionMode.Decompress);
        var catalog = await JsonSerializer.DeserializeAsync<Catalog>(gzip,JsonSerializerOptions.Web,cancel);
        return catalog is { Format:Format,Renderer:Renderer } ? catalog : null;
    }

    static bool Safe(string name) => name.Length > 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !name.Contains('\\') && !name.Contains(':');
    static bool ShaderName(string name) => name.Length == 69 && name.EndsWith(".dxbc",StringComparison.Ordinal) && name[..64].All(char.IsAsciiHexDigitLower);

    /// Installs whole categories, and what the cache has for the bundled presets. Returns the measurements by file.
    public async Task<Dictionary<string,double[]>> Install(Catalog catalog,string[] categories,Places places,IProgress<double> progress,CancellationToken cancel)
    {
        if (categories.Length == 0 || categories.Any(c => !PresetPack.Categories.Contains(c))) throw new ArgumentException("Unknown category.");
        Directory.CreateDirectory(places.Shaders);
        Directory.CreateDirectory(places.Folder);
        var bundled = Directory.EnumerateFiles(places.BuiltIn,"*.milk").GroupBy(f => Path.GetFileNameWithoutExtension(f),StringComparer.Ordinal)
            .ToDictionary(g => g.Key,g => g.First(),StringComparer.Ordinal);
        // Stage under the destination so each category can be renamed on its own volume.
        var staging = Directory.CreateDirectory(Path.Combine(places.Folder,Guid.NewGuid().ToString("N")));
        try
        {
            // What to do with the bytes of each chunk.
            var jobs = new Dictionary<int,List<(int[] Place,Action<byte[]> Use)>>();
            void Add(int[]? place,Action<byte[]> use)
            {
                if (place is not { Length:3 } || (uint)place[0] >= catalog.Chunks.Length) return;
                if (!jobs.TryGetValue(place[0],out var list)) jobs[place[0]] = list = [];
                list.Add((place,use));
            }
            var pictures = new List<(string Staged,string File)>();
            var measures = new Dictionary<string,double[]>(StringComparer.OrdinalIgnoreCase);
            var shaders = new HashSet<string>();
            int count = 0;
            foreach (var preset in catalog.Presets)
            {
                if ((uint)preset.Category >= catalog.Categories.Length || preset.Error != null) continue;
                string category = catalog.Categories[preset.Category], file;
                if (category == Bundled)
                {
                    if (!bundled.TryGetValue(preset.Name,out var known) || Hash(await File.ReadAllBytesAsync(known,cancel)) != preset.Sha256) continue;
                    file = known;
                }
                else
                {
                    if (!categories.Contains(category) || !Safe(preset.Name) || preset.Milk == null) continue;
                    // Names as PresetPack makes them.
                    var name = $"{++count:D5} - "+preset.Name[..Math.Min(preset.Name.Length,145)]+".milk";
                    var target = Path.Combine(Directory.CreateDirectory(Path.Combine(staging.FullName,category)).FullName,name);
                    file = Path.Combine(places.Folder,category,name);
                    Add(preset.Milk,bytes => File.WriteAllBytes(target,bytes));
                }
                if (preset.Measure is { Length:7 }) measures[file] = preset.Measure;
                var picture = Path.Combine(staging.FullName,pictures.Count+".jpg");
                pictures.Add((picture,file));
                Add(preset.Picture,bytes => File.WriteAllBytes(picture,bytes));
                foreach (var shader in preset.Shaders ?? [])
                {
                    var path = Path.Combine(places.Shaders,shader.Name);
                    if (!ShaderName(shader.Name) || !shaders.Add(shader.Name) || File.Exists(path)) continue;
                    Add(shader.Place,bytes =>
                    {
                        var temp = path+"."+Guid.NewGuid().ToString("N");
                        File.WriteAllBytes(temp,Inflate(bytes));
                        File.Move(temp,path,true);
                    });
                }
            }
            int done = 0;
            foreach (var (chunk,uses) in jobs)
            {
                var id = catalog.Chunks[chunk];
                var data = await Get($"chunks/{id}.bin",cancel);
                if (Hash(data) != id) throw new InvalidDataException("A file of the preset cache is damaged.");
                foreach (var (place,use) in uses)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (place[1] < 0 || place[2] < 1 || place[1] > data.Length-place[2]) throw new InvalidDataException("The preset cache is damaged.");
                    use(data[place[1]..(place[1]+place[2])]);
                }
                progress.Report((double)++done/jobs.Count);
            }
            cancel.ThrowIfCancellationRequested();
            if (categories.Any(c => !Directory.Exists(Path.Combine(staging.FullName,c)))) throw new InvalidDataException("The preset cache lacks a category.");
            foreach (var category in categories)
                Directory.Move(Path.Combine(staging.FullName,category),Path.Combine(places.Folder,category));
            foreach (var (staged,file) in pictures)
            {
                if (!File.Exists(staged)) continue;
                var target = places.Picture(file);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(staged,target,true);
            }
            return measures;
        }
        finally { staging.Delete(true); }
    }

    static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    static byte[] Inflate(byte[] data)
    {
        using var source = new DeflateStream(new MemoryStream(data),CompressionMode.Decompress);
        using var result = new MemoryStream();
        var buffer = new byte[65536];
        for (int n; (n = source.Read(buffer)) > 0;)
        {
            result.Write(buffer,0,n);
            if (result.Length > 1<<21) throw new InvalidDataException("A shader of the preset cache is too large.");
        }
        return result.ToArray();
    }
}
