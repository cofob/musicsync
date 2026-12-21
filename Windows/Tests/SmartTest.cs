using MusicSync;

static class SmartTest
{
    static void Check(bool success,string error) { if (!success) throw new Exception(error); }

    public static void Run(string root)
    {
        var db = new Library(root,new Server("https://example.org","rules",""));
        var now = DateTimeOffset.UtcNow;
        Song[] source = [
            new("a","Café 100%?", "Mira",AlbumId:"x",Favorite:true,Rating:4,Size:500000,Duration:30,Compilation:true),
            new("b","Sandbar","Low Atlas",Genre:"Ambient",Rating:3,Plays:20,Duration:35,Size:600000),
            new("c","Café 100x?", "Mira",Year:2023,Rating:5,Created:now.ToString("O"),Duration:60,Size:1000000)
        ];
        File.WriteAllText(db.OriginalFor(source[1]),"Audio");
        db.Record(new("a",now.ToUnixTimeSeconds(),50,50));
        var list = SmartList.Create("Smart");
        using var mirror = new SmartMirror(db,source);
        string Ids(params RuleTerm[] terms) => string.Concat(mirror.Evaluate(list with { Conditions = new(false,terms) }).Select(s => s.Id));
        Check(Ids(new RuleTerm("title","contains","CAFE 100%?")) == "a","Accent and literal wildcards");
        Check(Ids(new RuleTerm("title","contains","' OR 1 = 1")) == "","Value binding");
        Check(Ids(new("favorite","isTrue"),new("compilation","isTrue")) == "a","Flag fields");
        Check(Ids(new("downloaded","isTrue"),new("genre","is","Ambient")) == "b","Offline lookup");
        Check(Ids(new RuleTerm("dateAdded","inLast",Number:7)) == "c","Date added");
        Check(Ids(new RuleTerm("lastPlayed","inLast",Number:7)) == "a","Last play");
        var nested = list with { Conditions = new(false,[new("rating","inRange",Number:5,Number2:3)],
            [new(true,[new("favorite","isTrue"),new("genre","contains","Ambient")])]), Selection = new(true,1,"minutes","mostPlayed") };
        Check(mirror.Evaluate(nested).Single().Id == "b","Duration limit and nested OR");
        var bySize = list with { Conditions = new(false,[]), Selection = new(true,1,"megabytes","highestRated") };
        Check(mirror.Evaluate(bySize).Single().Id == "c","Size limit and descending rating");
        var random = nested with { Selection = new(true,2,"songs","random") };
        Check(mirror.Evaluate(random).Count == 2 && mirror.Evaluate(random).SequenceEqual(mirror.Evaluate(random)),"Stable random seed");
        var frozen = random with { LiveUpdating = false,Frozen = ["c","missing","b"] };
        frozen.Save(db);
        var loaded = SmartList.Read(db).Single();
        Check(mirror.Evaluate(loaded).Select(s => s.Id).SequenceEqual(["c","b"]) && loaded.Key == frozen.Key,
            "Frozen playlist, stable key and missing IDs");
        (loaded with { Name = "Renamed" }).Save(db);
        Check(SmartList.Read(db).Single().Name == "Renamed","Rename without a duplicate");
        loaded.Save(db,true);
        Check(SmartList.Read(db).Count == 0,"Delete");
        Console.WriteLine("Passed shared smart query compiler, bound values, nested rules, dates, history, limits and frozen lists.");
    }
}
