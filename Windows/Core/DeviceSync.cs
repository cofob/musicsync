using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace MusicSync;

public static partial class Device
{
    static string CheckedDatabase(string root)
    {
        string path = DeviceLibrary.Local(root,"iPod_Control/iTunes/iTunesDB")
            ?? throw new IOException("Unable to read the iPod database.");
        if (new FileInfo(path).Length is <=0 or >268435456) throw new InvalidDataException("Unexpected iPod database size.");
        return path;
    }

    // Only app-generated components are passed here. Reject existing links before
    // opening a target, including any intermediate directory on an attached disk.
    static string Destination(string root,string relative)
    {
        if (!Path.IsPathFullyQualified(root)) throw new IOException("A device root is required.");
        string path = root;
        foreach (var part in relative.Split('/'))
        {
            if (part is "" or "." or ".." || part.Contains('\\') || part.Contains(':'))
                throw new IOException("Invalid device directory.");
            path = Path.Combine(path,part);
            try
            {
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Device paths must not contain links.");
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        }
        return path;
    }

    public static string RelativeFile(Song song,string format)
    {
        string hash = Server.Hash(song.Id+song.Key);
        return format switch {
            "m4a" => $"iPod_Control/Music/F00/{hash[..8]}.m4a",
            "flac" or "opus" => $"Music/MusicSync/{hash[..16]}.{format}",
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };
    }

    public static string[] Existing(string root,string format,IEnumerable<Song> catalog)
    {
        if (format == "m4a") return Swift.Run("inspect",[],database:File.ReadAllBytes(CheckedDatabase(root))).Titles!;
        if (!Directory.Exists(Destination(root,".rockbox"))) throw new InvalidDataException("No Rockbox installation found.");
        // One directory enumeration avoids a per-track USB round trip.
        string folder = Destination(root,"Music/MusicSync");
        if (!Directory.Exists(folder)) return [];
        var files = Directory.EnumerateFiles(folder).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return catalog.Where(s => files.Contains(Path.GetFileName(RelativeFile(s,format)))).Select(s => s.Key).ToArray();
    }

    record Conversion(Song Song,string Relative,string Target,string Temporary);

    public static async Task<int> Sync(string root,string? guid,string format,IEnumerable<Song> selection,
        Func<Song,Task<string>> source,Action<int> progress,Func<string,Task<byte[]>>? cover = null,string? playlist = null,
        SyncPolicy? options = null,Func<Song,Task<string?>>? lyrics = null,Action<SyncStatus>? report = null,
        CancellationToken cancel = default,Dictionary<string,string[]>? playlists = null)
    {
        cancel.ThrowIfCancellationRequested();
        bool stock = format == "m4a";
        var policy = (options ?? new()).Normalize();
        var chosen = selection.ToArray();
        if (chosen.Any(s => s is DeviceSong)) throw new InvalidOperationException("Choose songs from the server library.");
        var lists = playlists == null ? new Dictionary<string,string[]>() : new Dictionary<string,string[]>(playlists);
        if (!string.IsNullOrWhiteSpace(playlist)) lists[playlist] = chosen.Select(s => s.Key).ToArray();
        byte[]? original = null;
        HashSet<string> existing = new(StringComparer.OrdinalIgnoreCase);
        if (stock)
        {
            if (guid == null || !Regex.IsMatch(guid,@"\A[0-9A-Fa-f]{16}\z"))
                throw new InvalidDataException("A 16-digit FireWire GUID is required.");
            original = await File.ReadAllBytesAsync(CheckedDatabase(root),cancel);
            existing.UnionWith(await Task.Run(() => Swift.Run("inspect",[],database:original,guid:guid).Titles!,cancel));
        }
        else if (format is not ("opus" or "flac") || !Directory.Exists(Destination(root,".rockbox")))
            throw new InvalidDataException("No Rockbox installation found.");

        var files = new List<Conversion>();
        var paths = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (var song in chosen)
        {
            if (!existing.Add(song.Key)) continue;
            var relative = RelativeFile(song,format);
            var target = Destination(root,relative);
            if (!stock)
            {
                paths[song.Key] = "/"+relative;
                if (File.Exists(target)) continue;
            }
            if (File.Exists(target)) throw new IOException("A file already occupies the destination for "+song.Title+".");
            files.Add(new(song,relative,target,target+"."+Guid.NewGuid()+"."+format));
        }

        // Each worker owns a distinct temporary file. Publish in playlist order
        // only after every encoder has finished and the original DB still matches.
        int next = -1, completed = 0;
        long converted = 0;
        var additions = new Song[files.Count];
        var tagged = new ConcurrentBag<string>();
        var pending = new List<string>();
        bool committed = false;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        void Stage(string phase,string title = "") => report?.Invoke(new(phase,Volatile.Read(ref completed),files.Count,title,Interlocked.Read(ref converted)));
        async Task Work()
        {
            try
            {
                while (true)
                {
                    int index = Interlocked.Increment(ref next);
                    if (index >= files.Count) return;
                    stop.Token.ThrowIfCancellationRequested();
                    var item = files[index];
                    var song = item.Song;
                    Stage("Preparing",song.Title);
                    var input = await source(song);
                    stop.Token.ThrowIfCancellationRequested();
                    string? words = policy.Lyrics && lyrics != null ? await lyrics(song) : null;
                    if (!string.IsNullOrWhiteSpace(words) && words.Length <= 12000 && !words.Contains('\0'))
                        tagged.Add(song.Id);
                    Stage("Converting",song.Title);
                    Directory.CreateDirectory(Path.GetDirectoryName(item.Target)!);
                    int rate = stock ? policy.Aac : policy.Opus;
                    await ConvertFile(input,item.Temporary,song,rate,words,stop.Token);
                    var size = new FileInfo(item.Temporary).Length;
                    if (size <= 0 || stock && size > uint.MaxValue) throw new InvalidDataException("Invalid audio file size for "+song.Title);
                    var gain = policy.SoundCheck switch { 0 => song.AlbumGain ?? song.Gain, 1 => song.Gain, _ => 0 };
                    additions[index] = song with { Location = item.Relative,Size = size,Gain = gain,BitRate = rate };
                    Interlocked.Add(ref converted,size);
                    int count = Interlocked.Increment(ref completed);
                    progress(count);
                    Stage("Converted",song.Title);
                }
            }
            catch { stop.Cancel(); throw; }
        }

        try
        {
            await Task.WhenAll(Enumerable.Range(0,Math.Min(files.Count,policy.Workers)).Select(_ => Work()));
            cancel.ThrowIfCancellationRequested();
            await CheckOriginal();
            CheckReserve();
            foreach (var item in files)
            {
                cancel.ThrowIfCancellationRequested();
                File.Move(item.Temporary,item.Target);
                pending.Add(item.Target);
            }
            if (stock && (files.Count > 0 || lists.Count > 0))
            {
                var cache = Directory.CreateTempSubdirectory();
                try
                {
                    var covers = new Dictionary<string,string>();
                    if (cover != null)
                        foreach (var id in additions.Select(s => s.Cover).Where(id => id.Length > 0).Distinct())
                        {
                            cancel.ThrowIfCancellationRequested();
                            Stage("Preparing artwork");
                            try { covers[id] = await Thumbnail(cache.FullName,await cover(id)); }
                            catch (Exception ex) when (ex is HttpRequestException or InvalidDataException) { }
                        }
                    cancel.ThrowIfCancellationRequested();
                    await CheckOriginal();
                    Stage("Writing iPod database");
                    await SaveDeviceDatabase(root,original!,guid!,additions,lists,covers,tagged.ToArray(),CheckReserve);
                }
                finally { try { cache.Delete(true); } catch (IOException) { } }
            }
            else if (!stock && lists.Count > 0)
            {
                cancel.ThrowIfCancellationRequested();
                Stage("Writing playlists");
                await SaveRockboxPlaylists(root,lists,paths);
            }
            committed = true;
            Stage("Complete");
            return additions.Length;
        }
        finally
        {
            if (!committed)
            {
                foreach (var item in files) await CleanPending(item.Temporary);
                foreach (var path in pending) await CleanPending(path);
            }
        }

        void CheckReserve()
        {
            if (policy.KeepFree > 0 && new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace < policy.KeepFree)
                throw new IOException("The device would have less free space than your sync reserve.");
        }

        async Task CheckOriginal()
        {
            if (stock && !(await File.ReadAllBytesAsync(CheckedDatabase(root),cancel)).SequenceEqual(original!))
                throw new IOException("Device contents changed during transfer.");
        }
    }

    // On Windows a terminated FFmpeg process can leave its last write handle
    // pending for a short time after Process.WaitForExitAsync returns.
    static async Task CleanPending(string path)
    {
        for (int attempt=0;;attempt++)
        {
            try { File.Delete(path); return; }
            catch (Exception ex) when (attempt < 5 && ex is IOException or UnauthorizedAccessException)
            { await Task.Delay(20 << attempt); }
        }
    }

    static void DeleteTemp(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
