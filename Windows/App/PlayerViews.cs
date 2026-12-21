using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Text;
using Windows.UI;
using Windows.System;

namespace MusicSync;

sealed partial class MainWindow
{
    static SolidColorBrush White => Paint(255,255,255);
    static SolidColorBrush Glass(byte alpha) => new(Color.FromArgb(alpha,255,255,255));
    static SolidColorBrush PlayerChrome => new(Color.FromArgb(180,14,14,18));

    internal static void PlayerCaption(Window window,bool dark = true)
    {
        dark |= Palette.Dark;
        var title = window.AppWindow.TitleBar;
        var background = dark ? Color.FromArgb(255,24,24,28) : Color.FromArgb(255,246,246,249);
        title.BackgroundColor = title.ButtonBackgroundColor = background;
        title.InactiveBackgroundColor = title.ButtonInactiveBackgroundColor = background;
        title.ForegroundColor = title.ButtonForegroundColor = dark ? White.Color : Ink.Color;
        title.InactiveForegroundColor = title.ButtonInactiveForegroundColor = dark ? Glass(182).Color : Muted.Color;
        title.ButtonHoverBackgroundColor = dark ? Color.FromArgb(255,53,53,57) : Color.FromArgb(255,226,226,231);
        title.ButtonHoverForegroundColor = dark ? White.Color : Ink.Color;
    }

    static TextBlock PlayerText(string value,double size,bool bold = false)
    {
        var label = Label(value,size);
        label.Foreground = bold ? White : Glass(196);
        label.FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal;
        return label;
    }

    static Button PlayerIcon(string glyph,string name,Action click,int size = 18,bool filled = false)
    {
        var b = IconButton(Glyph(glyph,size),name,click);
        b.Width = b.Height = size+20;
        b.Foreground = White;
        b.Background = filled ? Glass(32) : Clear;
        return b;
    }

    static Microsoft.UI.Xaml.Shapes.Path TransportIcon(string key,int size,SolidColorBrush color)
    {
        string data = key switch {
            "previous" => "M 12 0 L 0 8 L 12 16 Z M 24 0 L 12 8 L 24 16 Z",
            "next" => "M 0 0 L 12 8 L 0 16 Z M 12 0 L 24 8 L 12 16 Z",
            "pause" => "M 0 0 H 5 V 16 H 0 Z M 9 0 H 14 V 16 H 9 Z",
            _ => "M 0 0 L 14 8 L 0 16 Z"
        };
        var shape = (Microsoft.UI.Xaml.Shapes.Path)Microsoft.UI.Xaml.Markup.XamlReader.Load(
            $"<Path xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Data='{data}' Stretch='Uniform'/>");
        shape.Width = shape.Height = size;
        shape.Fill = color;
        return shape;
    }

    static LinearGradientBrush Shade(params (double Position,Color Tint)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = new(0,0), EndPoint = new(0,1) };
        foreach (var (position,tint) in stops) brush.GradientStops.Add(new GradientStop { Offset = position, Color = tint });
        return brush;
    }

    sealed partial class PlayerView
    {
        public readonly Grid Root = new() { RequestedTheme = ElementTheme.Dark, Background = Paint(24,22,32) };
        public readonly FontIcon Placeholder = Glyph("\uE8D6",54);
        public readonly Image Cover = new() { Stretch = Stretch.UniformToFill };
        public readonly StackPanel Detail;
        public readonly Grid Controls;
        public readonly ListView Upcoming = new() { SelectionMode = ListViewSelectionMode.Single };
        public readonly Grid QueuePane;
        public readonly Slider Scrub = new() { Height = 32, Minimum = 0, Maximum = 1 };
        public readonly Slider Level = new() { Width = 108, Maximum = 1, StepFrequency = .01 };
        readonly TextBlock song, artist;
        readonly TextBlock time = PlayerText("0:00",12), remaining = PlayerText("0:00",12);
        readonly Button toggle, loop, star, more, shuffle;
        readonly StackPanel transport;
        readonly Grid titleRow;
        readonly ScrollViewer marquee;
        readonly Microsoft.UI.Xaml.Shapes.Path playIcon, pauseIcon;
        readonly MainWindow host;
        readonly bool compact;
        Song? last;
        string? lastTitle;
        int lastPosition = -1;
        bool updating;

        public PlayerView(MainWindow host,bool compact)
        {
            this.host = host;
            this.compact = compact;
            song = PlayerText("",compact ? 17 : 19,true);
            artist = PlayerText("",compact ? 13 : 15);
            marquee = Marquee(song);
            marquee.SizeChanged += (_,e) =>
                song.MinWidth = Embedded != null && !compact ? e.NewSize.Width : 0;
            var copy = new StackPanel { Spacing = 2, Children = { marquee,artist } };
            star = PlayerIcon("\uEB51","Favorite",() =>
            {
                if (host.queue.ElementAtOrDefault(host.position) is Song track) host.Run(() => host.SetFavorite(track));
            },18,true);
            more = PlayerIcon("\uE712","Current song",() => {},15,true);
            more.Click += (_,_) => { if (last != null) Present(host.SongActions(last),more); };
            more.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            titleRow = Layout(false,(copy,true),(star,false),(more,false));
            var times = Layout(false,(time,true),(remaining,false));
            times.Margin = new Thickness(0,-5,0,0);
            Detail = new StackPanel { Children = { titleRow,Scrub,times } };
            Scrub.Margin = new Thickness(0,compact ? 1 : 7,0,0);
            Scrub.Resources["SliderTrackValueFill"] = White;
            Scrub.Resources["SliderThumbBackground"] = White;
            Level.Resources["SliderTrackValueFill"] = White;
            Hint(Scrub,"Seek");
            Hint(Level,"Volume");
            Scrub.ValueChanged += (_,e) => { if (!updating) host.seek.Value = e.NewValue; };
            Level.ValueChanged += (_,e) => { if (!updating) host.volume.Value = e.NewValue; };
            toggle = PlayerIcon("\uE768","Play or pause",host.Toggle,compact ? 21 : 26,true);
            var back = PlayerIcon("\uE892","Previous",() => host.Play(host.position-1),compact ? 18 : 22);
            var next = PlayerIcon("\uE893","Next",() => host.Play(host.position+1),compact ? 18 : 22);
            back.Content = TransportIcon("previous",compact ? 20 : 32,White);
            next.Content = TransportIcon("next",compact ? 20 : 32,White);
            playIcon = TransportIcon("play",compact ? 19 : 29,White);
            pauseIcon = TransportIcon("pause",compact ? 19 : 29,White);
            if (!compact) toggle.Background = Clear;
            loop = PlayerIcon("\uE8EE","Repeat",() => host.repeat.SelectedIndex = (host.repeat.SelectedIndex+1)%3);
            shuffle = PlayerIcon("\uE8B1","Shuffle upcoming songs",host.ShuffleUpcoming);
            transport = Row(shuffle,back,toggle,next,loop);
            transport.Spacing = compact ? 6 : 34;
            transport.HorizontalAlignment = HorizontalAlignment.Center;
            Controls = new Grid { Margin = new Thickness(0,compact ? 2 : 12,0,0), Children = { transport } };
            BuildPlaybackPanel();
            SetupQueue();
            var queueHeader = Layout(false,(queueTitle,true),
                (PlayerIcon("\uE711","Close queue",() => host.ToggleDrawer(this),14),false));
            QueuePane = Layout(true,(queueHeader,false),(queueTools,false),(new Grid { Children = { Upcoming,Lines } },true));
            QueuePane.Visibility = Visibility.Collapsed;
            QueuePane.Background = new SolidColorBrush(Color.FromArgb(150,10,9,16));
            QueuePane.Padding = new Thickness(16,12,16,12);
        }

        public void Update()
        {
            var track = host.NowTrack;
            if (last != track || lastTitle != host.current.Text || lastPosition != host.position)
            {
                lastPosition = host.position;
                last = track;
                lastTitle = host.current.Text;
                song.Text = track?.Title ?? lastTitle;
                artist.Text = track?.Label ?? host.artist.Text;
                Cover.Source = track is DeviceSong ? host.Cover(track) : track?.Cover is { Length: >0 } ? new BitmapImage(host.library!.CoverUri(host.server!,track.Cover,900)) : null;
                if (!compact && !detached) _ = host.TintPlayer(this,track);
                Placeholder.Glyph = host.station != null ? "\uE95A" : "\uE8D6";
                star.Visibility = track is null or DeviceSong || track.EpisodeId != "" || host.station != null || host.server!.PublicDemo ? Visibility.Collapsed : Visibility.Visible;
                ((FontIcon)star.Content).Glyph = track?.Favorite == true ? "\uEB52" : "\uEB51";
                if (ShowingLyrics) LoadLyrics(); else if (!detached) RefreshQueue();
            }
            mixBadge.Visibility = host.mixer?.IsMixing == true ? Visibility.Visible : Visibility.Collapsed;
            mixBadge.Text = host.mixMode == 3 ? "AutoMix" : "Crossfade";
            RefreshVisualizer();
            UpdateBackground();
            UpdateOverlay();
            updating = true;
            Scrub.Maximum = host.seek.Maximum;
            Scrub.Value = host.seek.Value;
            DescribeTime(Scrub);
            Level.Value = host.volume.Value;
            updating = false;
            Scrub.Visibility = host.station == null ? Visibility.Visible : Visibility.Collapsed;
            time.Text = host.station != null ? host.Playing ? "●  LIVE" : "RADIO" : ClockTime(Scrub.Value);
            remaining.Text = host.station != null ? "" : "−" + ClockTime(Scrub.Maximum <= 1 ? 0 : Scrub.Maximum-Scrub.Value);
            toggle.Content = host.Playing ? pauseIcon : playIcon;
            ((FontIcon)loop.Content).Glyph = host.repeat.SelectedIndex == 2 ? "\uE8ED" : "\uE8EE";
            loop.Foreground = host.Repeating ? Paint(255,108,148) : White;
            ApplyShuffle(shuffle,host.playback.Shuffled,true);
        }
    }

    PlayerView? now, small;
    Grid libraryShell = null!;
    Grid playerHost = null!;
    bool fullScreen, nowVisualizer;
    readonly DispatcherTimer playerClock = new() { Interval = TimeSpan.FromMilliseconds(200) };

    void ShuffleUpcoming()
    {
        playback.Shuffle(!playback.Shuffled);
        QueueEdited();
    }

    static void ApplyShuffle(Button button,bool enabled,bool dark)
    {
        if (button.Tag is bool old && old == enabled) return;
        button.Tag = enabled;
        button.Foreground = enabled ? dark ? Paint(255,108,148) : Accent : dark ? White : Ink;
        Hint(button,enabled ? "Turn shuffle off" : "Shuffle upcoming songs");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(button,enabled ? "On" : "Off");
    }

    void UpdateShuffle() => ApplyShuffle(libraryShuffle,playback.Shuffled,false);

    void ToggleDrawer(PlayerView view)
    {
        view.Panel(false);
        if (view == small && mini != null)
        {
            bool open = view.QueuePane.Visibility == Visibility.Visible;
            var w = mini.AppWindow.ClientSize.Width;
            if (mini.AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.IsResizable = true;
                mini.AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(w,
                    w+(open ? (int)(340*(mini.Content.XamlRoot?.RasterizationScale ?? 1)) : 0)));
                presenter.IsResizable = false;
            }
        }
    }

    void ToggleFullScreen()
    {
        fullScreen = !fullScreen;
        AppWindow.SetPresenter(fullScreen ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Overlapped);
    }

    void HideNow()
    {
        if (now == null) return;
        if (fullScreen) ToggleFullScreen();
        PlayerCaption(this,false);
        nowVisualizer = now.Embedded != null;
        now.CloseBackground();
        now.CloseVisuals();
        playerHost.Children.Remove(now.Root);
        now = null;
        libraryShell.Visibility = Visibility.Visible;
        if (small == null) playerClock.Stop();
    }

    void OpenNow()
    {
        if (now != null) return;
        PlayerCaption(this);
        var view = now = new PlayerView(this,false);
        var back = PlayerIcon("\uE711","Back to library",HideNow,18,true);
        back.Background = PlayerChrome;
        var title = new Grid();
        var volumeIcon = Glyph("\uE767",15);
        volumeIcon.Foreground = White;
        var sound = Row(volumeIcon,view.Level);
        sound.Background = PlayerChrome;
        sound.CornerRadius = new(22);
        sound.Padding = new Thickness(14,0,10,0);
        var miniButton = PlayerIcon("\uE8A7","MiniPlayer",MiniPlayer);
        var expand = PlayerIcon("\uE740","Full screen",ToggleFullScreen);
        miniButton.Background = expand.Background = PlayerChrome;
        var bar = Layout(false,(back,false),(title,true),(sound,false),(miniButton,false),(expand,false));
        view.TrackHover(bar);
        var artFrame = new Border { CornerRadius = new(16), Background = Glass(20), HorizontalAlignment = HorizontalAlignment.Center,
            Child = new Grid { Children = { view.Placeholder,view.Cover } } };
        view.Artwork = artFrame;
        var body = Layout(true,(artFrame,true),(view.PlaybackPanel,false));
        body.RowSpacing = 6;
        body.MaxWidth = 640;
        body.Margin = new Thickness(20,0,20,0);
        body.SizeChanged += (_,e) =>
        {
            double size = Math.Max(1,Math.Min(e.NewSize.Width,Math.Min(426,e.NewSize.Height-222)));
            artFrame.Width = artFrame.Height = size;
        };
        var settings = PlayerIcon("\uE713","Quick settings",() => {},17,true);
        settings.Background = PlayerChrome;
        settings.Click += (_,_) => view.ShowQuickSettings(settings);
        view.QuickSettings = settings;
        var switches = Layout(false,
            (PlayerIcon("\uE8F2","Lyrics",() => view.Panel(true)),false),
            (PlayerIcon("\uE90B","Up Next",() => ToggleDrawer(view)),false),
            (PlayerIcon("\uE714","Music video",() => { if (queue.ElementAtOrDefault(position) is Song song) Run(() => VideoFor(song)); }),false),
            (view.VisualizerButton(),false));
        switches.ColumnSpacing = 1;
        switches.Background = PlayerChrome;
        switches.CornerRadius = new(24);
        switches.Padding = new Thickness(5,0,5,0);
        var options = Layout(false,(Row(settings,view.ControlsPin()),false),(new Grid(),true),(switches,false));
        view.TrackHover(options);
        var center = Layout(true,(bar,false),(body,true),(options,false));
        center.Padding = new Thickness(24,14,24,16);
        center.RowSpacing = 2;
        view.QueuePane.Width = 420;
        view.Root.SizeChanged += (_,e) => view.QueuePane.Width = Math.Min(440,e.NewSize.Width*.41);
        // Keep the GPU viewport within the visible column. A queue drawn
        // over it would cut off the right side of the animated title.
        var stage = new Grid { Children = { view.VisualLayer,center } };
        var split = Layout(false,(stage,true),(view.QueuePane,false));
        split.ColumnSpacing = 0;
        view.AddBackground();
        view.Root.Children.Add(split);
        view.Overlay = center;
        center.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(240) };
        view.ConnectVisualizerKeys();
        BindWindowKey(view.Root,VirtualKey.Escape,() =>
        {
            if (view.Browser != null) view.Browser.Close();
            else if (fullScreen) ToggleFullScreen();
            else HideNow();
        });
        BindWindowKey(view.Root,VirtualKey.F11,() => { if (view.Browser == null) ToggleFullScreen(); });
        libraryShell.Visibility = Visibility.Collapsed;
        playerHost.Children.Add(view.Root);
        back.Focus(FocusState.Programmatic);
        if (nowVisualizer) view.RestoreVisuals();
        view.Update();
        playerClock.Start();
    }

    static void BindWindowKey(UIElement root,VirtualKey key,Action action,VirtualKeyModifiers modifiers = VirtualKeyModifiers.None)
    {
        // WinUI otherwise creates a shortcut tooltip over the entire window,
        // including blank space. Keep explicit hints on individual controls.
        root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        var shortcut = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        shortcut.Invoked += (_,args) => { args.Handled = true; action(); };
        root.KeyboardAccelerators.Add(shortcut);
    }
}
