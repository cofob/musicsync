using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace MusicSync;

public sealed partial class Library
{
    public string Folder { get; }
    static Library()
    {
        if (OperatingSystem.IsWindows()) SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());
        else SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_sqlite3());
    }

    public Library(string root, Server server)
    {
        Folder = Directory.CreateDirectory(Path.Combine(root, server.Account)).FullName;
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "CREATE TABLE IF NOT EXISTS items (id TEXT PRIMARY KEY, json TEXT NOT NULL)";
        command.ExecuteNonQuery();
    }

    SqliteConnection Open()
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = Path.Combine(Folder, "library.db"), Pooling = false }.ToString());
        db.Open();
        return db;
    }

    public void Save(IEnumerable<Song> songs, bool replace = false)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = tx;
        if (replace)
        {
            command.CommandText = "DELETE FROM items";
            command.ExecuteNonQuery();
        }
        command.CommandText = "INSERT OR REPLACE INTO items VALUES ($id, $json)";
        var id = command.Parameters.Add("$id", SqliteType.Text);
        var json = command.Parameters.Add("$json", SqliteType.Text);
        foreach (var s in songs)
        {
            id.Value = s.Id;
            json.Value = JsonSerializer.Serialize(s);
            command.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public List<Song> Load()
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT json FROM items";
        using var rows = command.ExecuteReader();
        var list = new List<string>();
        while (rows.Read()) list.Add(rows.GetString(0));
        return list.AsParallel().AsOrdered().Select(json => JsonSerializer.Deserialize<Song>(json)!).ToList();
    }

    public record Snapshot(string[] Ids, int Index, double Seconds, PlaybackQueue.Saved? Layout = null);
    public record Listen(string Id, long Time, double Seconds, int Duration, string Source = "other");

    public void SaveQueue(IEnumerable<Song> queue, int position, double seconds, PlaybackQueue.Saved? layout = null)
    {
        var path = Path.Combine(Folder, "queue.json");
        var state = new Snapshot(queue.Select(s => s.Id).ToArray(), position, seconds,layout);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(state));
        File.Move(path + ".tmp", path, true);
    }

    public Snapshot? Restore()
    {
        var path = Path.Combine(Folder, "queue.json");
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(path)); }
        catch (JsonException) { return null; }
    }

    public void Record(Listen entry)
    {
        File.AppendAllText(Path.Combine(Folder,"plays.jsonl"),JsonSerializer.Serialize(entry) + "\n");
    }

    public IEnumerable<Listen> History()
    {
        var path = Path.Combine(Folder,"plays.jsonl");
        if (!File.Exists(path)) yield break;
        foreach (var line in File.ReadLines(path))
        {
            Listen? entry;
            try { entry = JsonSerializer.Deserialize<Listen>(line); }
            catch (JsonException) { continue; }
            if (entry != null) yield return entry;
        }
    }

    string Artwork(string id) => Path.Combine(Folder, Server.Hash(id) + ".cover");

    public Uri CoverUri(Server server, string id, int size)
    {
        var path = Artwork(id);
        return File.Exists(path) ? new Uri(path) : server.Url("getCoverArt",("id",id),("size",size.ToString()));
    }

    public async Task CacheCover(Server server, Song song, CancellationToken token = default)
    {
        if (song.Cover.Length == 0) return;
        var path = Artwork(song.Cover);
        if (File.Exists(path)) return;
        var tmp = path + "." + Guid.NewGuid() + ".part";
        try
        {
            var bytes = await server.Cover(song.Cover,token);
            if (bytes.Length == 0) return;
            await File.WriteAllBytesAsync(tmp,bytes,token);
            lock (storage)
            {
                if (File.Exists(path)) return;
                File.Move(tmp,path);
                artworkBytes += bytes.LongLength;
                if (artworkBytes == null || ArtworkLimit > 0 && artworkBytes > ArtworkLimit) TrimArtwork(ArtworkLimit);
            }
        }
        // Artwork is optional. A failed thumbnail request must not abort audio downloads.
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException ||
            ex is OperationCanceledException && !token.IsCancellationRequested) { }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    public string OriginalFor(Song s) => Path.Combine(Folder, Server.Hash(s.Id) + "." +
        (s.Suffix.Length is > 0 and < 10 && s.Suffix.All(char.IsAsciiLetterOrDigit) && !Reserved.Contains(s.Suffix) ? s.Suffix : "audio"));
}
