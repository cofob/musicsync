using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MusicSync;

sealed partial class MainWindow
{
    void PickHit(SearchHit hit)
    {
        HideSuggestions();
        var song = hit.Song;
        if (hit.Kind == ResultKind.Track) { SetQueue([song],0); return; }
        if (song is DeviceSong)
        {
            Run(async () =>
            {
                Remember();
                await Browse("iPod");
                devicePane?.OpenAlbum(song);
            });
        }
        else if (hit.Kind == ResultKind.Artist) Navigate("Artists",hit.Title);
        else Navigate("Albums",AlbumId(song));
    }

    Grid HitLabel(SearchHit hit,int size)
    {
        bool round = hit.Kind == ResultKind.Artist;
        var picture = Mosaic([],size,round);
        var source = round ? Cover(Portrait(hit.Song)) : Cover(hit.Song);
        if (source != null) picture.Children.Add(new Image { Source = source,Stretch = Stretch.UniformToFill });
        if (!round) picture.CornerRadius = new(6);
        var title = Label(hit.Title);
        title.FontWeight = FontWeights.SemiBold;
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center,Spacing = 1,
            Children = { title,Label(hit.Subtitle,12,true) } };
        return Layout(false,(picture,false),(text,true));
    }

    FrameworkElement HitCard(SearchHit item)
    {
        var open = ActionButton(item.Title,() => PickHit(item));
        open.HorizontalAlignment = open.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        open.Padding = new(10);
        open.CornerRadius = new(11);
        open.Background = Clear;
        open.BorderThickness = new(0);
        open.Content = HitLabel(item,47);
        Hint(open,item.Title+" · "+item.Subtitle);
        var card = new Grid { Background = Palette.Card, CornerRadius = new(11) };
        if (item.Kind == ResultKind.Track)
        {
            var more = IconButton(Glyph("\uE712",15),"Actions for "+item.Title,() => {});
            more.Click += (_,_) => SongActions(item.Song).ShowAt(more);
            card.ContextFlyout = SongActions(item.Song);
            more.HorizontalAlignment = HorizontalAlignment.Right;
            more.Margin = new(0,0,5,0);
            open.Padding = new(10,10,39,10);
            card.Children.Add(open);
            card.Children.Add(more);
        }
        else
        {
            var arrow = Glyph("\uE76C",12);
            arrow.Foreground = Muted;
            arrow.HorizontalAlignment = HorizontalAlignment.Right;
            arrow.Margin = new(0,0,13,0);
            arrow.IsHitTestVisible = false;
            open.Padding = new(10,10,29,10);
            card.Children.Add(open);
            card.Children.Add(arrow);
        }
        return card;
    }

    static Grid AdaptiveGrid(IEnumerable<FrameworkElement> views,int maximum,double minimum)
    {
        var grid = new Grid { RowSpacing = 12,ColumnSpacing = 15 };
        foreach (var child in views) grid.Children.Add(child);
        void Resize(double width)
        {
            int count = Math.Clamp((int)((width+15)/(minimum+15)),1,maximum);
            if (count == grid.ColumnDefinitions.Count) return;
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();
            for (int i=0;i<count;i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i=0;i<grid.Children.Count;i++)
            {
                if (i%count == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn((FrameworkElement)grid.Children[i],i%count);
                Grid.SetRow((FrameworkElement)grid.Children[i],i/count);
            }
        }
        Resize(900);
        grid.SizeChanged += (_,args) => Resize(args.NewSize.Width);
        return grid;
    }

    void SearchResults(StackPanel target,LibrarySearch results,string query)
    {
        status.Text = SongCount(results.Songs.Length);
        var top = results.Top(6,deviceScope);
        if (top.Length == 0)
        {
            target.Children.Add(EmptyPage("\uE721","No matches for “"+query+"”","Try a different artist, album or song title."));
            return;
        }
        target.Children.Add(new StackPanel { Spacing = 12,Children = {
            SectionLabel("Top Results"),AdaptiveGrid(top.Select(HitCard),3,220) } });
        Shelf(target,"Artists",results.Artists.Select(a =>
            new Card(a.Title,SongCount(a.Items.Length),a.Items,() => PickHit(a),Round:true)));
        Shelf(target,"Albums",results.Albums.Select(a =>
            new Card(a.Title,AlbumArtist(a.Items),a.Items,() => PickHit(a))));
        var included = top.Where(h => h.Kind == ResultKind.Track).Select(h => h.Song.Id).ToHashSet();
        var tracks = results.Songs.Where(s => !included.Contains(s.Id)).ToArray();
        if (tracks.Length > 0) target.Children.Add(SearchSongs(tracks));
        if (tracks.Length > 40)
        {
            var device = deviceScope;
            target.Children.Add(CollectionButton($"Show all {SongCount(results.Songs.Length)}","\uE8D6",() => Run(async () =>
            {
                Remember();
                await Browse(device ? "iPod" : "Songs");
                search.Text = query;
            })));
        }
    }

    StackPanel SearchSongs(Song[] tracks)
    {
        var container = new StackPanel { Spacing = 8,Children = { SectionLabel("Songs") } };
        var body = new StackPanel();
        container.Children.Add(body);
        foreach (var (song,index) in tracks.Take(40).Select((s,i) => (s,i)))
        {
            var play = ActionButton(song.Title,() => SetQueue(tracks,index));
            var art = Mosaic([],41);
            art.CornerRadius = new(5);
            art.Children.Add(new Image { Source = Cover(song),Stretch = Stretch.UniformToFill });
            var title = Label(song.Title);
            title.FontWeight = FontWeights.SemiBold;
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title,Label(song.Artist,12,true) } };
            var album = Label(song.Album,13,true);
            play.Content = Layout(false,(art,false),(text,true),(album,true),(Label(song.Length,13,true),false));
            play.HorizontalAlignment = play.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            play.Background = Clear;
            play.Padding = new(6);
            play.BorderThickness = new(0);
            Hint(play,"Play "+song.Title);
            var menu = IconButton(Glyph("\uE712"),"More actions for "+song.Title,() => {});
            menu.Click += (_,_) => SongActions(song).ShowAt(menu);
            var row = Layout(false,(play,true),(menu,false));
            row.BorderBrush = Palette.Rule;
            row.BorderThickness = new(0,0,0,1);
            row.ContextFlyout = SongActions(song);
            body.Children.Add(row);
        }
        return container;
    }
}
