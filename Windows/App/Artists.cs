using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MusicSync;

sealed partial class MainWindow
{
    async Task ArtistSections(StackPanel root,List<Song> items)
    {
        var seed = items[0];
        var db = library!;
        var account = server!;
        var top = new StackPanel { Spacing = 8 };
        root.Children.Add(top);
        var local = items.OrderByDescending(s => s.Plays).ThenByDescending(s => s.Favorite)
            .ThenBy(s => s.Title).Take(9).ToArray();
        TopSongs(top,local);
        var albums = songs.GroupBy(AlbumId).ToDictionary(g => g.Key,g => g.OrderBy(s => s.Disc).ThenBy(s => s.Track).ToArray());
        var related = items.Select(AlbumId).Distinct().Where(albums.ContainsKey).Select(id => albums[id]).OrderByDescending(a => a[0].Year);
        Shelf(root,"Albums",related.Where(a => AlbumArtist(a) == seed.Artist).Select(AlbumCard));
        Shelf(root,"Appears On",related.Where(a => AlbumArtist(a) != seed.Artist).Select(AlbumCard));
        var similar = new StackPanel();
        var about = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed };
        root.Children.Add(similar);
        root.Children.Add(about);
        root.Children.Add(SectionLabel("All Songs"));
        try
        {
            var detail = await Task.Run(() => db.Artist(account,seed.ArtistId,seed.Artist));
            if (closed || db != library || !ReferenceEquals(list.Header,root)) return;
            var byId = songs.ToDictionary(s => s.Id);
            var ranked = detail.Top.Where(byId.ContainsKey).Select(id => byId[id]).Take(9).ToArray();
            if (ranked.Length > 0) TopSongs(top,ranked);
            var artists = songs.Where(s => s.Artist.Length > 0 && s.Artist != seed.Artist)
                .ToLookup(s => s.Artist,StringComparer.OrdinalIgnoreCase);
            var names = detail.Similar.Where(artists.Contains).Concat(artists
                .Where(g => seed.Genre != "" && g.Any(s => s.Genre == seed.Genre))
                .OrderByDescending(g => g.Sum(s => (long)s.Plays)).Select(g => g.Key))
                .Distinct(StringComparer.OrdinalIgnoreCase);
            Shelf(similar,"Similar Artists",names.Select(name =>
            {
                var tracks = artists[name].ToArray();
                var artist = tracks[0].Artist;
                return new Card(artist,tracks[0].Genre,tracks,() => Navigate("Artists",artist),Round:true);
            }));
            if (detail.Biography.Length > 0)
            {
                about.Visibility = Visibility.Visible;
                about.Children.Add(SectionLabel("About "+seed.Artist));
                var text = Label(detail.Biography,14,true);
                text.TextWrapping = TextWrapping.Wrap;
                text.IsTextSelectionEnabled = true;
                text.MaxLines = 4;
                about.Children.Add(text);
                var expand = ActionButton("Show more",() => {});
                expand.Click += (_,_) =>
                {
                    bool opening = text.MaxLines > 0;
                    text.MaxLines = opening ? 0 : 4;
                    expand.Content = opening ? "Show less" : "Show more";
                };
                expand.Foreground = Accent;
                expand.Background = Clear;
                expand.BorderThickness = new(0);
                expand.Padding = new(0,3,6,3);
                expand.Visibility = Visibility.Collapsed;
                text.SizeChanged += (_,_) => expand.Visibility = text.MaxLines == 0 || text.IsTextTrimmed ?
                    Visibility.Visible : Visibility.Collapsed;
                about.Children.Add(expand);
            }
            root.Tag = detail;
        }
        catch (Exception ex) { Smoke.Trace("Artist details · "+ex.Message); }
    }

    void TopSongs(StackPanel panel,Song[] top)
    {
        panel.Children.Clear();
        if (top.Length == 0) return;
        panel.Children.Add(SectionLabel("Top Songs"));
        var grid = new Grid { ColumnSpacing = 18, RowSpacing = 3 };
        for (int i=0;i<top.Length;i++)
        {
            int index = i;
            var song = top[i];
            var art = Mosaic([song.Cover],43);
            art.CornerRadius = new(6);
            var title = Label(song.Title);
            title.FontWeight = FontWeights.SemiBold;
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2,
                Children = { title,Label(song.Album,12,true) } };
            var play = ActionButton(song.Title,() => SetQueue(top,index));
            play.Content = Layout(false,(art,false),(text,true));
            play.HorizontalContentAlignment = play.HorizontalAlignment = HorizontalAlignment.Stretch;
            play.Background = Clear;
            play.BorderThickness = new(0);
            play.Padding = new(2,5,4,5);
            Hint(play,"Play "+song.Title);
            var more = IconButton(Glyph("\uE712",14),"Actions for "+song.Title,() => {});
            more.Click += (_,_) =>
            {
                var menu = CollectionMenu(() => Task.FromResult(new[] { song }));
                AddMenu(menu,"Song info","\uE946",() => Run(() => ShowInfo(song)));
                AddMenu(menu,"Go to album","\uE93C",() => Navigate("Albums",AlbumId(song)));
                menu.ShowAt(more);
            };
            var row = Layout(false,(play,true),(more,false));
            row.BorderBrush = Palette.Rule;
            row.BorderThickness = new(0,0,0,1);
            grid.Children.Add(row);
        }
        void Resize(double width)
        {
            int count = Math.Min((top.Length+2)/3,width >= 820 ? 3 : width >= 530 ? 2 : 1);
            if (grid.ColumnDefinitions.Count == count) return;
            int rows = (top.Length+count-1)/count;
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();
            for (int i=0;i<count;i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i=0;i<rows;i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i=0;i<grid.Children.Count;i++)
            {
                Grid.SetColumn((FrameworkElement)grid.Children[i],i/rows);
                Grid.SetRow((FrameworkElement)grid.Children[i],i%rows);
            }
        }
        Resize(list.ActualWidth);
        grid.SizeChanged += (_,args) => Resize(args.NewSize.Width);
        panel.Children.Add(grid);
    }
}
