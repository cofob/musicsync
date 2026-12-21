namespace MusicSync;

public record ServerRoles(bool Admin = false,bool Podcasts = false,bool Sharing = false,bool Jukebox = false,bool Downloads = false)
{
    public static async Task<ServerRoles> Read(Server account)
    {
        if (account.PublicDemo) return new();
        try
        {
            var user = (await account.Call("getUser",("username",account.Username)))["user"];
            bool Allowed(string role) => bool.TryParse(user?[role]?.ToString(),out var value) && value;
            bool admin = Allowed("adminRole");
            return new(admin,admin || Allowed("podcastRole"),Allowed("shareRole"),Allowed("jukeboxRole"),Allowed("downloadRole"));
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or System.Text.Json.JsonException or TaskCanceledException)
        { return new(); }
    }
}

public record RadioStation(string Id,string Name,string Stream,string Home = "")
{
    public static Uri? Web(string s) => Uri.TryCreate(s,UriKind.Absolute,out var url) &&
        url.Scheme is "http" or "https" && url.UserInfo == "" && url.Host.Length != 0 ? url : null;
    public Uri? Url => Web(Stream);
    public Uri? Website => Web(Home);
    public bool Valid => !string.IsNullOrWhiteSpace(Name) && Url != null && (Home == "" || Website != null);
    public string Host => Website?.IdnHost ?? Url?.IdnHost ?? "Invalid address";

    public static async Task<RadioStation[]> Read(Server account)
    {
        var response = await account.Call("getInternetRadioStations");
        return response["internetRadioStations"]?["internetRadioStation"].Rows()
            .Select(s => new RadioStation(s.Str("id"),s.Str("name"),s.Str("streamUrl"),
                s.Str("homePageUrl") is { Length: >0 } value ? value : s.Str("homepageUrl")))
            .OrderBy(s => s.Name,StringComparer.CurrentCultureIgnoreCase).ToArray() ?? [];
    }

    public async Task Save(Server account)
    {
        if (!Valid) throw new InvalidDataException("Enter a name and a valid HTTP or HTTPS address.");
        var fields = new List<(string,string)> { ("name",Name),("streamUrl",Stream),("homepageUrl",Home) };
        if (Id.Length > 0) fields.Add(("id",Id));
        await account.Call(Id.Length > 0 ? "updateInternetRadioStation" : "createInternetRadioStation",fields.ToArray());
    }

    public Task Delete(Server account) => account.Call("deleteInternetRadioStation",("id",Id));
}
