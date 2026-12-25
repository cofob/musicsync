using Microsoft.Windows.AppLifecycle;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Playback;
using Windows.Security.Credentials;

namespace MusicSync;

sealed partial class App : Application, IXamlMetadataProvider
{
    MainWindow? window;
    readonly Microsoft.UI.Xaml.XamlTypeInfo.XamlControlsXamlMetaDataProvider metadata = new();
    public IXamlType GetXamlType(Type type) => metadata.GetXamlType(type);
    public IXamlType GetXamlType(string name) => metadata.GetXamlType(name);
    public XmlnsDefinition[] GetXmlnsDefinitions() => metadata.GetXmlnsDefinitions();
    [STAThread]
    static void Main()
    {
        if (Smoke.Enabled) AppDomain.CurrentDomain.UnhandledException += (_,e) => Smoke.Log(e.ExceptionObject.ToString()!);
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Start(callback =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App();
        });
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        Smoke.Trace("Activation");
        Resources.MergedDictionaries.Add(new XamlControlsResources());
        var instance = AppInstance.FindOrRegisterForKey(Smoke.Enabled ? "smoke-" + Environment.ProcessId : Demo.Profile);
        if (!instance.IsCurrent)
        {
            await instance.RedirectActivationToAsync(AppInstance.GetCurrent().GetActivatedEventArgs());
            Exit();
            return;
        }
        if (Smoke.Enabled) UnhandledException += (_,e) => Smoke.Log(e.Exception.ToString());
        window = new MainWindow();
        Smoke.Trace("Window constructed");
        instance.Activated += (_, activation) => window.ActivateLink(activation);
        if (Smoke.Background) window.AppWindow.Show(false);
        else window.Activate();
    }
}

sealed partial class MainWindow : Window
{
    Demo? demo;
    static readonly string Root = Smoke.Enabled ? Smoke.Folder : Directory.CreateDirectory(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Demo.Profile)).FullName;
    readonly TextBox search = new() { PlaceholderText = "Search", Width = 260, CornerRadius = new(8), Padding = new Thickness(34,7,10,7) };
    readonly TextBlock heading = new() { FontSize = 32, FontWeight = Microsoft.UI.Text.FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock status = new() { FontSize = 12, Foreground = Muted, TextTrimming = TextTrimming.CharacterEllipsis, IsTextSelectionEnabled = true, MaxLines = 1 };
    readonly StackPanel tools = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    readonly ListView list = new() { SelectionMode = ListViewSelectionMode.Single };
    readonly GridView tiles = new() { Visibility = Visibility.Collapsed, IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.None };
    readonly PlaybackQueue playback = new();
    List<Song> queue => playback.Songs;
    readonly MediaPlayer player = new();
    readonly Image art = new() { Width = 34, Height = 34, Stretch = Stretch.UniformToFill };
    readonly TextBlock current = new() { Text = "MusicSync", FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock artist = new() { Opacity = .7, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly Slider seek = new() { Minimum = 0, Maximum = 1 };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly ComboBox repeat = new() { ItemsSource = new[] { "Repeat off","Repeat all","Repeat one" }, SelectedIndex = 0 };
    bool Repeating => repeat.SelectedIndex > 0;
    bool stopAfterSong;
    void FinishTrack()
    {
        if (station != null) { status.Text = "The radio stream ended."; player.Pause(); return; }
        SaveBookmark(true);
        if (stopAfterSong)
        {
            FinishHistory();
            stopAfterSong = false;
            Pause();
            StopMixer();
            player.Source = null;
            resume = 0;
            status.Text = "Sleep timer finished";
            return;
        }
        Play(repeat.SelectedIndex == 2 ? position : position+1);
    }
    readonly ComboBox groups = new() { MinWidth = 160, MaxWidth = 300 };
    Dictionary<string,List<Song>> sections = [];
    List<Song> songs = [], view = [];
    Server? server;
    Library? library;
    int position { get => playback.Position; set => playback.Position = value; }
    bool updating, busy;
    string page = "Songs";

    static Button ActionButton(string label, Action click)
    {
        var button = new Button { Content = label };
        button.Click += (_, _) => click();
        return button;
    }

    static StackPanel Row(params UIElement[] items)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        foreach (var item in items) panel.Children.Add(item);
        return panel;
    }

    static Grid Layout(bool vertical, params (FrameworkElement Element, bool Fill)[] items)
    {
        var grid = new Grid { RowSpacing = 10, ColumnSpacing = 12 };
        foreach (var (element, fill) in items)
        {
            var size = fill ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            if (vertical)
            {
                Grid.SetRow(element, grid.RowDefinitions.Count);
                grid.RowDefinitions.Add(new RowDefinition { Height = size });
            }
            else
            {
                Grid.SetColumn(element, grid.ColumnDefinitions.Count);
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = size });
            }
            grid.Children.Add(element);
        }
        return grid;
    }

    public MainWindow()
    {
        Smoke.Trace("Window constructor");
        Title = Demo.Preview ? "MusicSync · Navidrome preview" : Demo.Public ? "MusicSync · Navidrome public demo" : Demo.Enabled ? "MusicSync · Local demo" : "MusicSync";
        SystemBackdrop = new MicaBackdrop();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1240, 820));
        LoadPreferences();
        var body = BuildShell();
        libraryShell = body;
        playerHost = new Grid { Children = { body } };
        Content = playerHost;
        playerHost.AddHandler(UIElement.PointerPressedEvent,new Microsoft.UI.Xaml.Input.PointerEventHandler((_,args) =>
        {
            if (suggestions.Visibility != Visibility.Visible) return;
            var target = args.OriginalSource as DependencyObject;
            while (target != null && target != suggestions && target != search) target = VisualTreeHelper.GetParent(target);
            if (target == null) HideSuggestions();
        }),true);
        playerHost.ActualThemeChanged += (_,_) => ApplyTheme();
        playerHost.Loaded += (_,_) => ApplyTheme();
        SetTheme(prefs.Theme);
        playerHost.PreviewKeyDown += (_,args) =>
        {
            // OEM comma has no named WinRT VirtualKey and cannot be formatted
            // by KeyboardAccelerator on all Windows keyboard layouts.
            if (!Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
            if ((int)args.Key == 0xbc) { args.Handled = true; OpenPreferences(); }
            else if (args.Key == Windows.System.VirtualKey.T)
            {
                args.Handled = true;
                if (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift)
                    .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) OpenStandalone();
                else OpenMilkDrop();
            }
        };
        playerClock.Tick += (_,_) =>
        {
            UpdateTimeline();
            now?.Update();
            small?.Update();
        };
        seek.ValueChanged += (_, e) =>
        {
            if (!updating) recorder?.Seek(e.NewValue);
            if (!updating && mixer != null) mixer.Position = e.NewValue;
            else if (!updating && player.PlaybackSession.CanSeek)
                player.PlaybackSession.Position = TimeSpan.FromSeconds(e.NewValue);
        };
        PresetCatalog.Changed += MeasurementsChanged;
        Projector.DrawTitle = TitleImage.Png;
        RestoreAudio();
        EnableMediaKeys();
        timer.Tick += (_, _) =>
        {
            Tick();
            HandoffTick();
            DownloadTick();
            MirrorTick();
            FollowMusic();
            UpdateDisplay();
            UpdateTimeline();
            UpdateMediaKeys();
        };
        player.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (closed || player.Source == null) return;
            player.PlaybackSession.PlaybackRate = station != null ? 1 : playbackSpeed;
            if (resume > 0 && player.PlaybackSession.CanSeek) player.PlaybackSession.Position = TimeSpan.FromSeconds(resume);
            resume = 0;
        });
        player.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!closed && player.Source != null && mixer == null) FinishTrack();
        });
        player.MediaFailed += (_, e) => DispatcherQueue.TryEnqueue(() => status.Text = "Playback failed: " + e.Error);
        Closed += (_, args) => { closed = true; stopMirror?.Cancel(); windowsShare?.Close(); StopSearch(); CloseSpecialPage(); FinishHistory(); PresetCatalog.Changed -= MeasurementsChanged; PresetCatalog.Cancel(); PresetCompiler.Stop(); CancelAnalysis(); preferences?.Close(); timer.Stop(); playerClock.Stop(); now?.CloseBackground(); now?.CloseVisuals(); milk?.Close(); standalone?.Close(); if (transport != null) transport.IsEnabled = false; if (demo != null) _ = demo.Stop(); StopDownloads(); SavePlayback(); SavePreferences(); StopMixer(); player.Dispose(); _ = DisconnectRemote(); _ = StopDisplay(); };
        timer.Start();
        Smoke.Trace("Desktop integration");
        Desktop();
        body.Loaded += Start;
    }

    void UpdateTimeline()
    {
        updating = true;
        seek.Maximum = Math.Max(1, mixer?.Duration ?? player.PlaybackSession.NaturalDuration.TotalSeconds);
        seek.Value = mixer?.Position ?? player.PlaybackSession.Position.TotalSeconds;
        if (positionTrack != null && (mixer != null || player.Source != null) && seek.Maximum > 1)
            checkpoint = seek.Value;
        ObserveHistory(seek.Value);
        updating = false;
        UpdatePlayerBar();
    }

    async void Start(object sender, RoutedEventArgs args)
    {
        ((FrameworkElement)sender).Loaded -= Start;
        await Task.Yield();
        PresetCompiler.Initialize();
        ApplyCompat();
        if (!Smoke.Enabled) _ = Task.Run(ClearOldShares);
        if (Smoke.Projectors) { await ProjectorSmoke(); return; }
        if (Smoke.GpuOnly) { await RendererSmoke(); return; }
        if (Smoke.Enabled && !Demo.Public) { await SmokeTest(); return; }
        if (Demo.Public)
        {
            Run(async () =>
            {
                await Connect(Server.NavidromeDemo());
                await Refresh();
                await Browse(LaunchPage);
                status.Text = $"{songs.Count:N0} songs";
            });
            return;
        }
        if (Demo.Enabled)
        {
            Run(async () =>
            {
                demo = new Demo();
                await Connect(await demo.Start());
                await Refresh();
                await Browse(LaunchPage);
                status.Text = $"Local demo · {songs.Count} tracks · Double-click a song to play";
            });
            return;
        }
        if (projection.AutoConnect) foreach (var saved in projection.Receivers.Where(p => p.Enabled).ToArray())
        {
            try { EnableDisplay(saved.Host,saved); }
            catch (Exception ex) { status.Text = "Projector unavailable · " + ex.Message; }
        }
        Run(async () =>
        {
            var path = Path.Combine(Root, "account");
            if (!File.Exists(path)) { await Settings(); return; }
            try
            {
                var account = File.ReadAllLines(path);
                if (account.Length < 2) throw new InvalidDataException("Please enter your server and account.");
                var cred = new PasswordVault().Retrieve("MusicSync:" + account[0],account[1]);
                cred.RetrievePassword();
                await Connect(new Server(account[0],account[1],cred.Password),open:false);
            }
            catch (Exception ex)
            {
                OpenPreferences(SettingsPage.Server);
                preferences?.Error(ex);
                return;
            }
            if (Environment.GetCommandLineArgs().Contains("--server-settings")) OpenPreferences(SettingsPage.Server);
            if (songs.Count == 0)
            {
                await Browse("Songs");
                await Refresh();
            }
            else if (prefs.RefreshOnLaunch) _ = Refresh();
            await Browse(LaunchPage);
            await OpenLink(Link(AppInstance.GetCurrent().GetActivatedEventArgs()));
        });
    }

    async void Run(Func<Task> work)
    {
        if (busy) return;
        busy = true;
        try { await work(); }
        catch (Exception ex) { status.Text = ex.Message; }
        finally { busy = false; }
    }

    ContentDialog Dialog(string title,UIElement content,string primary)
    {
        var dialog = new ContentDialog { XamlRoot = Content.XamlRoot, RequestedTheme = playerHost.RequestedTheme, Title = title,
            Content = content,PrimaryButtonText = primary,CloseButtonText = "Close" };
        dialog.Resources["AccentButtonBackground"] = AccentFill;
        dialog.Resources["CheckBoxCheckBackgroundFillChecked"] = AccentFill;
        dialog.Resources["TextControlBorderBrushFocused"] = Accent;
        return dialog;
    }

    Task Settings()
    {
        OpenPreferences(SettingsPage.Server);
        return Task.CompletedTask;
    }

    async Task ChangeAccount(Server next,string url,string username,string password)
    {
        if (busy) throw new InvalidOperationException("A library operation is in progress. Try again when it finishes.");
        if (Demo.Public || Demo.Enabled) throw new InvalidOperationException("Open your personal profile to change accounts.");
        busy = true;
        try
        {
            if (server?.Account != next.Account)
            {
                if (mini != null) ShowMain();
                HideNow();
            }
            new PasswordVault().Add(new PasswordCredential("MusicSync:" + url,username,password));
            var path = Path.Combine(Root,"account");
            File.WriteAllLines(path+".tmp", [url,username]);
            File.Move(path+".tmp",path,true);
            await Connect(next);
            await Refresh();
            await Browse("Home");
        }
        finally { busy = false; }
    }

    async Task Connect(Server next,bool open = true)
    {
        await StopMirror();
        await DisconnectRemote();
        if (server != null) await StopDisplay();
        var db = new Library(Root,next);
        var cached = await Task.Run(db.Load);
        SavePlayback();
        FinishHistory();
        StopMixer();
        player.Pause();
        player.Source = null;
        if (transport != null) transport.IsEnabled = false;
        ClearRadio();
        manageRadio = false;
        stations = [];
        allowedRadioHosts.Clear();
        playback.Reset();
        repeat.SelectedIndex = 0;
        UpdateShuffle();
        deviceScope = false;
        server = next;
        server.RequestSeconds = prefs.Timeout;
        library = db;
        ResetSuggestions();
        InitializeMirror(db);
        playedEpisodes.Clear();
        bookmarks = new Bookmarks(next,db);
        loadingBookmarks = bookmarks.Load();
        StopDownloads();
        transfers = await Task.Run(() => new Transfers(db,next));
        resume = 0;
        navigation.Clear();
        images.Clear();
        collectionVersion++;
        lastArtist = null;
        collections = await Task.Run(db.Collections);
        playlistVersion++;
        playlists = await Task.Run(db.SavedPlaylists) ?? [];
        ShowPlaylistLinks();
        current.Text = "Not playing";
        artist.Text = "Select a song";
        art.Source = null;
        songs = cached;
        await LoadSmartLinks();
        RestorePlayback();
        ConfigureHandoff();
        DownloadRules();
        preferences?.AccountChanged();
        if (open) await Browse("Songs");
    }


}
