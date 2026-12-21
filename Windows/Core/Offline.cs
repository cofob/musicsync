namespace MusicSync;

public readonly record struct OfflineOptions(string? Format,int Bitrate,long LimitBytes);
public readonly record struct StorageUsage(int Songs,long AudioBytes,long ArtworkBytes,long LyricBytes);

public sealed partial class Library
{
    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
        { "cover","lyrics","part","tmp","json","jsonl","db","pfx","counts" };
    readonly object storage = new();
    long? cachedBytes;

    string ConvertedFor(Song song,string format) => Path.Combine(Folder,Server.Hash(song.Id)+".offline."+format);

    // Keep originals distinct from streams converted by the server. An export
    // or a device sync always requests the original even if AAC is on disk.
    public string FileFor(Song song)
    {
        if (song is DeviceSong local) return local.AudioFile ?? "";
        var original = OriginalFor(song);
        if (File.Exists(original)) return original;
        foreach (var format in new[] { "aac","mp3" })
        {
            var converted = ConvertedFor(song,format);
            if (File.Exists(converted)) return converted;
        }
        return original;
    }

    enum Kind { Audio, Cover, Lyrics }
    IEnumerable<(Kind Kind,FileInfo File)> Files()
    {
        foreach (var file in new DirectoryInfo(Folder).EnumerateFiles())
        {
            var name = file.Name;
            if (name.Length <= 65 || name[64] != '.' || !name[..64].All(char.IsAsciiHexDigit) ||
                file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            var suffix = name[65..];
            if (suffix == "cover") yield return (Kind.Cover,file);
            else if (suffix == "lyrics") yield return (Kind.Lyrics,file);
            else if (suffix is "offline.mp3" or "offline.aac" ||
                suffix.Length < 10 && suffix.All(char.IsAsciiLetterOrDigit) && !Reserved.Contains(suffix))
                yield return (Kind.Audio,file);
        }
    }

    public StorageUsage Measure()
    {
        lock (storage)
        {
            long audio = 0, artwork = 0, lyrics = 0;
            var songs = new HashSet<string>();
            foreach (var (kind,file) in Files())
            {
                if (kind == Kind.Cover) artwork += file.Length;
                else if (kind == Kind.Lyrics) lyrics += file.Length;
                else { audio += file.Length; songs.Add(file.Name[..64]); }
            }
            cachedBytes = audio;
            artworkBytes = artwork;
            return new(songs.Count,audio,artwork,lyrics);
        }
    }

    public void ClearCache(bool artwork)
    {
        lock (storage)
        {
            foreach (var (kind,file) in Files())
                if (kind == (artwork ? Kind.Cover : Kind.Lyrics)) file.Delete();
            if (artwork) artworkBytes = 0;
        }
    }

    // One directory scan for an entire library, including both converted
    // audio and originals. Ignore caches and unfinished transfers.
    public Dictionary<string,long> DownloadSizes(IEnumerable<Song> source)
    {
        Dictionary<string,long> files;
        lock (storage) files = Files().Where(f => f.Kind == Kind.Audio).GroupBy(f => f.File.Name[..64])
            .ToDictionary(g => g.Key,g => g.Sum(f => f.File.Length),StringComparer.OrdinalIgnoreCase);
        var sizes = new Dictionary<string,long>();
        if (files.Count > 0)
            foreach (var song in source)
                if (files.TryGetValue(Server.Hash(song.Id),out var bytes) && File.Exists(FileFor(song)))
                    sizes[song.Id] = bytes;
        return sizes;
    }

    public void RemoveDownloads(IEnumerable<Song> selection)
    {
        lock (storage)
        {
            cachedBytes = null;
            foreach (var song in selection)
            {
                File.Delete(OriginalFor(song));
                File.Delete(ConvertedFor(song,"aac"));
                File.Delete(ConvertedFor(song,"mp3"));
            }
        }
    }

    public async Task<string> Download(Server server,Song song,OfflineOptions options,CancellationToken cancel = default,
        bool originalOnly = false,Action<long,long?>? progress = null)
    {
        var existing = originalOnly ? OriginalFor(song) : FileFor(song);
        if (File.Exists(existing)) return existing;
        var format = !originalOnly && options.Format is "aac" or "mp3" ? options.Format : null;
        var path = format == null ? OriginalFor(song) : ConvertedFor(song,format);
        var stage = Path.Combine(Folder,Guid.NewGuid()+".part");
        try
        {
            await server.Download(song,stage,cancel,format == null ? null : server.Stream(song,format,options.Bitrate),progress:progress)
                .ConfigureAwait(false);
            // Downloads run in parallel. Serialize the final quota check and
            // rename so no combination of simultaneous jobs exceeds the limit.
            lock (storage)
            {
                cancel.ThrowIfCancellationRequested();
                existing = originalOnly ? OriginalFor(song) : FileFor(song);
                if (File.Exists(existing)) return existing;
                var length = new FileInfo(stage).Length;
                if (options.LimitBytes > 0 && (cachedBytes ?? Measure().AudioBytes) + length > options.LimitBytes)
                    throw new IOException("Download limit reached. Adjust storage in Settings → Downloads.");
                File.Move(stage,path);
                cachedBytes += length;
                return path;
            }
        }
        finally { File.Delete(stage); }
    }
}
