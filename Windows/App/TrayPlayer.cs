using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Forms = System.Windows.Forms;

namespace MusicSync;

sealed partial class MainWindow
{
    TrayPlayer? trayPlayer;

    void ToggleTrayPlayer()
    {
        if (closed) return;
        if (trayPlayer != null) { trayPlayer.Close(); return; }
        try
        {
            var popover = trayPlayer = new TrayPlayer(this);
            popover.Closed += (_,_) => { if (trayPlayer == popover) trayPlayer = null; };
            if (Smoke.Background) popover.AppWindow.Show(false);
            else popover.Activate();
        }
        catch (Exception ex) { status.Text = ex.Message; trayPlayer?.Close(); }
    }

    sealed class TrayPlayer : Window
    {
        readonly MainWindow host;
        readonly DispatcherTimer pulse = new() { Interval = TimeSpan.FromMilliseconds(225) };
        readonly TextBlock song = Label("",16), detail = Label("",13,true);
        readonly TextBlock time = Label("",12,true), remaining = Label("",12,true);
        readonly Image cover = new() { Stretch = Stretch.UniformToFill };
        readonly Slider scrub = new() { Minimum = 0,Maximum = 1,Height = 28,StepFrequency = .25 };
        readonly Slider level = new() { Minimum = 0,Maximum = 1,Height = 30,StepFrequency = .01 };
        readonly StackPanel peek = new() { Spacing = 2 };
        readonly FontIcon star = Glyph("\uEB51",16), play = Glyph("\uE768",17);
        readonly Button favorite, toggle;
        readonly StackPanel body = new() { Spacing = 9, Padding = new(17,17,17,12) };
        readonly Grid elapsed;
        readonly System.Drawing.Point cursor = Forms.Cursor.Position;
        Song? previous;
        int position = -2;
        long revision = -1;
        bool updating,ended;

        public TrayPlayer(MainWindow host)
        {
            this.host = host;
            Title = "MusicSync · Tray player";
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.IsResizable = presenter.IsMaximizable = presenter.IsMinimizable = false;
                presenter.SetBorderAndTitleBar(false,false);
                presenter.IsAlwaysOnTop = !Smoke.Enabled;
            }
            AppWindow.IsShownInSwitchers = false;
            song.FontWeight = FontWeights.SemiBold;
            var art = new Grid { Width = 57,Height = 57,CornerRadius = new(8),Background = Palette.Placeholder,
                Children = { Glyph("\uE8D6",20),cover } };
            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center,Spacing = 3,Children = { song,detail } };
            favorite = IconButton(star,"Favorite current song",() => host.GlobalCommand("favorite"));
            body.Children.Add(Layout(false,(art,false),(labels,true),(favorite,false)));
            scrub.ValueChanged += (_,e) => { if (!updating) host.seek.Value = e.NewValue; };
            level.ValueChanged += (_,e) => { if (!updating) host.volume.Value = e.NewValue; };
            Hint(scrub,"Track position");
            Hint(level,"Tray volume");
            scrub.Resources["SliderTrackValueFill"] = level.Resources["SliderTrackValueFill"] = AccentFill;
            scrub.Resources["SliderThumbBackground"] = level.Resources["SliderThumbBackground"] = AccentFill;
            elapsed = Layout(true,(scrub,false),(Layout(false,(time,true),(remaining,false)),false));
            elapsed.RowSpacing = 0;
            body.Children.Add(elapsed);
            toggle = IconButton(play,"Play or pause",host.Toggle,true);
            var transport = Row(IconButton(Glyph("\uE892"),"Previous song",() => host.Play(host.position-1)),
                toggle,IconButton(Glyph("\uE893"),"Next song",() => host.Play(host.position+1)));
            transport.HorizontalAlignment = HorizontalAlignment.Center;
            transport.Spacing = 24;
            body.Children.Add(transport);
            body.Children.Add(Layout(false,(Glyph("\uE993",14),false),(level,true),(Glyph("\uE995",14),false)));
            body.Children.Add(peek);
            body.Children.Add(new Border { Background = Palette.Line,Height = 1 });
            var open = ActionButton("Open MusicSync",() => { Close(); host.ShowMain(); });
            open.HorizontalAlignment = HorizontalAlignment.Left;
            var quit = ActionButton("Quit",() => { Close(); host.Close(); });
            var mini = IconButton(Glyph("\uE8A7",15),"MiniPlayer",() => { Close(); host.MiniPlayer(); });
            body.Children.Add(Layout(false,(open,true),(mini,false),(quit,false)));
            var shell = new Border { Background = Palette.Tray,BorderThickness = new(1),BorderBrush = Palette.Line,
                Child = new ScrollViewer { Content = body,VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                RequestedTheme = host.playerHost.RequestedTheme };
            BindWindowKey(shell,Windows.System.VirtualKey.Escape,Close);
            Content = shell;
            shell.Loaded += (_,_) => Position();
            body.SizeChanged += (_,_) => Position();
            Activated += (_,args) =>
            {
                if (args.WindowActivationState == WindowActivationState.Deactivated && !Smoke.Background && !ended)
                    DispatcherQueue.TryEnqueue(() => { if (!ended) Close(); });
            };
            Closed += (_,_) => { ended = true; pulse.Stop(); };
            pulse.Tick += (_,_) => Update();
            Update();
            Position();
            pulse.Start();
        }

        void Position()
        {
            if (ended) return;
            var area = Forms.Screen.FromPoint(cursor).WorkingArea;
            double scale = body.XamlRoot?.RasterizationScale ?? host.playerHost.XamlRoot?.RasterizationScale ?? 1;
            int width = Math.Min((int)Math.Round(352*scale),area.Width-16);
            int height = Math.Min((int)Math.Ceiling((body.ActualHeight > 0 ? body.ActualHeight+3 : 310)*scale),area.Height-16);
            int x = Math.Clamp(cursor.X-width/2,area.Left+8,area.Right-width-8);
            int y = Math.Clamp(cursor.Y > area.Top+area.Height/2 ? cursor.Y-height-12 : cursor.Y+12,
                area.Top+8,area.Bottom-height-8);
            AppWindow.MoveAndResize(new(x,y,width,height));
        }

        void Update()
        {
            if (ended || host.closed) return;
            var current = host.NowTrack;
            if (current != previous || revision != host.playback.Revision || position != host.position)
            {
                revision = host.playback.Revision;
                position = host.position;
                previous = current;
                cover.Source = current == null ? null : host.Cover(current);
                song.Text = current?.Title ?? "Not playing";
                detail.Text = current?.Artist ?? "Choose music in MusicSync.";
                star.Glyph = current?.Favorite == true ? "\uEB52" : "\uEB51";
                star.Foreground = current?.Favorite == true ? Accent : Muted;
                favorite.Visibility = current is null or DeviceSong || current.EpisodeId != "" || host.station != null || host.server?.PublicDemo != false ?
                    Visibility.Collapsed : Visibility.Visible;
                elapsed.Visibility = current != null && host.station == null ? Visibility.Visible : Visibility.Collapsed;
                Peek();
            }
            play.Glyph = host.Playing ? "\uE769" : "\uE768";
            updating = true;
            scrub.Maximum = host.seek.Maximum;
            scrub.Value = host.seek.Value;
            DescribeTime(scrub);
            time.Text = ClockTime(scrub.Value);
            remaining.Text = "−"+ClockTime(Math.Max(0,scrub.Maximum-scrub.Value));
            level.Value = host.volume.Value;
            updating = false;
        }

        void Peek()
        {
            peek.Children.Clear();
            if (host.station == null && position >= 0)
                for (int i=position+1;i<Math.Min(position+6,host.queue.Count);i++)
                {
                    if (peek.Children.Count == 0)
                    {
                        var heading = Label("Up Next",14,true);
                        heading.FontWeight = FontWeights.SemiBold;
                        heading.Margin = new(3,0,0,5);
                        peek.Children.Add(heading);
                    }
                    int at = i;
                    long version = revision;
                    var item = host.queue[i];
                    var button = ActionButton("",() =>
                    {
                        if (host.playback.Revision != version || host.queue.ElementAtOrDefault(at) != item) return;
                        host.resume = 0;
                        host.Play(at);
                        Update();
                    });
                    var cover = new Border { CornerRadius = new(4),Width = 34,Height = 34,Background = Palette.Placeholder,
                        Child = new Image { Source = host.Cover(item),Stretch = Stretch.UniformToFill } };
                    var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center,
                        Children = { Label(item.Title,13),Label(item.Artist,12,true) } };
                    button.Content = Layout(false,(cover,false),(labels,true),(Label(item.Length,12,true),false));
                    button.HorizontalAlignment = button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                    button.Background = Clear;
                    button.BorderThickness = new(0);
                    button.Padding = new(4,4,7,4);
                    Hint(button,"Play "+item.Title);
                    peek.Children.Add(button);
                }
            peek.Visibility = peek.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
