using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Text;
using Windows.UI;

namespace MusicSync;

sealed partial class MainWindow
{
    static readonly string[] shelfNames = ["Top Picks for You","Made for You","Because You Listened","Recently Played","Most Played","Discover"];
    sealed record Card(string Title,string Subtitle,Song[] Songs,Action Open,bool Mosaic = false,bool Round = false,Swift.Mix? Mix = null,bool Station = false);

    Grid CardView(Card card,string? featured)
    {
        int size = featured != null ? 290 : card.Station ? 150 : 180;
        var art = new Grid { Width = size, Height = size, CornerRadius = new(card.Round ? size*.5 : featured != null ? 14 : 9), Background = Palette.Placeholder };
        art.Children.Add(Glyph("\uE8D6",36));
        var covers = card.Songs.DistinctBy(s => s.Cover).Take(4).ToArray();
        if (card.Mix != null) art = MixArt(card.Mix,MixCovers(card.Songs),size);
        else if (card.Mosaic && covers.Length == 4)
        {
            for (int i=0;i<4;i++)
                art.Children.Add(new Image { Width = size/2, Height = size/2, Source = Cover(covers[i]), Stretch = Stretch.UniformToFill,
                    HorizontalAlignment = i%2 == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                    VerticalAlignment = i<2 ? VerticalAlignment.Top : VerticalAlignment.Bottom });
        }
        else art.Children.Add(new Image { Source = card.Round ? Cover(Portrait(covers[0])) : Cover(covers[0]), Stretch = Stretch.UniformToFill });
        var caption = Label(card.Title,featured != null ? 17 : 14);
        caption.FontWeight = featured != null ? FontWeights.Bold : FontWeights.SemiBold;
        var sub = Label(card.Subtitle,13,true);
        if (card.Round) caption.TextAlignment = sub.TextAlignment = TextAlignment.Center;
        var copy = new StackPanel { Children = { caption,sub } };
        if (card.Mix != null) caption.Visibility = Visibility.Collapsed;
        var body = new StackPanel { Width = size, Spacing = 6, Children = { art } };
        if (featured != null)
        {
            caption.TextWrapping = TextWrapping.Wrap;
            caption.MaxLines = 2;
            caption.Foreground = White;
            sub.Foreground = Glass(224);
            copy.Children.Insert(0,PlayerText(featured,13));
            copy.Margin = new Thickness(16);
            copy.VerticalAlignment = VerticalAlignment.Bottom;
            art.Children.Add(new Border { Background = Shade((.42,Color.FromArgb(0,0,0,0)),(1,Color.FromArgb(208,0,0,0))) });
            art.Children.Add(copy);
        }
        else body.Children.Add(copy);
        var open = ActionButton("",card.Open);
        open.Content = body;
        open.Padding = open.BorderThickness = new Thickness(0);
        open.Background = Clear;
        open.CornerRadius = featured != null ? new(12) : new(0);
        Hint(open,card.Title + " · " + card.Subtitle);
        var overlay = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Top,
            CornerRadius = art.CornerRadius };
        var container = new Grid { VerticalAlignment = VerticalAlignment.Top, Children = { open,overlay } };
        CardControls(container,overlay,card.Title,card.Station ? card.Open : () => SetQueue(card.Songs,0,source:card.Mix != null ? "mix" : "album"),
            () => card.Station ? SongActions(card.Songs[0]) :
                CollectionMenu(() => Task.FromResult(card.Songs),card.Open,card.Songs[0] is DeviceSong,card.Mix),card.Round);
        return container;
    }

    static void ShelfWheel(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs args)
    {
        var row = (StackPanel)sender;
        var wheel = args.GetCurrentPoint(row).Properties;
        if (wheel.MouseWheelDelta == 0 || wheel.IsHorizontalMouseWheel ||
            args.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Control)) return;

        // Handle the wheel on the content, before the horizontal viewer can
        // turn vertical motion into a sideways scroll. Shelves also occur
        // inside ListView headers, so find the actual vertical viewport.
        bool sideways = args.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Shift);
        for (var node = VisualTreeHelper.GetParent(row); node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is not ScrollViewer viewer) continue;
            if (!sideways && (viewer.VerticalScrollMode == ScrollMode.Disabled || viewer.ScrollableHeight <= 0)) continue;
            double extent = sideways ? viewer.ScrollableWidth : viewer.ScrollableHeight;
            double viewport = sideways ? viewer.ViewportWidth : viewer.ViewportHeight;
            double offset = sideways ? viewer.HorizontalOffset : viewer.VerticalOffset;
            int lines = System.Windows.Forms.SystemInformation.MouseWheelScrollLines;
            double step = lines < 0 ? viewport : Math.Min(viewport, lines * 16.0);
            double next = Math.Clamp(offset - wheel.MouseWheelDelta / 120.0 * step, 0, extent);
            args.Handled = true;
            if (next != offset) viewer.ChangeView(sideways ? next : null, sideways ? null : next, null, true);
            return;
        }
    }

    void Shelf(StackPanel target,string title,IEnumerable<Card> source,string? featured = null,Swift.Mix? station = null)
    {
        var cards = source.Take(16).ToArray();
        if (cards.Length == 0) return;
        var row = Row();
        row.Spacing = featured == null ? 18 : 22;
        row.Background = Clear;
        row.PointerWheelChanged += ShelfWheel;
        var scroll = new ScrollViewer { Content = row, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Disabled, IsVerticalScrollChainingEnabled = true };
        var left = IconButton(Glyph("\uE76B",12),"Previous "+title,() => scroll.ChangeView(Math.Max(0,scroll.HorizontalOffset-scroll.ViewportWidth*.85),null,null,false));
        var right = IconButton(Glyph("\uE76C",12),"More "+title,() => scroll.ChangeView(Math.Min(scroll.ScrollableWidth,scroll.HorizontalOffset+scroll.ViewportWidth*.85),null,null,false));
        left.Height = right.Height = left.Width = right.Width = 26;
        var text = SectionLabel(title);
        FrameworkElement heading = text;
        if (station != null || title == MixPage)
        {
            var button = ActionButton("",() => Navigate(MixPage,station?.Key));
            var chevron = Glyph("\uE76C",13);
            chevron.Foreground = Muted;
            button.Content = Layout(false,(text,true),(chevron,false));
            button.Padding = new(0,2,4,2);
            button.BorderThickness = new(0);
            button.Background = Clear;
            Hint(button,title);
            heading = button;
        }
        var copy = new StackPanel { Children = { heading } };
        if (station is { Reason.Length: > 0 }) copy.Children.Add(Label(station.Reason,14,true));
        var refresh = IconButton(Glyph("\uE72C",15),"New mixes",() => Run(RefreshMixes));
        refresh.Visibility = title == MixPage ? Visibility.Visible : Visibility.Collapsed;
        var header = Layout(false,(copy,true),(refresh,false),(left,false),(right,false));
        header.ColumnSpacing = 0;
        void Sync()
        {
            left.IsEnabled = scroll.HorizontalOffset > 1;
            right.IsEnabled = scroll.HorizontalOffset+1 < scroll.ScrollableWidth;
            left.Visibility = right.Visibility = scroll.ScrollableWidth > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        scroll.ViewChanged += (_,_) => Sync();
        scroll.SizeChanged += (_,_) => Sync();
        foreach (var card in cards) row.Children.Add(CardView(card,featured));
        target.Children.Add(Layout(true,(header,false),(scroll,false)));
    }

    Card AlbumCard(Song[] tracks) => new(tracks[0].Album,AlbumArtist(tracks),tracks,() => Navigate("Albums",AlbumId(tracks[0])));

    void SearchShelves(StackPanel target,string query)
    {
        bool Contains(string value) => value.Contains(query,StringComparison.OrdinalIgnoreCase);
        if (query == "")
        {
            Shelf(target,"Browse Categories",songs.Where(s => s.Genre != "").GroupBy(s => s.Genre).OrderBy(g => g.Key)
                .Select(g => new Card(g.Key,$"{g.Count()} songs",g.ToArray(),() => Navigate("Genres",g.Key),true)));
            return;
        }
        Shelf(target,"Artists",songs.Where(s => Contains(s.Artist)).GroupBy(s => s.Artist)
            .Select(g => new Card(g.Key,$"{g.Count()} songs",g.ToArray(),() => Navigate("Artists",g.Key),Round:true)));
        Shelf(target,"Albums",songs.Where(s => Contains(s.Album)).GroupBy(AlbumId)
            .Select(g => AlbumCard(g.OrderBy(s => s.Disc).ThenBy(s => s.Track).ToArray())));
        var found = songs.Where(s => Matches(s,query)).ToArray();
        Shelf(target,"Songs",found.Select((s,i) => new Card(s.Title,s.Artist,[s],() => SetQueue(found,i))));
        if (found.Length > 16)
            target.Children.Add(ActionButton($"Show all {found.Length} songs",() => Run(async () =>
            {
                Remember();
                await Browse("Songs");
                search.Text = query;
            })));
        if (target.Children.Count == 0) target.Children.Add(Label("No matches for “"+query+"”",16,true));
    }

    async void ShowHome()
    {
        var stack = new StackPanel { Spacing = 28, Margin = new Thickness(0,0,12,100) };
        home.Content = stack;
        home.ChangeView(null,0,null,true);
        var query = search.Text.Trim();
        if (query != "" || page == "Search") { SearchShelves(stack,query); return; }
        var snapshot = songs.ToArray();
        var db = library!;
        if (snapshot.Length == 0) { stack.Children.Add(Label("No albums in your library",15,true)); return; }
        stack.Children.Add(HomePlaceholder());
        try
        {
            var albums = snapshot.GroupBy(AlbumId).Select(g => g.OrderBy(s => s.Disc).ThenBy(s => s.Track).ToArray()).ToArray();
            var map = snapshot.ToDictionary(s => s.Id);
            var byAlbum = albums.Where(a => a[0].AlbumId != "").ToLookup(a => a[0].AlbumId);
            status.Text = $"{snapshot.Length:N0} songs · {albums.Length:N0} albums";
            var history = await Task.Run(() => ListeningHistory(db).ToArray());
            if (!ReferenceEquals(home.Content,stack) || db != library) return;
            Swift.Response? mixes = null;
            try { mixes = await MakeMixes(db,snapshot,history); }
            catch (Exception ex) { status.Text = "Recommendations unavailable · "+ex.Message; }
            if (!ReferenceEquals(home.Content,stack) || db != library) return;
            stack.Children.Clear();
            IEnumerable<Card> Mixes(string[]? keys)
            {
                foreach (var key in keys ?? [])
                {
                    if (mixes?.Groups?.TryGetValue(key,out var ids) != true) continue;
                    var tracks = ids!.Where(map.ContainsKey).Select(id => map[id]).ToArray();
                    var mix = mixes.MixInfo?.FirstOrDefault(m => m.Key == key);
                    if (tracks.Length > 0 && mix != null) yield return new Card(mix.Title,mix.Subtitle,tracks,
                        () => Navigate(MixPage,key),true,Mix:mix);
                }
            }
            var last = history.GroupBy(e => e.Id).ToDictionary(g => g.Key,g => g.Max(e => e.Time));
            long Recent(Song s) => Math.Max(last.GetValueOrDefault(s.Id),
                DateTimeOffset.TryParse(s.LastPlayed,out var time) ? time.ToUnixTimeSeconds() : 0);
            foreach (var name in visibleShelves)
            {
                switch (name)
                {
                    case "Top Picks for You":
                        var picks = (mixes?.Picks ?? []).SelectMany(id => byAlbum[id]).ToArray();
                        var newest = albums.OrderByDescending(a => a.Max(s => s.Created),StringComparer.Ordinal);
                        Shelf(stack,name,picks.Length > 0 ? picks.Select(AlbumCard) : newest.Select(AlbumCard),
                            picks.Length > 0 ? "Often Played "+mixes!.DayPart : snapshot.Any(s => !string.IsNullOrEmpty(s.Created)) ? "Recently Added" : "From Your Library");
                        break;
                    case "Made for You": Shelf(stack,name,Mixes(mixes?.Made)); break;
                    case "Because You Listened":
                        foreach (var station in Mixes(mixes?.Because))
                            Shelf(stack,MixTitle(station.Mix!),station.Songs.Select((song,i) => new Card(song.Title,song.Artist,[song],
                                () => SetQueue(station.Songs,i,shuffle:false,source:"mix"),Station:true)),station:station.Mix);
                        break;
                    case "Recently Played":
                        Shelf(stack,name,albums.Select(a => (Tracks:a,Time:a.Max(Recent))).Where(a => a.Time > 0)
                            .OrderByDescending(a => a.Time).Select(a => AlbumCard(a.Tracks)));
                        break;
                    case "Most Played":
                        Shelf(stack,name,albums.OrderByDescending(a => a.Sum(s => (long)s.Plays)).Select(AlbumCard));
                        break;
                    case "Discover":
                        var discovery = (mixes?.Discover ?? []).SelectMany(id => byAlbum[id]).ToArray();
                        Shelf(stack,name,discovery.Length > 0 ? discovery.Select(AlbumCard) : albums.OrderBy(_ => Random.Shared.Next()).Select(AlbumCard));
                        break;
                }
            }
            if (restoreOffset > 0)
            {
                double offset = restoreOffset;
                restoreOffset = 0;
                stack.UpdateLayout();
                home.ChangeView(null,offset,null,true);
            }
            if (stack.Children.Count == 0) stack.Children.Add(Label("No recommendations yet. Choose more shelves in Settings.",15,true));
        }
        catch (Exception ex) { if (ReferenceEquals(home.Content,stack)) { stack.Children.Clear(); stack.Children.Add(Label(ex.Message,14,true)); } }
    }
}
