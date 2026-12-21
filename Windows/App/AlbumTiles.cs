using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace MusicSync;

sealed partial class MainWindow
{
    sealed record Tile(string Key,string Title,string Subtitle,string[] Covers,bool Round = false,ServerPlaylist? Playlist = null,SmartList? Smart = null,Swift.Mix? Mix = null)
    {
        public override string ToString() => Title+", "+Subtitle;
    }

    static string SongCount(int count) => count == 1 ? "1 song" : $"{count:N0} songs";
    int CardSize => new[]{138,166,201}[prefs.CoverSize];

    void ApplyTileSize()
    {
        tiles.ItemTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <Grid Width="166" Margin="6,8"/>
            </DataTemplate>
            """.Replace("166",CardSize.ToString()));
    }

    Grid Mosaic(string[] covers,int size,bool round = false,bool playlist = false)
    {
        var art = new Grid { Width = size, Height = size, CornerRadius = new(round ? size*.5 : 10),
            Background = Palette.Placeholder };
        var icon = Glyph(playlist ? "\uE90B" : round ? "\uE716" : "\uE8D6",Math.Max(size*.21,12));
        icon.Foreground = Paint(163,159,182);
        art.Children.Add(icon);
        if (covers.Length >= 4)
        {
            for (int i=0;i<4;i++)
                art.Children.Add(new Image { Width = size*.5, Height = size*.5, Source = Cover(covers[i]), Stretch = Stretch.UniformToFill,
                    HorizontalAlignment = i%2 == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                    VerticalAlignment = i<2 ? VerticalAlignment.Top : VerticalAlignment.Bottom });
        }
        else if (covers.Length > 0) art.Children.Add(new Image { Source = Cover(covers[0]), Stretch = Stretch.UniformToFill });
        return art;
    }

    FrameworkElement TileView(Tile tile)
    {
        var art = tile.Mix != null ? MixArt(tile.Mix,tile.Covers,CardSize) : tile.Smart != null ? SmartCover(tile.Covers.FirstOrDefault(),CardSize) : Mosaic(tile.Covers,CardSize,tile.Round,tile.Playlist != null);
        var title = Label(tile.Title,14);
        title.FontWeight = FontWeights.SemiBold;
        var sub = Label(tile.Subtitle,13,true);
        if (tile.Round) title.TextAlignment = sub.TextAlignment = TextAlignment.Center;
        var card = new StackPanel { Spacing = 2, Children = { art,title,sub } };
        if (tile.Mix != null) title.Visibility = Visibility.Collapsed;
        art.Margin = new(0,0,0,6);
        Hint(title,tile.Title);
        Task<Song[]> Songs() => tile.Playlist is { } playlist ? PlaylistTracks(playlist) :
            Task.FromResult(sections.GetValueOrDefault(tile.Key)?.ToArray() ?? []);
        MenuFlyout Menu()
        {
            var menu = CollectionMenu(Songs,() => Run(() => OpenCategory(tile.Key)),mix:tile.Mix);
            if ((ArtistGrid || AlbumGrid) && sections.GetValueOrDefault(tile.Key)?.FirstOrDefault() is { } first)
                AppLinkItems(menu,AlbumGrid ? "album" : "artist",AlbumGrid ? first.AlbumId : first.ArtistId,tile.Title);
            if (tile.Smart != null) SmartActions(menu,tile.Smart);
            else if (tile.Playlist != null) AddPlaylistMenu(menu,tile.Playlist);
            else if ((ArtistGrid || AlbumGrid) && sections.GetValueOrDefault(tile.Key)?.FirstOrDefault() is { } song)
                FavoriteMenu(menu,song,AlbumGrid);
            return menu;
        }
        CardControls(card,art,tile.Title,() => Run(async () => SetQueue(await Songs(),0,source:tile.Mix == null ? null : "mix")),Menu,tile.Round);
        return card;
    }

    static void AddMenu(MenuFlyout menu,string name,string icon,Action click,bool enabled = true)
    {
        var item = new MenuFlyoutItem { Text = name, Icon = Glyph(icon,15), IsEnabled = enabled };
        item.Click += (_,_) => click();
        menu.Items.Add(item);
    }

    MenuFlyout CollectionMenu(Func<Task<Song[]>> songs,Action? open = null,bool local = false,Swift.Mix? mix = null)
    {
        var menu = new MenuFlyout();
        void Item(string name,string icon,Action<Song[]> action) => AddMenu(menu,name,icon,() => Run(async () =>
        {
            var items = await songs();
            if (items.Length == 0) { status.Text = "No songs here yet."; return; }
            action(items);
        }));
        if (open != null) AddMenu(menu,"Open","\uE8A7",open);
        Item("Play","\uE768",items => SetQueue(items,0,shuffle:false,source:mix != null ? "mix" : null));
        Item("Shuffle","\uE8B1",items => SetQueue(items,0,shuffle:true,source:mix != null ? "mix" : null));
        if (mix != null && server?.PublicDemo == false)
            AddMenu(menu,"Save as playlist…","\uE710",() => Run(async () => await NewPlaylist(await songs(),MixTitle(mix))));
        if (!local) Item("Create station","\uE93E",items => Run(() => CreateStation(items)));
        menu.Items.Add(new MenuFlyoutSeparator());
        Item("Play next","\uE893",items => QueueGroup(items,true));
        Item("Play last","\uE90B",items => QueueGroup(items,false));
        AddMenu(menu,"Save to folder…","\uE8B7",() => Run(async () => await SaveFiles(await songs(),false)));
        AddMenu(menu,"Share files…","\uE72D",() => Run(async () => await SaveFiles(await songs(),true)));
        if (local) return menu;
        if (server?.PublicDemo == false)
            AddMenu(menu,"Create public link…","\uE71B",() => Run(async () => await ShareMusic(await songs())));
        if (server?.PublicDemo == false)
            AddMenu(menu,"Add to playlist…","\uE710",() => Run(async () => await AddToPlaylist(await songs())));
        Item("Download","\uE896",DownloadSongs);
        AddMenu(menu,"Sync to iPod…","\uE8F1",() => Run(async () => await SyncDialog(null,await songs())));
        return menu;
    }

    static void CardControls(FrameworkElement tile,Grid art,string title,Action play,Func<MenuFlyout> menu,bool round = false)
    {
        var buttons = new Grid { Opacity = 0, IsHitTestVisible = false,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(135) } };
        var start = PlayerIcon("\uE768","Play "+title,play,15);
        var more = PlayerIcon("\uE712","More actions for "+title,() => {},15);
        start.Background = more.Background = new SolidColorBrush(Color.FromArgb(185,22,20,30));
        more.Click += (_,_) => menu().ShowAt(more);
        if (round)
        {
            var pair = Row(start,more);
            pair.HorizontalAlignment = HorizontalAlignment.Center;
            buttons.Children.Add(pair);
        }
        else
        {
            start.VerticalAlignment = more.VerticalAlignment = VerticalAlignment.Top;
            start.HorizontalAlignment = HorizontalAlignment.Left;
            more.HorizontalAlignment = HorizontalAlignment.Right;
            start.Margin = more.Margin = new Thickness(9);
            buttons.Children.Add(start);
            buttons.Children.Add(more);
        }
        art.Children.Add(buttons);
        void Visible(bool value)
        {
            buttons.IsHitTestVisible = value;
            buttons.Opacity = value ? 1 : 0;
        }
        tile.PointerEntered += (_,_) => Visible(true);
        tile.PointerExited += (_,_) => Visible(false);
        tile.GotFocus += (_,_) => Visible(true);
        tile.LostFocus += (_,_) => Visible(false);
        tile.ContextRequested += (_,args) =>
        {
            if (args.TryGetPosition(tile,out var point)) menu().ShowAt(tile,point);
            else menu().ShowAt(tile);
            args.Handled = true;
        };
    }
}
