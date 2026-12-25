using MusicSync;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}
var root = Directory.CreateTempSubdirectory().FullName;
try
{
    Check(SettingsIndex.Search("android",true).Single().Page == SettingsPage.Projector, "Android settings");
    Check(SettingsIndex.Search("output EQualizer",true).Single().Page == SettingsPage.Playback, "Multiple search terms");
    Check(SettingsIndex.Search("sharing",false).Count() == 0 && SettingsIndex.Search("",true).Count() == 13,"Settings availability");
    Check(MusicTime.Clock(double.PositiveInfinity) == "0:00" && MusicTime.Clock(96001) == "26:40:01" &&
        MusicTime.Clock(3712.99) == "1:01:52" && MusicTime.Spoken(3601) == "1 hour, 1 second" &&
        MusicTime.Spoken(183) == "3 minutes, 3 seconds" && MusicTime.Spoken(-50) == "0 seconds" &&
        MusicTime.Total(3570) == "1 hr 0 min" && MusicTime.Day("2024-02-29T23:59:00Z") == new DateOnly(2024,2,29).ToShortDateString()
        && MusicTime.Day("2024-02-30") == "", "Duration and server calendar date formatting");
    string preferences = Path.Combine(root,"preferences.json");
    File.WriteAllText(preferences,"""{"CompactRows":true,"HiddenRows":["Artists"],"Timeout":-1,"CoverSize":999,"RemotePort":80}""");
    var bindings = Shortcuts.Defaults();
    Check(Shortcuts.Assign(bindings,"show",bindings["play"]) == "play" && !bindings.ContainsKey("play"),"Move a hotkey");
    Check(new KeyChord(114,0).Valid && !new KeyChord(65,0).Valid && !new KeyChord(115,1).Valid &&
        !new KeyChord(123,3).Valid && !new KeyChord(46,3).Valid,"Invalid global shortcuts");
    var snapshotPrefs = UserPreferences.Read(preferences);
    snapshotPrefs.Bindings = bindings;
    Check(snapshotPrefs.CompactRows && snapshotPrefs.HiddenRows.Single() == "Artists" && snapshotPrefs.ShowTray && snapshotPrefs.Timeout == 100 &&
        snapshotPrefs.CoverSize == 2 && snapshotPrefs.RemotePort == 49807,"Existing user preferences and validation");
    snapshotPrefs.UseLyricsService = true;
    snapshotPrefs.ShelfOrder = ["Most Played","Discover"];
    UserPreferences.Write(preferences,snapshotPrefs);
    Check(UserPreferences.Read(preferences).LyricAccess == ServiceRule.Allow,"Existing lyrics preference migration");
    Check(UserPreferences.Read(preferences).Bindings["show"] == bindings["show"],"Shortcut preferences");
    Check(!new UserPreferences().WrapTitles && !new ProjectorState().Wrap,"MilkDrop cuts long titles by default");
    Check(UserPreferences.Read(preferences) is { UseLyricsService:true, ShelfOrder:["Most Played","Discover"] },"Preference round trip");
    snapshotPrefs.FavoritePresets.Add("Aurora");
    Check(UserPreferences.Read(preferences) is { LyricFont.Custom:false, AnnouncementFont.Custom:false },"Default fonts");
    snapshotPrefs.LyricFont = new("Arial",150,TitleLook.Bold);
    snapshotPrefs.AnnouncementFont = new("Georgia",33,(TitleLook)9);
    snapshotPrefs.RotateFavorites = true;
    UserPreferences.Write(preferences,snapshotPrefs);
    var restoredPrefs = UserPreferences.Read(preferences);
    Check(restoredPrefs.Font(true) == new TitleFont("Arial",150,TitleLook.Bold) && restoredPrefs.Font(false) == new TitleFont("Georgia"),"Separate fonts for lyrics and announcements");
    Check(restoredPrefs.PresetRotation(["sky.milk","Pack/aurora.milk"]) is ["Pack/aurora.milk"],"Favorite presets survive restarts and moves");
    Check(restoredPrefs.PresetRotation(["safe.milk"]) is ["safe.milk"],"Unavailable favorites fall back to eligible presets");
    restoredPrefs.RotateFavorites = false;
    Check(restoredPrefs.PresetRotation(["sky.milk","aurora.milk"]).Length == 2,"All presets remain available");
    var dance = new Song("1","CaramellDansen (Swedish Original)","Caramell");
    Check(SongPresets.Find(dance,["sky.milk","Pack/caramelldansen.milk"]) == "Pack/caramelldansen.milk" &&
        SongPresets.Find(dance with { Title = "Speedy mix",Album = "Caramelldansen" },["Caramelldansen.milk"]) == "Caramelldansen.milk" &&
        SongPresets.Find(dance,["sky.milk"]) == null && SongPresets.Find(null,["Caramelldansen.milk"]) == null &&
        SongPresets.Find(dance with { Title = "Vad heter du" },["Caramelldansen.milk"]) == null,"A song with its own preset");
    PresetDefectsTest.Run(root);
    if (args.Contains("--preferences-only")) { Console.WriteLine("Passed preference and preset rotation checks."); return; }
    Check(TrackColumns.Normalize(["artist","artist","unknown"]).SequenceEqual(["title","artist"]),"Repair stale column keys");
    var parsed = Song.Parse(System.Text.Json.Nodes.JsonNode.Parse("""{"id":"a","title":"A","size":5689000000,"bitRate":128,"path":"Music/a.mp3"}""")!);
    Check(parsed.Size == 5689000000 && parsed.Location == null && parsed.BitRate == 128 && parsed.ServerPath == "Music/a.mp3","Server song metadata");
    Song[] sortable = [parsed with { Disc = 2, Track = 1, Plays = 12 },new("b","B",Disc:1,Track:10,Plays:2),new("c","C",Disc:1,Track:2)];
    Check(TrackColumns.Order(sortable,"plays",true).Select(s => s.Id).SequenceEqual(["a","b","c"]) &&
        TrackColumns.Order(sortable,"track",false).Select(s => s.Id).SequenceEqual(["c","b","a"]) &&
        TrackColumns.Order(sortable,"size",true)[0].Id == "a","Typed track sorting");
    Check(ServerPlaylist.Move(5,[1,3],0).SequenceEqual([1,3,0,2,4]) &&
        ServerPlaylist.Move(5,[3,1],5).SequenceEqual([0,2,4,1,3]) &&
        ServerPlaylist.Move(5,[2],3).SequenceEqual([0,1,2,3,4]),"Playlist insertion boundaries and selection order");
    var stereo = new float[4096];
    var mono = new VisualizerSamples(new NAudio.Wave.WaveFormat(44100,16,1));
    mono.Add([0,128,0,64]);
    mono.Read(stereo);
    Check(stereo[^4..].SequenceEqual(new float[]{-1,-1,.5f,.5f}),"Mono microphone fan-out");
    mono.Clear();
    mono.Read(stereo);
    Check(stereo.All(f => f == 0),"Clearing a stopped visual input");
    var live = new VisualizerSamples(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000,2));
    var ramp = Enumerable.Range(0,4800).SelectMany(i => new float[] {i/5000f,-i/5000f}).ToArray();
    live.Add(System.Runtime.InteropServices.MemoryMarshal.AsBytes<float>(ramp));
    live.Read(stereo);
    Check(Math.Abs(stereo[0]-(4799-2047*48000.0/44100)/5000)<.00001 && stereo[1] == -stereo[0] &&
        stereo[^2] == ramp[^2] && stereo[^1] == ramp[^1],"Resample system audio and retain the newest stereo frame");
    var signed24 = new VisualizerSamples(new NAudio.Wave.WaveFormat(44100,24,2));
    signed24.Add([0,0,128,0,0,64]);
    signed24.Read(stereo);
    Check(stereo[^2] == -1 && stereo[^1] == .5f,"24-bit PCM endpoints");
    Console.WriteLine("Passed visualizer live input fixtures.");
    ProjectorAutoTest.Run();
    ProjectorModelTest.Run();
    await ProjectorTest.Run(root);
    await ProjectorGroupTest.Run(root);
    if (args.Contains("--projector-only")) return;
    using (var archive = new MemoryStream())
    {
        using (var gzip = new GZipStream(archive,CompressionMode.Compress,true))
        using (var writer = new TarWriter(gzip))
        {
            foreach (var name in new[] { "pack/! Transition/demo.milk","pack/Dancer/unselected.milk","pack/! Transition/readme.txt" })
                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile,name) { DataStream = new MemoryStream("test"u8.ToArray()) });
        }
        archive.Position = 0;
        var packs = Path.Combine(root,"packs");
        await PresetPack.Install(archive,packs,["Transition"],new Progress<int>(),CancellationToken.None);
        Check(File.ReadAllText(PresetPack.Files(packs,"Transition").Single()) == "test" &&
            !PresetPack.Files(packs,"Dancer").Any(), "Preset category extraction");
        Console.WriteLine("Passed MilkDrop preset pack fixture.");
    }
    await PresetCacheTest.Run(root);
    var server = new Server("https://example.org/music/", "user & me", "secret", new HttpClient(new Stub()));
    var serverList = ServerPlaylist.Parse(System.Text.Json.Nodes.JsonNode.Parse("""{"id":"../../1","name":"Repeated songs","owner":"user & me","songCount":2}""")!);
    var listCache = new Library(root,server);
    listCache.SavePlaylists([serverList]);
    listCache.SaveTracks(serverList.Id,[parsed,parsed]);
    Check(listCache.SavedPlaylists()?.Single() == serverList && listCache.SavedTracks(serverList.Id)?.Length == 2 &&
        serverList.CanEdit(server) && !(serverList with { Owner = "other" }).CanEdit(server) && !(serverList with { ReadOnly = true }).CanEdit(server),
        "Account-scoped playlist cache and ownership");
    var shared = new Server("https://demo.navidrome.org/","demo","demo",new HttpClient(new Stub()));
    Check(!(serverList with { Owner = "" }).CanEdit(shared),"Public demo playlist edits are disabled");
    try { await shared.Call("scrobble"); throw new Exception("Public demo submitted a play"); }
    catch (InvalidOperationException ex) when (ex.Message.Contains("read-only")) {}
    var songs = await server.Mirror(_ => {});
    Check(songs.Count == 2 && songs[0].Favorite, "Pagination");
    var saved = await server.LoadQueue();
    Check(saved.Index == 1 && saved.Seconds == 1.25 && saved.Songs.Length == 2, "Resume server queue");
    await server.SaveQueue(songs,songs[1],1.25);
    var library = new Library(root, server);
    library.Save(songs, true);
    Check(library.Load().SequenceEqual(songs), "SQLite round trip");
    Check(new Library(root, new Server("https://example.org","other","")).Load().Count == 0, "Account isolation");
    await server.Download(songs[0], library.FileFor(songs[0]));
    Check(File.ReadAllText(library.FileFor(songs[0])) == "audio", "Download");
    var withArt = songs[0] with { Cover = "cover/1" };
    Check(!library.CoverUri(server,withArt.Cover,160).IsFile, "Uncached cover");
    await library.CacheCover(server,withArt);
    Check(library.CoverUri(server,withArt.Cover,344).IsFile, "Offline cover");
    var converted = await library.Download(server,songs[1],new("aac",192,10));
    Check(converted.EndsWith(".offline.aac") && library.FileFor(songs[1]) == converted &&
        library.OriginalFor(songs[1]) != converted && library.Measure() is { AudioBytes:10, Songs:2 },"Converted offline audio");
    try { await library.Download(server,songs[1],new(null,0,10),originalOnly:true); throw new Exception("Cap exceeded"); }
    catch (IOException) { }
    var original = await library.Download(server,songs[1],default,originalOnly:true);
    Check(library.FileFor(songs[1]) == original && File.ReadAllText(original) == "audio","Original required for iPod and export");
    string lyricFile = Path.Combine(library.Folder,Server.Hash(songs[1].Id)+".lyrics");
    File.WriteAllText(lyricFile,"cached");
    library.RemoveDownloads([songs[1]]);
    Check(!File.Exists(original) && !File.Exists(converted) && File.Exists(lyricFile) && library.Measure().AudioBytes == 5,
        "Download removal scoped to audio");
    library.ClearCache(false);
    Check(!File.Exists(lyricFile) && library.Load().Count == songs.Count,"Cache removal preserves library");
    await DownloadTest.Run(root);
    var line = new PlaybackQueue();
    var catalog = Enumerable.Range(0,7).Select(i => songs[0] with { Id = i.ToString() }).ToArray();
    var source = new[] { catalog[0],catalog[1],catalog[2],catalog[0],catalog[3] };
    line.Replace(source,1,false);
    line.RecordStart();
    line.Insert([catalog[5]],false);
    line.Insert([catalog[4]],true);
    line.AppendAutoPlay([catalog[6]]);
    Check(line.Songs.Select(s => s.Id).SequenceEqual(["0","1","4","5","2","0","3","6"]),"Queue origins and insertion order");
    line.Shuffle(true);
    Check(line.Shuffled && line.Position == 0 && line.Songs[0].Id == "1" &&
        line.Songs[1].Id == "4" && line.Songs[2].Id == "5" && line.Songs[^1].Id == "6","Shuffle preserves current, user and AutoPlay");
    library.SaveQueue(line.Songs,line.Position,22,line.State(2));
    var restored = new PlaybackQueue();
    var queueSave = library.Restore()!;
    restored.Restore(queueSave,catalog.ToDictionary(s => s.Id));
    Check(restored.Shuffled && restored.Songs.SequenceEqual(line.Songs) && queueSave.Layout?.Repeat == 2,"Saved shuffle");
    restored.Shuffle(false);
    Check(restored.Position == 1 && restored.Songs.Select(s => s.Id).SequenceEqual(["0","1","4","5","2","0","3","6"]),
        "Unshuffle restores each occurrence");
    restored.Restore(queueSave,catalog.Where(s => s.Id != "2").ToDictionary(s => s.Id));
    restored.Shuffle(false);
    Check(restored.Songs.Select(s => s.Id).SequenceEqual(["0","1","4","5","0","3","6"]),"Restore with missing songs");
    line.Remove(0,line.Songs.IndexOf(catalog[2]));
    line.Shuffle(false);
    Check(line.Position == 1 && line.Songs.Select(s => s.Id).SequenceEqual(["0","1","4","5","0","3","6"]),
        "Remove during shuffle keeps current and excludes removed tracks");
    line.Move(2,3);
    Check(line.Songs[2].Id == "5" && line.Songs[3].Id == "4","Queue move");
    line.ClearUpcoming();
    Check(line.Songs.Select(s => s.Id).SequenceEqual(["0","1","6"]) && line.Origin(2) == QueueOrigin.AutoPlay,
        "Clear leaves AutoPlay");
    for (int i=0;i<230;i++) line.RecordStart();
    Check(line.History.Count == 200,"Bounded playback history");
    line.Replace(source,3,true);
    line.Replace(source,3);
    Check(line.Shuffled && line.Position == 0 && line.Songs[0] == source[3],"Start on selected song when shuffled");
    line.Shuffle(false);
    Check(line.Position == 3 && line.Songs.SequenceEqual(source),"Second identical song retained");
    var presets = Swift.Run("equalizer",[]).Equalizer!;
    Check(presets.Length > 10 && presets.All(p => p.Bands.Length == 10),"Shared equalizer presets");
    Check(Swift.Run("radio", songs, songs[0].Id).Groups!["Radio"][0] == songs[0].Id, "Radio");
    var odd = songs[0] with { Id = "odd",Title = "Tab\tand\nline",Artist = "Björk 音楽",Created = "2026-01-02T03:04:05.678Z" };
    Check(Swift.Run("radio",[odd,..songs],odd.Id).Groups!["Radio"][0] == odd.Id,"Separators and other scripts in song names");
    // The library stays indexed on the Swift side, until one of its songs is another one.
    long Plays(Song[] list) => Swift.Run("stats",list).Statistics!.Plays;
    var counted = songs.ToArray();
    var before = Plays(counted);
    Check(Plays(counted.ToArray()) == before,"Statistics of the same library");
    counted[^1] = counted[^1] with { Plays = counted[^1].Plays+5 };
    Check(Plays(counted) == before+5 && Plays(songs.ToArray()) == before,"Statistics after one song changed");
    Parallel.For(0,64,i => Check(Plays(i % 2 == 0 ? counted : songs.ToArray()) == before+(i % 2 == 0 ? 5 : 0),
        "Two libraries at the same time"));
    Check(!Swift.Run("continue",songs,playlistKeys: [songs[0].Id]).Groups!["AutoPlay"].Contains(songs[0].Id), "AutoPlay excludes queue");
    Check(server.Stream(songs[0],"mp3",96).Query.Contains("maxBitRate=96") &&
        !server.Stream(songs[0],null,96).Query.Contains("maxBitRate"), "Metered stream quality");
    var home = Swift.Run("mixes",songs);
    Check(home.Made != null && home.Because != null && home.Picks != null && home.Discover != null &&
        home.Made.Concat(home.Because).All(key => home.Groups!.ContainsKey(key)), "Swift Home shelves");
    Song[] localSet = [
        new("a","One","F","A","albumA",Duration:60,Favorite:true),
        new("b","Two","F","A","albumA",Duration:60),
        new("c","Three","F","B","albumB",Duration:60,Plays:13),
        new("d","Four","F","C","albumC",Duration:60,Plays:37)
    ];
    var textMatches = LibrarySearch.Find([new("u","Blue Saturday","Sól","Window","a"),
        new("v","Sky","Sól","Yellow","b")],"ＳＯｌ blu");
    Check(textMatches.Songs.Single().Id == "u" && textMatches.Top(6).Single().Kind == ResultKind.Track,"Diacritics, width, multiword search");
    var d = LibrarySearch.Find(localSet,"F",true);
    Check(d.Top(8,true).First().Kind == ResultKind.Album && d.Artists.Length == 0 && d.Completions.Length == 0,"Device suggestions");
    Check(Swift.Bookmark(8,900) == -1 && Swift.Bookmark(31.5,900) == 31500 && Swift.Bookmark(880,900) == 0 &&
        Swift.Resume(14500,960) == 14.5 && Swift.Resume(14500,600) == 0,"Long-track position decisions");
    var handoff = new ServerQueue(localSet,1,73,DateTimeOffset.UtcNow,"MusicSync");
    Check(handoff.Offer("a",0,null,null,0) && !handoff.Offer("a",0,null,"b",73.5) &&
        !handoff.Offer("b",78,null,null,0) && !handoff.Offer("a",0,handoff.Changed,null,0),"Server queue echo prevention");
    var largeQueue = Enumerable.Range(1,370).Select(n => new Song(n.ToString(),"Song")).ToList();
    Check(ServerQueue.Window(largeQueue,135).Length == 200 && ServerQueue.Window(largeQueue,135)[20] == largeQueue[135] &&
        ServerQueue.Window(largeQueue,368)[^1] == largeQueue[^1],"Server queue window");
    var syncPolicy = new SyncPolicy(Aac:128,FullAlbums:true);
    long needed = syncPolicy.Estimate(localSet[0],"m4a");
    var planned = DevicePlan.Create([localSet[0],localSet[0]],localSet,[localSet[0].Key],"m4a",syncPolicy,new(true,true),2*needed);
    Check(planned.Fits && planned.Add.Select(s => s.Id).SequenceEqual(["b","d"]) && planned.Filled == 1 &&
        planned.AlreadyThere == 1 && planned.Remaining == 0 && planned.Favorites.Length == 1,"Whole albums, duplicates and filling with most played");
    var over = DevicePlan.Create([localSet[0]],localSet,[],"m4a",syncPolicy with { KeepFree = 500_000_000 },new(),needed*2);
    Check(!over.Fits && over.Add.Length == 2,"Sync size guard");
    var fixture = Swift.Run("fixture", []).Database!;
    var encoded = Swift.Run("append", [songs[0] with { Location = "iPod_Control/Music/F00/TEST.m4a", Size = 500 }],
        database: fixture, guid: "000A27001234ABCD", playlist: "Test").Database!;
    Check(Swift.Run("inspect", [], database: encoded).Titles!.Single() == songs[0].Key, "iPod round trip");
    var deviceView = Swift.Run("browseDevice",[],database:encoded);
    var deviceTrack = deviceView.DeviceTracks!.Single();
    Check(deviceTrack.Title == songs[0].Title && deviceView.DeviceLists!.Single(l => l.Name == "Test").Ids.Single() == deviceTrack.Id,
        "iPod browser track and playlist");
    try { Swift.Run("inspect", [], database: [0,1,2]); throw new Exception("Invalid DB accepted"); }
    catch (InvalidDataException) {}
    var path = Device.Database(root);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllBytes(path, encoded);
    int added = await Device.Sync(root, "000A27001234ABCD", "m4a", [songs[0]], _ => throw new Exception("Duplicate"), _ => {});
    Check(added == 0 && File.ReadAllBytes(path).SequenceEqual(encoded), "Duplicate sync");
    var smart = new SmartList("Favorite artists","", "",0,0,true,"Most played",1,true);
    smart.Save(library,false);
    using (var mirror = new SmartMirror(library,songs))
        Check(mirror.Evaluate(SmartList.Read(library).Single()).Count == 1,"Smart downloads");
    SmartTest.Run(root);
    var lyrics = Swift.Run("lrc",[],seed:"[offset:+100]\n[00:02.30]Hello").Lyrics!;
    Check(lyrics.At(2.1) == -1 && lyrics.At(2.3) == 0,"Synced lyrics");
    using (var stream = File.Create(Path.Combine(Path.GetDirectoryName(path)!,"Play Counts")))
    using (var writer = new BinaryWriter(stream))
    {
        writer.Write("mhdp"u8);
        writer.Write(16); writer.Write(12); writer.Write(1);
        writer.Write(2); writer.Write(3700000000U); writer.Write(0);
    }
    Check(await Device.Scrobble(root,"000A27001234ABCD",[songs[0]],library,server) == 2,"Import plays");
    Check(await Device.Scrobble(root,"000A27001234ABCD",[songs[0]],library,server) == 0,"Repeated plays");
    Check(Swift.Run("append",[],database:encoded,guid:"000A27001234ABCD",playlist:"Test",
        playlistKeys:[songs[0].Key]).Database!.SequenceEqual(encoded),"Playlist idempotence");
    Swift.Response Access(string route, string cookie = "", string code = "", string host = "localhost")
    {
        return Swift.Run("authorize", [], web: new {
            method = route == "pair" ? "POST" : "GET",
            path = new[] { "api",route }, headers = new { cookie,host }, query = new { code },
            peer = new byte[] { 192,168,0,1 }, body = Array.Empty<byte>()
        });
    }
    Check(Access("state").Status == 401,"Unauthenticated browser");
    var pairing = Swift.Run("pairing",[]).Code!;
    var paired = Access("pair",code:pairing);
    Check(paired.Status == 200 && paired.Cookie != null,"Pairing");
    var cookie = paired.Cookie!.Split(';')[0];
    Check(Access("state",cookie).Status == null,"Authorized browser");
    Check(Access("state",cookie,host:"example.org").Status == 403,"Non-local host");
    Check(Access("pair",code:pairing).Status != 200,"Code reuse");
    Swift.Run("disconnect",[]);
    Check(Access("state",cookie).Status == 401,"Revoked browser");
    Console.WriteLine("Passed remote authorization, pairing and revocation.");
    var first = new Deck(Enumerable.Repeat(.25f,Deck.Hz*2).ToArray(),1);
    var second = new Deck(Enumerable.Repeat(.5f,Deck.Hz*2).ToArray(),1);
    var mixer = new Mixer(first);
    mixer.Prepare(second,0,false);
    var samples = new float[Deck.Hz*4];
    Check(mixer.Read(samples,0,samples.Length) == samples.Length &&
        samples[Deck.Hz*2-1] == .25f && samples[Deck.Hz*2] == .5f,"Gapless boundary");
    var click = new float[Deck.Hz*2*40];
    for (int i=0; i<click.Length; i+=Deck.Hz) click[i] = 1;
    var a = new Deck(click,1);
    Check(a.Analysis[5] == 120,"Beat detection");
    var detailed = a.AnalyzeTrack();
    Check(detailed != null && Math.Abs(detailed.Bpm-120)<1 && detailed.Valid,"Analysis via Swift desktop bridge");
    var notes = new float[TrackAnalysis.Rate*52];
    for (int i=0; i<notes.Length; i++)
    {
        bool high = i >= notes.Length/2;
        notes[i] = (float)((high ? .6 : .1)*Math.Sin(i*2*Math.PI*(high ? 1500 : 160)/TrackAnalysis.Rate));
    }
    var parts = TrackAnalysis.FromMono(notes)!;
    Check(parts.Sections.Any(t => Math.Abs(t-26) < 1.5) && parts.Target(5)?.Length == 6 &&
        parts.Part(5) != parts.Part(40),"Musical sections and mood analysis");
    string analysisFile = Path.Combine(root,"parts.json");
    UserPreferences.Write(analysisFile,parts);
    Check(TrackAnalysis.Read(analysisFile)?.Mood == parts.Mood,"Song mood cache");
    File.WriteAllText(analysisFile,"{}");
    Check(TrackAnalysis.Read(analysisFile) == null,"Broken song mood cache");
    Console.WriteLine("Passed Swift beat, section and mood analysis.");
    var auto = new Mixer(a);
    auto.Prepare(new Deck(click,1),6,true);
    auto.Position = 39;
    Check(auto.Read(samples,0,samples.Length) > 0 && auto.Position < 20,"Swift AutoMix transition");
    Console.WriteLine("Passed gapless boundary, beat detection and AutoMix.");
    library.SaveQueue(songs,1,7.5);
    Check(library.Restore()?.Seconds == 7.5,"Queue persistence");
    var clock = new PlayRecorder(songs[0] with { Duration = 10 },0,1700000000);
    clock.Observe(1.25);
    clock.Observe(8);
    clock.Seek(1.5);
    clock.Observe(2.5);
    Check(clock.History?.Seconds == 2.25 && clock.TakeScrobble() == null,"Short plays and seeks");
    for (int i=3;i<=7;i++) clock.Observe(i);
    Check(clock.TakeScrobble() != null && clock.TakeScrobble() == null && clock.History?.Seconds == 6.75,
        "Time after the scrobble threshold remains in history");
    library.Record(new(songs[0].Id,1700000000,60,100));
    var timestamp = DateTimeOffset.UtcNow;
    var ranked = Swift.Run("stats",songs,history:[new(songs[0].Id,timestamp.AddDays(-60).ToUnixTimeSeconds(),60,100),
        new(songs[1].Id,timestamp.AddDays(-3).ToUnixTimeSeconds(),64,100)],period:"Last 4 Weeks").Statistics!;
    Check(!ranked.FromServer && ranked.Plays == 1 && ranked.Songs.Single().Key == songs[1].Id &&
        ranked.Bars.Sum(b => b.Seconds) == 64 && ranked.Bars.Length is 28 or 29,"Period statistics and listening chart");
    Check(Swift.Run("stats",songs,history: library.History()).Groups!.Single().Value.Contains(songs[0].Id),"Listening stats");
    try { Swift.Run("inspect", [], database: encoded, guid: "1111111111111111"); throw new Exception("GUID mismatch accepted"); }
    catch (InvalidDataException) {}
    if (Environment.GetEnvironmentVariable("MUSICSYNC_TEST_AUDIO") is string audio)
    {
        var selection = new Song[] { new("test","Another song","Artist","Personal library",Duration:1,Cover:"test",AlbumArtist:"Host",Disc:2,Rating:4) };
        await DeckTest.Run(root);
        var decoded = await Deck.Decode(audio,1,CancellationToken.None);
        var audioReport = await TrackAnalysis.FromFile(audio,CancellationToken.None);
        Check(audioReport?.Mood?.Valid == true && audioReport.Part(0) == 0,"Analyze decoded FFmpeg audio");
        var graph = new Mixer(decoded);
        graph.Equalize(new float[10]);
        graph.Read(samples,0,4096);
        var spectrum = graph.Visual(true);
        Check(Math.Abs(Array.IndexOf(spectrum,spectrum.Max())*Deck.Hz/2048.0-440)<15,"Spectrum peak");
        Task<string> Source(Song _) => Task.FromResult(audio);
        Check(await Device.Sync(root, "000A27001234ABCD","m4a",selection,Source,_ => {}, _ => Task.FromResult(new byte[] { 80,54,10,49,32,49,10,50,53,53,10,255,0,0 })) == 1, "AAC transfer");
        var art = Path.Combine(root,"iPod_Control","Artwork");
        Check(File.Exists(Path.Combine(art,"ArtworkDB")) && Directory.GetFiles(art,"*.ithmb").Length == 4,"Artwork formats");
        var disk = DeviceLibrary.Read(root);
        var copy = disk.Songs.Single(s => s.Title == "Another song");
        Check(copy is { Disc:2, AlbumArtist:"Host", Rating:4 } && copy.AudioFile != null && File.Exists(copy.AudioFile),
            "Device metadata and audio");
        var deviceArt = copy.ReadArtwork();
        Check(deviceArt is { Width:320, Height:320 } && deviceArt.Bgra[0] < 10 && deviceArt.Bgra[2] > 245,
            "iPod RGB565 color, dimensions and image ID");
        Check(disk.Playlists.Single(p => p.Name == "Test").Songs.Single().Title == songs[0].Title,
            "iPod playlist order");
        foreach (var bad in new[] {"../other.mp3","/iPod_Control/Music/F00/track.mp3","C:/secret.wav",
            "iPod_Control/Music/F00/../../sample.m4a","iPod_Control/Music/F00/file.m4a:hidden.mp3",
            "iPod_Control/Music/F00/sample.exe","iPod_Control/Music/F00/..\\..\\sample.mp3"})
            Check(disk.Media(bad) == null,"Device path validation");
        var onDisk = await Deck.Decode(copy.AudioFile!,1,CancellationToken.None);
        Check(onDisk.Duration > .8,"Read device audio");
        Console.WriteLine("Passed device album metadata, RGB565 extraction, playlist, AAC playback and local path guards.");
        Check(Swift.Run("inspect", [], database: File.ReadAllBytes(path)).Titles!.Length == 2, "Existing songs preserved");
        Check(File.ReadAllBytes(Directory.GetFiles(Path.GetDirectoryName(path)!,"*.bak").Single()).SequenceEqual(encoded), "Backup");
        var originalState = File.ReadAllBytes(path);
        string MediaPath(Song s) => Path.Combine(root,Device.RelativeFile(s,"m4a"));
        using (var stop = new CancellationTokenSource())
        {
            try
            {
                await Device.Sync(root,"000A27001234ABCD","m4a",localSet,Source,_ => stop.Cancel(),
                    options:new(Workers:2),cancel:stop.Token);
                throw new Exception("Cancelled sync completed");
            }
            catch (OperationCanceledException) { }
        }
        Check(!localSet.Any(s => File.Exists(MediaPath(s))) && File.ReadAllBytes(path).SequenceEqual(originalState) &&
            Directory.GetFiles(Path.GetDirectoryName(MediaPath(localSet[0]))!).Length == 1,"Cancel removes only pending files · "+string.Join(",",Directory.GetFiles(Path.GetDirectoryName(MediaPath(localSet[0]))!).Select(Path.GetFileName)));
        bool changed = false;
        try
        {
            await Device.Sync(root,"000A27001234ABCD","m4a",[localSet[0]],Source,_ =>
            {
                File.WriteAllBytes(path,encoded);
                changed = true;
            });
            throw new Exception("Concurrent database change accepted");
        }
        catch (IOException) when (changed) { }
        Check(!File.Exists(MediaPath(localSet[0])) && File.ReadAllBytes(path).SequenceEqual(encoded),"Concurrent edits preserved");
        File.WriteAllBytes(path,originalState);
        var extra = localSet.Take(2).Select(s => s with { Cover = "green" }).ToArray();
        var mixed = new Dictionary<string,string[]> { ["Favorites"] = [extra[0].Key], ["Order"] = [extra[1].Key,extra[0].Key,extra[1].Key] };
        Check(await Device.Sync(root,"000A27001234ABCD","m4a",extra,Source,_ => {},
            _ => Task.FromResult(new byte[] { 80,54,10,49,32,49,10,50,53,53,10,0,255,0 }),
            options:new(Aac:192,Workers:2,Lyrics:true),lyrics:_ => Task.FromResult<string?>("First\nSecond"),
            playlists:mixed) == 2,"Multiple encoders");
        var updatedDisk = DeviceLibrary.Read(root);
        Check(updatedDisk.Songs.Single(s => s.Title == "Another song").ReadArtwork()!.Bgra[2] > 245 &&
            updatedDisk.Songs.Single(s => s.Title == "One").ReadArtwork()!.Bgra[1] > 245,"Staged artwork preserves previous images");
        Check(updatedDisk.Songs.Single(s => s.Title == "Two").BitRate == 192 &&
            updatedDisk.Playlists.Single(p => p.Name == "Order").Songs.Select(s => s.Key).SequenceEqual(mixed["Order"]),
            "Encoded bitrate and duplicate playlist entries");
        Check(System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(MediaPath(extra[0]))).Contains("First\nSecond"),"Lyrics embedded in AAC file");
        Check(await Device.Sync(root,"000A27001234ABCD","m4a",extra,Source,_ => {},playlists:mixed) == 0 &&
            DeviceLibrary.Read(root).Playlists.Length == updatedDisk.Playlists.Length,"No duplicate playlists on resync");
        Console.WriteLine("Passed sync planning, concurrency, cancellation, staged artwork, lyric tags and duplicate playlist entries.");
        Directory.CreateDirectory(Path.Combine(root,".rockbox"));
        foreach (var format in new[] { "opus","flac" })
            Check(await Device.Sync(root,null,format,selection,Source,_ => {}) == 1,"Rockbox " + format);
        Check(await Device.Sync(root,null,"flac",[selection[0],selection[0]],Source,_ => {},playlist:"../../Live/音楽") == 0,"Rockbox duplicate");
        var m3u = Directory.GetFiles(Path.Combine(root,"Playlists","MusicSync"),"*.m3u8").Single();
        var paths = File.ReadAllLines(m3u);
        Check(paths.Length == 2 && paths[0] == paths[1] && File.Exists(Path.Combine(root,paths[0].TrimStart('/'))),"Rockbox playlist order and paths");
        Console.WriteLine("Passed AAC, FLAC and Opus transfers and backup verification.");
    }
    Console.WriteLine("Passed server, SQLite, downloads, Swift radio, iPod round trip and duplicate sync.");
}
finally { Directory.Delete(root, true); }

sealed class Stub : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var url = request.RequestUri!;
        if (!url.AbsolutePath.StartsWith("/music/rest/") || !url.Query.Contains("u=user%20%26%20me") ||
            url.Query.Contains("secret") || !url.Query.Contains("&t=")) throw new Exception("Invalid URL");
        if (url.AbsolutePath.EndsWith("savePlayQueue.view") &&
            !url.Query.EndsWith("&id=song%2F0&id=song%2F1&current=song%2F1&position=1250"))
            throw new Exception("Queue order, escaping or timestamp incorrect");
        var offset = int.Parse(url.Query.Split("songOffset=").LastOrDefault(x => int.TryParse(x,out _)) ?? "0");
        var rows = offset < 2 ? new[] { new { id = "song/" + offset, title = "Björk 音楽", starred = "today" } } : [];
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
            Content = url.AbsolutePath.EndsWith("stream.view") && url.Query.Contains("format=aac&maxBitRate=192") ?
                new StringContent("coded") : url.AbsolutePath.EndsWith("download.view") ? new StringContent("audio") :
                JsonContent.Create(new Dictionary<string,object> {
                    ["subsonic-response"] = new { status = "ok", playQueue = new { current = "b", position = 1250, entry = new[] {new {id = "a"}, new {id = "b"}} }, searchResult3 = new { song = rows } }
                })
        });
    }
}
