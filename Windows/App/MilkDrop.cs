using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Windows.System;

namespace MusicSync;

// Keep WinUI object access on the UI thread. The rendering thread receives
// immutable sizing/settings snapshots, copied stereo audio and preset paths.
sealed partial class MilkDrop : IDisposable
{
    const string Library = "MusicSyncVisualizer";
    [DllImport(Library)] static extern nint ms_open(nint panel);
    [DllImport(Library)] static extern void ms_detach(nint panel);
    [DllImport(Library)] static extern void ms_close(nint context);
    [DllImport(Library)] static extern nint ms_error(nint context);
    [DllImport(Library,CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int ms_init(nint context,string textures,StringBuilder device,int capacity);
    [DllImport(Library,CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int ms_render(nint context,int width,int height,float sx,float sy,
        float[] samples,string? preset,double blend,in Classic config,[Out] byte[]? pixels,int backdrop,double effect,double now);
    [DllImport(Library)] static extern int ms_title(nint context,byte[]? rgba,int width,int height,double seconds);
    [StructLayout(LayoutKind.Sequential)]
    struct Classic
    {
        public int Mode,Peaks,Segmented,Limit,Palette;
        public float Falloff,Scale;
    }

    public readonly SwapChainPanel Surface = new();
    public UserPreferences Settings = new();
    public event Action? Closed;
    public Window? Host { get; private set; }
    public bool Rendered => Frames > 0;
    public int Frames => Volatile.Read(ref frames);
    public string Statistics => statistics;
    public string? Current => Mode == 2 ? shown : null;
    public int Mode => projectionMode() switch { "spectrum" => 0,"scope" => 1,"milkdrop" => 2,_ => Settings.VisualMode };
    public int Palette { get; set; }
    public bool Preview { get; init; }
    public bool Background { get; init; }
    public bool Suspended { get; set; }
    public MilkDrop CreatePreview() => new(source,_ => {},() => null,() => null,_ => {}) {
        Preview = true, Settings = new() { VisualSeconds = 0, VisualFrameRate = 30,
            BlendPresets = false, ShowBrokenPresets = true, ReduceFlashing = Settings.ReduceFlashing } };
    public bool Held { get; set; }
    public bool FollowsParts { get; set; }
    public bool Waiting => Mode == 2 && Settings.FilterFlashing && files.Length == 0;
    volatile bool withheld;
    public string? Notice { get; private set; }
    public long NoticeEnd { get; private set; }
    public void Notify(string message)
    {
        Notice = message;
        NoticeEnd = Environment.TickCount64+4000;
        Warning?.Invoke(message);
    }
    public Action? Changed;
    public Action<string>? Warning;
    public Action<string>? Rejected;
    readonly HashSet<string> skipped = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyCollection<string> Skipped => skipped;
    public Action? OnTick;
    /// The preset of the present song (`SongPresets`).
    public Func<string?>? Preferred;
    string? preferred, before;
    public static readonly string[] Styles = ["Spectrum","Oscilloscope","MilkDrop"];
    int frames, presets;
    public int ActivatedPresets => Volatile.Read(ref presets);
    volatile string statistics = "Starting Direct3D…";

    readonly Action<float[]> source;
    readonly Action<string> error;
    readonly Func<string?> projectionMode;
    readonly Func<string?> shared;
    readonly Action<string?> choose;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(125) };
    readonly Microsoft.UI.Dispatching.DispatcherQueue dispatcher;
    string? shown, pending;
    int index;
    long change;
    volatile bool stopped;
    bool attached;
    readonly record struct Options(double Blend,int Fps,int Effect,Classic Visual);
    sealed record Viewport(int Width,int Height,float ScaleX,float ScaleY,Options Config);
    volatile Viewport? viewport;
    public sealed record Capture(int Width,int Height,byte[] Pixels);
    TaskCompletionSource<Capture>? snapshot;

    public static string UserPresets => Smoke.Enabled ? Path.Combine(Smoke.Folder,"Presets") :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),Demo.Profile,"Presets");
    public static string Packs => Path.Combine(UserPresets,"Packs");
    public static string[] PresetFiles() => Directory.GetFiles(Path.Combine(AppContext.BaseDirectory,"Presets"),"*.milk")
        .Concat(Directory.Exists(UserPresets) ? Directory.GetFiles(UserPresets,"*.milk") : [])
        .Concat(PresetPack.Categories.SelectMany(c => PresetPack.Files(Packs,c)))
        .GroupBy(Path.GetFileNameWithoutExtension,StringComparer.OrdinalIgnoreCase).Select(group => group.Last()).ToArray();
    string[] files = [];
    static string BuiltIn => Path.Combine(AppContext.BaseDirectory,"Presets");
    public static bool IsBuiltIn(string path) => path.StartsWith(BuiltIn+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    public static string[] Rotation(UserPreferences settings, IEnumerable<string>? skipped = null) =>
        settings.PresetRotation(EligiblePresets(settings,skipped));

    public static string[] EligiblePresets(UserPreferences settings, IEnumerable<string>? skipped = null)
    {
        var all = PresetFiles().Where(f => !MainWindow.PresetCatalog.Damaged(f,settings)).ToArray();
        var own = settings.VisualBuiltIn ? all : all.Where(path => !IsBuiltIn(path)).ToArray();
        return (own.Length == 0 ? all : own)
            .Where(f => MainWindow.PresetCatalog.Allowed(f,settings) && skipped?.Contains(f) != true)
            .OrderBy(Path.GetFileNameWithoutExtension,StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
    public void Reload()
    {
        files = Rotation(Settings,skipped);
        index = shown == null ? -1 : Array.IndexOf(files,shown);
        if (Settings.FilterFlashing && (shown == null || !MainWindow.PresetCatalog.Allowed(shown,Settings)))
        {
            withheld = true;
            Surface.Opacity = 0;
            shown = null;
            Interlocked.Exchange(ref pending,null);
            Measure();
        }
        else if (withheld && !Settings.FilterFlashing)
        {
            withheld = false;
            Surface.Opacity = 1;
        }
        // The next tick picks a replacement.
        if (shown != null && MainWindow.PresetCatalog.Damaged(shown,Settings))
        {
            shown = null;
            Interlocked.Exchange(ref pending,null);
        }
    }
    public void LoadAgain() { if (shown != null) Queue(shown); }

    public MilkDrop(Action<float[]> source,Action<string> error,Func<string?> projectionMode,
        Func<string?> shared,Action<string?> choose)
    {
        this.source = source;
        this.error = error;
        this.projectionMode = projectionMode;
        this.shared = shared;
        this.choose = choose;
        dispatcher = Surface.DispatcherQueue;
        Surface.Loaded += (_,_) => Start();
        Surface.SizeChanged += (_,_) => Measure();
        Surface.CompositionScaleChanged += (_,_) => Measure();
        Surface.Unloaded += (_,_) => viewport = null;
        timer.Tick += (_,_) => Update();
    }

    public void Show(FrameworkElement? overlay = null)
    {
        if (Host != null) { Activate(); return; }
        var root = new Grid { Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Black) };
        root.RequestedTheme = ElementTheme.Dark;
        root.Children.Add(Surface);
        if (overlay != null) root.Children.Add(overlay);
        var window = Host = new Window { Title = "MusicSync · MilkDrop", Content = root };
        MainWindow.PlayerCaption(window);
        window.AppWindow.ResizeClient(new(1100,660));
        if (window.AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 350;
            presenter.PreferredMinimumHeight = 318;
        }
        window.Closed += (_,_) =>
        {
            Host = null;
            Dispose();
            Closed?.Invoke();
        };
        root.PreviewKeyDown += (_,args) =>
        {
            if (Held || args.OriginalSource is TextBox || args.Handled) return;
            switch (args.Key)
            {
                case VirtualKey.Escape:
                    if (window.AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen) ToggleFullScreen();
                    else Close();
                    break;
                case VirtualKey.Space when overlay == null: NextPreset(); break;
                case VirtualKey.F11: ToggleFullScreen(); break;
                case VirtualKey.O:
                    using (var dialog = new System.Windows.Forms.OpenFileDialog { Filter = "MilkDrop preset|*.milk" })
                    {
                        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) SelectPreset(dialog.FileName);
                    }
                    break;
                default: return;
            }
            args.Handled = true;
        };
        Surface.DoubleTapped += (_,args) => { args.Handled = true; ToggleFullScreen(); };
        if (Smoke.Background)
        {
            window.AppWindow.Show(false);
            return;
        }
        window.Activate();
        Surface.IsTabStop = true;
        if (overlay != null) { overlay.IsTabStop = true; overlay.Focus(FocusState.Programmatic); }
        else Surface.Focus(FocusState.Programmatic);
    }

    public void Activate()
    {
        if (Host?.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } app)
            app.Restore();
        Host?.Activate();
    }
    public void ToggleFullScreen()
    {
        if (Host == null) return;
        var app = Host.AppWindow;
        app.SetPresenter(app.Presenter.Kind == AppWindowPresenterKind.FullScreen ?
            AppWindowPresenterKind.Overlapped : AppWindowPresenterKind.FullScreen);
    }
    public void Close()
    {
        if (Host != null) Host.Close();
        else Dispose();
    }

    public void RestartRotation() => change = Settings.VisualSeconds == 0 ? long.MaxValue :
        Environment.TickCount64 + Settings.VisualSeconds*1000L;
    public void SelectPreset(string path)
    {
        MainWindow.PresetCatalog.Inspect(path);
        if (!MainWindow.PresetCatalog.Allowed(path,Settings))
        {
            Notify(MainWindow.PresetCatalog.Unavailable(path));
            return;
        }
        Settings.VisualMode = 2;
        if (projectionMode() != null) { choose(path); Update(); }
        else Queue(path);
    }
    public void NextPreset() => Step(1);
    public void Step(int delta)
    {
        if (files.Length == 0) Reload();
        if (files.Length == 0) return;
        int i = Array.IndexOf(files,shown);
        if (i < 0 && delta < 0) i = 0;
        SelectPreset(files[((i+delta)%files.Length+files.Length)%files.Length]);
    }

    public void RandomPreset()
    {
        if (files.Length == 0) Reload();
        if (files.Length > 0) SelectPreset(RandomFile());
    }

    public void Advance(double[]? mood)
    {
        if (Held) return;
        if (Mode != 2) { Palette++; return; }
        if (Own is {} own)
        {
            if (shown != own) Queue(own);
            else RestartRotation();
            return;
        }
        if (files.Length == 0) return;
        string? match = mood == null ? null : MainWindow.PresetCatalog.Match(files,shown,mood);
        Queue(match ?? (Settings.VisualShuffle ? RandomFile() : files[(index+1)%files.Length]));
    }

    string? Own => Preferred?.Invoke() is {} file && !skipped.Contains(file) ? file : null;

    /// A song with its own preset starts or ends.
    void FollowSong()
    {
        var own = Own;
        if (own == preferred || Held) return;
        var last = preferred;
        preferred = own;
        if (own != null)
        {
            if (last == null) before = shown;
            Advance(null);
        }
        // The user can have another preset by now.
        else if (shown == last)
        {
            if (Settings.VisualSeconds == 0 && before != null && before != last && MainWindow.PresetCatalog.Allowed(before,Settings)) Queue(before);
            else Advance(null);
        }
    }

    string RandomFile()
    {
        int i = Random.Shared.Next(files.Length);
        if (files[i] == shown && files.Length > 1) i = (i+1+Random.Shared.Next(files.Length-1))%files.Length;
        return files[i];
    }
    void Queue(string file)
    {
        shown = file;
        Measure();
        index = Array.IndexOf(files,file);
        if (Host != null)
            Host.Title = Path.GetFileNameWithoutExtension(file) + "   ·   MilkDrop";
        RestartRotation();
        Interlocked.Exchange(ref pending,file);
        Changed?.Invoke();
    }

    void Update()
    {
        if (stopped) return;
        Measure();
        OnTick?.Invoke();
        if (Mode != 2) return;
        if (projectionMode() != null)
        {
            var file = shared();
            if (file != null && file != shown && MainWindow.PresetCatalog.Allowed(file,Settings)) Queue(file);
        }
        else FollowSong();
        if (projectionMode() == null && files.Length > 0 && (shown == null || (!FollowsParts && Environment.TickCount64 >= change)))
            Advance(null);
    }

    void Measure()
    {
        if (stopped || Suspended || !Surface.IsLoaded || Surface.ActualWidth <= 0 || Surface.ActualHeight <= 0 ||
            Surface.XamlRoot?.IsHostVisible == false ||
            Host?.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized })
        {
            viewport = null;
            return;
        }
        if (withheld)
        {
            Surface.Opacity = Mode == 2 ? 0 : 1;
            if (Mode == 2 && shown == null) { viewport = null; return; }
        }
        double scale = Background ? .33 : Settings.VisualScale/100.0;
        var sx = Math.Max(.05f,Surface.CompositionScaleX*(float)scale);
        var sy = Math.Max(.05f,Surface.CompositionScaleY*(float)scale);
        int width = Math.Clamp((int)Math.Round(Surface.ActualWidth*sx),16,16384);
        int height = Math.Clamp((int)Math.Round(Surface.ActualHeight*sy),16,16384);
        viewport = new(width,height,sx,sy,new(Settings.BlendPresets ? Settings.BlendSeconds : 0,
            Background ? 30 : Settings.VisualFrameRate,Settings.VisualEffectRate,new Classic {
                Mode = Mode, Limit = Settings.ReduceFlashing ? 1 : 0, Peaks = Settings.VisualPeaks ? 1 : 0,
                Segmented = Settings.VisualSegments ? 1 : 0, Palette = Palette,
                Falloff = (float)Settings.VisualFalloff, Scale = sx
            }));
    }

    nint PanelPointer => ((WinRT.IWinRTObject)Surface).NativeObject.ThisPtr;

    void Start()
    {
        if (stopped) return;
        if (!attached && !Preview) Reload();
        Update();
        if (attached) return;
        nint context = 0;
        try
        {
            if (files.Length == 0 && !Preview && !Settings.FilterFlashing) throw new InvalidOperationException("No MilkDrop presets were found.");
            context = ms_open(PanelPointer);
            GC.KeepAlive(Surface);
            if (context == 0) throw new InvalidOperationException("Could not attach the Direct3D 11 display.");
            attached = true;
            timer.Start();
            new Thread(() => Render(context)) { IsBackground = true, Name = "MusicSync Direct3D" }.Start();
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
            if (context != 0) ms_close(context);
        }
    }

    void Reject(string path,string reason)
    {
        if (stopped || path != shown) return;
        skipped.Add(path);
        Notify($"{Path.GetFileNameWithoutExtension(path)} · {reason}");
        if (Preview) return;
        Rejected?.Invoke(path);
        if (projectionMode() != null) return;
        Reload();
        if (files.Length > 0) Queue(Settings.VisualShuffle ? RandomFile() : files[0]);
        else { Settings.VisualMode = 0; Changed?.Invoke(); }
    }

    void Fail(string message)
    {
        if (stopped) return;
        error("MilkDrop · " + message);
        Close();
    }
    static Exception NativeError(nint context) =>
        new InvalidOperationException(Marshal.PtrToStringUTF8(ms_error(context)) ?? "Could not render MilkDrop.");

    public Task<Capture> CaptureForTest()
    {
        if (!Smoke.Enabled || stopped) throw new InvalidOperationException();
        var request = new TaskCompletionSource<Capture>(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Exchange(ref snapshot,request)?.TrySetCanceled();
        return request.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    void Render(nint context)
    {
        try
        {
            var name = new StringBuilder(160);
            if (ms_init(context,Path.Combine(AppContext.BaseDirectory,"Textures"),name,name.Capacity) == 0)
                throw NativeError(context);
            var samples = new float[4096];
            var clock = Stopwatch.StartNew();
            double report = 0, deadline = 0;
            int count = 0;
            string? lastRequest = null;
            while (!stopped)
            {
                if (viewport is not { } target) { Thread.Sleep(35); continue; }
                var config = target.Config;
                double now = clock.Elapsed.TotalSeconds;
                if (config.Fps > 0)
                {
                    if (deadline > now+.001)
                    {
                        Thread.Sleep(Math.Min(30,(int)((deadline-now)*1000)));
                        continue;
                    }
                    double period = 1.0/config.Fps;
                    if (deadline < now-period) deadline = now;
                    deadline += period;
                }
                else deadline = now;
                source(samples);
                if (Interlocked.Exchange(ref announcement,null) is { } text) UploadTitle(context,target.Width,target.Height,text,Settings.WrapTitles,Settings.Font(text.Lyric));
                string? preset = Interlocked.Exchange(ref pending,null);
                lastRequest = preset ?? lastRequest;
                var request = Volatile.Read(ref snapshot);
                var bytes = request == null ? null : new byte[checked(target.Width*target.Height*4)];
                int status = ms_render(context,target.Width,target.Height,target.ScaleX,target.ScaleY,
                    samples,preset,withheld ? 0 : config.Blend,config.Visual,bytes,Background ? 1 : 0,config.Effect,0);
                if (status == -2 && lastRequest is { } path)
                {
                    var reason = NativeError(context).Message;
                    dispatcher.TryEnqueue(() => Reject(path,reason));
                    continue;
                }
                if (status < 0) throw NativeError(context);
                if (status == 0) { Thread.Sleep(2); continue; }
                if (status > 1)
                {
                    Interlocked.Increment(ref presets);
                    if (withheld && lastRequest is { } activated)
                        dispatcher.TryEnqueue(() =>
                        {
                            if (stopped || shown != activated || !MainWindow.PresetCatalog.Allowed(activated,Settings)) return;
                            withheld = false;
                            Surface.Opacity = 1;
                        });
                }
                if (status == 3)
                    dispatcher.TryEnqueue(() => { if (!stopped) Notify("This preset uses a fallback shader."); });
                if (request != null && Interlocked.CompareExchange(ref snapshot,null,request) == request)
                    request.TrySetResult(new(target.Width,target.Height,bytes!));
                Interlocked.Increment(ref frames);
                count++;
                now = clock.Elapsed.TotalSeconds;
                if (now-report >= 1)
                {
                    statistics = $"{target.Width} × {target.Height}  ·  {count/(now-report):F1} FPS  ·  Direct3D 11  ·  {name}";
                    count = 0;
                    report = now;
                }
            }
        }
        catch (Exception ex) { dispatcher.TryEnqueue(() => Fail(ex.Message)); }
        finally
        {
            Interlocked.Exchange(ref snapshot,null)?.TrySetCanceled();
            ms_close(context);
        }
    }

    public void Dispose()
    {
        if (stopped) return;
        stopped = true;
        timer.Stop();
        if (attached)
        {
            ms_detach(PanelPointer);
            GC.KeepAlive(Surface);
            attached = false;
        }
        Host?.Close();
    }
}
