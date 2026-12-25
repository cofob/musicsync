using System.Runtime.InteropServices;
using System.Text.Json;

namespace MusicSync;

public static class Swift
{
    [DllImport("MusicSyncCore", EntryPoint = "ms_request_v1", CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr Request(byte[] json);
    [DllImport("MusicSyncCore", EntryPoint = "ms_recommend_v1", CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr Recommend(Catalog library,byte[] json);
    [DllImport("MusicSyncCore", EntryPoint = "ms_library_open_v1", CallingConvention = CallingConvention.Cdecl)]
    static extern Catalog OpenLibrary(byte[] table,int count);
    [DllImport("MusicSyncCore", EntryPoint = "ms_library_close_v1", CallingConvention = CallingConvention.Cdecl)]
    static extern void CloseLibrary(IntPtr library);

    // The library as the recommendations keep it on the Swift side.
    sealed class Catalog() : SafeHandle(IntPtr.Zero,true)
    {
        public override bool IsInvalid => handle == IntPtr.Zero;
        protected override bool ReleaseHandle() { CloseLibrary(handle); return true; }
    }
    static readonly object gate = new();
    static Song[] indexed = [];
    static Catalog? catalog;

    // Songs never change in place, so the same objects mean the same library. One that is replaced
    // can still be in use by another request. The garbage collector closes it after that.
    static Catalog Index(IEnumerable<Song> songs)
    {
        var list = songs.ToArray();
        lock (gate)
        {
            if (catalog != null && list.Length == indexed.Length && !list.Where((song,i) => !ReferenceEquals(song,indexed[i])).Any())
                return catalog;
            var table = Table(list);
            catalog = OpenLibrary(table,table.Length);
            indexed = list;
            return catalog;
        }
    }
    [DllImport("MusicSyncCore", EntryPoint = "ms_free_v1", CallingConvention = CallingConvention.Cdecl)]
    static extern void Free(IntPtr result);

    [DllImport("MusicSyncCore", EntryPoint = "ms_bookmark_v1", CallingConvention = CallingConvention.Cdecl)]
    public static extern long Bookmark(double elapsed,int duration);
    [DllImport("MusicSyncCore", EntryPoint = "ms_resume_v1", CallingConvention = CallingConvention.Cdecl)]
    public static extern double Resume(long position,int duration);

    public record Bound(string? Text,double? Number);
    public record Statement(string Sql,Bound[] Params,bool History,bool Downloaded);
    public record EqualizerPreset(string Name,float[] Bands);
    public record Ranked(string Key,long Plays);
    public record PeriodBar(long Start,double Seconds);
    public record Statistics(bool FromServer,long Plays,double Seconds,Ranked[] Songs,Ranked[] Artists,Ranked[] Albums,PeriodBar[] Bars);
    public record DeviceTrack(uint Id,string Title,string Artist,string Album,uint Duration,uint Track,uint Disc,
        string AlbumArtist,string Genre,string Location,uint Year,uint Rating,uint Plays,uint Bitrate,uint Size,uint Cover);
    public record DevicePicture(uint Id,string File,uint Offset,int Width,int Height);
    public record DeviceList(string Name,uint[] Ids);
    public record DevicePlay(string Key,uint Count,double? Last);
    public record Mix(string Key,string Id,string Kind,string Title,string Subtitle,string Reason);
    public record Response(string? Error, Dictionary<string,string[]>? Groups, byte[]? Database, string[]? Titles, int? Status, string? Cookie, string? Code, Dictionary<string,string>? Parameters, DevicePlay[]? Plays, Verses? Lyrics,
        string[]? Made, string[]? Because, string[]? Picks, string[]? Discover, string? DayPart, string? DeviceName, DeviceTrack[]? DeviceTracks, DeviceList[]? DeviceLists, EqualizerPreset[]? Equalizer, Statistics? Statistics, DevicePicture[]? DevicePictures,Statement? Query,Mix[]? MixInfo,string? Note);
    static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
        { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // A line per song with only what the recommendations use. For a large library,
    // JSON objects take seconds to read on the other side.
    static byte[] Table(IEnumerable<Song> songs)
    {
        var table = new System.Text.StringBuilder();
        void Add(string? value)
        {
            if (value.AsSpan().IndexOfAny('\t','\n') >= 0) value = value!.Replace('\t',' ').Replace('\n',' ');
            table.Append(value).Append('\t');
        }
        foreach (var s in songs)
        {
            foreach (var text in new[] { s.Id,s.Title,s.Artist,s.AlbumArtist,s.AlbumId,s.Genre,s.Created,s.LastPlayed }) Add(text);
            table.Append(s.Year).Append('\t').Append(s.Duration).Append('\t').Append(s.Rating).Append('\t')
                .Append(s.Plays).Append('\t').Append(s.Favorite ? 1 : 0).Append('\n');
        }
        return System.Text.Encoding.UTF8.GetBytes(table.ToString());
    }

    public static Response Run(string action, IEnumerable<Song> songs, string? seed = null,
        byte[]? database = null, string? guid = null, string? playlist = null, IEnumerable<Library.Listen>? history = null, object? web = null, string? artwork = null, Dictionary<string,string>? covers = null, Dictionary<string,string>? files = null, string[]? playlistKeys = null, byte[]? counts = null, string? period = null,
        Dictionary<string,string[]>? devicePlaylists = null,string[]? lyricKeys = null,Dictionary<string,long>? artSizes = null,object? handoff = null,object? offline = null,object? smart = null,object? matches = null,Suggestions? suggestions = null)
    {
        var library = action is "mixes" or "radio" or "continue" or "stats" ? songs : null;
        if (library != null) songs = [];
        var request = new { action, suggestions, period, handoff, offline, smart, matches, artSizes, devicePlaylists, lyricKeys, counts, files, playlistKeys, artwork, covers, web, history, songs, seed, database, guid, playlist, day = DateTime.Today.ToString("yyyy-MM-dd") };
        IntPtr ptr;
        try
        {
            byte[] json = [..JsonSerializer.SerializeToUtf8Bytes(request, Options),0];
            ptr = library == null ? Request(json) : Recommend(Index(library),json);
        }
        catch (DllNotFoundException ex) { throw new InvalidOperationException("This feature requires the MusicSync Swift library, unavailable in this preview.",ex); }
        if (ptr == IntPtr.Zero) throw new InvalidDataException("Swift returned an empty response.");
        try
        {
            var result = JsonSerializer.Deserialize<Response>(Marshal.PtrToStringUTF8(ptr)!, Options)!;
            if (result.Error != null) throw new InvalidDataException(result.Error);
            return result;
        }
        finally { Free(ptr); }
    }
}
