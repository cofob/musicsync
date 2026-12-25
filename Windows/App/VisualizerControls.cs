using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;
using Windows.System;
using Windows.UI;

namespace MusicSync;

sealed partial class MainWindow
{
    void VisualStyle(int style)
    {
        prefs.VisualMode = style;
        if (display != null)
        {
            modeIndex = projection.Mode = style;
            SaveProjection();
            UpdateDisplay();
        }
        SavePreferences();
    }

    void ChangeInterval(int seconds)
    {
        prefs.VisualSeconds = seconds;
        foreach (var visual in PlaybackVisuals()) visual.RestartRotation();
        standalone?.RestartRotation();
        RestartProjectorTimer();
        SavePreferences();
    }

    void ToggleFavoritePreset(string name)
    {
        if (!prefs.FavoritePresets.Add(name)) prefs.FavoritePresets.Remove(name);
        if (prefs.RotateFavorites)
        {
            if (prefs.FavoritePresets.Count == 0) prefs.RotateFavorites = false;
            RefreshRotation();
        }
        SavePreferences();
    }

    [DllImport("MilkDropCore",CallingConvention=CallingConvention.Cdecl)]
    static extern void md_set_compat(int mode);

    void ApplyCompat()
    {
        try { md_set_compat(prefs.MilkDropCompat); }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException) { Smoke.Trace("Compatibility · "+ex.Message); }
    }

    void ChangeCompat(int mode)
    {
        prefs.MilkDropCompat = mode;
        ApplyCompat();
        foreach (var visual in PlaybackVisuals()) visual.LoadAgain();
        standalone?.LoadAgain();
        SavePreferences();
    }

    void ReloadPresets()
    {
        RefreshRotation();
        CheckPresets(true);
    }

    void RefreshRotation()
    {
        presetFiles = null;
        foreach (var visual in PlaybackVisuals()) visual.Reload();
        standalone?.Reload();
    }

    sealed partial class PlayerView
    {
        public readonly Border PlaybackPanel = new() { RequestedTheme = ElementTheme.Dark };
        readonly VisualizerLyrics lyricOverlay = new();
        readonly TextBlock visualNotice = new() {
            TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 15, FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxLines = 3,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Padding = new(12,6,12,7), Margin = new(15,66,15,0), Foreground = White, IsHitTestVisible = false };
        readonly TextBlock visualCaption = new() {
            TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 32, FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxLines = 3,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Margin = new(25), Foreground = White, IsHitTestVisible = false };
        readonly Button[] modeButtons = new Button[3];
        readonly StackPanel styles = Row();
        Button styleMenu = null!, presets = null!, overlayLyrics = null!, full = null!;
        StackPanel presetButtons = null!;
        Grid visualBar = null!;
        bool detached, overDock, menuOpen, browsing;
        MenuFlyout? openMenu;
        int previousMode = -1;
        string? announced, lastPreset;
        int lastCaption = -1;
        long announcementEnd;

        static Button VisualButton(string title,string? glyph,Action action)
        {
            var b = ActionButton(title,action);
            b.CornerRadius = new(16);
            b.Background = Clear;
            b.Foreground = White;
            b.FontSize = 13;
            b.FontWeight = FontWeights.SemiBold;
            b.Padding = new(10,4,10,5);
            b.Height = 30;
            b.MinWidth = 0;
            b.BorderThickness = new(0);
            b.VerticalAlignment = VerticalAlignment.Center;
            if (glyph != null) b.Content = Row(Glyph(glyph,14),new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold });
            Hint(b,title);
            return b;
        }

        static void SelectedButton(Button button,bool selected)
        {
            button.Background = selected ? White : Clear;
            button.Foreground = selected ? Paint(21,21,24) : White;
            button.Resources["ButtonForegroundPointerOver"] = selected ? Paint(21,21,24) : White;
            button.Resources["ButtonBackgroundPointerOver"] = selected ? Glass(225) : Glass(38);
            AutomationProperties.SetItemStatus(button,selected ? "Selected" : "");
        }

        void BuildPlaybackPanel()
        {
            styles.Background = Glass(29);
            styles.Spacing = 0;
            styles.CornerRadius = new(17);
            styles.Padding = new(2);
            for (int i=0; i<modeButtons.Length; i++)
            {
                int style = i;
                var button = modeButtons[i] = VisualButton(MilkDrop.Styles[i],null,() => PickStyle(style));
                button.FontSize = 12;
                styles.Children.Add(button);
            }
            styleMenu = VisualButton("Style",null,ShowStyles);
            var modes = new Grid { Children = {styles,styleMenu} };
            presets = VisualButton("Presets","\uE8B1",ShowPresets);
            Hint(presets,"Preset browser and options");
            presetButtons = Row(PlayerIcon("\uE76B","Previous preset",() => Step(-1),13),
                presets,PlayerIcon("\uE76C","Next preset",() => Step(1),13));
            presetButtons.Spacing = 0;
            overlayLyrics = PlayerIcon("\uE8F2","Show synced lyrics",() =>
            {
                host.prefs.VisualLyrics = !host.prefs.VisualLyrics;
                lastCaption = -1;
                if (!host.prefs.VisualLyrics) Embedded?.Announce("",0);
                host.SavePreferences();
                RefreshVisualizer();
            },15);
            full = PlayerIcon("\uE740","Full screen",FullScreen,14);
            var end = Row(overlayLyrics,full);
            end.Spacing = 2;
            visualBar = Layout(false,(modes,false),(new Grid(),true),(presetButtons,false),(end,false));
            visualBar.Margin = new(0,8,0,0);
            visualBar.ColumnSpacing = 6;
            visualBar.SizeChanged += (_,_) => FitVisualizer();
            var content = new StackPanel { Children = { Detail,Controls,visualBar } };
            PlaybackPanel.Child = content;
            PlaybackPanel.PointerEntered += (_,_) => { overDock = true; WakeOverlay(); };
            PlaybackPanel.PointerExited += (_,_) => { overDock = false; LastMove = Environment.TickCount64; };
            StylePlaybackPanel(false);
        }

        public void TrackHover(FrameworkElement controls)
        {
            controls.PointerEntered += (_,_) => { Hovering = true; WakeOverlay(); };
            controls.PointerExited += (_,_) => { Hovering = false; LastMove = Environment.TickCount64; };
        }

        public void WakeOverlay()
        {
            LastMove = Environment.TickCount64;
            if (Overlay != null) { Overlay.Opacity = 1; Overlay.IsHitTestVisible = true; }
            if (scrim != null) scrim.Opacity = 1;
        }

        void StylePlaybackPanel(bool visual)
        {
            bool card = visual && !compact;
            // A rounded WinUI border clips its children even when transparent.
            // Only the visualizer card has an inset around the title and controls.
            PlaybackPanel.CornerRadius = new(card ? 22 : 0);
            visualBar.Visibility = visual ? Visibility.Visible : Visibility.Collapsed;
            PlaybackPanel.Background = card ? new SolidColorBrush(Color.FromArgb(188,10,10,14)) : Clear;
            PlaybackPanel.BorderBrush = Glass(38);
            PlaybackPanel.BorderThickness = new(card ? 1 : 0);
            PlaybackPanel.MaxWidth = compact ? double.PositiveInfinity : card ? 640 : 440;
            PlaybackPanel.Padding = card ? new(18,12,18,12) : new(0);
            PlaybackPanel.Margin = card && !detached ? new(0,0,0,12) : new(0);
            Controls.Margin = new(0,compact ? 2 : card ? 5 : 12,0,0);
            song.FontSize = compact ? 17 : card ? 16 : 19;
            song.TextAlignment = card ? TextAlignment.Center : TextAlignment.Left;
            song.MinWidth = card ? marquee.ActualWidth : 0;
            artist.FontSize = card ? 13 : compact ? 13 : 15;
            artist.TextAlignment = card ? TextAlignment.Center : TextAlignment.Left;
            marquee.HorizontalContentAlignment = card ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            Scrub.Margin = new(2,compact || card ? 1 : 7,2,0);
            Grid.SetColumn(star,card ? 0 : 1);
            Grid.SetColumn((FrameworkElement)titleRow.Children[0],card ? 1 : 0);
            titleRow.ColumnDefinitions[0].Width = card ? new GridLength(38) : new(1,GridUnitType.Star);
            titleRow.ColumnDefinitions[1].Width = card ? new(1,GridUnitType.Star) : GridLength.Auto;
            titleRow.ColumnDefinitions[2].Width = card ? new GridLength(38) : GridLength.Auto;
            announced = lastPreset = null;
            previousMode = lastCaption = -1;
            if (!visual) artist.Text = last?.Label ?? host.artist.Text;
            FitVisualizer();
            WakeOverlay();
        }

        void FitVisualizer()
        {
            if (Embedded == null) { transport.Spacing = compact ? 6 : 34; return; }
            double w = visualBar.ActualWidth;
            bool narrow = w < 568;
            styles.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            styleMenu.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
            if (w < 292)
            {
                styleMenu.Content = Glyph("\uE9D2",15);
                presets.Content = Glyph("\uE8A9",15);
            }
            else
            {
                styleMenu.Content = MilkDrop.Styles[Embedded.Mode]+"  ▾";
                presets.Content = "Presets  ▾";
            }
            if (w >= 520)
            {
                overlayLyrics.Content = Row(Glyph("\uE8F2",14),new TextBlock { Text = "Lyrics", FontSize = 13 });
                overlayLyrics.Width = 82;
            }
            else { overlayLyrics.Content = Glyph("\uE8F2",15); overlayLyrics.Width = 34; }
            full.Visibility = compact || w < 262 ? Visibility.Collapsed : Visibility.Visible;
            transport.Spacing = compact ? 6 : Math.Clamp((w-218)/5,3,23);
        }

        void FullScreen()
        {
            if (detached) Embedded?.ToggleFullScreen();
            else if (!compact) host.ToggleFullScreen();
            WakeOverlay();
        }

        void PickStyle(int mode)
        {
            if (Embedded == null) return;
            host.VisualStyle(mode);
            RefreshVisualizer();
            WakeOverlay();
        }

        void Step(int delta)
        {
            if (Embedded == null) return;
            if (Embedded.Mode == 2) Embedded.Step(delta);
            else Embedded.Palette = Math.Max(0,Embedded.Palette+delta);
            WakeOverlay();
        }

        public void Present(MenuFlyout menu,Button anchor)
        {
            if (menuOpen) return;
            menuOpen = true;
            openMenu = menu;
            void Closed(object? sender,object args)
            {
                menu.Closed -= Closed;
                openMenu = null;
                menuOpen = false;
                WakeOverlay();
            }
            menu.Closed += Closed;
            menu.ShowAt(anchor,new FlyoutShowOptions { Placement = FlyoutPlacementMode.Top });
        }

        static void Option(ICollection<MenuFlyoutItemBase> items,string name,Action action,string? glyph = null)
        {
            var item = new MenuFlyoutItem { Text = name, KeyboardAcceleratorTextOverride = name switch {
                "Browse presets…" => "B","Random preset" => "R",_ => "" } };
            if (glyph != null) item.Icon = Glyph(glyph);
            item.Click += (_,_) => action();
            items.Add(item);
        }

        static void Check(ICollection<MenuFlyoutItemBase> items,string name,bool value,Action<bool> apply,string key = "")
        {
            var item = new ToggleMenuFlyoutItem { Text = name, IsChecked = value,KeyboardAcceleratorTextOverride = key };
            item.Click += (_,_) => apply(item.IsChecked);
            items.Add(item);
        }

        void ShowStyles()
        {
            if (Embedded == null) return;
            var menu = new MenuFlyout();
            for (int i=0;i<3;i++)
            {
                int mode = i;
                Check(menu.Items,MilkDrop.Styles[i],Embedded.Mode == i,_ => PickStyle(mode));
            }
            Present(menu,styleMenu);
        }

        public Button? QuickSettings;

        void RotationOptions(ICollection<MenuFlyoutItemBase> options)
        {
            var cycle = new MenuFlyoutSubItem { Text = "Change presets", Icon = Glyph("\uE916") };
            int schedule = external != null && host.prefs.VisualParts ? 1 : host.prefs.VisualChange;
            Check(cycle.Items,"Never",schedule == 0,_ => host.ChangePresetSchedule(0));
            Check(cycle.Items,$"Every {(host.prefs.VisualSeconds == 0 ? 20 : host.prefs.VisualSeconds)} seconds",
                schedule == 1,_ => host.ChangePresetSchedule(1));
            if (external == null)
            {
                Check(cycle.Items,"With song parts",schedule == 2,_ => host.ChangePresetSchedule(2));
                Check(cycle.Items,"Match the mood",schedule == 3,_ => host.ChangePresetSchedule(3));
            }
            cycle.Items.Add(new MenuFlyoutSeparator());
            var intervals = new MenuFlyoutSubItem { Text = "Timer interval" };
            foreach (int seconds in UserPreferences.PresetIntervals.Where(s => s > 0))
                Check(intervals.Items,$"{seconds} seconds",host.prefs.VisualSeconds == seconds,_ => host.ChangeInterval(seconds));
            cycle.Items.Add(intervals);
            options.Add(cycle);
        }

        void FlashOptions(ICollection<MenuFlyoutItemBase> options)
        {
            Check(options,"Reduce flashing",host.prefs.FilterFlashing,host.FilterPresets);
            Check(options,"Limit brightness changes",host.prefs.ReduceFlashing,on =>
            {
                host.prefs.ReduceFlashing = on;
                host.SavePreferences();
            });
        }

        public void ShowQuickSettings(Button anchor)
        {
            var menu = new MenuFlyout();
            var options = menu.Items;
            var background = new MenuFlyoutSubItem { Text = "Background", Icon = Glyph("\uE91B") };
            for (int i=0;i<UserPreferences.Backgrounds.Length;i++)
            {
                int choice = i;
                Check(background.Items,UserPreferences.Backgrounds[i],host.prefs.PlayerBackground == i,_ =>
                {
                    if (Embedded != null) CloseVisuals();
                    host.ChangeBackground(choice);
                    UpdateBackground();
                });
            }
            options.Add(background);
            options.Add(new MenuFlyoutSeparator());
            var style = new MenuFlyoutSubItem { Text = "Visualizer style", Icon = Glyph("\uE9D2") };
            for (int i=0;i<MilkDrop.Styles.Length;i++)
            {
                int mode = i;
                Check(style.Items,MilkDrop.Styles[i],(Embedded?.Mode ?? host.prefs.VisualMode) == i,_ =>
                {
                    host.VisualStyle(mode);
                    if (Embedded == null && Backdrop == null) ToggleVisuals();
                });
            }
            options.Add(style);
            RotationOptions(options);
            Option(options,"Browse presets…",() =>
            {
                host.VisualStyle(2);
                if (Embedded == null) ToggleVisuals();
                BrowsePresets();
            },"\uE8A9");
            Option(options,"Next preset",() =>
            {
                host.VisualStyle(2);
                if (Embedded == null && Backdrop == null) ToggleVisuals();
                else (Embedded ?? Backdrop)?.NextPreset();
            });
            Check(options,"Show synced lyrics",host.prefs.VisualLyrics,on =>
            {
                host.prefs.VisualLyrics = on;
                host.SavePreferences();
                RefreshVisualizer();
            });
            FlashOptions(options);
            DisplayOptions(options);
            Option(options,"Open visualizer window",host.OpenMilkDrop,"\uE8A7");
            options.Add(new MenuFlyoutSeparator());
            Option(options,"Audio and equalizer…",() => host.OpenPreferences(SettingsPage.Playback),"\uE767");
            Option(options,"Sleep timer…",() => host.Run(host.Sleep),"\uE708");
            Option(options,"Android projector…",() => host.OpenPreferences(SettingsPage.Projector),"\uE7F4");
            Present(menu,anchor);
        }

        readonly Border performance = new() {
            IsHitTestVisible = false, Margin = new(20,66,20,0), Padding = new(10,6,10,6), CornerRadius = new(9),
            Visibility = Visibility.Collapsed, Background = new SolidColorBrush(Color.FromArgb(195,10,10,14)),
            Child = PlayerText("",12,true), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        Button? controlsPin;

        public Button ControlsPin()
        {
            controlsPin ??= PlayerIcon("\uE718","Keep controls visible (P)",() => KeepControls(!host.prefs.KeepVisualControls),15,true);
            controlsPin.Visibility = Embedded != null ? Visibility.Visible : Visibility.Collapsed;
            UpdateVisualOptions();
            return controlsPin;
        }

        void KeepControls(bool keep)
        {
            host.prefs.KeepVisualControls = keep;
            host.SavePreferences();
            WakeOverlay();
            UpdateVisualOptions();
        }

        void Metrics(bool show)
        {
            host.prefs.VisualMetrics = show;
            host.SavePreferences();
            UpdateVisualOptions();
        }

        void UpdateVisualOptions()
        {
            if (Embedded is not { } visual) return;
            bool keep = host.prefs.KeepVisualControls;
            if (controlsPin != null && !Equals(controlsPin.Tag,keep))
            {
                controlsPin.Tag = keep;
                controlsPin.Background = keep ? AccentFill : PlayerChrome;
                ((FontIcon)controlsPin.Content).Glyph = keep ? "\uE77A" : "\uE718";
                Hint(controlsPin,keep ? "Auto-hide controls (P)" : "Keep controls visible (P)");
                AutomationProperties.SetItemStatus(controlsPin,keep ? "Pinned" : "Auto-hide");
            }
            bool metrics = host.prefs.VisualMetrics && visual.Statistics.Length > 0;
            performance.Visibility = metrics ? Visibility.Visible : Visibility.Collapsed;
            if (metrics && performance.Child is TextBlock label)
            {
                var parts = visual.Statistics.Split("  ·  ");
                var text = string.Join("  ·  ",parts.Take(compact ? 2 : 3));
                if (label.Text != text) label.Text = text;
            }
        }

        void DisplayOptions(ICollection<MenuFlyoutItemBase> options)
        {
            Check(options,"Keep controls visible",host.prefs.KeepVisualControls,KeepControls,"P");
            Check(options,"Show frame rate",host.prefs.VisualMetrics,Metrics,"I");
        }

        void ShowPresets()
        {
            if (Embedded is not { } visual) return;
            var menu = new MenuFlyout();
            var options = menu.Items;
            Option(options,"Browse presets…",BrowsePresets,"\uE8A9");
            if (visual.Current is { } path)
            {
                string name = Path.GetFileNameWithoutExtension(path);
                bool favorite = host.prefs.FavoritePresets.Contains(name);
                Option(options,favorite ? "Remove preset from favorites" : "Add preset to favorites",
                    () => host.ToggleFavoritePreset(name),favorite ? "\uE735" : "\uE734");
            }
            if (host.prefs.FavoritePresets.Count > 0)
                Check(options,"Rotate favorites only",host.prefs.RotateFavorites,on =>
                {
                    host.prefs.RotateFavorites = on;
                    host.RefreshRotation();
                    host.SavePreferences();
                });
            Option(options,"Random preset",visual.RandomPreset,"\uE8B1");
            options.Add(new MenuFlyoutSeparator());
            RotationOptions(options);
            if (external == null) Check(options,"Announce songs",host.prefs.AnnounceSongs,on =>
            {
                host.prefs.AnnounceSongs = on;
                host.SavePreferences();
                if (on) announced = null; else visual.Announce("",0);
            });
            FlashOptions(options);
            Check(options,"Include broken presets",host.prefs.ShowBrokenPresets,host.IncludeBroken);
            DisplayOptions(options);
            if (visual.Skipped.Count > 0) options.Add(new MenuFlyoutItem {
                Text = visual.Skipped.Count == 1 ? "1 preset could not load" : $"{visual.Skipped.Count} presets could not load",
                IsEnabled = false });
            options.Add(new MenuFlyoutSeparator());
            Option(options,"Import presets and textures…",async () =>
            {
                try { await host.ImportPresets(detached ? visual.Host! : compact ? host.mini! : host); }
                catch (Exception ex) { host.status.Text = ex.Message; }
            },"\uE8E5");
            Option(options,"Show presets folder",async () =>
            {
                var folder = Directory.CreateDirectory(MilkDrop.UserPresets);
                await Launcher.LaunchFolderPathAsync(folder.FullName);
            },"\uE838");
            Option(options,"Visualizer settings…",() => host.OpenPreferences(SettingsPage.Visualizer),"\uE713");
            Present(menu,presets);
        }

        void RefreshVisualizer()
        {
            if (Embedded is not { } visual) return;
            UpdateVisualOptions();
            if (external == null) host.FollowMusic();
            var mode = visual.Mode;
            var file = visual.Current;
            string feedback = visual.Waiting ? PresetCatalog.Busy ? "Checking presets for flashing…" :
                "No checked presets are available. Review Reduce flashing in Visualizer settings." :
                Environment.TickCount64 < visual.NoticeEnd ? visual.Notice ?? "" : "";
            if (visualNotice.Text != feedback)
            {
                visualNotice.Text = feedback;
                visualNotice.Visibility = feedback.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            if (previousMode != mode || file != lastPreset)
            {
                if (previousMode != mode)
                {
                    if (mode != 2) visual.Announce("",0);
                    lyricOverlay.Update(null,-1);
                    lastCaption = -1;
                    for (int i=0;i<3;i++) SelectedButton(modeButtons[i],mode == i);
                    presetButtons.Visibility = mode == 2 ? Visibility.Visible : Visibility.Collapsed;
                    Hint(styleMenu,"Visualizer style · "+MilkDrop.Styles[mode]);
                    FitVisualizer();
                }
                previousMode = mode;
                lastPreset = file;
                if (visual.Host != null)
                    visual.Host.Title = file == null ? "MusicSync · "+MilkDrop.Styles[mode] :
                        Path.GetFileNameWithoutExtension(file)+"   ·   MilkDrop";
            }
            if (external != null)
            {
                if (visual.Host != null)
                {
                    string label = external.Active ? capturingMicrophone ? "Microphone" : "System audio" : "Standalone visualizer";
                    var name = "MusicSync · "+label+" · "+(Path.GetFileNameWithoutExtension(file) ?? MilkDrop.Styles[mode]);
                    if (visual.Host.Title != name) visual.Host.Title = name;
                }
                return;
            }
            if (!compact)
            {
                string detail = string.Join("  ·  ",new[] { host.mixer?.IsMixing == true ? "AutoMix" : null,
                    last?.Artist,Path.GetFileNameWithoutExtension(file) }.Where(s => !string.IsNullOrWhiteSpace(s)));
                if (artist.Text != detail) artist.Text = detail;
            }
            if (last == null && song.Text.Length == 0) song.Text = "Not Playing";
            bool lyrics = !ShowingLyrics && host.prefs.VisualLyrics;
            if (overlayLyrics.IsEnabled == ShowingLyrics)
            {
                overlayLyrics.IsEnabled = !ShowingLyrics;
                Hint(overlayLyrics,ShowingLyrics ? "Lyrics are open in the side panel" : "Show synced lyrics");
            }
            if (overlayLyrics.Tag is not bool active || active != lyrics)
            {
                SelectedButton(overlayLyrics,lyrics);
                overlayLyrics.Tag = lyrics;
                if (!lyrics) visual.Announce("",0);
            }
            var stamp = last?.Id ?? "";
            if (announced != stamp)
            {
                announced = stamp;
                lastCaption = -1;
                visualCaption.Text = "";
                lyricOverlay.Update(null,-1);
                if (host.prefs.AnnounceSongs && last != null)
                {
                    var text = string.Join(" - ",new[] { last.Artist,last.Title }.Where(t => !string.IsNullOrWhiteSpace(t)));
                    if (mode == 2) visual.Announce(text);
                    else
                    {
                        announcementEnd = Environment.TickCount64+4000;
                        ApplyFont(visualCaption,host.prefs.AnnouncementFont,32,FontWeights.SemiBold);
                        visualCaption.Text = text;
                    }
                }
            }
            if (lyrics && last != null && host.captionSong != last) _ = host.LoadCaptions(last);
            var lines = host.captions;
            int row = lyrics && host.captionSong == last && lines?.Synced == true ? lines.At(host.seek.Value+.25) : -1;
            if (lastCaption != row)
            {
                lastCaption = row;
                string text = row < 0 ? "" : lines!.Line[row].Value;
                visualCaption.Text = "";
                lyricOverlay.Use(host.prefs.LyricFont);
                lyricOverlay.Update(mode == 2 ? null : lines,row);
                if (mode == 2) visual.Announce(text,row < 0 ? 0 : CaptionDuration(lines!,row),true);
            }
            if (mode == 2 || row < 0 && Environment.TickCount64 > announcementEnd) visualCaption.Text = "";
        }

        public void ConnectVisualizerKeys()
        {
            Root.PointerMoved += (_,_) => WakeOverlay();
            Root.PointerPressed += (_,_) => WakeOverlay();
            Root.PreviewKeyDown += (_,args) =>
            {
                WakeOverlay();
                if (Embedded == null || args.Handled || menuOpen || browsing ||
                    args.OriginalSource is TextBox or Slider or ListViewBase) return;
                foreach (var modifier in new[] { VirtualKey.Control,VirtualKey.Menu,VirtualKey.LeftWindows,VirtualKey.RightWindows })
                    if (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(modifier)
                        .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
                switch (args.Key)
                {
                    case VirtualKey.Left: Step(-1); break;
                    case VirtualKey.Right: Step(1); break;
                    case VirtualKey.F when !compact: FullScreen(); break;
                    case VirtualKey.B when Embedded.Mode == 2: BrowsePresets(); break;
                    case VirtualKey.R when Embedded.Mode == 2: Embedded.RandomPreset(); break;
                    case VirtualKey.P: KeepControls(!host.prefs.KeepVisualControls); break;
                    case VirtualKey.I: Metrics(!host.prefs.VisualMetrics); break;
                    case VirtualKey.Space when external != null && args.OriginalSource is not Button:
                        Embedded.NextPreset(); break;
                    case VirtualKey.Space when detached && args.OriginalSource is not Button:
                        host.Toggle(); break;
                    default: return;
                }
                args.Handled = true;
            };
            Root.ContextRequested += (_,args) =>
            {
                if (Embedded?.Mode != 2 || overDock || menuOpen || browsing || Hovering || args.Handled) return;
                for (var node = args.OriginalSource as DependencyObject; node != null; node = VisualTreeHelper.GetParent(node))
                {
                    if (node is ButtonBase or Slider or ListViewBase or TextBox) return;
                    if (node == Root) break;
                }
                args.Handled = true;
                WakeOverlay();
                ShowPresets();
            };
            Root.DoubleTapped += (_,args) =>
            {
                if (Embedded == null || compact || overDock || menuOpen || browsing) return;
                for (var node = args.OriginalSource as DependencyObject; node != null; node = VisualTreeHelper.GetParent(node))
                {
                    if (node is ButtonBase or Slider or ListViewBase or TextBox) return;
                    if (node == Root) break;
                }
                FullScreen();
                args.Handled = true;
            };
        }

        public void ShowVisualizer(MilkDrop viewer,VisualInput? input = null)
        {
            detached = true;
            Embedded = viewer;
            StylePlaybackPanel(true);
            if (input != null) SetupInput(input);
            ConnectVisualizerKeys();
            Root.Background = Clear;
            Root.Children.Add(visualCaption);
            Root.Children.Add(lyricOverlay);
            Root.Children.Add(visualNotice);
            Root.Children.Add(performance);
            var settings = PlayerIcon("\uE713","Visualizer settings",() => host.OpenPreferences(SettingsPage.Visualizer),15,true);
            var speaker = Glyph("\uE767",15);
            speaker.Foreground = White;
            var volume = Row(speaker,Level);
            settings.Background = volume.Background = PlayerChrome;
            volume.CornerRadius = new(18);
            volume.Padding = new(12,0,9,0);
            if (input != null) volume.Visibility = Visibility.Collapsed;
            var top = Layout(false,(Row(settings,ControlsPin()),false),(new Grid(),true),(volume,false));
            top.VerticalAlignment = VerticalAlignment.Top;
            var layer = new Grid { Padding = new(22,18,22,20), Children = { top,PlaybackPanel } };
            PlaybackPanel.VerticalAlignment = VerticalAlignment.Bottom;
            layer.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(225) };
            Root.Children.Add(layer);
            if (activeMic != null) Root.Children.Add(activeMic);
            Overlay = layer;
            TrackHover(top);
            viewer.OnTick = () =>
            {
                if (host.closed) return;
                if (input == null) { host.UpdateTimeline(); Update(); }
                else { RefreshVisualizer(); UpdateOverlay(); }
            };
            viewer.Changed = RefreshVisualizer;
            viewer.Show(Root);
            if (viewer.Host != null)
                viewer.Host.AppWindow.SetIcon(Microsoft.UI.Win32Interop.GetIconIdFromIcon(host.tray.Icon!.Handle));
            if (input == null) Update(); else RefreshVisualizer();
        }
    }
}
