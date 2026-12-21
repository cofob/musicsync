namespace MusicSync;

public sealed record SyncPolicy(int Aac = 256,int Opus = 128,int Workers = 1,int SoundCheck = 1,
    long KeepFree = 0,bool Lyrics = false,bool FullAlbums = false)
{
    public static readonly int[] AacRates = [128,192,256,320];
    public static readonly int[] OpusRates = [96,128,160,192,256];
    public static readonly long[] Reserves = [0,500_000_000,1_000_000_000,2_000_000_000,5_000_000_000,10_000_000_000];
    public static int MaxWorkers => Math.Clamp(Environment.ProcessorCount,1,8);
    public SyncPolicy Normalize() => this with {
        Aac = AacRates.Contains(Aac) ? Aac : 256,
        Opus = OpusRates.Contains(Opus) ? Opus : 128,
        Workers = Math.Clamp(Workers,1,MaxWorkers),
        SoundCheck = Math.Clamp(SoundCheck,0,2),
        KeepFree = Reserves.Contains(KeepFree) ? KeepFree : 500_000_000
    };

    public long Estimate(Song song,string format)
    {
        long seconds = song.Duration > 0 ? song.Duration : 240;
        long estimate = format switch {
            "m4a" => seconds*Aac*125, "opus" => seconds*Opus*125,
            "flac" => Math.Max(seconds*125_000,Math.Min(2_000_000_000,song.Size ?? 0)),
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };
        return estimate + estimate/20 + 16384;
    }
}

public record DeviceSelection(bool Favorites = false,bool FillMostPlayed = false);
public record SyncStatus(string Stage,int Completed,int Total,string Title = "",long Bytes = 0);

public sealed record DevicePlan(Song[] Chosen,Song[] Add,Song[] Favorites,int AlreadyThere,int Filled,
    long Bytes,long Available,long Reserve)
{
    public long Remaining => Available-Bytes;
    public bool Fits => Add.Length == 0 || Remaining >= Reserve;

    public static DevicePlan Create(IEnumerable<Song> selection,IEnumerable<Song> library,
        IEnumerable<string> existing,string format,SyncPolicy policy,DeviceSelection choices,long free)
    {
        policy = policy.Normalize();
        var input = selection.ToArray();
        var favorites = choices.Favorites ? library.Where(s => s.Favorite).ToArray() : [];
        var wanted = input.Concat(favorites).ToList();
        var chosen = new List<Song>();
        var fresh = new List<Song>();
        var onDisk = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var included = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var covers = new HashSet<string>();
        long bytes = 0;
        string Album(Song s) => s.AlbumId.Length > 0 ? "id:"+s.AlbumId : "album:"+s.Album+"\u001f"+(s.AlbumArtist.Length > 0 ? s.AlbumArtist : s.Artist);
        if (policy.FullAlbums)
        {
            var ids = wanted.Where(s => s.Album.Length > 0).Select(Album).ToHashSet();
            wanted.AddRange(library.Where(s => ids.Contains(Album(s))));
        }
        long Cost(Song song,bool countCover) => policy.Estimate(song,format) +
            (format == "m4a" && song.Cover.Length != 0 && countCover ? 300_000 : 0);
        void Include(Song s)
        {
            if (s is DeviceSong) throw new InvalidOperationException("Choose songs from the server library.");
            if (!included.Add(s.Key)) return;
            chosen.Add(s);
            if (onDisk.Contains(s.Key)) return;
            fresh.Add(s);
            bytes = checked(bytes+Cost(s,covers.Add(s.Cover)));
        }
        foreach (var song in wanted) Include(song);
        int requested = fresh.Count;
        if (choices.FillMostPlayed)
        {
            var albums = library.Where(s => s.Album.Length > 0).GroupBy(Album)
                .Select(g => (Tracks:g,Plays:g.Sum(s => (long)s.Plays))).Where(a => a.Plays > 0)
                .OrderByDescending(a => a.Plays).ThenBy(a => a.Tracks.Key,StringComparer.Ordinal);
            foreach (var album in albums)
            {
                var missing = album.Tracks.Where(s => !included.Contains(s.Key) && !onDisk.Contains(s.Key))
                    .DistinctBy(s => s.Key,StringComparer.OrdinalIgnoreCase).ToArray();
                var artwork = new HashSet<string>();
                var size = missing.Sum(s => Cost(s,!covers.Contains(s.Cover) && artwork.Add(s.Cover)));
                if (size > free-policy.KeepFree-bytes) continue;
                foreach (var song in missing.OrderBy(s => s.Disc).ThenBy(s => s.Track)) Include(song);
            }
        }
        return new([..chosen],[..fresh],favorites,chosen.Count-fresh.Count,fresh.Count-requested,bytes,free,policy.KeepFree);
    }
}
