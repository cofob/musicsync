using System.Text.Json;

namespace MusicSync;

public record MirrorStep(string Phase,int Count = 0,int Total = 0,int Warnings = 0)
{
    public string Summary => Total > 0 ? $"{Phase}  ·  {Count:N0} of {Total:N0}" :
        Count > 0 ? $"{Phase}  ·  {Count:N0}" : Phase;
}

public record MirrorStamp(DateTimeOffset Completed,int Tracks,int Albums,int Artists,int Playlists,int Warnings);

public sealed partial class Library
{
    string StampFile => Path.Combine(Folder,"library-status.json");
    string LyricPath(string id) => Path.Combine(Folder,Server.Hash(id)+".lyrics");
    string MembershipFile => Path.Combine(Folder,"playlist-versions.json");
    public long DatabaseBytes => new FileInfo(Path.Combine(Folder,"library.db")).Length;

    public MirrorStamp? LastMirror() => Cached<MirrorStamp>(StampFile);

    public MirrorStamp SaveMirror(IEnumerable<Song> tracks,int lists,int warnings)
    {
        var stamp = new MirrorStamp(DateTimeOffset.Now,tracks.Count(),
            tracks.Select(s => s.AlbumId != "" ? s.AlbumId : s.AlbumArtist+"\t"+s.Album).Distinct().Count(),
            tracks.Select(s => s.ArtistId != "" ? s.ArtistId : s.Artist).Distinct().Count(),lists,warnings);
        UserPreferences.Write(StampFile,stamp);
        return stamp;
    }

    public Verses? SavedLyrics(string id) => Cached<Verses>(LyricPath(id));
    public void SaveLyrics(string id,Verses lines) => UserPreferences.Write(LyricPath(id),lines);

    // Keep only the newest cached covers under the limit. No audio files,
    // settings or device art live in this set.
    long? artworkBytes;
    public long ArtworkLimit { get; set; } = 500_000_000;
    public long TrimArtwork(long limit)
    {
        lock (storage)
        {
            var files = Files().Where(f => f.Kind == Kind.Cover).Select(f => f.File).ToArray();
            long size = files.Sum(f => f.Length);
            if (limit > 0 && size > limit)
                foreach (var file in files.OrderBy(f => f.LastWriteTimeUtc))
                {
                    if (size <= limit) break;
                    long bytes = file.Length;
                    file.Delete();
                    size -= bytes;
                }
            artworkBytes = size;
            return size;
        }
    }

    // Only the mirror writes this journal. A stale record causes one more fetch.
    // Failed fetches keep the last good playlist and are retried next time.
    public async Task<int> MirrorPlaylists(Server account,ServerPlaylist[] lists,bool rebuild,
        Action<MirrorStep> report,CancellationToken cancel)
    {
        var old = rebuild ? [] : Cached<Dictionary<string,string>>(MembershipFile) ?? [];
        var versions = new Dictionary<string,string>();
        int warnings = 0, count = 0;
        foreach (var item in lists)
        {
            cancel.ThrowIfCancellationRequested();
            string version = item.Changed+"|"+item.Count;
            if (item.Changed.Length == 0 || !old.TryGetValue(item.Id,out var saved) ||
                version != saved || !File.Exists(PlaylistFile(item.Id)))
            {
                try
                {
                    await Task.Delay(50,cancel);
                    var tracks = await item.Tracks(account,cancel);
                    cancel.ThrowIfCancellationRequested();
                    SaveTracks(item.Id,tracks);
                }
                catch (Exception ex) when (OptionalFailure(ex,cancel))
                {
                    report(new("Playlists",++count,lists.Length,++warnings));
                    continue;
                }
            }
            versions[item.Id] = version;
            if (++count == lists.Length || count%5 == 0) report(new("Playlists",count,lists.Length,warnings));
        }
        UserPreferences.Write(MembershipFile,versions);
        return warnings;
    }

    static bool OptionalFailure(Exception error,CancellationToken cancel) =>
        !cancel.IsCancellationRequested && error is HttpRequestException or OperationCanceledException or
            InvalidDataException or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException;

    // Server metadata only. A requester enabling offline lyrics never sends
    // the whole library to a third party. Throttle and bound concurrent requests.
    public async Task<int> MirrorExtras(Server account,Song[] tracks,bool covers,bool lyrics,long coverLimit,
        Action<MirrorStep> report,CancellationToken cancel)
    {
        int warnings = 0;
        var options = new ParallelOptions { CancellationToken = cancel,MaxDegreeOfParallelism = 3 };
        async Task Fill(string phase,Song[] missing,Func<Song,CancellationToken,Task> fetch)
        {
            int finished = 0;
            report(new(phase,0,missing.Length,warnings));
            await Parallel.ForEachAsync(missing,options,async (song,token) =>
            {
                try
                {
                    await Task.Delay(70,token);
                    await fetch(song,token);
                }
                catch (Exception ex) when (OptionalFailure(ex,token)) { Interlocked.Increment(ref warnings); }
                int count = Interlocked.Increment(ref finished);
                if (count%10 == 0 || count == missing.Length) report(new(phase,count,missing.Length,warnings));
            });
        }
        if (covers)
        {
            long bytes = TrimArtwork(coverLimit);
            var missing = tracks.Where(s => s.Cover.Length != 0).DistinctBy(s => s.Cover)
                .Where(s => !File.Exists(Artwork(s.Cover))).ToArray();
            if (coverLimit <= 0 || bytes < coverLimit)
                await Fill("Cover thumbnails",missing,async (song,token) =>
                {
                    if (coverLimit > 0 && Interlocked.Read(ref bytes) >= coverLimit) return;
                    await CacheCover(account,song,token);
                    var file = new FileInfo(Artwork(song.Cover));
                    if (file.Exists) Interlocked.Add(ref bytes,file.Length);
                    else Interlocked.Increment(ref warnings);
                });
            TrimArtwork(coverLimit);
        }
        if (lyrics)
        {
            var missing = tracks.Where(s => !File.Exists(LyricPath(s.Id))).ToArray();
            await Fill("Lyrics",missing,async (song,token) =>
            {
                var verses = await Verses.Fetch(account,song,token);
                token.ThrowIfCancellationRequested();
                if (verses is { Line.Length: > 0 }) SaveLyrics(song.Id,verses);
            });
        }
        return warnings;
    }
}
