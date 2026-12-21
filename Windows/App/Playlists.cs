using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MusicSync;

sealed partial class MainWindow
{
    readonly StackPanel playlistLinks = new() { Spacing = 1 };
    ServerPlaylist[] playlists = [];
    bool compactSidebar, allPlaylistLinks, savedPlaylists, savedTracks;
    int playlistVersion;
    ServerPlaylist? CurrentPlaylist => inDetail && page == "Playlists" && groups.SelectedItem is string id ?
        playlists.FirstOrDefault(p => p.Id == id) : null;

    async Task RefreshPlaylistLinks()
    {
        try { await ReadPlaylists(); }
        catch (Exception ex) { Smoke.Trace("Playlist sidebar · "+ex.Message); }
    }

    async Task ReadPlaylists()
    {
        var account = server!;
        var db = library!;
        int version = ++playlistVersion;
        ServerPlaylist[] result;
        try { result = await ServerPlaylist.Read(account); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException)
        {
            if (version != playlistVersion || account != server) return;
            if (playlists.Length == 0) throw;
            savedPlaylists = true;
            return;
        }
        if (version != playlistVersion || account != server) return;
        savedPlaylists = false;
        if (!result.SequenceEqual(playlists))
        {
            playlists = result;
            ShowPlaylistLinks();
            try { await Task.Run(() => db.SavePlaylists(result)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Smoke.Trace(ex.Message); }
        }
    }

    void UpdatePlaylistLinks()
    {
        smartLinks.Visibility = compactSidebar || hiddenRows.Contains(SmartPage) ? Visibility.Collapsed : Visibility.Visible;
        foreach (var b in smartLinks.Children.OfType<Button>())
        {
            bool selected = page == SmartPage && inDetail && b.Tag is SmartList rule && rule.Key == groups.SelectedItem as string;
            b.Background = selected ? Palette.Selection : Clear;
            if (selected) links[SmartPage].Background = Clear;
        }
        playlistLinks.Visibility = compactSidebar || hiddenRows.Contains("Playlists") ? Visibility.Collapsed : Visibility.Visible;
        var current = CurrentPlaylist;
        foreach (var b in playlistLinks.Children.OfType<Button>())
            if (b.Tag is ServerPlaylist item)
            {
                b.Background = item.Id == current?.Id ? Palette.Selection : Clear;
                b.FontWeight = item.Id == current?.Id ? FontWeights.SemiBold : FontWeights.Normal;
            }
        if (current != null) links["Playlists"].Background = Clear;
    }

    void ShowPlaylistLinks()
    {
        playlistLinks.Children.Clear();
        foreach (var item in playlists.Take(allPlaylistLinks ? playlists.Length : 8))
        {
            var button = ActionButton(item.Name,() => Navigate("Playlists",item.Id));
            var image = Mosaic(item.Cover.Length == 0 ? [] : [item.Cover],23,playlist:true);
            image.CornerRadius = new(4);
            var text = Label(item.Name,13);
            button.Content = Layout(false,(image,false),(text,true));
            button.Height = 33;
            button.Padding = new(12,2,7,2);
            button.BorderThickness = new(0);
            button.HorizontalAlignment = button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.CornerRadius = new(7);
            button.Tag = item;
            Hint(button,item.Name+" · "+SongCount(item.Count));
            button.ContextRequested += (_,args) =>
            {
                var menu = CollectionMenu(() => PlaylistTracks(item),() => Navigate("Playlists",item.Id));
                AddPlaylistMenu(menu,item);
                menu.ShowAt(button);
                args.Handled = true;
            };
            if (item.CanEdit(server!)) Target(button,"Add to "+item.Name,tracks => Run(() => AppendPlaylist(item,tracks)));
            playlistLinks.Children.Add(button);
        }
        if (playlists.Length > 8)
        {
            var toggle = ActionButton(allPlaylistLinks ? "Show fewer" : $"Show all {playlists.Length:N0}",() =>
            {
                allPlaylistLinks = !allPlaylistLinks;
                ShowPlaylistLinks();
            });
            toggle.Foreground = Accent;
            toggle.FontSize = 12;
            toggle.Margin = new(9,0,0,0);
            toggle.Background = Clear;
            toggle.BorderThickness = new(0);
            playlistLinks.Children.Add(toggle);
        }
        UpdatePlaylistLinks();
    }

    void ShowPlaylistTiles(string query)
    {
        var cards = playlists.Where(item => query == "" ||
            (item.Name+" "+item.Owner+" "+item.Comment).Contains(query,StringComparison.OrdinalIgnoreCase))
            .Select(item => new Tile(item.Id,item.Name,SongCount(item.Count) +
                (item.Owner.Length != 0 && item.Owner != server!.Username ? " · "+item.Owner : item.Public ? " · Public" : ""),
                item.Cover.Length > 0 ? [item.Cover] : [],Playlist:item)).ToArray();
        tiles.ItemsSource = cards;
        empty.Visibility = cards.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        empty.Text = query != "" ? $"No playlists match “{query}”" : "No playlists yet.";
        status.Text = (savedPlaylists ? "Offline · " : "") + (cards.Length == 1 ? "1 playlist" : $"{cards.Length:N0} playlists");
        view = [];
    }

    async Task<Song[]> PlaylistTracks(ServerPlaylist item)
    {
        var db = library!;
        var account = server!;
        Song[] tracks;
        try { tracks = await item.Tracks(account); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            var cached = await Task.Run(() => db.SavedTracks(item.Id));
            if (cached == null) throw;
            savedTracks = true;
            return cached;
        }
        savedTracks = false;
        try { await Task.Run(() => db.SaveTracks(item.Id,tracks)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Smoke.Trace(ex.Message); }
        return tracks;
    }

    async Task OpenPlaylist(ServerPlaylist item,bool remember)
    {
        var target = sections;
        status.Text = "Loading "+item.Name+"…";
        var entries = await PlaylistTracks(item);
        if (target != sections || page != "Playlists") return;
        if (remember) Remember();
        target[item.Id] = [..entries];
        inDetail = bindingPage = true;
        groups.SelectedItem = item.Id;
        search.Text = "";
        search.PlaceholderText = "Find in playlist";
        tiles.Visibility = groups.Visibility = newPlaylist.Visibility = heading.Visibility = tools.Visibility = Visibility.Collapsed;
        list.ItemTemplate = songsTemplate;
        list.Header = PlaylistHeader(item,entries);
        list.Footer = null;
        list.Visibility = Visibility.Visible;
        bindingPage = false;
        Filter();
        UpdatePlaylistLinks();
        if (savedTracks) status.Text = "Offline · "+SongCount(entries.Length);
        list.ContextFlyout = PlaylistRowMenu(item);
    }

    Grid PlaylistHeader(ServerPlaylist item,Song[] entries)
    {
        var covers = entries.Select(t => t.Cover).Where(c => c != "").Distinct().Take(4).ToArray();
        if (covers.Length < 4 && item.Cover.Length > 0) covers = [item.Cover];
        var cover = Mosaic(covers,172,playlist:true);
        var title = Label(item.Name,29);
        title.FontWeight = FontWeights.Bold;
        Hint(title,item.Name);
        var editable = item.CanEdit(server!);
        var owner = item.Owner.Length > 0 && item.Owner != server!.Username ? item.Owner : "Playlist";
        var details = new[] { owner, item.Public ? "Public" : "",SongCount(entries.Length),
            entries.Length == 0 ? "" : MusicTime.Total(entries.Sum(s => (long)s.Duration)),savedTracks ? "Offline" : "" };
        var summary = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 6,
            Children = { title,Label(string.Join("   ·   ",details.Where(s => s != "")),14,true) } };
        if (item.Comment.Length > 0) summary.Children.Add(new TextBlock { Text = item.Comment, Foreground = Muted,
            MaxLines = 2, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis });
        var play = CollectionButton("Play","\uE768",() => SetQueue(sections[item.Id],0,shuffle:false));
        var shuffle = CollectionButton("Shuffle","\uE8B1",() => SetQueue(sections[item.Id],0,shuffle:true));
        var download = PinButton("playlist:"+item.Id,item.Name,() => sections[item.Id].ToArray());
        play.IsEnabled = shuffle.IsEnabled = download.IsEnabled = entries.Length > 0;
        var more = IconButton(Glyph("\uE712"),"Playlist actions",() => {});
        more.Click += (_,_) =>
        {
            var menu = CollectionMenu(() => Task.FromResult(sections[item.Id].ToArray()));
            AddPlaylistMenu(menu,item);
            menu.ShowAt(more);
        };
        var row = Row(play,shuffle,download,more);
        if (editable) row.Children.Add(IconButton(Glyph("\uE70F"),"Edit playlist",() => Run(() => RenamePlaylist(item))));
        row.Margin = new(0,10,0,0);
        summary.Children.Add(row);
        var header = Layout(false,(cover,false),(summary,true));
        header.ColumnSpacing = 24;
        header.Margin = new(0,0,12,16);
        header.SizeChanged += (_,e) =>
        {
            cover.Visibility = e.NewSize.Width < 490 ? Visibility.Collapsed : Visibility.Visible;
            download.Visibility = e.NewSize.Width < 530 ? Visibility.Collapsed : Visibility.Visible;
        };
        return header;
    }
}
