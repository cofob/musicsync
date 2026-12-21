namespace MusicSync;

// Persist stable keys in the profile so a future label change does not
// silently discard a user's layout. Title always remains available.
public static class TrackColumns
{
    public record Column(string Key,string Name,int Width,int Weight = 0);
    public static readonly Column[] All = [
        new("track","Track",59),new("title","Title",186,5),new("artist","Artist",112,3),
        new("album","Album",112,3),new("time","Time",62),new("plays","Plays",64),
        new("rating","Rating",138),new("star","Favorite",42),new("genre","Genre",89,2),
        new("year","Year",62),new("added","Date added",109),new("bitRate","Bit rate",89),new("size","Size",87)];
    public static readonly string[] Defaults = ["title","time","artist","album","genre","star","rating","plays"];

    public static string[] Normalize(string[]? columns)
    {
        if (columns == null || columns.Length == 0) return [..Defaults];
        var result = columns.Distinct().Where(key => All.Any(c => c.Key == key)).ToList();
        if (!result.Contains("title")) result.Insert(0,"title");
        return result.ToArray();
    }

    public static List<Song> Order(IEnumerable<Song> songs,string key,bool descending)
    {
        IOrderedEnumerable<Song> Sort<T>(Func<Song,T> field,IComparer<T>? comparer = null) =>
            descending ? songs.OrderByDescending(field,comparer) : songs.OrderBy(field,comparer);
        var text = StringComparer.CurrentCultureIgnoreCase;
        var ordered = key switch {
            "artist" => Sort(s => s.Artist,text).ThenBy(s => s.Album,text),
            "album" => Sort(s => s.Album,text).ThenBy(s => s.AlbumArtist,text),
            "track" => Sort(s => s.Disc).ThenBy(s => descending ? -s.Track : s.Track),
            "time" => Sort(s => s.Duration), "genre" => Sort(s => s.Genre,text),
            "star" => Sort(s => s.Favorite), "year" => Sort(s => s.Year),
            "rating" => Sort(s => s.Rating), "plays" => Sort(s => s.Plays),
            "added" => Sort(s => s.Created,StringComparer.Ordinal),
            "size" => Sort(s => s.Size ?? 0), "bitRate" => Sort(s => s.BitRate),
            _ => Sort(s => s.Title,text)
        };
        if (key is "artist" or "album") ordered = ordered.ThenBy(s => s.Disc).ThenBy(s => s.Track);
        return ordered.ThenBy(s => s.Title,text).ThenBy(s => s.Artist,text).ThenBy(s => s.Id,StringComparer.Ordinal).ToList();
    }

    public static string Display(Song song,string key) => key switch {
        "title" => song.Title, "artist" => song.Artist, "album" => song.Album, "genre" => song.Genre,
        "time" => song.Length, "track" => song.Track > 0 ? song.TrackLabel : "",
        "plays" => song.Plays > 0 ? song.Plays.ToString("N0") : "",
        "year" => song.Year > 0 ? song.Year.ToString() : "",
        "added" => MusicTime.Day(song.Created),
        "size" => song.Size is > 0 ? Size(song.Size.Value) : "",
        "bitRate" => song.BitRate > 0 ? $"{song.BitRate} kbps" : "",
        _ => ""
    };
    public static string Size(long bytes) => bytes switch {
        >= 1_000_000_000 => $"{bytes/1e9:0.##} GB", >= 1_000_000 => $"{bytes/1e6:0.#} MB",
        >= 1000 => $"{bytes/1e3:0.#} KB", _ => $"{bytes} B"
    };
}
