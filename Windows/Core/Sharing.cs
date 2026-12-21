using System.Text.Json.Nodes;

namespace MusicSync;

public record ShareLink(string Id,string Url,string Description,int? Visits,int Count,DateTimeOffset? Created,DateTimeOffset? Expires)
{
    static DateTimeOffset? Date(string value) => DateTimeOffset.TryParse(value,out var d) ? d.ToLocalTime() : null;
    public static ShareLink Parse(JsonNode item)
    {
        int? visits = int.TryParse(item.Str("visitCount"),out var count) ? count : null;
        var entries = item["entry"].Rows().ToArray();
        var name = item.Str("description");
        if (name.Length == 0) name = entries.FirstOrDefault()?.Str("title") ?? item.Str("url");
        return new(item.Str("id"),item.Str("url"),name,visits,entries.Length,Date(item.Str("created")),Date(item.Str("expires")));
    }

    public static async Task<ShareLink[]> Read(Server account)
    {
        var result = await account.Call("getShares");
        return result["shares"]?["share"].Rows().Select(Parse).OrderByDescending(l => l.Created).ToArray() ?? [];
    }

    public static async Task<ShareLink> Create(Server account,string[] ids,string description,bool downloadable,DateTimeOffset? expires)
    {
        if (ids.Length == 0 || ids.Any(string.IsNullOrEmpty)) throw new InvalidDataException("Choose music to share.");
        var args = ids.Select(id => ("id",id)).ToList();
        if (!string.IsNullOrWhiteSpace(description)) args.Add(("description",description.Trim()));
        args.Add(("downloadable",downloadable ? "true" : "false"));
        if (expires != null) args.Add(("expires",expires.Value.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var response = await account.Call("createShare",args.ToArray());
        var link = response["shares"]?["share"].Rows().Select(Parse).FirstOrDefault();
        if (link == null || !Uri.TryCreate(link.Url,UriKind.Absolute,out var uri) || uri.Scheme is not ("http" or "https")
            || uri.UserInfo.Length != 0) throw new InvalidDataException("The server returned no valid share link. Check Settings → Sharing.");
        return link;
    }

    public Task Revoke(Server account) => account.Call("deleteShare",("id",Id));
}
