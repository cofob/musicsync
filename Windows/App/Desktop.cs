using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;
using System.Runtime.InteropServices;
using Windows.ApplicationModel.Activation;
using Forms = System.Windows.Forms;

namespace MusicSync;

sealed class Hotkeys : Forms.NativeWindow, IDisposable
{
    [DllImport("user32.dll")] static extern bool RegisterHotKey(nint hwnd,int id,uint modifiers,uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint hwnd,int id);
    readonly Dictionary<int,Action> actions = [];
    public HashSet<string> Taken { get; } = [];

    public Hotkeys(Dictionary<string,KeyChord> keys,Action<string> invoke)
    {
        CreateHandle(new Forms.CreateParams { Parent = (nint)(-3) });
        int id = 0;
        foreach (var (name,chord) in keys)
        {
            id++;
            if (!chord.Valid || !RegisterHotKey(Handle,id,0x4000u|(uint)chord.Modifiers,(uint)chord.Key))
                Taken.Add(name);
            else actions.Add(id,() => invoke(name));
        }
    }

    protected override void WndProc(ref Forms.Message message)
    {
        if (message.Msg == 0x312 && actions.TryGetValue((int)message.WParam,out var action)) action();
        else base.WndProc(ref message);
    }

    public void Dispose()
    {
        foreach (int id in actions.Keys) UnregisterHotKey(Handle,id);
        actions.Clear();
        DestroyHandle();
    }
}

sealed partial class MainWindow
{
    readonly Forms.NotifyIcon tray = new();
    Window? mini;
    Hotkeys? keys;
    readonly Microsoft.UI.Xaml.Controls.TextBlock miniText = new() {
        TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 17 };

    public static Uri? Link(AppActivationArguments args)
    {
        if (args.Data is IProtocolActivatedEventArgs protocol) return protocol.Uri;
        if (args.Data is ILaunchActivatedEventArgs launch && Uri.TryCreate(launch.Arguments.Trim('"'),UriKind.Absolute,out var link))
            return link;
        return null;
    }

    public void ActivateLink(AppActivationArguments args)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            ShowMain();
            if (args.Data is ILaunchActivatedEventArgs launch && launch.Arguments.Split(' ').Contains("--server-settings"))
                OpenPreferences(SettingsPage.Server);
            else Run(() => OpenLink(Link(args)));
        });
    }

    async Task OpenLink(Uri? link)
    {
        if (link?.Scheme != "musicsync" || server == null) return;
        var parts = link.AbsolutePath.Split('/',StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        if (link.Host == "command" && parts.Length == 1)
        {
            switch (parts[0])
            {
                case "play": if (!Playing) Toggle(); break;
                case "pause": Pause(); break;
                case "toggle": Toggle(); break;
                case "next": Play(position+1); break;
                case "previous": Play(position-1); break;
                case "favorite" when queue.ElementAtOrDefault(position) is Song song: await SetFavorite(song); break;
            }
            return;
        }
        await Browse("Songs");
        if (link.Host == "search") { search.Text = System.Web.HttpUtility.ParseQueryString(link.Query)["q"] ?? ""; return; }
        bool play = link.Host == "play";
        if (parts.Length != (play ? 2 : 1)) return;
        string kind = play ? parts[0] : link.Host;
        string id = parts[^1];
        List<Song> items = kind switch
        {
            "album" => songs.Where(s => s.AlbumId == id).OrderBy(s => s.Track).ToList(),
            "artist" => songs.Where(s => s.ArtistId == id).ToList(),
            "song" => songs.Where(s => s.Id == id).ToList(),
            "playlist" => (await server.Call("getPlaylist",("id",id)))["playlist"]?["entry"].Rows().Select(Song.Parse).ToList() ?? [],
            _ => []
        };
        if (items.Count == 0) return;
        sections["Songs"] = items;
        Filter();
        if (play) SetQueue(items,0);
    }

    void ShowMain()
    {
        if (mini != null) { mini.Close(); return; }
        if (Smoke.Background) { AppWindow.Show(false); return; }
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Minimized) p.Restore();
        Activate();
    }

    Button? miniPin;
    bool foreground;

    void SetMiniPin(bool pinned)
    {
        if (mini?.AppWindow.Presenter is OverlappedPresenter presenter)
            presenter.IsAlwaysOnTop = pinned;
        if (miniPin != null) miniPin.Foreground = pinned ? White : Glass(135);
    }

    void UpdateTray(Song? changed = null)
    {
        string text = prefs.TrayTitle && NowTrack != null ? miniText.Text : "MusicSync";
        tray.Text = text[..Math.Min(text.Length,63)];
        if (changed != null && !foreground && !closed && prefs.ShowTray && prefs.NotifyTrack && mini == null)
            tray.ShowBalloonTip(3000,changed.Title.Length == 0 ? "MusicSync" : changed.Title,
                string.IsNullOrWhiteSpace(changed.Artist) ? "Now playing" : changed.Artist,Forms.ToolTipIcon.None);
    }

    void MiniPlayer()
    {
        if (mini != null) { mini.Activate(); return; }
        // Keep the two windows' choices independent, and run just the visible renderer.
        var previous = now?.Embedded != null ? now : null;
        previous?.CloseVisuals();
        var window = mini = new Window { Title = "MusicSync · MiniPlayer" };
        PlayerCaption(window);
        var view = small = new PlayerView(this,true);
        var pin = miniPin = PlayerIcon("\uE718","Keep on top",() =>
        {
            prefs.PinMini = !prefs.PinMini;
            SetMiniPin(prefs.PinMini);
            SavePreferences();
        },15,true);
        var actions = Layout(false,(pin,false),(new Grid(),true),
            (view.VisualizerButton(),false),
            (PlayerIcon("\uE90B","Up Next",() => ToggleDrawer(view),15,true),false),
            (PlayerIcon("\uE8A7","Return to main window",window.Close,15,true),false));
        var controls = Layout(true,(actions,false),(new Grid(),true),(view.PlaybackPanel,false));
        controls.RowSpacing = 0;
        controls.Padding = new Thickness(18,14,18,12);
        controls.Background = Shade((0,Windows.UI.Color.FromArgb(142,0,0,0)),(.24,Windows.UI.Color.FromArgb(0,0,0,0)),
            (.6,Windows.UI.Color.FromArgb(164,0,0,0)),(1,Windows.UI.Color.FromArgb(248,12,10,16)));
        var panel = new Grid { Background = Paint(55,41,61), Children = { view.Placeholder,view.Cover,view.VisualLayer,controls } };
        view.Overlay = controls;
        controls.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(200) };
        panel.PointerEntered += (_,_) => { view.Hovering = true; controls.Opacity = 1; controls.IsHitTestVisible = true; };
        panel.PointerExited += (_,_) => { view.Hovering = false; };
        panel.DoubleTapped += (_,args) => { if (ReferenceEquals(args.OriginalSource,controls) || ReferenceEquals(args.OriginalSource,view.Cover)) window.Close(); };
        var layout = Layout(true,(panel,true),(view.QueuePane,false));
        layout.RowSpacing = 0;
        view.QueuePane.Height = 340;
        view.Root.Children.Add(layout);
        window.Content = view.Root;
        if (window.AppWindow.Presenter is OverlappedPresenter presenter)
        {
            SetMiniPin(prefs.PinMini);
            presenter.IsMaximizable = false;
            presenter.IsResizable = false;
        }
        var size = (int)(360*(Content.XamlRoot?.RasterizationScale ?? 1));
        window.AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(size,size));
        window.AppWindow.SetIcon(Microsoft.UI.Win32Interop.GetIconIdFromIcon(tray.Icon!.Handle));
        window.Closed += (_,_) =>
        {
            view.CloseVisuals();
            miniPin = null;
            small = null;
            mini = null;
            if (now == null) playerClock.Stop();
            if (!closed)
            {
                ShowMain();
                if (previous != null && previous == now) previous.RestoreVisuals();
                now?.WakeOverlay();
            }
        };
        view.ConnectVisualizerKeys();
        BindWindowKey(view.Root,Windows.System.VirtualKey.Escape,() =>
        {
            if (view.Browser != null) view.Browser.Close(); else window.Close();
        });
        view.Update();
        if (Smoke.Background) window.AppWindow.Show(false);
        else window.Activate();
        AppWindow.Hide();
        if (prefs.MiniVisualizer) view.RestoreVisuals();
        playerClock.Start();
    }

    void Desktop()
    {
        var menu = new Forms.ContextMenuStrip();
        void Add(string name,Action action) => menu.Items.Add(name,null,(_,_) => DispatcherQueue.TryEnqueue(() => action()));
        Add("Show library",ShowMain);
        Add("MiniPlayer",MiniPlayer);
        Add("Previous",() => Play(position-1));
        Add("Play / pause",Toggle);
        Add("Next",() => Play(position+1));
        Add("Settings",() => OpenPreferences());
        Add("Hide window",AppWindow.Hide);
        Add("Quit",Close);
        tray.ContextMenuStrip = menu;
        tray.Icon ??= System.Drawing.SystemIcons.Application;
        tray.Text = "MusicSync";
        tray.MouseClick += (_,args) =>
        {
            if (args.Button == Forms.MouseButtons.Left) DispatcherQueue.TryEnqueue(ToggleTrayPlayer);
        };
        tray.DoubleClick += (_,_) => { trayPlayer?.Close(); ShowMain(); };
        tray.Visible = prefs.ShowTray && !Smoke.Enabled;
        Activated += (_,args) => ActiveWindow(args.WindowActivationState != WindowActivationState.Deactivated);
        Closed += (_,_) => { keys?.Dispose(); trayPlayer?.Close(); tray.Dispose(); menu.Dispose(); mini?.Close(); };
    }
}
