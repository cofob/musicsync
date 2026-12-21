using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.UI;

namespace MusicSync;

sealed partial class MainWindow
{
    static string MixTitle(Swift.Mix mix) => mix.Kind == "because" ? "Because You Listened to "+mix.Title : mix.Title;
    static string[] MixCovers(IEnumerable<Song> items) => items.Select(s => s.Cover).Where(c => c != "").Distinct().Take(4).ToArray();

    Grid MixArt(Swift.Mix mix,string[] covers,int size)
    {
        int.TryParse(mix.Id.AsSpan(Math.Min(6,mix.Id.Length)),out int number);
        var (light,dark) = mix.Kind switch
        {
            "favorites" => (0xff5980,0xd91940),
            "heavyRotation" => (0xff9e33,0xe54c1a),
            "rediscover" => (0xb373ff,0x6b33bf),
            "fresh" => (0x59d999,0x0d8c73),
            "deepCuts" => (0x668cff,0x2638b3),
            "because" => (0x8c8c8c,0x404040),
            _ => (Math.Max(0,number-1)%4) switch
            {
                1 => (0xff80b3,0xb32680), 2 => (0xffcc4d,0xd9730d),
                3 => (0x73e6d9,0x1a8099), _ => (0x4dbfff,0x0d66bf)
            }
        };
        var art = Mosaic(covers,size);
        var bg = Shade((0,Palette.Rgb(light)),(1,Palette.Rgb(dark)));
        bg.EndPoint = new(1,1);
        art.Background = bg;
        if (covers.Length == 0) art.Children.Clear();
        Color Alpha(int rgb,byte alpha) => Color.FromArgb(alpha,(byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb);
        art.Children.Add(new Border { Background = Shade((0,Alpha(light,26)),(.75,Alpha(dark,242))) });
        var label = PlayerText(mix.Kind == "because" ? "Station" : mix.Title,size*.12,true);
        label.FontWeight = FontWeights.ExtraBold;
        label.Margin = new(size*.07);
        label.VerticalAlignment = VerticalAlignment.Bottom;
        label.TextWrapping = TextWrapping.Wrap;
        label.MaxLines = 2;
        art.Children.Add(label);
        return art;
    }

    void MixTiles(string query)
    {
        var items = mixInfo.Where(mix => LibrarySearch.Terms(query).All(term =>
            (MixTitle(mix)+" "+mix.Subtitle).Contains(term,StringComparison.CurrentCultureIgnoreCase)))
            .Select(mix => new Tile(mix.Key,MixTitle(mix),mix.Kind == "because" ? mix.Title+" · "+mix.Subtitle : mix.Subtitle,MixCovers(sections[mix.Key]),Mix:mix)).ToArray();
        tiles.ItemsSource = items;
        empty.Visibility = items.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        empty.Text = query != "" ? "No mixes match “"+query+"”" : "Play or favorite more music to get personalized mixes.";
        status.Text = items.Length == 1 ? "1 mix" : $"{items.Length:N0} mixes";
        view = [];
    }

    void OpenMix(string key,bool remember)
    {
        if (mixInfo.FirstOrDefault(mix => mix.Key == key) is not { } mix || !sections.TryGetValue(key,out var items)) return;
        if (remember) Remember();
        inDetail = bindingPage = true;
        groups.SelectedItem = key;
        search.Text = "";
        search.PlaceholderText = "Find in mix";
        tiles.Visibility = groups.Visibility = newPlaylist.Visibility = heading.Visibility = tools.Visibility = Visibility.Collapsed;
        list.ItemTemplate = songsTemplate;
        var art = new Viewbox { Width = 186,Height = 186,Child = MixArt(mix,MixCovers(items),186) };
        var title = Label(MixTitle(mix),28);
        title.TextWrapping = TextWrapping.Wrap;
        title.MaxLines = 2;
        title.FontWeight = FontWeights.Bold;
        var subtitle = Label(mix.Subtitle,20);
        subtitle.Foreground = Accent;
        subtitle.FontWeight = FontWeights.SemiBold;
        subtitle.TextWrapping = TextWrapping.Wrap;
        subtitle.MaxLines = 2;
        var meta = Label(SongCount(items.Count)+"   ·   "+MusicTime.Total(items.Sum(s => (long)s.Duration)),14,true);
        var play = CollectionButton("Play","\uE768",() => SetQueue(items,0,shuffle:false,source:"mix"));
        var shuffle = CollectionButton("Shuffle","\uE8B1",() => SetQueue(items,0,shuffle:true,source:"mix"));
        var row = Row(play,shuffle);
        if (server?.PublicDemo == false)
            row.Children.Add(IconButton(Glyph("\uE710"),"Save as playlist",() => Run(() => NewPlaylist(items.ToArray(),MixTitle(mix)))));
        var more = IconButton(Glyph("\uE712"),"Mix actions",() => {});
        more.Click += (_,_) => CollectionMenu(() => Task.FromResult(items.ToArray()),mix:mix).ShowAt(more);
        row.Children.Add(more);
        row.Margin = new(0,10,0,0);
        var copy = new StackPanel { VerticalAlignment = VerticalAlignment.Center,Spacing = 4,Children = { title,subtitle,meta } };
        if (mix.Reason != "") copy.Children.Add(Label(mix.Reason,14,true));
        copy.Children.Add(row);
        var header = Layout(false,(art,false),(copy,true));
        header.ColumnSpacing = 24;
        header.Margin = new(0,0,12,16);
        header.SizeChanged += (_,e) =>
        {
            art.Width = art.Height = e.NewSize.Width < 510 ? 100 : e.NewSize.Width < 590 ? 138 : 186;
            art.Visibility = e.NewSize.Width < 410 ? Visibility.Collapsed : Visibility.Visible;
        };
        list.Header = header;
        list.Footer = null;
        list.Visibility = Visibility.Visible;
        bindingPage = false;
        Filter();
    }
}
