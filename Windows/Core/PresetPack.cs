using System.Formats.Tar;
using System.IO.Compression;

namespace MusicSync;

// Keep the revision and category list aligned with MilkDropKit/Library/PresetPack.swift.
public static class PresetPack
{
    const string Revision = "0180df21f5e0bd39b9060cc5de420ed2f1f9e509";
    public static readonly string[] Categories = ["Dancer","Drawing","Fractal","Geometric","Hypnotic",
        "Particles","Reaction","Sparkle","Supernova","Transition","Waveform"];

    public static IEnumerable<string> Files(string folder,string category)
    {
        if (!Categories.Contains(category)) throw new ArgumentException("Unknown preset category.");
        var path = Path.Combine(folder,category);
        return Directory.Exists(path) ? Directory.EnumerateFiles(path,"*.milk") : [];
    }

    public static async Task Download(string folder,string[] categories,IProgress<int> progress,CancellationToken cancel)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        using var stream = await http.GetStreamAsync(
            $"https://codeload.github.com/projectM-visualizer/presets-cream-of-the-crop/tar.gz/{Revision}",cancel);
        await Install(stream,folder,categories,progress,cancel);
    }

    public static async Task Install(Stream stream,string folder,string[] categories,IProgress<int> progress,CancellationToken cancel)
    {
        if (categories.Length == 0 || categories.Any(c => !Categories.Contains(c))) throw new ArgumentException("Unknown category.");
        Directory.CreateDirectory(folder);
        // Stage under the destination so each category can be renamed on its own volume.
        var staging = Directory.CreateDirectory(Path.Combine(folder,Guid.NewGuid().ToString("N")));
        try
        {
            using var gzip = new GZipStream(stream,CompressionMode.Decompress,true);
            using var tar = new TarReader(gzip);
            int count = 0;
            long total = 0;
            while (await tar.GetNextEntryAsync(copyData:false,cancellationToken:cancel) is {} entry)
            {
                if ((total += entry.Length) > 1024L*1024*1024) throw new InvalidDataException("Preset pack exceeds size limit.");
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) ||
                    entry.DataStream == null || entry.Length is < 1 or > 1048576) continue;
                var parts = entry.Name.Split('/');
                if (parts.Length < 3) continue;
                string category = parts[1].Trim('!',' '), name = parts[^1];
                if (!categories.Contains(category) || !name.EndsWith(".milk",StringComparison.OrdinalIgnoreCase) ||
                    name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('\\') || name.Contains(':')) continue;
                // The tar directory structure, links and device names are never extracted.
                var dir = Directory.CreateDirectory(Path.Combine(staging.FullName,category));
                var path = Path.Combine(dir.FullName,$"{++count:D5} - "+name[..Math.Min(name.Length-5,145)]+".milk");
                await using var target = new FileStream(path,FileMode.CreateNew,FileAccess.Write);
                await entry.DataStream.CopyToAsync(target,cancel);
                if (count%50 == 0) progress.Report(count);
            }
            cancel.ThrowIfCancellationRequested();
            if (categories.Any(c => !Directory.Exists(Path.Combine(staging.FullName,c)))) throw new InvalidDataException("Incomplete preset archive.");
            foreach (var category in categories)
                Directory.Move(Path.Combine(staging.FullName,category),Path.Combine(folder,category));
            progress.Report(count);
        }
        finally { staging.Delete(true); }
    }
}
