using System.Globalization;

namespace MusicSync;

public enum ResultKind { Artist,Album,Track }

public sealed record SearchHit(ResultKind Kind,string Title,Song[] Items)
{
    public Song Song => Items[0];
    public string Subtitle => Kind switch {
        ResultKind.Artist => "Artist",
        ResultKind.Album => "Album · "+(Song.AlbumArtist.Length > 0 ? Song.AlbumArtist : Song.Artist),
        _ => "Song · "+Song.Artist
    };
}

public sealed record LibrarySearch(SearchHit[] Artists,SearchHit[] Albums,Song[] Songs,string[] Completions)
{
    const CompareOptions comparison = CompareOptions.IgnoreCase|CompareOptions.IgnoreNonSpace|CompareOptions.IgnoreWidth;

    public SearchHit[] Top(int limit,bool device = false)
    {
        IEnumerable<SearchHit> tracks = Songs.Take(limit).Select(s => new SearchHit(ResultKind.Track,s.Title,[s]));
        return device ? Albums.Take(3).Concat(tracks.Take(5)).Take(limit).ToArray() :
            Artists.Take(1).Concat(Albums.Take(1)).Concat(tracks).Concat(Albums.Skip(1)).Concat(Artists.Skip(1)).Take(limit).ToArray();
    }

    public static bool Matches(Song song,string[] words)
    {
        var info = CultureInfo.CurrentCulture.CompareInfo;
        bool In(string field,string term) => info.IndexOf(field,term,comparison) >= 0;
        foreach (var word in words)
            if (!In(song.Title,word) && !In(song.Artist,word) && !In(song.Album,word) &&
                !In(song.AlbumArtist,word) && !In(song.Genre,word)) return false;
        return true;
    }

    public static string[] Terms(string query) => query.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);

    public static LibrarySearch Find(IReadOnlyList<Song> source,string query,bool device = false,CancellationToken cancel = default)
    {
        query = query.Trim();
        var terms = Terms(query);
        if (terms.Length == 0) return new([],[],[],[]);
        var info = CultureInfo.CurrentCulture.CompareInfo;
        bool In(string value,string term) => info.IndexOf(value,term,comparison) >= 0;
        int Rank(string value) => info.Compare(value,query,comparison) == 0 ? 0 :
            info.IsPrefix(value,query,comparison) ? 1 : In(value,query) ? 2 : 3;
        var found = new List<Song>();
        for (int i=0;i<source.Count;i++)
        {
            if ((i&127) == 0) cancel.ThrowIfCancellationRequested();
            if (Matches(source[i],terms)) found.Add(source[i]);
        }
        cancel.ThrowIfCancellationRequested();
        SearchHit[] artists = device ? [] : found.Where(s => s.Artist.Length > 0 && terms.All(w => In(s.Artist,w)))
            .GroupBy(s => s.Artist).OrderBy(g => Rank(g.Key)).ThenBy(g => g.Key)
            .Take(20).Select(g => new SearchHit(ResultKind.Artist,g.Key,g.ToArray())).ToArray();
        var albums = found.Where(s => s.Album.Length > 0 &&
            terms.All(w => In(s.Album,w) || In(s.Artist,w) || In(s.AlbumArtist,w)))
            .GroupBy(s => (s.Album,Artist:s.AlbumId.Length == 0 ? s.Artist : s.AlbumId))
            .OrderBy(g => Rank(g.Key.Album)).ThenByDescending(g => g.Max(s => s.Year)).ThenBy(g => g.Key.Album)
            .Take(40).Select(g => new SearchHit(ResultKind.Album,g.Key.Album,
                g.OrderBy(s => s.Disc).ThenBy(s => s.Track).ToArray())).ToArray();
        cancel.ThrowIfCancellationRequested();
        var tracks = found.OrderBy(s => Rank(s.Title)).ThenByDescending(s => s.Plays).ThenBy(s => s.Title).ToArray();
        var names = artists.Select(a => a.Title).Concat(albums.Select(a => a.Title))
            .Concat(tracks.Take(20).Select(s => s.Title)).Concat(tracks.Take(20).Select(s => s.Artist+" "+s.Title));
        string[] completions = device ? [] : names.Where(n => In(n,query))
            .Distinct(info.GetStringComparer(comparison)).OrderBy(Rank).Take(3).Select(n => n.ToLower(CultureInfo.CurrentCulture)).ToArray();
        return new(artists,albums,tracks,completions);
    }
}
