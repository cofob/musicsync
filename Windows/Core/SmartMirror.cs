using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MusicSync;

// Read-only snapshot for an editor session or a batch of playlists. The
// temporary schema matches the Mac query compiler. It never writes to the
// user's library and the only SQL executed comes from the shared compiler.
public sealed class SmartMirror : IDisposable
{
    readonly SqliteConnection connection = new("Data Source=:memory:;Pooling=False");
    readonly Dictionary<string,Song> tracks;
    readonly Library library;
    readonly Library.Listen[]? history;
    bool prepared,filledHistory,filledDownloads;

    public SmartMirror(Library library,IEnumerable<Song> source,Library.Listen[]? history = null)
    {
        this.library = library;
        tracks = source.DistinctBy(s => s.Id).ToDictionary(s => s.Id);
        this.history = history;
    }

    static string Key(string value)
    {
        var key = new StringBuilder(value.Length);
        foreach (var rune in value.ToLowerInvariant().Normalize(NormalizationForm.FormKD).EnumerateRunes())
            if (Rune.GetUnicodeCategory(rune) != UnicodeCategory.NonSpacingMark) key.Append(rune);
        return key.ToString().Normalize(NormalizationForm.FormC);
    }

    void Insert(string table,int width,IEnumerable<object?[]> values)
    {
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var names = Enumerable.Range(1,width).Select(n => "$p"+n).ToArray();
        command.CommandText = $"INSERT OR IGNORE INTO {table} VALUES ({string.Join(',',names)})";
        foreach (var name in names) command.Parameters.AddWithValue(name,DBNull.Value);
        command.Prepare();
        foreach (var row in values)
        {
            for (int i=0;i<row.Length;i++) command.Parameters[i].Value = row[i] ?? DBNull.Value;
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    void Prepare(Swift.Statement query)
    {
        if (!prepared)
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TEMP TABLE songs(id TEXT PRIMARY KEY, titleKey TEXT, artistKey TEXT, albumKey TEXT, albumId TEXT,
                    duration INTEGER, disc INTEGER, track INTEGER, playCount INTEGER, bitRate INTEGER,
                    starred INTEGER, created TEXT, suffix TEXT, json TEXT) WITHOUT ROWID;
                CREATE TEMP TABLE albums(id TEXT PRIMARY KEY, artist TEXT, json TEXT) WITHOUT ROWID;
                CREATE TEMP TABLE smart_plays(songId TEXT PRIMARY KEY, plays INTEGER NOT NULL, lastPlayed REAL) WITHOUT ROWID;
                CREATE TEMP TABLE smart_downloads(songId TEXT PRIMARY KEY) WITHOUT ROWID;
                """;
            command.ExecuteNonQuery();
            Insert("songs",14,tracks.Values.Select(s => new object?[] { s.Id, Key(s.Title),Key(s.Artist),Key(s.Album),s.AlbumId,
                s.Duration,s.Disc > 0 ? s.Disc : 1,s.Track,s.Plays,s.BitRate,s.Favorite ? 1 : null,s.Created,s.Suffix,
                JsonSerializer.Serialize(new { size = s.Size,genre = s.Genre,userRating = s.Rating,year = s.Year,
                    albumArtist = s.AlbumArtist.Length > 0 ? s.AlbumArtist : s.Artist }) }));
            Insert("albums",3,tracks.Values.Where(s => s.AlbumId.Length > 0).GroupBy(s => s.AlbumId)
                .Select(g => new object?[] { g.Key,g.First().AlbumArtist,
                    JsonSerializer.Serialize(new { isCompilation = g.Any(s => s.Compilation) }) }));
            prepared = true;
        }
        if (query.History && !filledHistory)
        {
            Insert("smart_plays",3,(history ?? library.History()).GroupBy(e => e.Id)
                .Select(g => new object?[] { g.Key,g.Count(),g.Max(e => e.Time) }));
            filledHistory = true;
        }
        if (query.Downloaded && !filledDownloads)
        {
            Insert("smart_downloads",1,library.DownloadSizes(tracks.Values).Keys.Select(id => new object?[] { id }));
            filledDownloads = true;
        }
    }

    public List<Song> Evaluate(SmartList list)
    {
        if (list.Conditions == null) return list.Legacy(tracks.Values);
        if (!list.LiveUpdating && list.Frozen != null) return list.Frozen.Where(tracks.ContainsKey).Select(id => tracks[id]).ToList();
        var definition = list.SwiftValue;
        var query = Swift.Run("smart",[],smart:definition).Query ?? throw new InvalidDataException("Smart playlists require the Swift library.");
        Prepare(query);
        using var command = connection.CreateCommand();
        // Microsoft.Data.Sqlite uses named parameters. A literal question mark
        // typed in a rule is always in the bound value, never in the query.
        var parts = query.Sql.Split('?');
        if (parts.Length != query.Params.Length+1) throw new InvalidDataException("Mismatched playlist parameters.");
        var sql = new StringBuilder(parts[0]);
        for (int i=0;i<query.Params.Length;i++)
        {
            string key = "$p"+i;
            var bound = query.Params[i];
            sql.Append(key).Append(parts[i+1]);
            command.Parameters.AddWithValue(key,(object?)bound.Text ?? bound.Number ?? throw new InvalidDataException("Invalid playlist value."));
        }
        command.CommandText = sql.ToString();
        using var rows = command.ExecuteReader();
        var matches = new List<Song>();
        while (rows.Read()) matches.Add(tracks[rows.GetString(0)]);
        if (list.Selection?.IsOn != true) return matches;
        var result = Swift.Run("smart",[],smart:definition,matches:matches.Select(s =>
            new { s.Id,duration = Math.Max(0,s.Duration),size = Math.Clamp(s.Size ?? 0,0,1L<<40) }));
        return (result.Titles ?? []).Select(id => tracks[id]).ToList();
    }

    public void Dispose() => connection.Dispose();
}
