using System.Text.Json;

namespace MusicSync;

public record RuleTerm(string Field,string Op,string Text = "",double Number = 0,double Number2 = 0)
{
    internal object SwiftValue => new { id = Guid.NewGuid(),Field,Op,Text,Number,Number2 };
}

public record RuleGroup(bool Any,RuleTerm[] Rules,RuleGroup[]? Groups = null)
{
    internal object SwiftValue => new
    {
        id = Guid.NewGuid(), match = Any ? "any" : "all",
        items = Rules.Select(term => (object)new { rule = new { _0 = term.SwiftValue } })
            .Concat((Groups ?? []).Select(child => new { group = new { _0 = child.SwiftValue } }))
    };
}

public record RuleLimit(bool IsOn = false,double Amount = 25,string Unit = "songs",string By = "random");

// Retain the old fields so rules saved with the first Windows builds still
// open and use their original order until the listener edits them.
public record SmartList(string Name,string Artist = "",string Genre = "",int Rating = 0,int Year = 0,bool Favorites = false,
    string Order = "Title",int Limit = 50,bool Offline = false)
{
    public string? Id { get; init; }
    public RuleGroup? Conditions { get; init; }
    public RuleLimit? Selection { get; init; }
    public bool LiveUpdating { get; init; } = true;
    public string[]? Frozen { get; init; }
    public long Seed { get; init; } = Random.Shared.NextInt64(1,1L<<53);
    [System.Text.Json.Serialization.JsonIgnore]
    public string Key => Id ?? "smart:"+Server.Hash(Name);

    public static SmartList Create(string name) => new(name)
    {
        Id = "smart:"+Guid.NewGuid(), Conditions = new(false,[new("artist","contains")]), Selection = new()
    };

    public SmartList Edit()
    {
        if (Conditions != null) return this;
        var terms = new List<RuleTerm>();
        if (Artist != "") terms.Add(new("artist","contains",Artist));
        if (Genre != "") terms.Add(new("genre","contains",Genre));
        if (Rating > 0) terms.Add(new("rating","greater",Number:Rating-1));
        if (Year > 0) terms.Add(new("year","greater",Number:Year-1));
        if (Favorites) terms.Add(new("favorite","isTrue"));
        if (terms.Count == 0) terms.Add(new("artist","contains"));
        return this with { Id = Key,Conditions = new(false,terms.ToArray()),Selection = new(true,Limit,"songs",
            Order switch { "Most played" => "mostPlayed","Least played" => "leastPlayed","Rating" => "highestRated",
                "Year" => "recentlyAdded",_ => "random" }) };
    }

    internal object SwiftValue => new
    {
        id = Key, Name, rules = Conditions!.SwiftValue, limit = Selection ?? new(), LiveUpdating, Frozen, Seed
    };

    internal List<Song> Legacy(IEnumerable<Song> library)
    {
        var filtered = library.Where(s => s.Artist.Contains(Artist,StringComparison.OrdinalIgnoreCase) &&
            s.Genre.Contains(Genre,StringComparison.OrdinalIgnoreCase) && s.Rating >= Rating &&
            s.Year >= Year && (!Favorites || s.Favorite));
        var sorted = Order switch
        {
            "Most played" => filtered.OrderByDescending(s => s.Plays),
            "Least played" => filtered.OrderBy(s => s.Plays),
            "Rating" => filtered.OrderByDescending(s => s.Rating),
            "Year" => filtered.OrderByDescending(s => s.Year),
            _ => filtered.OrderBy(s => s.Title)
        };
        return sorted.ThenBy(s => s.Id).Take(Math.Max(0,Limit)).ToList();
    }


    public static List<SmartList> Read(Library db)
    {
        var path = Path.Combine(db.Folder,"rules.json");
        if (!File.Exists(path)) return [];
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var rules = new List<SmartList>();
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                try
                {
                    if (item.Deserialize<SmartList>() is { } playlist && !string.IsNullOrWhiteSpace(playlist.Name))
                        rules.Add(playlist);
                }
                catch (JsonException) { }
            }
            return rules.DistinctBy(rule => rule.Key).ToList();
        }
        catch (JsonException ex) { throw new InvalidDataException("This library’s playlist rules could not be read.",ex); }
    }

    public void Save(Library db,bool remove = false)
    {
        var list = Read(db);
        int position = list.FindIndex(r => r.Key == Key);
        if (remove)
        {
            if (position < 0) return;
            list.RemoveAt(position);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(Name) || list.Any(r => r.Key != Key && r.Name.Equals(Name,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Choose a unique playlist name.");
            if (position < 0) list.Add(this); else list[position] = this;
        }
        UserPreferences.Write(Path.Combine(db.Folder,"rules.json"),list);
    }
}
