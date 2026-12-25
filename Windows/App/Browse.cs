using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace MusicSync;

sealed partial class MainWindow
{
    Song? captionSong;
    Verses? captions;

    async Task<Verses?> CaptionLines(Song s)
    {
        if (s is DeviceSong || s == broadcast) return null;
        var db = library!;
        if (db.SavedLyrics(s.Id) is { } saved) return saved;
        var lines = await Verses.Fetch(server!,s);
        if (lines == null && prefs.LyricAccess == ServiceRule.Allow && prefs.UseLyricsService) lines = await Verses.External(s);
        if (lines != null) db.SaveLyrics(s.Id,lines);
        return lines;
    }

    async Task LoadCaptions(Song s)
    {
        captionSong = s;
        captions = null;
        try
        {
            var lines = await CaptionLines(s);
            if (s == captionSong) captions = lines;
        }
        catch (Exception) { /* Captions are optional during playback. */ }
    }

    string? projectedSong;
    long projectedTitleEnd;
    DispatcherTimer? captionClock;
    // Between the updates of the whole state, so that short lyric lines appear and none is late.
    void UpdateCaption()
    {
        if (projectors.Any(l => l.Stream.Next?.Ready == true)) UpdateDisplay();
        foreach (var link in projectors)
        {
            if (link.Display is not { Connected: true, State.Playing: true } receiver) continue;
            var caption = Caption(receiver);
            receiver.State = receiver.State with { Caption = caption.Text,CaptionSeconds = caption.Seconds,Line = caption.Line,Font = prefs.Font(caption.Line >= 0) };
        }
    }

    (string Text,double Seconds,int Line) Caption(Projector receiver)
    {
        // This PC draws the text into pictures that the projector shows later.
        double ahead = .25 + (receiver is { State: { Mode: "milkdrop" } state } &&
            (state.VideoWidth != 0 || state.Scene != 0 && receiver.Scene?.Live == true) ? receiver.LeadMs/1000d : 0);
        var song = NowTrack;
        if (song?.Id != projectedSong)
        {
            projectedSong = song?.Id;
            projectedTitleEnd = Environment.TickCount64+4000;
        }
        if (song == null) return ("",4,-1);
        if (prefs.VisualLyrics && captionSong != song) _ = LoadCaptions(song);
        if (prefs.AnnounceSongs && Environment.TickCount64 < projectedTitleEnd)
            return (string.Join(" – ",new[] { song.Artist,song.Title }.Where(t => !string.IsNullOrWhiteSpace(t))),4,-1);
        if (prefs.VisualLyrics && captions is { Synced:true } lines && captionSong == song)
        {
            int index = lines.At((mixer?.Position ?? seek.Value)+ahead);
            if (index >= 0) return (lines.Line[index].Value,CaptionDuration(lines,index),index);
        }
        return ("",4,-1);
    }

    Task Lyrics() => LyricsFor(Selection());

    async Task LyricsFor(Song s,bool fetchOnly = false)
    {
        var lines = await CaptionLines(s);
        if (lines == null)
        {
            if (prefs.LyricAccess == ServiceRule.Deny) { status.Text = "LRCLIB is disabled in Advanced settings."; return; }
            if (prefs.UseLyricsService) { status.Text = "No lyrics found"; return; }
            var ask = Dialog("Search LRCLIB?",new TextBlock { TextWrapping = TextWrapping.Wrap,
                Text = "Send the artist, title, album and duration of this track to lrclib.net." },"Search");
            if (prefs.LyricAccess != ServiceRule.Allow && await ask.ShowAsync() != ContentDialogResult.Primary) return;
            lines = await Verses.External(s);
            if (lines == null) { status.Text = "No lyrics found"; return; }
            library!.SaveLyrics(s.Id,lines);
        }
        if (s.Id == queue.ElementAtOrDefault(position)?.Id) { captions = lines; captionSong = queue[position]; }
        if (fetchOnly) return;
        var rows = new ListView { ItemsSource = lines.Line.Select(l => l.Value).ToArray(), MaxHeight = 440, MinWidth = 340 };
        bool active() => lines.Synced && s.Id == queue.ElementAtOrDefault(position)?.Id;
        rows.DoubleTapped += (_,_) =>
        {
            if (active() && rows.SelectedIndex >= 0 && lines.Seconds(lines.Line[rows.SelectedIndex]) is double seconds)
                seek.Value = Math.Clamp(seconds,0,seek.Maximum);
        };
        var clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        clock.Tick += (_,_) =>
        {
            if (!active()) return;
            int index = lines.At(mixer?.Position ?? player.PlaybackSession.Position.TotalSeconds);
            if (index < 0 || index == rows.SelectedIndex) return;
            rows.SelectedIndex = index;
            rows.ScrollIntoView(rows.SelectedItem);
        };
        clock.Start();
        try { await Dialog(s.Title,rows,"").ShowAsync(); }
        finally { clock.Stop(); }
    }

    Task Video() => VideoFor(Selection());

    static async Task<(Uri Url,string Title)?> FindVideo(Server account,Song s)
    {
        if (string.IsNullOrWhiteSpace(s.Title)) return null;
        var videos = (await account.Call("getVideos"))["videos"]?["video"];
        var match = videos.Rows().FirstOrDefault(row => row.Str("title").Contains(s.Title,StringComparison.OrdinalIgnoreCase) &&
            (row.Str("artist") == "" || row.Str("artist") == s.Artist || row.Str("title").Contains(s.Artist,StringComparison.OrdinalIgnoreCase)));
        if (match == null || string.IsNullOrEmpty(match.Str("id"))) return null;
        return (account.Url("stream",("id",match.Str("id"))),match.Str("title"));
    }

    async Task VideoFor(Song s)
    {
        RequireServerItems([s]);
        var account = server!;
        var match = await FindVideo(account,s);
        if (closed || account != server) return;
        if (match == null)
        {
            status.Text = "No matching server video.";
            if (now != null) await Dialog("Music video",new TextBlock { Text = status.Text },"").ShowAsync();
            return;
        }
        Pause();
        using var video = new MediaPlayer { Source = MediaSource.CreateFromUri(match.Value.Url) };
        var element = new MediaPlayerElement { AreTransportControlsEnabled = true, Width = 480, Height = 270 };
        element.SetMediaPlayer(video);
        video.Play();
        try { await Dialog(match.Value.Title,element,"").ShowAsync(); }
        finally { video.Pause(); element.SetMediaPlayer(null); }
    }
    void GroupChanged()
    {
        if (!bindingPage) Filter();
    }

    async Task Browse(string name)
    {
        StopSearch();
        if (name == "iPod") { await ShowDevice(); return; }
        if (server == null) { await Settings(); return; }
        var result = new Dictionary<string,List<Song>>();
        Swift.Statistics? statistics = null;
        switch (name)
        {
            case "Recently Added": case "Albums": case "Artists": case "Genres":
                result = songs.GroupBy(s => name switch {
                    "Albums" or "Recently Added" => AlbumId(s),
                    "Artists" => s.Artist, _ => s.Genre
                }).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.OrderBy(s => s.Album).ThenBy(s => Math.Max(1,s.Disc)).ThenBy(s => s.Track).ToList());
                break;
            case "Listening stats":
                var db = library!;
                var range = periods[prefs.StatsPeriod];
                statistics = (await Task.Run(() => Swift.Run("stats",songs,history:ListeningHistory(db),period:range))).Statistics
                    ?? throw new InvalidDataException("Update the MusicSync Swift library to display listening stats.");
                var byId = songs.ToDictionary(s => s.Id);
                result[name] = statistics.Songs.Select(s => byId.GetValueOrDefault(s.Key)).OfType<Song>().ToList();
                break;
            case MixPage:
                var currentLibrary = library!;
                var map = songs.ToDictionary(s => s.Id);
                var mixes = await MakeMixes(currentLibrary,map.Values.ToArray());
                if (currentLibrary != library) return;
                mixInfo = mixes.MixInfo ?? [];
                foreach (var (title, ids) in mixes.Groups!)
                    result[title] = ids.Where(map.ContainsKey).Select(id => map[id]).ToList();
                break;
            case SmartPage:
                result = await ReadSmartLists();
                break;
            case "Podcasts":
                await Podcasts();
                return;
            case "Internet radio":
                await InternetRadio();
                return;
            case "Playlists":
                await ReadPlaylists();
                foreach (var item in playlists) result[item.Id] = [];
                break;
            case "Favorites":
                await ReadCollections(collections.Portraits.Count == 0,true);
                result = FavoriteGroups();
                break;
            case "Downloads":
                var active = transfers!;
                downloadRevision = active.Revision;
                var source = songs.ToArray();
                downloaded = await Task.Run(() => active.Rows(source));
                if (transfers != active) return;
                result[name] = [];
                break;
            case "Up Next": result[name] = queue; break;
            default: result[name] = songs; break;
        }
        CloseSpecialPage();
        inDetail = false;
        list.Header = list.Footer = null;
        heading.Visibility = Visibility.Visible;
        backButton.Visibility = navigation.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        bindingPage = true;
        statsButton.Visibility = name == "Home" ? Visibility.Visible : Visibility.Collapsed;
        sortBy.Visibility = name == "Albums" ? Visibility.Visible : Visibility.Collapsed;
        if (editableRows.Contains(name)) prefs.LastPage = name;
        heading.Text = page = name;
        UseTable(name == "Songs");
        PickFavoriteView();
        PickScope();
        SelectPage(name);
        home.Visibility = name is "Home" or "Search" ? Visibility.Visible : Visibility.Collapsed;
        statsPeriod.Visibility = statistics == null ? Visibility.Collapsed : Visibility.Visible;
        empty.Visibility = Visibility.Collapsed;
        sections = result;
        if (statistics != null) ShowStats(statistics);
        groups.ItemsSource = result.Keys.ToArray();
        groups.Visibility = name is "Albums" or "Genres" or "Artists" or "Made for You" or "Smart playlists"
            ? Visibility.Visible : Visibility.Collapsed;
        groups.SelectedIndex = result.Count == 0 || name == "Playlists" ? -1 : 0;
        search.Text = "";
        bindingPage = false;
        tools.Children.Clear();
        void Add(string label, Action click)
        {
            var b = ActionButton(label,click);
            b.CornerRadius = new(8);
            if (label is "Play" or "Shuffle")
            {
                b.Content = Row(Glyph(label == "Play" ? "\uE768" : "\uE8B1",14),new TextBlock { Text = label });
                if (label == "Play") { b.Background = AccentFill; b.Foreground = Paint(255,255,255); b.BorderThickness = new Thickness(0); }
            }
            tools.Children.Add(b);
        }
        var extra = new MenuFlyout();
        moreActions.Flyout = extra;
        void Menu(string label,params (string Name,Action Action)[] items)
        {
            var menu = new MenuFlyout();
            foreach (var (title,action) in items)
            {
                if (server.PublicDemo && title is "Add to playlist" or "Create public link…" or "Rate" or "Favorite / unfavorite" or "Replace server queue" or "Save list as playlist" or "Jukebox") continue;
                var item = new MenuFlyoutItem { Text = title };
                item.Click += (_,_) => action();
                menu.Items.Add(item);
            }
            if (label == "Player") playbackOptions.Flyout = menu;
            else if (label is "Library" or "Song" or "Queue")
            {
                if (extra.Items.Count > 0) extra.Items.Add(new MenuFlyoutSeparator());
                while (menu.Items.Count > 0)
                {
                    var item = menu.Items[0];
                    menu.Items.RemoveAt(0);
                    extra.Items.Add(item);
                }
            }
            else tools.Children.Add(new DropDownButton { Content = label, Flyout = menu, Background = Clear, BorderThickness = new Thickness(0) });
        }
        bool albums = AlbumGrid || ArtistGrid || name is "Genres" or "Playlists" or SmartPage or MixPage;
        tiles.Visibility = albums ? Visibility.Visible : Visibility.Collapsed;
        list.Visibility = albums ? Visibility.Collapsed : Visibility.Visible;
        if (name is "Home" or "Search") list.Visibility = tools.Visibility = Visibility.Collapsed;
        if (albums) groups.Visibility = Visibility.Collapsed;
        tools.Visibility = albums || name is "Home" or "Search" or "Listening stats" ? Visibility.Collapsed : Visibility.Visible;

        newPlaylist.Visibility = (name is SmartPage or MixPage) || name == "Playlists" && !server.PublicDemo ? Visibility.Visible : Visibility.Collapsed;
        search.PlaceholderText = name == "Search" ? deviceScope ? "Search this iPod" : "Search artists, albums and songs" : name == "Home" ? "Search" : "Find in "+name;
        if (name is SmartPage or "Playlists" or MixPage)
        {
            string label = name == MixPage ? "New mixes" : name == SmartPage ? "New smart playlist" : "New playlist";
            newPlaylist.Content = Row(Glyph(name == MixPage ? "\uE72C" : "\uE710",14),new TextBlock { Text = label,FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            Hint(newPlaylist,label);
        }
        if (name == "Up Next")
        {
            Menu("Edit queue", ("Move up",() => EditUpcoming(-1)),("Move down",() => EditUpcoming(1)),
                ("Remove",() => EditUpcoming(0)),("Clear upcoming songs",() =>
                {
                    playback.ClearUpcoming();
                    QueueEdited();
                }));
            Menu("Server queue", ("Resume from server", () => Run(ResumeServerQueue)),
                ("Replace server queue", () => Run(SaveServerQueue)));
        }
        if (name == "Downloads") tools.Children.Add(DownloadFilters());
        Add("Play", PlaySelection);
        Add("Shuffle", () => SetQueue(view,0,shuffle:true));
        if (name == "Downloads") Add("Remove", () => Run(RemoveDownload));
        Menu("Queue",("Play next",() => Enqueue(true)),("Play last",() => Enqueue(false)));
        Menu("Song",("Song info",() => Run(() => ShowInfo(Selection()))),("Add to playlist",() => Run(() => AddToPlaylist(SelectedSongs()))),("Favorite / unfavorite",() => Run(Favorite)),("Rate",() => Run(Rate)),
            ("Radio",() => Run(Radio)),("Lyrics",() => Run(Lyrics)),("Music video",() => Run(Video)),("Save to folder…",() => Run(Export)),("Share files…",() => Run(() => SaveFiles(SelectedSongs(),true))),("Copy MusicSync link",() => Run(CopySelectionLink)),("Create public link…",() => Run(Share)));
        FeedbackMenu(extra);
        Menu("Library",("Download selection",() => Run(() => { DownloadSongs(SelectedSongs()); return Task.CompletedTask; })),
            ("Download all",() => DownloadSongs(view.ToArray())),
            ("Cancel downloads",StopDownloads),
            ("New smart playlist",() => Run(() => EditRule(false))),("Save list as playlist",() => Run(Playlist)),
            ("Sync to iPod",() => Run(SyncDialog)));
        tools.Children.Add(moreActions);
        if (name == "Songs")
        {
            var choose = IconButton(Glyph("\uE8FD"),"Choose columns",() => {});
            choose.Click += (_,_) => ColumnMenu().ShowAt(choose);
            tools.Children.Add(choose);
        }
        selectionStatus.Visibility = Visibility.Collapsed;
        tools.Children.Add(selectionStatus);
        list.ContextFlyout = extra;
        Menu("Player",("Playback settings",() => OpenPreferences(SettingsPage.Playback)),
            ("MiniPlayer",MiniPlayer),("Global shortcuts",() => OpenPreferences(SettingsPage.Shortcuts)),
            ("Manage queue",() => Navigate("Up Next")),("Browser remote",() => OpenPreferences(SettingsPage.Remote)),
            ("Android projector",() => OpenPreferences(SettingsPage.Projector)),
            ("Spectrum and scope",() => Run(Visualizer)),("MilkDrop",() => { VisualStyle(2); OpenMilkDrop(); }),
            ("Standalone visualizer",OpenStandalone),
            ("Jukebox",() => Run(Jukebox)),("Sleep timer",() => Run(Sleep)));
        if (page == "Artists") SetArtistLayout(); else Filter();
    }

    bool bindingPage;
    void Filter()
    {
        if (bindingPage) return;
        if (specialFilter != null) { specialFilter(search.Text.Trim()); return; }
        if (page == "Search") { view = []; SearchPage(); return; }
        if (page == "Home") { view = []; if (library != null) ShowHome(); return; }
        var source = sections.GetValueOrDefault(groups.SelectedItem as string ?? "") ?? [];
        var query = choosingArtist ? "" : search.Text.Trim();
        if (artistSplit && !choosingArtist) { FilterArtists(query); return; }
        if (tiles.Visibility == Visibility.Visible)
        {
            if (page == "Playlists") { ShowPlaylistTiles(query); return; }
            if (page == SmartPage) { SmartTiles(query); return; }
            if (page == MixPage) { MixTiles(query); return; }
            var matches = sections.Where(pair => pair.Value.Count > 0 && (query == "" ||
                pair.Key.Contains(query,StringComparison.OrdinalIgnoreCase) ||
                pair.Value.Any(s => s.Artist.Contains(query,StringComparison.OrdinalIgnoreCase))));
            if (AlbumGrid)
                matches = (page == "Recently Added" ? 3 : sortBy.SelectedIndex) switch {
                    1 => matches.OrderBy(p => AlbumArtist(p.Value)).ThenBy(p => p.Value[0].Year).ThenBy(p => p.Value[0].Album),
                    2 => matches.OrderBy(p => p.Value[0].Year).ThenBy(p => p.Value[0].Album),
                    3 => matches.OrderByDescending(p => p.Value.Max(s => s.Created),StringComparer.Ordinal),
                    _ => matches.OrderBy(p => p.Value[0].Album)
                };
            var cards = matches.Select(pair =>
            {
                var s = pair.Value[0];
                return new Tile(pair.Key,AlbumGrid ? s.Album : pair.Key,
                    AlbumGrid ? AlbumArtist(pair.Value) : SongCount(pair.Value.Count),
                    ArtistGrid ? [Portrait(s)] : pair.Value.Select(t => t.Cover).Where(c => c != "").Distinct().Take(page == "Genres" ? 4 : 1).ToArray(),
                    Round:ArtistGrid);
            }).ToArray();
            tiles.ItemsSource = cards;
            empty.Visibility = cards.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            empty.Text = query.Length > 0 ? $"No matches for “{query}”" : page == "Favorites" ? ArtistGrid ? "No favorite artists yet." : "No favorite albums yet." : "Your library is empty.";
            status.Text = $"{cards.Length:N0} {page.ToLowerInvariant()}";
            view = [];
            return;
        }
        if (page == "Downloads") source = DownloadSections(query);
        var rows = source.Where(s => Matches(s,query));
        view = page == "Songs" ? TrackColumns.Order(rows,prefs.SongSort,prefs.Descending) : rows.ToList();
        multipleDiscs = AlbumPage && inDetail && source.Select(s => Math.Max(1,s.Disc)).Distinct().Skip(1).Any();
        list.ItemsSource = page == "Songs" ? new System.Collections.ObjectModel.ObservableCollection<Song>(view) : view;
        empty.Visibility = view.Count == 0 && page is not ("Listening stats" or "Downloads") ? Visibility.Visible : Visibility.Collapsed;
        empty.Text = query != "" ? "No matches for “" + query + "”" : page switch {
            "Favorites" => "No favorite songs yet.",
            "Playlists" when server?.PublicDemo == false => "Drag songs onto this playlist in the sidebar to add them.",
            "Up Next" => "Your queue is empty. Choose a song to start playing.",
            "Downloads" => "Choose Download selection to listen offline.",
            SmartPage => "No songs match these rules.",
            _ => "No songs here yet."
        };
        status.Text = SongCount(view.Count);
    }

    Song Selection() => list.SelectedItem as Song ?? throw new InvalidOperationException("Select a song first.");

    string SongFile(Song song) => song is DeviceSong local ? local.AudioFile ?? "" : library!.FileFor(song);

    async Task<string> Local(Song song)
    {
        if (song is DeviceSong local) return local.AudioFile ?? throw new IOException("Reconnect this iPod to read the song.");
        var db = library!;
        var account = server!;
        var file = await db.Download(account,song,Offline,originalOnly:true);
        await db.CacheCover(account,song);
        return file;
    }

    Task Favorite() => SetFavorite(Selection());

    async Task SetFavorite(Song song)
    {
        if (song is DeviceSong || song == broadcast || server?.PublicDemo != false) return;
        await server.Call(song.Favorite ? "unstar" : "star", ("id",song.Id));
        var updated = song with { Favorite = !song.Favorite };
        UpdateSong(updated,"star");
        if (page == "Favorites") await Browse(page);
        status.Text = updated.Favorite ? "Added to favorites" : "Removed from favorites";
    }

    async Task Radio()
    {
        await RadioFor(Selection());
    }

    Task RadioFor(Song song) => CreateStation([song]);


    Task Playlist() => NewPlaylist(view.ToArray());

    async Task ResumeServerQueue()
    {
        var account = server!;
        var state = await account.LoadQueue();
        if (server != account) return;
        if (state.Songs.Length == 0) { status.Text = "No queue saved on this server."; return; }
        AcceptQueue(state);
        if (page == "Up Next") Filter();
    }

    async Task SaveServerQueue()
    {
        if (queue.ElementAtOrDefault(position) is not Song song)
            throw new InvalidOperationException("Start a song before saving the queue.");
        RequireServerItems(queue);
        var seconds = mixer?.Position ?? (player.Source == null ? resume : player.PlaybackSession.Position.TotalSeconds);
        var snapshot = queue.ToArray();
        await queueWrite;
        await server!.SaveQueue(snapshot,song,seconds);
        (lastUploaded,uploadedAt) = (song.Id,seconds);
        HideOffer();
        status.Text = "Queue saved to server.";
    }

    async Task RemoveDownload()
    {
        var active = transfers!;
        var tracks = SelectedSongs();
        if (tracks.Any(t => t.Id == NowTrack?.Id) && (output != null || player.Source != null))
            throw new InvalidOperationException("Switch tracks before removing the current download.");
        var copy = new TextBlock { TextWrapping = TextWrapping.Wrap,Text = "Remove "+SongCount(tracks.Length)+
            " from this PC? This also unpins affected collections. Server files stay in place. Smart rules may download matches again." };
        if (await Dialog("Remove downloads?",copy,"Remove").ShowAsync() != ContentDialogResult.Primary ||
            active != transfers) return;
        await Task.Run(() => active.Remove(tracks));
        await ReloadDownloads();
    }

    int[] SelectedRows() => list.SelectedRanges
        .SelectMany(range => Enumerable.Range(range.FirstIndex,checked((int)range.Length)))
        .Where(i => i >= 0 && i < view.Count).Order().ToArray();

    Song[] SelectedSongs()
    {
        var indices = SelectedRows();
        if (indices.Length == 0) throw new InvalidOperationException("Select a song first.");
        return indices.Select(i => view[i]).ToArray();
    }

    void Enqueue(bool next)
    {
        if (list.SelectedItem == null) { status.Text = "Select a song first."; return; }
        QueueGroup(SelectedSongs(),next);
    }

    void RemoveUpcoming()
    {
        if (page != "Up Next") return;
        var query = search.Text.Trim();
        var rows = queue.Select((song,i) => (song,i)).Where(item => Matches(item.song,query))
            .Select(item => item.i).ToArray();
        var indices = SelectedRows().Where(i => i < rows.Length).Select(i => rows[i]).Where(i => i > position).ToArray();
        if (indices.Length == 0) { status.Text = "Select an upcoming song."; return; }
        playback.Remove(indices);
        QueueEdited();
    }

    int SelectedQueueIndex()
    {
        if (list.SelectedIndex < 0) return -1;
        var query = search.Text.Trim();
        return queue.Select((song,i) => (song,i))
            .Where(item => Matches(item.song,query))
            .Skip(list.SelectedIndex).Select(item => item.i).FirstOrDefault(-1);
    }

    static bool Matches(Song s,string query) => query == "" ||
        (s.Title + " " + s.Label + " " + s.Genre).Contains(query, StringComparison.OrdinalIgnoreCase);

    void EditUpcoming(int direction)
    {
        if (direction == 0) RemoveUpcoming();
        else MoveUpcoming(SelectedQueueIndex(),direction);
    }

    void MoveUpcoming(int index,int direction)
    {
        if (index <= position || index < 0) { status.Text = "Select an upcoming song."; return; }
        int target = index+direction;
        if (target <= position || target >= queue.Count) return;
        if (direction == 0) playback.Remove(index);
        else playback.Move(index,target);
        QueueEdited();
        if (page == "Up Next" && direction != 0 && search.Text.Length == 0) list.SelectedIndex = target;
    }

    void PlaySelection()
    {
        if (page == "Up Next" && SelectedQueueIndex() is int index && index >= 0)
        {
            resume = 0;
            Play(index);
        }
        else if (list.SelectedItems.Count > 1) SetQueue(SelectedSongs(),0);
        else SetQueue(view, Math.Max(0,list.SelectedIndex));
    }

    void SetQueue(IEnumerable<Song> items, int index, double seconds = 0, bool? shuffle = null,string? source = null)
    {
        var snapshot = items.ToArray();
        if (snapshot.Length == 0) return;
        if (snapshot[0] is DeviceSong) SavePlayback();
        resume = seconds;
        autoReason = stationReason = "";
        playSource = source ?? page switch { MixPage => "mix", "Albums" or "Recently Added" => "album",
            "Playlists" or SmartPage => "playlist", _ => "other" };
        playback.Replace(snapshot,index,shuffle);
        Play(position);
        QueueEdited();
    }

    void Toggle()
    {
        if (Playing) Pause();
        else if (output != null) PlayMixer();
        else if (position < 0 && player.Source != null) player.Play();
        else if (player.Source == null && position >= 0) Play(position);
        else if (position < 0 && queue.Count > 0) Play(0);
        else if (position < 0 && view.Count == 0 && songs.Count > 0) SetQueue(songs,0);
        else if (position < 0) PlaySelection();
        else player.Play();
    }

    void Play(int index)
    {
        if (queue.Count == 0) return;
        HideOffer();
        ClearRadio();
        StopMixer();
        FinishHistory();
        if (index >= queue.Count && !Repeating) { player.Pause(); return; }
        position = Math.Max(0,index) % queue.Count;
        var s = queue[position];
        var file = SongFile(s);
        if (s is DeviceSong && !File.Exists(file))
        {
            player.Source = null;
            status.Text = "Reconnect the iPod to play "+s.Title+".";
            resume = 0;
            return;
        }
        if (resume <= 0 && !privateSession && s is not DeviceSong) resume = bookmarks?.Resume(s) ?? 0;
        StartHistory(s,resume);
        ShowTrack(s);
        if (display != null || mixMode > 0 && (streamMixer || File.Exists(file)))
        {
            _ = StartMixer(s,file);
            return;
        }
        var uri = s is DeviceSong || File.Exists(file) ? new Uri(file) : PlaybackStream(s);
        player.Source = MediaSource.CreateFromUri(uri);
        player.Play();
    }

    bool autoPlay;
    bool extending;

    async void ExtendQueue()
    {
        if (extending || !autoPlay || Repeating || position < 0 || queue.Count-position > 2 || queue[position] is DeviceSong || queue[position].EpisodeId != "") return;
        var ids = queue.Select(s => s.Id).ToArray();
        var db = library!;
        var snapshot = songs.ToArray();
        extending = true;
        try
        {
            var result = await Station(db,snapshot,ids,true);
            var next = result.Groups!["AutoPlay"];
            if (db != library || !autoPlay || Repeating || !ids.SequenceEqual(queue.Select(s => s.Id))) return;
            var lookup = snapshot.ToDictionary(s => s.Id);
            suggested.UnionWith(next);
            autoReason = result.Note ?? "";
            playback.AppendAutoPlay(next.Where(lookup.ContainsKey).Select(id => lookup[id]).ToArray());
            QueueEdited();
        }
        catch (Exception ex) { status.Text = "AutoPlay unavailable · " + ex.Message; }
        finally { extending = false; }
    }

    void ShowTrack(Song s)
    {
        ExtendQueue();
        PublishTrack(s);
        if (display != null && prefs.VisualLyrics && captionSong != s) _ = LoadCaptions(s);
        current.Text = s.Title;
        miniText.Text = s.Title + " · " + s.Artist;
        UpdateTray(s);
        artist.Text = s.Label;
        art.Source = Cover(s);
        now?.Update();
        small?.Update();
    }
}
