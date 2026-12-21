using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Text;
using Windows.UI;

namespace MusicSync;

sealed partial class MainWindow
{
    static SolidColorBrush Paint(byte r, byte g, byte b) => new(Color.FromArgb(255,r,g,b));
    static readonly Windows.UI.Color[] accents = [
        Color.FromArgb(255,219,27,73), Color.FromArgb(255,0,103,183),
        Color.FromArgb(255,97,77,183), Color.FromArgb(255,4,126,118),
        Color.FromArgb(255,40,130,68), Color.FromArgb(255,183,82,12)
    ];
    static readonly SolidColorBrush Accent = new(accents[0]);

    void SetAccent(int choice)
    {
        prefs.Accent = Math.Clamp(choice,0,accents.Length-1);
        AccentFill.Color = accents[prefs.Accent];
        Accent.Color = Palette.Dark ? Palette.Rgb(darkAccents[prefs.Accent]) : AccentFill.Color;
    }
    static SolidColorBrush Clear => new(Microsoft.UI.Colors.Transparent);
    readonly Dictionary<string,Button> links = [];
    readonly ScrollViewer home = new() { Visibility = Visibility.Collapsed, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly TextBlock elapsed = Label("0:00",12,true), length = Label("0:00",12,true);
    readonly Microsoft.UI.Xaml.Shapes.Path playIcon = TransportIcon("play",15,Ink), pauseIcon = TransportIcon("pause",15,Ink);
    Button playButton = null!, libraryShuffle = null!;
    readonly FontIcon repeatGlyph = Glyph("\uE8EE"), speaker = Glyph("\uE767");
    readonly Slider volume = new() { Width = 104, Maximum = 1, StepFrequency = .01, Value = .8 };
    readonly TextBlock empty = new() { Foreground = Muted, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    readonly Button playbackOptions = IconButton(Glyph("\uE713"),"Player settings",() => {});
    readonly Button moreActions = IconButton(Glyph("\uE712"),"More actions",() => {});
    Button newPlaylist = null!;
    readonly Dictionary<string,BitmapImage> images = [];

    static TextBlock Label(string text, double size = 14, bool muted = false) => new() {
        Text = text, FontSize = size, Foreground = muted ? Muted : Ink, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis };
    static FontIcon Glyph(string code, double size = 17) => new() {
        FontFamily = new FontFamily("Segoe Fluent Icons"), Glyph = code, FontSize = size };
    static void Hint(FrameworkElement element,string name)
    {
        AutomationProperties.SetName(element,name);
        ToolTipService.SetToolTip(element,name);
    }
    static Button IconButton(FontIcon icon,string name,Action action,bool primary = false)
    {
        var b = ActionButton(name,action);
        b.Content = icon;
        b.Width = b.Height = primary ? 40 : 34;
        b.Padding = new Thickness(0);
        b.CornerRadius = new CornerRadius(24);
        b.Background = primary ? AccentFill : Clear;
        b.Foreground = primary ? Paint(255,255,255) : Ink;
        b.BorderThickness = new Thickness(0);
        Hint(b,name);
        return b;
    }

    void SelectPage(string name)
    {
        UpdatePlaylistLinks();
        foreach (var (key,b) in links)
        {
            b.Background = key == name ? Palette.Selection : Clear;
            b.Foreground = Ink;
            b.FontWeight = key == name ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    Grid Sidebar()
    {
        var panel = new StackPanel { Spacing = 1 };
        Button Link(string name, string glyph, Action? open = null)
        {
            var b = ActionButton(name, open ?? (() => Run(() => { navigation.Clear(); return Browse(name); })));
            var icon = Glyph(glyph,16);
            icon.Foreground = Accent;
            icon.Width = 22;
            var row = Row(icon,new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
            row.Spacing = 11;
            b.Content = row;
            b.Height = 32;
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            b.Background = Clear;
            b.CornerRadius = new CornerRadius(8);
            b.BorderThickness = new Thickness(0);
            b.Padding = new Thickness(12,0,6,0);
            AutomationProperties.SetName(b,name);
            links[name] = b;
            return b;
        }
        void Section(string text)
        {
            var section = Label(text,12,true);
            section.FontWeight = FontWeights.SemiBold;
            section.Margin = new Thickness(14,12,0,4);
            panel.Children.Add(section);
        }
        void Add(string name,string icon) => panel.Children.Add(Link(name,icon));
        panel.Margin = new Thickness(0,12,0,0);
        panel.Children.Add(Link("Search","\uE721",GlobalSearch));
        Add("Home","\uE80F");
        Section("Library");
        Add("Recently Added","\uE823");
        Add("Artists","\uE716"); Add("Albums","\uE93C"); Add("Songs","\uE8D6");
        Add("Genres","\uE8EC"); Add("Favorites","\uE734"); Add("Downloads","\uE896");
        Add("Internet radio","\uE95A"); Add("Podcasts","\uE720");
        Section("Playlists");
        Add("Playlists","\uE90B"); Add("Smart playlists","\uE945");
        Add("Made for You","\uE8B1"); Add("Listening stats","\uE9D2");
        panel.Children.Add(smartLinks);
        panel.Children.Add(playlistLinks);
        var device = Link("iPod","\uE8F1",() => Run(DeviceOverview));
        device.Margin = new(0,5,0,0);
        var settings = Link("Settings","\uE713",() => OpenPreferences());
        var refresh = mirrorButton = IconButton(Glyph("\uE72C",15),"Refresh library",ToggleMirror);
        mirrorSpinner = new ProgressRing { Width = 17, Height = 17,Foreground = Accent,IsActive = false };
        refresh.Foreground = Accent;
        var state = mirrorCaption = Label("Library",13);
        state.FontWeight = FontWeights.SemiBold;
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { state,status } };
        var details = ActionButton("",() => OpenPreferences(SettingsPage.Library));
        details.Content = info;
        details.HorizontalAlignment = details.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        details.Padding = details.BorderThickness = new(0);
        details.Background = Clear;
        AutomationProperties.SetName(details,"Library sync details");
        var footer = Layout(false,(refresh,false),(details,true));
        footer.ColumnSpacing = 3;
        footer.CornerRadius = new(12);
        footer.Padding = new Thickness(4,6,6,6);
        footer.Margin = new Thickness(0,4,0,12);
        footer.Background = Palette.Tray;
        status.RegisterPropertyChangedCallback(TextBlock.TextProperty,(_,_) =>
        {
            if (!Syncing && mirrorIssue == null) state.Text = server?.PublicDemo == true ? "Demo · Read-only" : "Library";
            ToolTipService.SetToolTip(footer,status.Text);
        });
        var divider = new Border { Background = Palette.Line,Height = 1, Margin = new(5,5,5,0) };
        var sidebar = Layout(true,(new ScrollViewer { Content = panel },true),(divider,false),(device,false),(settings,false),(footer,false));
        sidebar.RowSpacing = 0;
        sidebar.Padding = new Thickness(12,0,12,0);
        sidebar.Width = 210;
        sidebar.SizeChanged += (_,e) =>
        {
            bool small = e.NewSize.Width < 120;
            compactSidebar = small;
            UpdatePlaylistLinks();
            info.Visibility = small ? Visibility.Collapsed : Visibility.Visible;
            foreach (var header in panel.Children.OfType<TextBlock>())
                header.Visibility = small ? Visibility.Collapsed : Visibility.Visible;
        };
        sidebar.Background = Palette.Sidebar;
        return sidebar;
    }

    Grid BuildShell()
    {
        SetupLists();
        list.Padding = new Thickness(0,0,0,86);
        // Keep the entire grid viewport, including its scrollbar, above the player.
        tiles.Padding = new(0,0,12,8);
        tiles.Margin = new(0,0,0,78);
        tiles.Background = Clear;
        ScrollViewer.SetVerticalScrollBarVisibility(tiles,ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollMode(tiles,ScrollMode.Enabled);
        ScrollViewer.SetHorizontalScrollMode(tiles,ScrollMode.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(tiles,ScrollBarVisibility.Disabled);
        sortBy.Visibility = Visibility.Collapsed;
        var magnify = Glyph("\uE721",14);
        magnify.HorizontalAlignment = HorizontalAlignment.Left;
        magnify.Margin = new Thickness(12,0,0,0);
        magnify.Foreground = Muted;
        magnify.IsHitTestVisible = false;
        BuildSearch();
        groups.SelectionChanged += (_,_) => GroupChanged();
        var field = new Grid { VerticalAlignment = VerticalAlignment.Center, Children = { search,magnify } };
        field.HorizontalAlignment = HorizontalAlignment.Center;
        var back = IconButton(Glyph("\uE72B",15),"Back",GoBack);
        backButton = back;
        back.Visibility = Visibility.Collapsed;
        var top = new Grid { Children = { back,field } };
        var stats = ActionButton("",() => Navigate("Listening stats"));
        stats.Content = Row(Glyph("\uE9D2",15),new TextBlock { Text = "Your Stats", FontWeight = FontWeights.SemiBold });
        stats.Foreground = Accent;
        stats.Background = Palette.Control;
        stats.CornerRadius = new(18);
        stats.BorderThickness = new Thickness(0);
        stats.Padding = new Thickness(18,7,18,7);
        statsButton = stats;
        heading.VerticalAlignment = VerticalAlignment.Center;
        newPlaylist = ActionButton("New playlist",() => Run(() => page == MixPage ? RefreshMixes() : page == SmartPage ? EditRule(false) : NewPlaylist([])));
        newPlaylist.Content = Row(Glyph("\uE710",14),new TextBlock { Text = "New playlist", FontWeight = FontWeights.SemiBold });
        newPlaylist.Foreground = Accent;
        newPlaylist.CornerRadius = new(18);
        newPlaylist.Padding = new(16,6,16,6);
        newPlaylist.Visibility = Visibility.Collapsed;
        BuildFavoritesPicker();
        var header = Layout(false,(heading,true),(stats,false),(sortBy,false),(newPlaylist,false),(BuildArtistMode(),false),(statsPeriod,false),(favoritesPicker,false),(scopePicker,false));
        statsPeriod.SelectionChanged += (_,_) =>
        {
            if (bindingPage || page != "Listening stats" || statsPeriod.SelectedIndex < 0 || !statsPeriod.IsEnabled) return;
            prefs.StatsPeriod = statsPeriod.SelectedIndex;
            SavePreferences();
            Run(() => Browse("Listening stats"));
        };
        header.Margin = new Thickness(0,10,0,6);
        sortBy.SelectionChanged += (_,_) => { if (tiles.Visibility == Visibility.Visible) { SavePreferences(); Filter(); } };
        var actions = new ScrollViewer { Content = tools, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var toolbar = actions;
        toolbar.Margin = new Thickness(0,4,0,5);
        var body = Layout(true,(top,false),(resumeBanner,false),(header,false),(groups,false),(toolbar,false),
            (new Grid { Children = { BuildArtistArea(BuildTable()),tiles,home,empty,specialPage,
                new Border { Height = 96, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false,
                    Background = footerFade }
            } },true));
        body.RowSpacing = 3;
        body.Margin = new Thickness(32,12,20,0);
        var sidebar = Sidebar();
        ApplyRows();
        var detail = new Grid { Children = { body,PlayerBar(),suggestions } };
        detail.SizeChanged += (_,args) => SizeSuggestions(args.NewSize.Width,args.NewSize.Height);
        var main = Layout(false,(sidebar,false),(detail,true));
        main.SizeChanged += (_,e) =>
        {
            bool compact = e.NewSize.Width < 950;
            sidebar.Width = compact ? 68 : 210;
            foreach (var b in links.Values)
                if (b.Content is StackPanel row)
                {
                    row.Children[1].Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
                    ToolTipService.SetToolTip(b,compact ? AutomationProperties.GetName(b) : null);
                }
            search.Width = Math.Clamp(e.NewSize.Width*.42,165,400);
            body.Margin = new Thickness(compact ? 18 : 32,12,compact ? 12 : 20,0);
        };
        main.ColumnSpacing = 0;
        var shell = main;
        AutomationProperties.SetAcceleratorKey(search,"Ctrl+F");
        BindWindowKey(shell,Windows.System.VirtualKey.F,GlobalSearch,Windows.System.VirtualKeyModifiers.Control);
        BindWindowKey(shell,Windows.System.VirtualKey.Left,GoBack,Windows.System.VirtualKeyModifiers.Menu);
        shell.Background = Palette.Page;
        using var bitmap = new System.Drawing.Bitmap(Path.Combine(AppContext.BaseDirectory,"icon.png"));
        var handle = bitmap.GetHicon();
        tray.Icon = System.Drawing.Icon.FromHandle(handle);
        AppWindow.SetIcon(Microsoft.UI.Win32Interop.GetIconIdFromIcon(handle));
        Closed += (_,_) => DestroyIcon(handle);
        return shell;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool DestroyIcon(nint icon);

    static string ClockTime(double value) => MusicTime.Clock(value);

    static void DescribeTime(Slider slider)
    {
        var label = slider.Maximum <= 1 ? "Playback position" :
            "Playback position, "+MusicTime.Spoken(slider.Value)+" of "+MusicTime.Spoken(slider.Maximum);
        if (AutomationProperties.GetName(slider) != label) AutomationProperties.SetName(slider,label);
    }

    void UpdatePlayerBar()
    {
        UpdateLiveLabel();
        playButton.Content = Playing ? pauseIcon : playIcon;
        DescribeTime(seek);
        elapsed.Text = ClockTime(seek.Value);
        length.Text = ClockTime(seek.Maximum <= 1 ? 0 : seek.Maximum);
    }

    static ScrollViewer Marquee(TextBlock label)
    {
        var viewport = new ScrollViewer { Content = label, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, IsHitTestVisible = false };
        var clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        long start = 0;
        void Restart()
        {
            clock.Stop();
            viewport.ChangeView(0,null,null,true);
            if (viewport.IsLoaded && viewport.ScrollableWidth > 1 && new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
            {
                start = Environment.TickCount64;
                clock.Start();
            }
        }
        clock.Tick += (_,_) =>
        {
            var offset = (Environment.TickCount64-start-1600)*.03;
            if (offset > viewport.ScrollableWidth+52) Restart();
            else if (offset > 0) viewport.ChangeView(Math.Min(offset,viewport.ScrollableWidth),null,null,true);
        };
        viewport.Loaded += (_,_) => Restart();
        viewport.Unloaded += (_,_) => clock.Stop();
        viewport.SizeChanged += (_,_) => Restart();
        label.SizeChanged += (_,_) => Restart();
        return viewport;
    }

    Grid PlayerBar()
    {
        var background = Glyph("\uE8D6",16);
        background.Foreground = Accent;
        var frame = new Border { CornerRadius = new(5), Background = Palette.EmptyCover,
            Child = new Grid { Children = { background,art } } };
        current.FontWeight = FontWeights.SemiBold;
        current.Text = "Not playing";
        artist.FontSize = 12;
        artist.Text = "Select a song";
        var text = new StackPanel { Children = { Marquee(current),artist } };
        var expand = ActionButton("Now Playing",OpenNow);
        expand.Background = Clear;
        expand.BorderThickness = expand.Padding = new Thickness(0);
        expand.Content = Layout(false,(frame,false),(text,true));
        expand.CornerRadius = new(6);
        expand.HorizontalAlignment = expand.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Hint(expand,"Now Playing");
        seek.Opacity = 0;
        seek.Height = 22;
        seek.Margin = new Thickness(-6,-8,-6,-5);
        Hint(seek,"Seek");
        var progress = new Border { Height = 3, Background = Palette.Progress, CornerRadius = new(2) };
        var fill = new Border { HorizontalAlignment = HorizontalAlignment.Left, Height = 3, Background = Ink, Width = 0, CornerRadius = new(2) };
        void UpdateFill() => fill.Width = progress.ActualWidth * seek.Value / Math.Max(1,seek.Maximum);
        progress.SizeChanged += (_,_) => UpdateFill();
        seek.ValueChanged += (_,_) => UpdateFill();
        var scrub = new Grid { Height = 9, Children = { progress,fill,seek } };
        progressBar = scrub;
        live.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 6, Height = 6, Fill = Accent });
        var badge = Label("LIVE",10);
        badge.FontWeight = FontWeights.Bold;
        badge.Foreground = Accent;
        live.Children.Add(badge);
        live.Visibility = Visibility.Collapsed;
        live.Height = 20;
        live.Margin = new(0,0,9,0);
        live.HorizontalAlignment = HorizontalAlignment.Center;
        var expandLine = Layout(false,(expand,true),(live,false));
        expandLine.ColumnSpacing = 0;
        var track = Layout(true,(expandLine,false),(scrub,false));
        track.RowSpacing = 0;
        track.Margin = new Thickness(0,5,0,0);
        track.VerticalAlignment = VerticalAlignment.Center;
        var times = Row(elapsed,length);
        ToolTipService.SetToolTip(seek,times);
        var shuffle = libraryShuffle = IconButton(Glyph("\uE8B1"),"Shuffle upcoming songs",ShuffleUpcoming);
        var loop = IconButton(repeatGlyph,"Repeat off",() => repeat.SelectedIndex = (repeat.SelectedIndex+1)%3);
        repeat.SelectionChanged += (_,_) =>
        {
            repeatGlyph.Glyph = repeat.SelectedIndex == 2 ? "\uE8ED" : "\uE8EE";
            repeatGlyph.Foreground = Repeating ? Accent : Muted;
            Hint(loop,repeat.SelectedItem.ToString()!);
            QueueEdited();
        };
        playButton = IconButton(Glyph("\uE768"),"Play or pause",Toggle);
        playButton.Content = playIcon;
        var prev = IconButton(Glyph("\uE892"),"Previous",() => Play(position-1));
        var next = IconButton(Glyph("\uE893"),"Next",() => Play(position+1));
        prev.Content = TransportIcon("previous",17,Ink);
        next.Content = TransportIcon("next",17,Ink);
        var controls = Row(shuffle,prev,playButton,next,loop);
        player.Volume = volume.Value;
        volume.ValueChanged += (_, e) =>
        {
            player.Volume = e.NewValue;
            if (mixer != null) mixer.Volume = (float)e.NewValue;
            speaker.Glyph = e.NewValue == 0 ? "\uE74F" : "\uE767";
        };
        double previous = .8;
        var mute = IconButton(speaker,"Mute or unmute",() => { if (volume.Value > 0) { previous = volume.Value; volume.Value = 0; } else volume.Value = previous; });
        var levels = IconButton(Glyph("\uE9E9",15),"Volume",() => {});
        levels.Flyout = new Flyout { Content = Row(Glyph("\uE993",14),volume,Glyph("\uE995",14)) };
        var menu = IconButton(Glyph("\uE712",15),"Current song",() => {});
        menu.Click += (_,_) =>
        {
            if (NowTrack is Song song) SongActions(song).ShowAt(menu);
        };
        var visual = IconButton(Glyph("\uE9D2",15),"Visualizer (Ctrl+T)",OpenMilkDrop);
        var lyrics = IconButton(Glyph("\uE8F2",15),"Lyrics",() => { OpenNow(); now!.Panel(true); });
        var up = IconButton(Glyph("\uE90B",15),"Up Next",() => { OpenNow(); ToggleDrawer(now!); });
        var miniButton = IconButton(Glyph("\uE8A7",15),"MiniPlayer",MiniPlayer);
        EnableDrag(up);
        var right = Row(menu,lyrics,up,visual,miniButton,playbackOptions,mute,levels);
        controls.Spacing = right.Spacing = 2;
        foreach (var b in controls.Children.Concat(right.Children).OfType<Button>())
            b.Width = b.Height = 30;
        var grid = Layout(false,(controls,false),(track,true),(right,false));
        grid.VerticalAlignment = VerticalAlignment.Bottom;
        grid.Height = 54;
        grid.Margin = new Thickness(20,0,20,14);
        grid.Padding = new Thickness(16,0,12,0);
        grid.CornerRadius = new(27);
        grid.Background = playerSurface;
        grid.BorderThickness = new Thickness(1);
        grid.BorderBrush = playerOutline;
        grid.Shadow = new ThemeShadow();
        grid.Translation = new System.Numerics.Vector3(0,0,24);
        grid.SizeChanged += (_,e) =>
        {
            var w = e.NewSize.Width;
            menu.Visibility = shuffle.Visibility = loop.Visibility = w < 640 ? Visibility.Collapsed : Visibility.Visible;
            visual.Visibility = mute.Visibility = w < 750 ? Visibility.Collapsed : Visibility.Visible;
            levels.Visibility = lyrics.Visibility = up.Visibility = w < 445 ? Visibility.Collapsed : Visibility.Visible;
        };
        foreach (var slider in new[]{seek,volume})
        {
            slider.Resources["SliderTrackValueFill"] = Accent;
            slider.Resources["SliderThumbBackground"] = Accent;
        }
        return grid;
    }
}
