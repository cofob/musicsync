using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace MusicSync;

sealed partial class MainWindow
{
    readonly Grid tableHeader = new() {
        Visibility = Visibility.Collapsed, Padding = new(16,0,16,0),
        BorderBrush = Palette.Rule, BorderThickness = new(0,0,0,1) };
    readonly Canvas headerViewport = new() { Height = 36 };
    readonly RectangleGeometry headerClip = new();
    ScrollViewer? songViewport;
    readonly TextBlock selectionStatus = Label("",13,true);
    Grid tableBody = null!;
    string? draggedColumn;
    string? tableKey;
    TrackColumns.Column[] columns = [];

    Grid BuildTable()
    {
        headerViewport.Children.Add(tableHeader);
        headerViewport.Clip = headerClip;
        headerViewport.Visibility = Visibility.Collapsed;
        tableBody = Layout(true,(headerViewport,false),(list,true));
        tableBody.RowSpacing = 0;
        // A collapsed song list must not leave a transparent hit target over
        // Albums, Genres or any other grid sharing this part of the window.
        tableBody.Visibility = list.Visibility;
        list.RegisterPropertyChangedCallback(UIElement.VisibilityProperty,(_,_) => tableBody.Visibility = list.Visibility);
        list.Loaded += (_,_) => AttachSongViewport();
        list.SizeChanged += (_,_) => AttachSongViewport();
        headerViewport.SizeChanged += (_,_) =>
            headerClip.Rect = new(0,0,headerViewport.ActualWidth,headerViewport.ActualHeight);
        list.SelectionMode = ListViewSelectionMode.Extended;
        list.SelectionChanged += (_,_) =>
        {
            int count = list.SelectedItems.Count;
            selectionStatus.Text = count > 1 ? $"{count:N0} selected" : "";
            selectionStatus.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        };
        list.KeyDown += (_,args) =>
        {
            if (args.Handled || args.OriginalSource is TextBox or RatingControl or Button || list.SelectedIndex < 0) return;
            if (args.Key == VirtualKey.Enter) PlaySelection();
            else if (args.Key == VirtualKey.I && Microsoft.UI.Input.InputKeyboardSource
                .GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
                Run(() => ShowInfo(Selection()));
            else if (args.Key == VirtualKey.Delete && page == "Up Next") RemoveUpcoming();
            else if (args.Key == VirtualKey.Delete && CurrentPlaylist != null) Run(RemovePlaylistSelection);
            else return;
            args.Handled = true;
        };
        return tableBody;
    }

    void AttachSongViewport()
    {
        // The list's own ScrollViewer keeps both axes within the visible
        // window and preserves ListView row virtualization.
        static ScrollViewer? FindViewport(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); ++i)
            {
                var child = VisualTreeHelper.GetChild(parent,i);
                if (child is ScrollViewer scroll) return scroll;
                if (FindViewport(child) is { } nested) return nested;
            }
            return null;
        }
        if (FindViewport(list) is not { } viewer) return;
        if (songViewport != viewer)
        {
            if (songViewport != null) songViewport.ViewChanged -= AlignTableHeader;
            songViewport = viewer;
            viewer.ViewChanged += AlignTableHeader;
        }
        FitColumns();
    }

    void AlignTableHeader(object? sender,ScrollViewerViewChangedEventArgs args) =>
        Canvas.SetLeft(tableHeader,-(songViewport?.HorizontalOffset ?? 0));

    void ScrollColumns(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs args)
    {
        if (args.KeyModifiers != VirtualKeyModifiers.Shift || songViewport is not { ScrollableWidth: > 0 } viewer) return;
        var wheel = args.GetCurrentPoint(viewer).Properties;
        if (wheel.IsHorizontalMouseWheel || wheel.MouseWheelDelta == 0) return;
        viewer.ChangeView(Math.Clamp(viewer.HorizontalOffset - wheel.MouseWheelDelta * .8,0,viewer.ScrollableWidth),null,null,true);
        args.Handled = true;
    }

    void UseTable(bool active)
    {
        tableHeader.Visibility = headerViewport.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        tableBody.Margin = new(0,0,0,active ? 80 : 0);
        list.Padding = new(0,0,0,active ? 12 : 86);
        songViewport?.ChangeView(0,null,null,true);
        Canvas.SetLeft(tableHeader,0);
        tableKey = null;
        if (active) RebuildTable();
        else
        {
            FitColumns();
            list.ItemTemplate = inDetail && AlbumPage ? albumTemplate : songsTemplate;
        }
    }

    void FitColumns()
    {
        bool active = tableHeader.Visibility == Visibility.Visible;
        double minimum = 32 + columns.Sum(c => c.Width);
        bool overflow = active && minimum > list.ActualWidth;
        ScrollViewer.SetHorizontalScrollMode(list,overflow ? ScrollMode.Enabled : ScrollMode.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(list,overflow ? ScrollBarVisibility.Visible : ScrollBarVisibility.Disabled);
        if (songViewport?.Content is FrameworkElement presenter)
            presenter.Width = active ? Math.Max(list.ActualWidth,minimum) : double.NaN;
        tableHeader.Width = Math.Max(list.ActualWidth,minimum);
        if (!overflow) Canvas.SetLeft(tableHeader,0);
    }

    void RebuildTable()
    {
        if (tableHeader.Visibility != Visibility.Visible) return;
        var key = string.Join(",",prefs.SongColumns)+prefs.CompactRows;
        if (tableKey != key)
        {
            tableKey = key;
            columns = prefs.SongColumns.Select(k => TrackColumns.All.First(c => c.Key == k)).ToArray();
            FitColumns();
            // The ListView virtualizes the rows. Its viewport is bounded
            // vertically even when every optional column is turned on.
            list.ItemTemplate = (DataTemplate)XamlReader.Load("""
                <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                    <Grid Name="TrackRow" Padding="0,3" BorderThickness="0,0,0,1" BorderBrush="{ThemeResource DividerStrokeColorDefaultBrush}"/>
                </DataTemplate>
                """);
        }
        tableHeader.Children.Clear();
        tableHeader.ColumnDefinitions.Clear();
        for (int i=0;i<columns.Length;i++)
        {
            var c = columns[i];
            tableHeader.ColumnDefinitions.Add(ColumnWidth(c));
            bool sorted = c.Key == prefs.SongSort;
            var button = ActionButton(c.Name,() => SortSongs(c.Key));
            if (c.Key == "star") button.Content = Glyph("\uEB51",14);
            else button.Content = c.Name + (sorted ? prefs.Descending ? "  ↓" : "  ↑" : "");
            button.FontSize = 12;
            button.FontWeight = FontWeights.SemiBold;
            button.Foreground = sorted ? Accent : Muted;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = c.Key == "star" ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            button.MinWidth = 0;
            button.Padding = new(1,5,0,5);
            button.Background = Clear;
            button.BorderThickness = new(0);
            button.CanDrag = button.AllowDrop = true;
            Hint(button,"Sort by "+c.Name+(sorted ? prefs.Descending ? " · descending" : " · ascending" : ""));
            button.ContextRequested += (_,args) =>
            {
                ColumnMenu(c.Key).ShowAt(button);
                args.Handled = true;
            };
            button.DragStarting += (_,args) =>
            {
                draggedColumn = c.Key;
                args.AllowedOperations = DataPackageOperation.Move;
                args.Data.SetText(c.Name);
            };
            button.DropCompleted += (_,_) => draggedColumn = null;
            button.DragOver += (_,args) =>
            {
                if (draggedColumn == null || draggedColumn == c.Key) return;
                args.AcceptedOperation = DataPackageOperation.Move;
                args.DragUIOverride.Caption = "Move column";
                args.Handled = true;
            };
            button.Drop += (_,args) =>
            {
                if (draggedColumn == null) return;
                var source = draggedColumn;
                draggedColumn = null;
                args.Handled = true;
                MoveColumn(source,Array.IndexOf(prefs.SongColumns,c.Key));
            };
            Grid.SetColumn(button,i);
            tableHeader.Children.Add(button);
        }
    }

    static ColumnDefinition ColumnWidth(TrackColumns.Column c) => new() {
        Width = c.Weight == 0 ? new GridLength(c.Width) : new(c.Weight,GridUnitType.Star), MinWidth = c.Width };

    void SortSongs(string key)
    {
        prefs.Descending = key == prefs.SongSort ? !prefs.Descending : key is "star" or "rating" or "plays" or "added";
        prefs.SongSort = key;
        SavePreferences();
        RebuildTable();
        Filter();
        if (view.Count > 0) list.ScrollIntoView(view[0]);
    }

    void SetColumns(string[] visible)
    {
        prefs.SongColumns = TrackColumns.Normalize(visible);
        bool sort = !prefs.SongColumns.Contains(prefs.SongSort);
        if (sort) { prefs.SongSort = "title"; prefs.Descending = false; }
        SavePreferences();
        RebuildTable();
        if (sort && page == "Songs") Filter();
    }

    void MoveColumn(string key,int target)
    {
        var order = prefs.SongColumns.ToList();
        if (target < 0 || target >= order.Count || !order.Remove(key)) return;
        order.Insert(target,key);
        SetColumns([..order]);
    }

    MenuFlyout ColumnMenu(string? key = null)
    {
        var menu = new MenuFlyout();
        void Item(string text,Action action,bool enabled = true)
        {
            var entry = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
            entry.Click += (_,_) => action();
            menu.Items.Add(entry);
        }
        if (key != null)
        {
            int index = Array.IndexOf(prefs.SongColumns,key);
            Item("Move left",() => MoveColumn(key,index-1),index>0);
            Item("Move right",() => MoveColumn(key,index+1),index+1<prefs.SongColumns.Length);
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        foreach (var column in TrackColumns.All)
        {
            bool shown = prefs.SongColumns.Contains(column.Key);
            var item = new ToggleMenuFlyoutItem { Text = column.Name, IsChecked = shown, IsEnabled = column.Key != "title" };
            item.Click += (_,_) => SetColumns(item.IsChecked ? [..prefs.SongColumns,column.Key] :
                prefs.SongColumns.Where(k => k != column.Key).ToArray());
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        Item("Restore columns",() => SetColumns(TrackColumns.Defaults));
        return menu;
    }

    void BindTrack(Grid row,Song song)
    {
        if (row.Tag is not Action<Song> bind)
        {
            row.PointerWheelChanged += ScrollColumns;
            var setters = new List<Action<Song>>();
            foreach (var c in columns)
            {
                var cell = SongCell(c.Key,setters);
                Grid.SetColumn(cell,row.ColumnDefinitions.Count);
                row.ColumnDefinitions.Add(ColumnWidth(c));
                row.Children.Add(cell);
            }
            bind = entry => { foreach (var setter in setters) setter(entry); };
            row.Tag = bind;
        }
        bind(song);
    }

    FrameworkElement SongCell(string key,List<Action<Song>> setters)
    {
        switch (key)
        {
            case "title":
                int size = prefs.CompactRows ? 30 : 40;
                var image = new Image { Stretch = Stretch.UniformToFill };
                var art = new Border { Width = size, Height = size, CornerRadius = new(5), Background = Palette.Placeholder,
                    Child = new Grid { Children = { Glyph("\uE8D6",14),image } } };
                var title = Label("",14);
                title.FontWeight = FontWeights.SemiBold;
                var grid = Layout(false,(art,false),(title,true));
                grid.Margin = new(0,0,12,0);
                setters.Add(s =>
                {
                    image.Source = Cover(s);
                    title.Text = s.Title;
                    title.Foreground = queue.ElementAtOrDefault(position)?.Id == s.Id ? Accent : Ink;
                    Hint(grid,s.Title+" · "+s.Artist);
                });
                return grid;
            case "star":
                var icon = Glyph("\uEB51",15);
                var star = IconButton(icon,"Favorite",() => {});
                star.HorizontalAlignment = HorizontalAlignment.Center;
                star.Click += (_,_) =>
                {
                    if (star.Tag is Song s && server?.PublicDemo == false) Run(() => SetFavorite(s));
                };
                setters.Add(s =>
                {
                    star.Tag = s;
                    star.IsEnabled = server?.PublicDemo == false;
                    icon.Glyph = s.Favorite ? "\uEB52" : "\uEB51";
                    icon.Foreground = s.Favorite ? Accent : Paint(174,172,184);
                    Hint(star,s.Favorite ? "Remove from Favorites" : "Add to Favorites");
                    AutomationProperties.SetItemStatus(star,s.Favorite ? "On" : "Off");
                });
                return star;
            case "rating":
                var rating = new RatingControl { HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center, IsClearEnabled = true, InitialSetValue = 1 };
                rating.Resources["RatingControlSelectedForeground"] = Accent;
                rating.Resources["RatingControlPointerOverSelectedForeground"] = Accent;
                rating.Resources["RatingControlUnselectedForeground"] = Paint(187,188,198);
                bool binding = false;
                setters.Add(s =>
                {
                    binding = true;
                    rating.Tag = s;
                    rating.IsReadOnly = server?.PublicDemo != false;
                    rating.Value = s.Rating > 0 ? s.Rating : -1;
                    AutomationProperties.SetName(rating,"Rating for "+s.Title);
                    binding = false;
                });
                rating.ValueChanged += (_,_) =>
                {
                    if (!binding && rating.Tag is Song s && !rating.IsReadOnly)
                        Run(() => SetRating(s,Math.Clamp((int)rating.Value,0,5)));
                };
                return rating;
            default:
                var text = Label("",13,true);
                text.Margin = new(0,0,9,0);
                setters.Add(s =>
                {
                    text.Text = TrackColumns.Display(s,key);
                    if (key == "time") AutomationProperties.SetName(text,MusicTime.Spoken(s.Duration));
                });
                return text;
        }
    }
}
