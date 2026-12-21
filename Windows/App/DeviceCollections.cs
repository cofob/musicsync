using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace MusicSync;

sealed partial class MainWindow
{
    sealed partial class DevicePane
    {
        readonly GridView grid = new() { Padding = new(0,0,0,96), IsItemClickEnabled = true,SelectionMode = ListViewSelectionMode.None };
        readonly ListView songs = new() { Padding = new(0,0,0,96),SelectionMode = ListViewSelectionMode.Extended };
        readonly TextBlock songCount = Label("",13,true);
        readonly TextBlock noMatches = Label("",15,true);
        readonly ComboBox sort = new() { MinWidth = 100 };
        readonly TrackColumns.Column[] columns = TrackColumns.All.Where(c => c.Key is not ("star" or "added")).ToArray();
        Song[] filtered = [];
        bool descending;
        string searchText = "";
        Grid listPane = null!;

        void ConfigureLists()
        {
            grid.ItemTemplate = (DataTemplate)XamlReader.Load("""
                <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                  <Grid Width="166" Margin="6,8"/>
                </DataTemplate>
                """.Replace("166",host.CardSize.ToString()));
            grid.ContainerContentChanging += (_,args) =>
            {
                if (args.InRecycleQueue || args.Item is not DeviceLibrary.Collection item ||
                    args.ItemContainer.ContentTemplateRoot is not Grid root) return;
                root.Children.Clear();
                root.Children.Add(Card(item));
                AutomationProperties.SetName(args.ItemContainer,item.Name);
            };
            grid.ItemClick += (_,args) =>
            {
                if (args.ClickedItem is DeviceLibrary.Collection item) Select(section,item);
            };
            songs.ContainerContentChanging += (_,args) =>
            {
                if (args.InRecycleQueue || args.Item is not DeviceSong song) return;
                if (args.ItemContainer.ContentTemplateRoot is FrameworkElement root && root.FindName("CoverImage") is Image img)
                    img.Source = host.DeviceCover(song);
            };
            songs.DoubleTapped += (_,args) =>
            {
                if (RowAt(args.OriginalSource) >= 0) PlaySelection();
            };
            songs.KeyDown += (_,args) =>
            {
                if (args.Key == VirtualKey.Enter && songs.SelectedIndex >= 0) { PlaySelection(); args.Handled = true; }
            };
            songs.ContextRequested += (_,args) =>
            {
                int index = RowAt(args.OriginalSource);
                if (index >= 0 && !songs.SelectedItems.Contains(filtered[index])) songs.SelectedIndex = index;
                if (songs.SelectedItem is not DeviceSong current) return;
                var menu = songs.SelectedItems.Count > 1 ? Menu(Selected()) : host.SongActions(current);
                if (args.TryGetPosition(songs,out var point)) menu.ShowAt(songs,point);
                else menu.ShowAt(songs);
                args.Handled = true;
            };
            sort.ItemsSource = columns.Select(c => c.Name).ToArray();
            sort.SelectedIndex = Array.FindIndex(columns,c => c.Key == "title");
            Hint(sort,"Sort iPod songs by");
            sort.SelectionChanged += (_,_) => { if (device != null && sort.SelectedIndex >= 0) ShowSongs(searchText); };
            var glyph = Glyph("\uE74A",14);
            var order = IconButton(glyph,"Reverse iPod song order",() =>
            {
                descending = !descending;
                glyph.Glyph = descending ? "\uE74B" : "\uE74A";
                ShowSongs(searchText);
            });
            var actions = PlaybackButtons(() => filtered);
            var header = Layout(false,(actions,false),(songCount,true),(Row(sort,order),false));
            noMatches.HorizontalAlignment = HorizontalAlignment.Center;
            noMatches.Margin = new(0,0,0,90);
            listPane = Layout(true,(HorizontalStrip(header),false),(new Grid { Children = { songs,noMatches } },true));
        }

        int RowAt(object source)
        {
            var node = source as DependencyObject;
            while (node != null && node != songs)
            {
                if (node is ListViewItem item) return songs.IndexFromContainer(item);
                node = VisualTreeHelper.GetParent(node);
            }
            return -1;
        }

        Song[] Selected() => songs.SelectedRanges.SelectMany(r => Enumerable.Range(r.FirstIndex,checked((int)r.Length)))
            .Order().Where(i => i >= 0 && i < filtered.Length).Select(i => filtered[i]).ToArray();

        void PlaySelection()
        {
            if (songs.SelectedItems.Count > 1) host.SetQueue(Selected(),0);
            else if (songs.SelectedIndex >= 0) host.SetQueue(filtered,songs.SelectedIndex);
        }

        MenuFlyout Menu(Song[] items,Action? open = null)
        {
            var menu = new MenuFlyout();
            if (open != null) AddMenu(menu,"Open","\uE8A7",open);
            AddMenu(menu,"Play","\uE768",() => host.SetQueue(items,0,shuffle:false),items.Length > 0);
            AddMenu(menu,"Shuffle","\uE8B1",() => host.SetQueue(items,0,shuffle:true),items.Length > 0);
            menu.Items.Add(new MenuFlyoutSeparator());
            AddMenu(menu,"Play next","\uE893",() => host.QueueGroup(items,true),items.Length > 0);
            AddMenu(menu,"Play last","\uE90B",() => host.QueueGroup(items,false),items.Length > 0);
            return menu;
        }

        StackPanel PlaybackButtons(Func<Song[]> get)
        {
            var play = CollectionButton("Play","\uE768",() => host.SetQueue(get(),0,shuffle:false));
            var shuffle = CollectionButton("Shuffle","\uE8B1",() => host.SetQueue(get(),0,shuffle:true));
            AutomationProperties.SetName(play,"Play iPod songs");
            AutomationProperties.SetName(shuffle,"Shuffle iPod songs");
            return Row(play,shuffle);
        }

        Grid Art(DeviceSong[] items,int size)
        {
            var box = host.Mosaic([],size,playlist:section == 3);
            var cover = items.FirstOrDefault(s => s.ImageId > 0);
            if (cover != null) box.Children.Add(new Image { Source = host.DeviceCover(cover),Stretch = Stretch.UniformToFill });
            return box;
        }

        FrameworkElement Card(DeviceLibrary.Collection item)
        {
            var art = Art(item.Songs,host.CardSize);
            art.Margin = new(0,0,0,6);
            var title = Label(item.Name);
            title.FontWeight = FontWeights.SemiBold;
            var subtitle = section == 2 ? AlbumArtist(item.Songs) : SongCount(item.Songs.Length);
            var tile = new StackPanel { Spacing = 2, Children = { art,title,Label(subtitle,13,true) } };
            Hint(title,item.Name);
            CardControls(tile,art,item.Name,() => host.SetQueue(item.Songs,0),
                () => Menu(item.Songs,() => Select(section,item)));
            return tile;
        }

        void ShowCollections(string query)
        {
            var groups = section == 2 ? device!.Albums : device!.Playlists;
            var items = groups.Where(g => g.Name.Contains(query,StringComparison.CurrentCultureIgnoreCase) ||
                g.Songs.Any(s => Matches(s,query))).ToArray();
            host.status.Text = $"{items.Length:N0} {labels[section].ToLowerInvariant()}";
            grid.ItemsSource = items;
            Put(items.Length == 0 ? EmptyPage(section == 2 ? "\uE93C" : "\uE90B",
                query.Length > 0 ? "No matches" : "No "+labels[section].ToLowerInvariant(),
                query.Length > 0 ? "Try a different search." : "Sync music from the library to see it here.") : grid);
        }

        void ShowSongs(string query)
        {
            searchText = query;
            var terms = LibrarySearch.Terms(query);
            var rows = (detail?.Songs ?? device!.Songs).Where(s => LibrarySearch.Matches(s,terms));
            filtered = detail == null ? [..TrackColumns.Order(rows,columns[Math.Max(0,sort.SelectedIndex)].Key,descending)] : rows.ToArray();
            songCount.Text = host.status.Text = SongCount(filtered.Length);
            noMatches.Visibility = filtered.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            noMatches.Text = query.Length == 0 ? "No songs here yet." : "No matches for “"+query+"”";
            songs.ItemTemplate = detail != null && section == 2 ? host.albumTemplate : host.songsTemplate;
            songs.ItemsSource = filtered;
            var sortBar = (FrameworkElement)listPane.Children[0];
            sortBar.Visibility = detail == null ? Visibility.Visible : Visibility.Collapsed;
            songs.Header = null;
            if (detail != null)
            {
                long seconds = detail.Songs.Sum(s => (long)s.Duration);
                string info = (section == 2 ? AlbumArtist(detail.Songs)+"  ·  " : "")+SongCount(detail.Songs.Length)
                    +"  ·  "+ListeningTime(seconds);
                var title = SectionLabel(detail.Name);
                title.FontSize = 25;
                var text = new StackPanel { Spacing = 7, VerticalAlignment = VerticalAlignment.Center,
                    Children = { title,Label(info,14,true),PlaybackButtons(() => filtered) } };
                var header = Layout(false,(Art(detail.Songs,138),false),(text,true));
                header.ColumnSpacing = 23;
                header.Margin = new(0,3,12,22);
                songs.Header = header;
            }
            if (body.Children.FirstOrDefault() != listPane) Put(listPane);
        }
    }
}
