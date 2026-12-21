using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MusicSync;

sealed partial class MainWindow
{
    Transfers? transfers;
    OfflineOptions Offline => new(EncodingName(prefs.OfflineFormat),prefs.OfflineBitrate,prefs.OfflineLimitGB * 1_000_000_000L);
    async void DownloadSongs(IEnumerable<Song> selection)
    {
        if (transfers is not { } active) return;
        try
        {
            var tracks = selection.ToArray();
            RequireServerItems(tracks);
            var options = Offline;
            var progress = DownloadProgress(active);
            await Task.Run(() => active.Fetch(tracks,progress,options));
            if (active == transfers && page == "Downloads") await ReloadDownloads();
        }
        catch (OperationCanceledException) { if (active == transfers) status.Text = "Downloads stopped"; }
        catch (Exception ex) { if (active == transfers) status.Text = ex.Message; }
    }

    IProgress<string> DownloadProgress(Transfers active) =>
        new Progress<string>(message => { if (!closed && transfers == active) status.Text = message; });

    SmartList[] smartLists = [];
    readonly StackPanel smartLinks = new() { Spacing = 1 };
    const string SmartPage = "Smart playlists";

    async Task EditRule(bool edit,string? key = null)
    {
        var db = library!;
        var draft = edit ? SmartList.Read(db).Single(r => r.Key == (key ?? groups.SelectedItem as string)).Edit() :
            SmartList.Create(NextPlaylistName("Untitled smart playlist"));
        var editor = new RuleEditor(this,draft,!edit);
        if (await editor.Open() is not { } result || library != db) return;
        result.Save(db);
        await SavedRule(result);
    }

    string NextPlaylistName(string name)
    {
        var used = smartLists.Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!used.Contains(name)) return name;
        int n = 2;
        while (used.Contains(name+" "+n)) n++;
        return name+" "+n;
    }

    async Task SavedRule(SmartList result)
    {
        DownloadRules();
        if (page != SmartPage || !inDetail) Remember();
        await Browse(SmartPage);
        OpenSmart(result.Key,false);
    }

    async Task DuplicateSmart(SmartList rule)
    {
        var copy = rule with { Name = NextPlaylistName(rule.Name+" copy"),Id = "smart:"+Guid.NewGuid(),Offline = false };
        copy.Save(library!);
        await SavedRule(copy);
    }

    async Task DeleteSmart(SmartList rule)
    {
        var db = library!;
        var body = new TextBlock { Text = "Remove “"+rule.Name+"” from this PC? Your songs will stay in the library.",
            TextWrapping = TextWrapping.Wrap };
        if (await Dialog("Delete smart playlist?",body,"Delete").ShowAsync() != ContentDialogResult.Primary || db != library) return;
        rule.Save(db,true);
        transfers?.Unpin("playlist:"+rule.Key);
        DownloadRules();
        await Browse(SmartPage);
    }

    void SmartActions(MenuFlyout menu,SmartList rule)
    {
        if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        AddMenu(menu,"Edit rules…","\uE70F",() => Run(() => EditRule(true,rule.Key)));
        AddMenu(menu,"Duplicate","\uE8C8",() => Run(() => DuplicateSmart(rule)));
        AddMenu(menu,"Delete…","\uE74D",() => Run(() => DeleteSmart(rule)));
        AddMenu(menu,"New smart playlist…","\uE710",() => Run(() => EditRule(false)));
    }

    async Task<Dictionary<string,List<Song>>> ReadSmartLists()
    {
        var db = library!;
        var tracks = songs.ToArray();
        var result = await Task.Run(() =>
        {
            var rules = SmartList.Read(db).OrderBy(r => r.Name).ToArray();
            using var mirror = new SmartMirror(db,tracks);
            return (Rules:rules,Matches:rules.ToDictionary(rule => rule.Key,mirror.Evaluate));
        });
        if (library == db)
        {
            smartLists = result.Rules;
            ShowSmartLinks(result.Matches);
        }
        return result.Matches;
    }

    async Task LoadSmartLinks()
    {
        smartLists = [];
        smartLinks.Children.Clear();
        if (!File.Exists(Path.Combine(library!.Folder,"rules.json"))) return;
        try { await ReadSmartLists(); }
        catch (Exception ex) { status.Text = "Smart playlists · "+ex.Message; }
    }

    void ShowSmartLinks(Dictionary<string,List<Song>> matches)
    {
        smartLinks.Children.Clear();
        foreach (var rule in smartLists)
        {
            var items = matches[rule.Key];
            var button = ActionButton(rule.Name,() => Navigate(SmartPage,rule.Key));
            var art = SmartCover(items.FirstOrDefault()?.Cover,23);
            var text = Label(rule.Name,13);
            button.Content = Layout(false,(art,false),(text,true));
            button.Height = 33;
            button.Padding = new(12,2,7,2);
            button.BorderThickness = new(0);
            button.HorizontalAlignment = button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.CornerRadius = new(7);
            button.Tag = rule;
            Hint(button,rule.Name+" · Smart playlist · "+SongCount(items.Count));
            button.ContextRequested += (_,args) =>
            {
                var menu = CollectionMenu(async () =>
                {
                    var current = await ReadSmartLists();
                    return current.GetValueOrDefault(rule.Key)?.ToArray() ?? [];
                },() => Navigate(SmartPage,rule.Key));
                SmartActions(menu,rule);
                menu.ShowAt(button);
                args.Handled = true;
            };
            smartLinks.Children.Add(button);
        }
        UpdatePlaylistLinks();
    }

    Grid SmartCover(string? id,int size)
    {
        var art = Mosaic(string.IsNullOrEmpty(id) ? [] : [id],size);
        art.CornerRadius = new(size < 50 ? 4 : 12);
        var gear = Glyph("\uE713",id is null or "" ? Math.Max(14,size*.36) : Math.Max(9,size*.14));
        gear.Foreground = White;
        if (id is null or "")
        {
            art.Children.Clear();
            art.Background = AccentFill;
            art.Children.Add(gear);
        }
        else art.Children.Add(new Border { Background = PlayerChrome, CornerRadius = new(30),Padding = new(Math.Max(2,size*.03)),
            Child = gear,Margin = new(size < 50 ? 0 : 7),VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Right });
        return art;
    }

    void SmartTiles(string query)
    {
        var cards = smartLists.Where(rule => rule.Name.Contains(query,StringComparison.CurrentCultureIgnoreCase)).Select(rule =>
        {
            var items = sections[rule.Key];
            var cover = items.FirstOrDefault()?.Cover;
            return new Tile(rule.Key,rule.Name,SongCount(items.Count)+(rule.LiveUpdating ? "" : " · Frozen"),
                string.IsNullOrEmpty(cover) ? [] : [cover],Smart:rule);
        }).ToArray();
        tiles.ItemsSource = cards;
        empty.Visibility = cards.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        empty.Text = query != "" ? "No playlists match “"+query+"”" : "Choose New smart playlist to create rules for your library.";
        status.Text = cards.Length == 1 ? "1 smart playlist" : $"{cards.Length:N0} smart playlists";
        view = [];
    }

    void OpenSmart(string key,bool remember)
    {
        if (smartLists.FirstOrDefault(rule => rule.Key == key) is not { } rule || !sections.TryGetValue(key,out var items)) return;
        if (remember) Remember();
        inDetail = bindingPage = true;
        groups.SelectedItem = key;
        search.Text = "";
        search.PlaceholderText = "Find in smart playlist";
        tiles.Visibility = groups.Visibility = newPlaylist.Visibility = heading.Visibility = tools.Visibility = Visibility.Collapsed;
        list.ItemTemplate = songsTemplate;
        var cover = SmartCover(items.FirstOrDefault()?.Cover,172);
        var title = Label(rule.Name,29);
        title.FontWeight = Microsoft.UI.Text.FontWeights.Bold;
        var summary = "Smart playlist   ·   "+SongCount(items.Count)+"   ·   "+(rule.LiveUpdating ? "Live updating" : "Frozen");
        var play = CollectionButton("Play","\uE768",() => SetQueue(items,0,shuffle:false));
        var shuffle = CollectionButton("Shuffle","\uE8B1",() => SetQueue(items,0,shuffle:true));
        var save = PinButton("playlist:"+key,rule.Name,() => items.ToArray());
        var edit = IconButton(Glyph("\uE70F"),"Edit rules",() => Run(() => EditRule(true,key)));
        var more = IconButton(Glyph("\uE712"),"Smart playlist actions",() => {});
        more.Click += (_,_) =>
        {
            var menu = CollectionMenu(() => Task.FromResult(items.ToArray()));
            SmartActions(menu,rule);
            menu.ShowAt(more);
        };
        play.IsEnabled = shuffle.IsEnabled = save.IsEnabled = items.Count > 0;
        var row = Row(play,shuffle,save,edit,more);
        row.Margin = new(0,12,0,0);
        var copy = new StackPanel { VerticalAlignment = VerticalAlignment.Center,Spacing = 6,Children = { title,Label(summary,14,true),row } };
        var header = Layout(false,(cover,false),(copy,true));
        header.ColumnSpacing = 24;
        header.Margin = new(0,0,12,16);
        header.SizeChanged += (_,e) => cover.Width = cover.Height = e.NewSize.Width < 550 ? 106 : 172;
        list.Header = header;
        list.Footer = null;
        list.Visibility = Visibility.Visible;
        bindingPage = false;
        Filter();
        UpdatePlaylistLinks();
    }
}
