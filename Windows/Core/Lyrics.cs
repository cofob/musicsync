using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MusicSync;

public record Verse(int? Start,string Value);
public record Verses(bool Synced,int? Offset,Verse[] Line)
{
    public double? Seconds(Verse l) => l.Start == null ? null : (l.Start.Value + (double)(Offset ?? 0))/1000;
    public int At(double time) => Array.FindLastIndex(Line,l => Seconds(l) <= time);

    public static async Task<Verses?> Fetch(Server server,Song song,CancellationToken cancel = default)
    {
        try
        {
            var list = (await server.CallAsync("getLyricsBySongId",cancel,("id",song.Id)))["lyricsList"]?["structuredLyrics"];
            var best = list.Rows().Select(item => item.Deserialize<Verses>(JsonSerializerOptions.Web))
                .Where(v => v?.Line?.Length > 0).OrderByDescending(v => v!.Synced).FirstOrDefault();
            if (best != null) return best;
        }
        catch (Exception e) when (e is InvalidDataException or HttpRequestException or JsonException) {}
        var text = (await server.CallAsync("getLyrics",cancel,("artist",song.Artist),("title",song.Title)))["lyrics"]?.Str("value");
        return string.IsNullOrWhiteSpace(text) ? null : Swift.Run("lrc",[],seed:text).Lyrics;
    }

    public static async Task<Verses?> External(Song song)
    {
        using var client = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MusicSync (https://github.com/cofob/musicsync)");
        var url = "https://lrclib.net/api/get?artist_name=" + Uri.EscapeDataString(song.Artist) +
            "&track_name=" + Uri.EscapeDataString(song.Title) + "&album_name=" + Uri.EscapeDataString(song.Album) +
            "&duration=" + song.Duration;
        using var reply = await client.GetAsync(url);
        if (reply.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        reply.EnsureSuccessStatusCode();
        return Swift.Run("lrclib",[],database:await reply.Content.ReadAsByteArrayAsync()).Lyrics;
    }
}
