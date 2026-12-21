using System.Text.RegularExpressions;

namespace MusicSync;

public static partial class Device
{
    static async Task SaveDeviceDatabase(string root,byte[] original,string guid,Song[] additions,
        Dictionary<string,string[]> playlists,Dictionary<string,string> covers,string[] lyrics,Action checkReserve)
    {
        var path = CheckedDatabase(root);
        var suffix = "."+Guid.NewGuid();
        var staged = path+suffix+".tmp";
        using var artwork = new ArtworkUpdate(root,covers.Count > 0,suffix);
        try
        {
            var output = await Task.Run(() => Swift.Run("append",additions,database:original,guid:guid,
                artwork:artwork.Stage,artSizes:artwork.Lengths,covers:covers,
                files:additions.ToDictionary(s => s.Location!,s => Path.Combine(root,s.Location!)),
                devicePlaylists:playlists,lyricKeys:lyrics).Database!);
            if (output.SequenceEqual(original)) return;
            await using (var file = new FileStream(staged,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                await file.WriteAsync(output);
                file.Flush(true);
            }
            if (!(await File.ReadAllBytesAsync(staged)).SequenceEqual(output) ||
                !(await File.ReadAllBytesAsync(CheckedDatabase(root))).SequenceEqual(original))
                throw new IOException("Device contents changed during transfer.");
            File.Copy(path,path+suffix+".bak");
            await artwork.Apply();
            checkReserve();
            if (!(await File.ReadAllBytesAsync(CheckedDatabase(root))).SequenceEqual(original))
                throw new IOException("Device contents changed during transfer.");
            File.Move(staged,path,true);
            artwork.Commit();
        }
        finally { DeleteTemp(staged); }
    }

    // Work on a private copy of ArtworkDB and generate only append deltas.
    // Keep thumbnail handles exclusive until the new iTunesDB has been published.
    sealed class ArtworkUpdate : IDisposable
    {
        public string? Stage { get; }
        public Dictionary<string,long>? Lengths { get; }
        readonly string? folder,index,backup,staged;
        readonly byte[]? original;
        readonly List<(FileStream Stream,long Length,bool Created)> writes = [];
        bool published,committed;

        public ArtworkUpdate(string root,bool active,string suffix)
        {
            if (!active) return;
            folder = Destination(root,"iPod_Control/Artwork");
            index = Destination(root,"iPod_Control/Artwork/ArtworkDB");
            backup = index+suffix+".bak";
            staged = index+suffix+".tmp";
            Lengths = new(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(folder))
            {
                foreach (var file in Directory.EnumerateFiles(folder))
                {
                    if (file.EndsWith(".musicsync-new",StringComparison.OrdinalIgnoreCase))
                        throw new IOException("An unfinished artwork update needs recovery before syncing.");
                    if (!IsThumbnail(file)) continue;
                    if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
                        throw new IOException("Unable to write artwork through a link.");
                    Lengths[Path.GetFileName(file)] = new FileInfo(file).Length;
                }
            }
            if (File.Exists(index))
            {
                if (new FileInfo(index).Length > 67108864) throw new InvalidDataException("Unexpected artwork database size.");
                original = File.ReadAllBytes(index);
            }
            Stage = Directory.CreateTempSubdirectory().FullName;
            try { if (original != null) File.WriteAllBytes(Path.Combine(Stage,"ArtworkDB"),original); }
            catch { Dispose(); throw; }
        }

        static bool IsThumbnail(string path) => Regex.IsMatch(Path.GetFileName(path),@"\AF[0-9]+_[0-9]+\.ithmb\z",RegexOptions.IgnoreCase);

        public async Task Apply()
        {
            if (Stage == null || !File.Exists(Path.Combine(Stage,"ArtworkDB"))) return;
            Directory.CreateDirectory(folder!);
            File.Copy(Path.Combine(Stage,"ArtworkDB"),staged!);
            foreach (var delta in Directory.EnumerateFiles(Stage).Where(IsThumbnail))
            {
                var name = Path.GetFileName(delta);
                var target = Path.Combine(folder!,name);
                bool exists = Lengths!.TryGetValue(name,out long length);
                var stream = new FileStream(target,exists ? FileMode.Open : FileMode.CreateNew,FileAccess.Write,FileShare.None);
                if (stream.Length != length)
                {
                    stream.Dispose();
                    throw new IOException("Artwork changed during transfer.");
                }
                writes.Add((stream,length,!exists));
                stream.Position = length;
                await using var input = File.OpenRead(delta);
                await input.CopyToAsync(stream);
                stream.Flush(true);
            }
            if (original != null)
            {
                if (!(await File.ReadAllBytesAsync(index!)).SequenceEqual(original))
                    throw new IOException("Artwork changed during transfer.");
                File.Copy(index!,backup!);
            }
            File.Move(staged!,index!,original != null);
            published = true;
        }

        public void Commit() => committed = true;

        public void Dispose()
        {
            if (Stage == null) return;
            try
            {
                if (!committed && published)
                {
                    if (original == null) File.Delete(index!);
                    else File.Copy(backup!,index!,true);
                    published = false;
                }
            }
            finally
            {
                foreach (var (stream,length,created) in writes)
                {
                    string path = stream.Name;
                    try { if (!published && !created) stream.SetLength(length); }
                    catch (IOException) { /* Unreferenced trailing bytes are safe after a device is unplugged. */ }
                    finally { stream.Dispose(); }
                    if (!published && created) DeleteTemp(path);
                }
                DeleteTemp(staged!);
                try { Directory.Delete(Stage,true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    static async Task SaveRockboxPlaylists(string root,Dictionary<string,string[]> lists,Dictionary<string,string> files)
    {
        string folder = Destination(root,"Playlists/MusicSync");
        Directory.CreateDirectory(folder);
        var changes = new List<(string Target,string Stage,string? Backup)>();
        int moved = 0;
        try
        {
            foreach (var (title,keys) in lists)
            {
                if (string.IsNullOrWhiteSpace(title)) continue;
                var lines = keys.Where(files.ContainsKey).Select(key => files[key]).ToArray();
                if (lines.Length == 0) continue;
                var safe = Regex.Replace(title,@"[^\p{L}\p{N} _-]","_");
                if (safe.Length > 60) safe = safe[..60];
                var list = Destination(root,$"Playlists/MusicSync/{safe}-{Server.Hash(title)[..8]}.m3u8");
                var stage = list+"."+Guid.NewGuid()+".tmp";
                string? backup = File.Exists(list) ? stage+".bak" : null;
                changes.Add((list,stage,backup));
                await File.WriteAllLinesAsync(stage,lines);
                if (backup != null) File.Copy(list,backup);
            }
            foreach (var change in changes)
            {
                File.Move(change.Stage,change.Target,true);
                moved++;
            }
        }
        catch
        {
            foreach (var change in changes.Take(moved))
                if (change.Backup != null) File.Move(change.Backup,change.Target,true);
                else DeleteTemp(change.Target);
            throw;
        }
        finally
        {
            foreach (var change in changes)
            {
                DeleteTemp(change.Stage);
                if (change.Backup != null) DeleteTemp(change.Backup);
            }
        }
    }
}
