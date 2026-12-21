using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Text;

namespace MusicSync;

sealed partial class MainWindow
{
    Button backButton = null!, statsButton = null!;
    readonly ComboBox sortBy = new() { ItemsSource = new[] { "Name","Artist","Year","Date Added" }, SelectedIndex = 0 };
    readonly Stack<(string Page,string? Key,string Search,double Offset)> navigation = new();
    bool restoring, inDetail;
    double restoreOffset;
    bool AlbumPage => page is "Albums" or "Recently Added";

    void GlobalSearch() => Run(async () =>
    {
        if (page != "Search") await Browse("Search");
        search.Focus(FocusState.Programmatic);
        search.SelectAll();
    });

    void Remember()
    {
        if (!restoring)
            navigation.Push((page,inDetail || groups.Visibility == Visibility.Visible ? groups.SelectedItem as string : null,
                search.Text,home.VerticalOffset));
        backButton.Visibility = Visibility.Visible;
    }

    void GoBack() => Run(async () =>
    {
        if (page == "iPod" && devicePane?.Back() == true) return;
        if (page == "Podcasts" && podcastDetail != null) { await Podcasts(); return; }
        if (!navigation.TryPop(out var previous)) return;
        restoring = true;
        try
        {
            await Browse(previous.Page);
            if (previous.Key != null && sections.ContainsKey(previous.Key))
            {
                if (tiles.Visibility == Visibility.Visible || artistSplit) await OpenCategory(previous.Key,false);
                else groups.SelectedItem = previous.Key;
            }
            search.Text = previous.Search;
            if (page == "Home") restoreOffset = previous.Offset;
        }
        finally
        {
            restoring = false;
            backButton.Visibility = navigation.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    });

    void Navigate(string name,string? key = null)
    {
        if (mini != null) ShowMain();
        HideNow();
        Run(async () =>
        {
            Remember();
            await Browse(name);
            if (key == null || !sections.ContainsKey(key)) return;
            if (tiles.Visibility == Visibility.Visible || artistSplit) await OpenCategory(key,false);
            else groups.SelectedItem = key;
        });
    }

    MenuFlyout SongActions(Song song)
    {
        if (song == broadcast && station != null) return StationMenu(station);
        var menu = new MenuFlyout();
        void Add(string name,Action action)
        {
            var item = new MenuFlyoutItem { Text = name };
            item.Click += (_,_) => action();
            menu.Items.Add(item);
        }
        Add("Song info",() => Run(() => ShowInfo(song)));
        if (song.EpisodeId.Length > 0)
        {
            Add("Go to podcast",() => { HideNow(); Run(() => Podcasts(song.ChannelId)); });
            Add("Play next",() => QueueGroup([song],true));
            Add("Add to queue",() => QueueGroup([song],false));
            return menu;
        }
        if (song is DeviceSong)
        {
            Add("Browse iPod",() => Navigate("iPod"));
            Add("Play next",() => QueueGroup([song],true));
            Add("Add to queue",() => QueueGroup([song],false));
            return menu;
        }
        Add("Go to Album",() => Navigate("Albums",AlbumId(song)));
        Add("Go to Artist",() => Navigate("Artists",song.Artist));
        if (FeedbackText(song) is { } feedback) Add(feedback,() => Run(() => ToggleFeedback(song)));
        Add("Song Radio",() => { HideNow(); Run(() => RadioFor(song)); });
        if (server?.PublicDemo == false)
            Add(song.Favorite ? "Remove from Favorites" : "Add to Favorites",() => Run(() => SetFavorite(song)));
        Add("Download",() => DownloadSongs([song]));
        AppLinkItems(menu,"song",song.Id,song.Title);
        Add("Save to folder…",() => Run(() => SaveFiles([song],false)));
        Add("Share file…",() => Run(() => SaveFiles([song],true)));
        if (server?.PublicDemo == false) Add("Create public link…",() => Run(() => ShareMusic([song])));
        Add("Lyrics",() => { OpenNow(); now!.Panel(true); });
        return menu;
    }

    async Task OpenCategory(string key,bool remember = true)
    {
        if (page == SmartPage) { OpenSmart(key,remember); return; }
        if (page == MixPage) { OpenMix(key,remember); return; }
        if (page == "Favorites" && (AlbumGrid || ArtistGrid))
        {
            if (remember) Remember();
            await Browse(AlbumGrid ? "Albums" : "Artists");
            OpenGroup(key,false);
        }
        else if (page == "Playlists")
        {
            if (playlists.FirstOrDefault(p => p.Id == key) is { } item) await OpenPlaylist(item,remember);
        }
        else OpenGroup(key,remember);
    }

    static Button CollectionButton(string name,string icon,Action click)
    {
        var button = ActionButton(name,click);
        button.Content = Row(Glyph(icon,14),new TextBlock { Text = name, FontWeight = FontWeights.SemiBold });
        button.CornerRadius = new(18);
        button.Background = name == "Play" ? AccentFill : Palette.Control;
        button.Foreground = name == "Play" ? White : Accent;
        button.Padding = new Thickness(18,7,18,7);
        button.BorderThickness = new Thickness(0);
        return button;
    }

    void OpenGroup(string key,bool remember = true)
    {
        if (artistSplit && !choosingArtist) { SelectArtist(key); return; }
        if (!sections.TryGetValue(key,out var items) || items.Count == 0) return;
        if (remember) Remember();
        inDetail = true;
        bindingPage = true;
        groups.SelectedItem = key;
        tiles.Visibility = sortBy.Visibility = groups.Visibility = Visibility.Collapsed;
        list.Visibility = Visibility.Visible;
        tools.Visibility = Visibility.Collapsed;
        heading.Visibility = artistSplit ? Visibility.Visible : Visibility.Collapsed;
        if (!artistSplit && page == "Artists") artistMode.Visibility = Visibility.Collapsed;
        var first = items[0];
        heading.Text = artistSplit ? "Artists" : AlbumPage ? first.Album : key;
        list.ItemTemplate = AlbumPage ? albumTemplate : songsTemplate;
        if (!artistSplit)
        {
            search.Text = "";
            search.PlaceholderText = "Find in "+(AlbumPage ? "album" : page == "Artists" ? "artist" : "genre");
        }
        bindingPage = false;
        Filter();
        var cover = new Border { Width = 176, Height = 176, CornerRadius = new(page == "Artists" ? 88 : 10),
            Background = Palette.Placeholder, Child = new Image { Source = Cover(ArtistGrid ? Portrait(first) : first.Cover), Stretch = Stretch.UniformToFill } };
        var artistName = AlbumPage ? AlbumArtist(items) : $"{items.Select(AlbumId).Distinct().Count()} albums";
        var line = SectionLabel(artistName);
        if (AlbumPage && songs.Any(s => s.Artist == artistName))
        {
            line.Foreground = Accent;
            line.Tapped += (_,_) => Navigate("Artists",artistName);
            Hint(line,"Go to Artist");
        }
        var tags = new[] { first.Genre,AlbumPage && first.Year > 0 ? first.Year.ToString() : "",
            items.GroupBy(s => s.Suffix).MaxBy(g => g.Count())?.Key.ToUpperInvariant(),
            SongCount(items.Count),MusicTime.Total(items.Sum(s => (long)s.Duration)) };
        var title = Label(artistSplit ? key : heading.Text,30);
        title.FontWeight = FontWeights.Bold;
        Hint(title,title.Text);
        var summary = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 5,
            Children = { title,line,Label(string.Join("   ·   ",tags.Where(t => !string.IsNullOrEmpty(t))),13,true) } };
        var more = IconButton(Glyph("\uE712"),"Album actions",() => {});
        var menu = new MenuFlyout();
        void Add(string name,Action action)
        {
            var item = new MenuFlyoutItem { Text = name };
            item.Click += (_,_) => action();
            menu.Items.Add(item);
        }
        Add("Play Next",() => QueueGroup(items,true));
        Add("Play Last",() => QueueGroup(items,false));
        Add("Sync to iPod",() => Run(SyncDialog));
        if (server?.PublicDemo == false) Add("Save as playlist",() => Run(Playlist));
        if (AlbumPage || ArtistGrid) AppLinkItems(menu,AlbumPage ? "album" : "artist",
            AlbumPage ? first.AlbumId : first.ArtistId,heading.Text);
        Add("Save to folder…",() => Run(() => SaveFiles(items.ToArray(),false)));
        Add("Share files…",() => Run(() => SaveFiles(items.ToArray(),true)));
        if (server?.PublicDemo == false) Add("Create public link…",() => Run(() => ShareMusic(items.ToArray())));
        more.Flyout = menu;
        var extra = Row(CollectionButton("Play","\uE768",() => SetQueue(items,0,shuffle:false)),
            CollectionButton("Shuffle","\uE8B1",() => SetQueue(items,0,shuffle:true)),
            AlbumPage ? PinButton("album:"+key,first.Album,() => items.ToArray()) :
                IconButton(Glyph("\uE896"),"Download",() => DownloadSongs(items)),more);
        if ((AlbumPage || ArtistGrid) && server?.PublicDemo == false && (AlbumPage ? first.AlbumId : first.ArtistId) != "")
            extra.Children.Insert(2,FavoriteButton(first,AlbumPage));
        extra.Margin = new Thickness(0,12,0,0);
        summary.Children.Add(extra);
        var header = Layout(false,(cover,false),(summary,true));
        header.ColumnSpacing = 24;
        header.Margin = new Thickness(0,0,12,18);
        header.SizeChanged += (_,e) => cover.Width = cover.Height = e.NewSize.Width < 550 ? 106 : 176;
        if (ArtistGrid)
        {
            var top = new StackPanel { Spacing = 16, Margin = new(0,0,12,16) };
            top.Children.Add(header);
            list.Header = top;
            list.Footer = null;
            _ = ArtistSections(top,items);
        }
        else
        {
            list.Header = header;
            list.Footer = DetailShelves(items);
        }

    }

    StackPanel DetailShelves(List<Song> items)
    {
        var stack = new StackPanel { Spacing = 26, Margin = new Thickness(0,18,18,8) };
        var seed = items[0];
        var albums = songs.GroupBy(AlbumId).Where(g => !AlbumPage || g.Key != AlbumId(seed))
            .Select(g => g.OrderBy(s => s.Disc).ThenBy(s => s.Track).ToArray()).ToArray();
        if (AlbumPage)
        {
            var artist = AlbumArtist(items);
            Shelf(stack,"More by "+artist,albums.Where(a => AlbumArtist(a) == artist && artist != "Various Artists")
                .OrderByDescending(a => a[0].Year).Select(AlbumCard));
            if (seed.Genre != "") Shelf(stack,"You Might Also Like",albums.Where(a =>
                a[0].Genre == seed.Genre && AlbumArtist(a) != artist).OrderByDescending(a => a.Sum(s => (long)s.Plays)).Select(AlbumCard));
        }
        else
        {
            var ids = items.Select(AlbumId).ToHashSet();
            var related = albums.Where(a => ids.Contains(AlbumId(a[0]))).OrderByDescending(a => a[0].Year);
            Shelf(stack,"Albums",related.Select(AlbumCard));
        }
        return stack;
    }

    void QueueGroup(IEnumerable<Song> items,bool next)
    {
        var snapshot = items.ToArray();
        if (snapshot.Length == 0) return;
        if (position < 0) { SetQueue(snapshot,0); return; }
        playback.Insert(snapshot,next);
        QueueEdited();
        status.Text = $"Queued {snapshot.Length} songs";
    }
}
