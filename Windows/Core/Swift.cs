using System.Runtime.InteropServices;
using System.Text.Json;

namespace MusicSync;

public static class Swift
{
    [DllImport("MusicSyncCore", EntryPoint = "ms_request_v1", CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr Request([MarshalAs(UnmanagedType.LPUTF8Str)] string json);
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
    static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static Response Run(string action, IEnumerable<Song> songs, string? seed = null,
        byte[]? database = null, string? guid = null, string? playlist = null, IEnumerable<Library.Listen>? history = null, object? web = null, string? artwork = null, Dictionary<string,string>? covers = null, Dictionary<string,string>? files = null, string[]? playlistKeys = null, byte[]? counts = null, string? period = null,
        Dictionary<string,string[]>? devicePlaylists = null,string[]? lyricKeys = null,Dictionary<string,long>? artSizes = null,object? handoff = null,object? offline = null,object? smart = null,object? matches = null,Suggestions? suggestions = null)
    {
        var request = new { action, suggestions, period, handoff, offline, smart, matches, artSizes, devicePlaylists, lyricKeys, counts, files, playlistKeys, artwork, covers, web, history, songs, seed, database, guid, playlist, day = DateTime.Today.ToString("yyyy-MM-dd") };
        IntPtr ptr;
        try { ptr = Request(JsonSerializer.Serialize(request, Options)); }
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
