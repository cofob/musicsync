using System.Diagnostics;
using System.Text.RegularExpressions;

namespace MusicSync;

public static partial class Device
{
    // Keep an account-scoped high-water mark. The iPod owns Play Counts, so
    // cumulative counters must not be submitted again after a later sync.
    public static async Task<int> Scrobble(string root,string guid,IEnumerable<Song> catalog,Library db,Server server)
    {
        var path = DeviceLibrary.Local(root,"iPod_Control/iTunes/Play Counts");
        if (path == null) return 0;
        if (new FileInfo(path).Length > 67108864) throw new InvalidDataException("Unexpected play count file size.");
        var entries = Swift.Run("plays",[],database:await File.ReadAllBytesAsync(CheckedDatabase(root)),
            guid:guid,counts:await File.ReadAllBytesAsync(path)).Plays!;
        var index = catalog.GroupBy(s => s.Key,StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key,g => g.Single(),StringComparer.OrdinalIgnoreCase);
        var journal = Path.Combine(db.Folder,Server.Hash(guid.ToUpperInvariant()) + ".counts");
        var sent = File.Exists(journal) ?
            System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,Counter>>(File.ReadAllText(journal))! : [];
        int total = 0;
        foreach (var entry in entries)
        {
            if (!index.TryGetValue(entry.Key,out var song) || entry.Count > 10000) continue;
            var old = sent.GetValueOrDefault(song.Id);
            var remaining = old == null || entry.Count < old.Count ? entry.Count :
                entry.Count == old.Count && entry.Last > old.Last ? 1 : entry.Count - old.Count;
            var last = (long)(entry.Last ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            while (remaining > 0)
            {
                long time = last - (remaining-1L)*Math.Max(1,song.Duration);
                await server.Call("scrobble",("id",song.Id),("submission","true"),("time",(time*1000).ToString()));
                remaining--;
                sent[song.Id] = new Counter(entry.Count-remaining,entry.Last);
                File.WriteAllText(journal+".tmp",System.Text.Json.JsonSerializer.Serialize(sent));
                File.Move(journal+".tmp",journal,true);
                total++;
            }
        }
        return total;
    }

    record Counter(uint Count,double? Last);
    static async Task<string> Thumbnail(string folder, byte[] input)
    {
        var file = Path.Combine(folder,Guid.NewGuid() + ".rgba");
        var info = new ProcessStartInfo(FFmpeg) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
        foreach (var arg in new[] { "-v","error","-protocol_whitelist","pipe","-i","pipe:0","-frames:v","1",
            "-vf","scale=320:320:force_original_aspect_ratio=decrease,pad=320:320:(ow-iw)/2:(oh-ih)/2",
            "-pix_fmt","rgba","-f","rawvideo",file }) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        try { await process.StandardInput.BaseStream.WriteAsync(input); }
        finally { process.StandardInput.Close(); await process.WaitForExitAsync(); }
        if (process.ExitCode != 0) throw new InvalidDataException("Cover conversion failed.");
        return file;
    }

    public static string Database(string root) => Path.Combine(root, "iPod_Control", "iTunes", "iTunesDB");
    public static string? GuidFromDisk(string root)
    {
        foreach (var name in new[] { "SysInfoExtended", "SysInfo" })
        {
            var path = DeviceLibrary.Local(root,"iPod_Control/Device/"+name);
            if (path == null || new FileInfo(path).Length is <=0 or >1048576) continue;
            var match = Regex.Match(File.ReadAllText(path), @"FireWireGUID(?:</key>\s*<string>|:\s*)(?:0x)?([a-f0-9]{16})\b",
                RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
            if (match.Success) return match.Groups[1].Value;
        }
        return null;
    }

    public static string FFmpeg => File.Exists(Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"))
        ? Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe") : "ffmpeg";

    public static async Task ConvertFile(string input, string output, Song? metadata = null,int bitrate = 0,string? lyrics = null,
        CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo(FFmpeg) { UseShellExecute = false, CreateNoWindow = true };
        foreach (string arg in new[] { "-nostdin","-v","error","-n","-protocol_whitelist","file,pipe","-i",input,"-map","0:a:0","-vn" })
            info.ArgumentList.Add(arg);
        var codec = Path.GetExtension(output) switch {
            ".flac" => new[] { "-c:a","flac" },
            ".opus" => ["-c:a","libopus","-b:a",(SyncPolicy.OpusRates.Contains(bitrate) ? bitrate : 128)+"k"],
            ".mp3" => ["-c:a","libmp3lame","-b:a","256k"],
            ".m4a" => ["-c:a","aac","-b:a",(SyncPolicy.AacRates.Contains(bitrate) ? bitrate : 256)+"k","-ar","44100","-ac","2"],
            _ => throw new ArgumentException("Unknown audio format")
        };
        foreach (var arg in codec) info.ArgumentList.Add(arg);
        if (metadata != null)
        {
            foreach (var (name,value) in new (string,string)[] {
                ("title",metadata.Title), ("artist",metadata.Artist), ("album",metadata.Album),
                ("album_artist",metadata.AlbumArtist), ("disc",metadata.Disc > 0 ? metadata.Disc.ToString() : ""),
                ("genre",metadata.Genre), ("track",metadata.Track > 0 ? metadata.Track.ToString() : ""),
                ("date",metadata.Year > 0 ? metadata.Year.ToString() : "") })
            {
                if (value.Length == 0) continue;
                info.ArgumentList.Add("-metadata");
                info.ArgumentList.Add(name + "=" + value);
            }
        }
        if (!string.IsNullOrWhiteSpace(lyrics) && lyrics.Length <= 12000 && !lyrics.Contains('\0'))
        {
            info.ArgumentList.Add("-metadata");
            info.ArgumentList.Add("lyrics="+lyrics);
        }
        if (Path.GetExtension(output) == ".m4a")
            foreach (var argument in new[] { "-movflags","+faststart","-f","ipod" }) info.ArgumentList.Add(argument);
        info.ArgumentList.Add(output);
        using var process = Process.Start(info)!;
        try { await process.WaitForExitAsync(cancel); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { }
            await process.WaitForExitAsync();
            throw;
        }
        if (process.ExitCode != 0) throw new IOException("FFmpeg conversion failed.");
    }
}
