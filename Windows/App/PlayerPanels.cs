using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace MusicSync;

sealed partial class MainWindow
{
    sealed partial class PlayerView
    {
        public readonly Grid VisualLayer = new() { Visibility = Visibility.Collapsed, Background = Paint(0,0,0) };
        public readonly ScrollViewer Lines = new() { Visibility = Visibility.Collapsed, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
        Border? scrim;
        public FrameworkElement? Artwork;
        public FrameworkElement? Overlay;
        public bool Hovering;
        public long LastMove = Environment.TickCount64;
        public MilkDrop? Embedded;
        public int Frames => Embedded?.Frames ?? 0;
        readonly List<Button> lyricsRows = [];
        readonly TextBlock queueTitle = PlayerText("Up Next",18,true);
        Verses? verses;
        int lineIndex = -2, lyricRequest;
        public bool ShowingLyrics => Lines.Visibility == Visibility.Visible;

        Button? visualToggle;

        public Button VisualizerButton()
        {
            visualToggle = PlayerIcon("\uE9D2","Visualizer",ToggleVisuals,compact ? 15 : 18,compact);
            UpdateToggle();
            return visualToggle;
        }

        void UpdateToggle()
        {
            if (visualToggle == null) return;
            bool active = Embedded != null;
            SelectedButton(visualToggle,active);
            if (compact && !active) visualToggle.Background = Glass(32);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(visualToggle,active ? "On" : "Off");
            if (controlsPin != null) controlsPin.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        }

        public void CloseVisuals()
        {
            if (Embedded == null) return;
            Browser?.Close();
            Embedded.Changed = null;
            Embedded.Dispose();
            Embedded = null;
            UpdateToggle();
            StylePlaybackPanel(false);
            if (!compact) QueuePane.Background = new SolidColorBrush(Color.FromArgb(110,10,9,16));
            host.StopVisuals();
            VisualLayer.Visibility = Visibility.Collapsed;
            VisualLayer.Children.Clear();
            scrim = null;
            if (Artwork != null) Artwork.Visibility = Visibility.Visible;
        }

        public void ToggleVisuals()
        {
            if (Embedded != null) CloseVisuals();
            else
            {
                if (!compact && QueuePane.Visibility == Visibility.Visible) Panel(ShowingLyrics);
                RestoreVisuals();
            }
            if (compact)
            {
                host.prefs.MiniVisualizer = Embedded != null;
                host.SavePreferences();
            }
        }

        public void RestoreVisuals()
        {
            if (Embedded != null) return;
            try
            {
                var render = new MilkDrop(host.ReadVisualStereo, msg => {
                    host.status.Text = msg;
                    host.DispatcherQueue.TryEnqueue(CloseVisuals);
                },() => host.display?.State.Mode, () => host.preset,host.ChoosePreset) { Settings = host.prefs, Preferred = () => host.SongPreset, Warning = message => host.status.Text = message, Rejected = host.SkipBrokenPreset };
                host.StartVisuals();
                Embedded = render;
                UpdateToggle();
                StylePlaybackPanel(true);
                if (!compact) QueuePane.Background = new SolidColorBrush(Color.FromArgb(213,8,7,10));
                UpdateBackground();
                render.Changed = RefreshVisualizer;
                VisualLayer.Children.Add(render.Surface);
                if (!compact)
                {
                    scrim = new Border { Background = Shade((0,Color.FromArgb(80,0,0,0)),
                        (.38,Color.FromArgb(0,0,0,0)),(1,Color.FromArgb(84,0,0,0))),
                        OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(240) },
                        IsHitTestVisible = false };
                    VisualLayer.Children.Add(scrim);
                }
                VisualLayer.Children.Add(visualCaption);
                VisualLayer.Children.Add(lyricOverlay);
                VisualLayer.Children.Add(visualNotice);
                VisualLayer.Children.Add(performance);
                VisualLayer.Visibility = Visibility.Visible;
                if (Artwork != null) Artwork.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex) { CloseVisuals(); host.status.Text = ex.Message; }
        }

        public async void LoadLyrics()
        {
            int request = ++lyricRequest;
            verses = null;
            lyricsRows.Clear();
            lineIndex = -2;
            if (last == null) { Lines.Content = PlayerText("Choose a song to see lyrics",16); return; }
            if (host.station != null) { Lines.Content = PlayerText("Live radio",16); return; }
            if (last is DeviceSong) { Lines.Content = PlayerText("Lyrics aren’t available for this device track.",16); return; }
            Lines.Content = new ProgressRing { IsActive = true, Width = 32, Height = 32 };
            try
            {
                var song = last;
                var loaded = await host.CaptionLines(song);
                if (request != lyricRequest || host.now != this || last != song) return;
                if (loaded == null || loaded.Line.Length == 0)
                {
                    var find = ActionButton("Search LRCLIB",() => host.Run(async () =>
                    {
                        await host.LyricsFor(song,true);
                        if (host.now == this && last == song) LoadLyrics();
                    }));
                    if (host.prefs.LyricAccess == ServiceRule.Deny || host.prefs.UseLyricsService) find.Visibility = Visibility.Collapsed;
                    Lines.Content = new StackPanel { Spacing = 16, Children = { PlayerText("No lyrics on this server",16),find } };
                    return;
                }
                verses = loaded;
                var rows = new StackPanel { Spacing = 12, Margin = new Thickness(0,100,0,210) };
                foreach (var line in loaded.Line)
                {
                    var text = PlayerText(string.IsNullOrWhiteSpace(line.Value) ? "• • •" : line.Value,25,true);
                    text.TextWrapping = TextWrapping.Wrap;
                    text.TextTrimming = TextTrimming.None;
                    var button = ActionButton("",() =>
                    {
                        if (loaded.Seconds(line) is double seconds)
                            host.seek.Value = Math.Clamp(seconds,0,host.seek.Maximum);
                    });
                    button.Content = text;
                    button.Background = Clear;
                    button.BorderThickness = new Thickness(0);
                    button.HorizontalAlignment = HorizontalAlignment.Stretch;
                    button.HorizontalContentAlignment = HorizontalAlignment.Left;
                    button.Opacity = loaded.Synced ? .45 : 1;
                    lyricsRows.Add(button);
                    rows.Children.Add(button);
                }
                Lines.Content = rows;
                rows.Loaded += (_,_) => { lineIndex = -2; FollowLyrics(); };
            }
            catch (Exception ex) { if (request == lyricRequest) Lines.Content = PlayerText(ex.Message,14); }
        }

        void FollowLyrics()
        {
            if (!ShowingLyrics || verses?.Synced != true || lyricsRows.Count == 0) return;
            int index = verses.At(host.seek.Value+.25);
            if (index == lineIndex) return;
            if (lineIndex >= 0) lyricsRows[lineIndex].Opacity = .45;
            lineIndex = index;
            if (index < 0) { Lines.ChangeView(null,0,null); return; }
            var item = lyricsRows[index];
            item.Opacity = 1;
            var point = item.TransformToVisual((UIElement)Lines.Content).TransformPoint(new(0,0));
            Lines.ChangeView(null,Math.Max(0,point.Y+100-Lines.ViewportHeight*.35),null,false);
        }

        public void Panel(bool lyrics)
        {
            bool open = QueuePane.Visibility == Visibility.Collapsed || lyrics != ShowingLyrics;
            QueuePane.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            queueTools.Visibility = Upcoming.Visibility = lyrics ? Visibility.Collapsed : Visibility.Visible;
            Lines.Visibility = lyrics && open ? Visibility.Visible : Visibility.Collapsed;
            if (ShowingLyrics)
            {
                queueTitle.Text = "Lyrics";
                LoadLyrics();
            }
            else RefreshQueue();
        }

        void UpdateOverlay()
        {
            FollowLyrics();
            if (Overlay == null) return;
            bool idle = external?.Active != false && (compact ? host.prefs.AutoHideMini : Embedded != null) &&
                (Embedded == null || !host.prefs.KeepVisualControls) && !Hovering && !overDock && !menuOpen && !browsing &&
                Environment.TickCount64-LastMove > (Embedded == null ? 4000 : 2700);
            lyricOverlay.Layout(compact,!idle,0,
                PlaybackPanel.ActualHeight + (compact ? 6 : detached ? 23 : 74));
            if (scrim != null) scrim.Opacity = idle ? 0 : 1;
            Overlay.Opacity = idle ? 0 : 1;
            Overlay.IsHitTestVisible = !idle;
        }
    }
}
