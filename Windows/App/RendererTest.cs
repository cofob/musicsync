using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MusicSync;

sealed partial class MainWindow
{
    static async Task SaveFrame(MilkDrop viewer,string name)
    {
        if (!Smoke.Enabled || Environment.GetEnvironmentVariable("MUSICSYNC_SCREENSHOTS") != "1") return;
        var image = await viewer.CaptureForTest();
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId,output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Ignore,(uint)image.Width,
            (uint)image.Height,96,96,image.Pixels);
        await encoder.FlushAsync();
        output.Seek(0);
        using var reader = output.AsStreamForRead();
        await using var target = File.Create(Path.Combine(Smoke.Folder,name+".png"));
        await reader.CopyToAsync(target);
    }

    async Task CheckSongPreset(MilkDrop viewer)
    {
        var (settings,seconds,song) = (viewer.Settings,prefs.VisualSeconds,queue[0]);
        var others = MilkDrop.PresetFiles().Where(f => !f.Contains("Caramelldansen")).Take(2).ToArray();
        async Task Shows(string part,string what)
        {
            for (int i=0; i<60 && viewer.Current?.Contains(part) != true; i++) await Task.Delay(50);
            await Task.Delay(400);
            if (viewer.Current?.Contains(part) != true) throw new Exception($"{what} · {viewer.Current}");
        }
        void Title(string title) => playback.Replace([song with { Title = title }],0,false);
        prefs.VisualSeconds = 0;
        viewer.Settings = prefs;
        viewer.Preferred = () => SongPreset;
        viewer.SelectPreset(others[0]);
        await Shows(others[0],"Selected preset");
        Title("CARAMELLDANSEN (Speedycake Remix)");
        await Shows("Caramelldansen","The song's own preset");
        Title("The Evening Sky");
        await Shows(others[0],"The preset before the song");
        Title("Caramelldansen");
        await Shows("Caramelldansen","The song's own preset again");
        viewer.SelectPreset(others[1]);
        await Shows(others[1],"A selected preset during the song");
        Title("The Evening Sky");
        await Shows(others[1],"A selected preset after the song");
        prefs.VisualSeconds = 1;
        viewer.RestartRotation();
        Title("Caramelldansen");
        await Shows("Caramelldansen","The song's own preset with the timer");
        await Task.Delay(1500);
        await Shows("Caramelldansen","The timer keeps the song's own preset");
        prefs.FilterFlashing = true;
        RefreshRotation();
        if (SongPreset != null) throw new Exception("The song's own preset passed the flash filter");
        (prefs.FilterFlashing,prefs.VisualSeconds) = (false,seconds);
        RefreshRotation();
        playback.Replace([song],0,false);
        (viewer.Preferred,viewer.Settings) = (null,settings);
        Smoke.Log("Song with its own preset");
    }

    static async Task CheckRenderer(MilkDrop viewer)
    {
        await Task.Delay(1250);
        Smoke.Log(viewer.Statistics);
        string? fixture = Environment.GetEnvironmentVariable("MUSICSYNC_RENDERER_CHECK");
        if (string.IsNullOrEmpty(fixture)) return;
        if (!File.Exists(fixture)) throw new FileNotFoundException("Missing resize test preset",fixture);
        var app = viewer.Host!.AppWindow;
        viewer.Settings.BlendPresets = false;
        viewer.Settings.ReduceFlashing = false;
        int id = viewer.ActivatedPresets;
        viewer.SelectPreset(fixture);
        for (int i=0; i<120 && viewer.ActivatedPresets == id; i++) await Task.Delay(50);
        if (viewer.ActivatedPresets == id) throw new Exception("Test pattern never became active");
        foreach (var (w,h,scale) in new[] { (705,488,100), (1600,540,100), (500,680,75),
                (460,460,100), (1911,773,67), (3440,1440,100) })
        {
            if (w == 3440 && app.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
                presenter.SetBorderAndTitleBar(false,false);
            viewer.Settings.VisualScale = scale;
            app.ResizeClient(new(w,h));
            await Task.Delay(260);
            var grab = await viewer.CaptureForTest();
            var size = app.ClientSize;
            Smoke.Log($"Swap chain {size.Width} × {size.Height} at {scale}% → {grab.Width} × {grab.Height}");
            if (Math.Abs(grab.Width-size.Width*scale/100d)>2 || Math.Abs(grab.Height-size.Height*scale/100d)>2)
                throw new Exception("Stale swap chain size");
            foreach (int x in new[] { 2,grab.Width-3 })
                foreach (int y in new[] { 2,grab.Height-3 })
                {
                    int p = (y*grab.Width+x)*4;
                    if ((x < grab.Width/2 ? grab.Pixels[p+2] > 8 : grab.Pixels[p+2] < 247) ||
                        (y < grab.Height/2 ? grab.Pixels[p+1] > 8 : grab.Pixels[p+1] < 247) ||
                        Math.Abs(grab.Pixels[p]-127) > 3)
                        throw new Exception($"Missing corner at {x},{y} · BGR {grab.Pixels[p]},{grab.Pixels[p+1]},{grab.Pixels[p+2]}");
                }
        }
        await SaveFrame(viewer,"WindowsCorners");
        viewer.Settings.ReduceFlashing = true;
        var library = MilkDrop.PresetFiles().Order(StringComparer.Ordinal).ToArray();
        foreach (int i in new[] { 0,50,100 })
        {
            viewer.SelectPreset(library[i]);
            await Task.Delay(550);
            var start = viewer.Frames;
            var timer = Stopwatch.StartNew();
            await Task.Delay(2200);
            var fps = (viewer.Frames-start)/timer.Elapsed.TotalSeconds;
            if (fps < 1) throw new Exception("Presentation stalled");
            Smoke.Log($"Swap chain {fps:F1} FPS · {Path.GetFileName(library[i])} · {viewer.Statistics}");
            await SaveFrame(viewer,$"WindowsMilk{i}");
            viewer.Settings.BlendPresets = true;
        }
        for (int i=0; i<55; i++)
        {
            app.ResizeClient(new(510+i*15,405+i*4));
            await Task.Delay(14);
        }
        await Task.Delay(350);
        await SaveFrame(viewer,"WindowsResized");
        Smoke.Log("Live resize complete · "+viewer.Statistics);
    }

    [DllImport("user32")] static extern bool PrintWindow(nint hwnd,nint dc,uint flags);
    static async Task GrabVisualizer(MilkDrop viewer,string name)
    {
        if (!Smoke.Enabled || viewer.Host == null) return;
        await SaveFrame(viewer,name+"-GPU");
        await GrabWindow(viewer.Host,name);
    }

    static async Task GrabWindow(Microsoft.UI.Xaml.Window window,string name)
    {
        if (!Smoke.Enabled || Environment.GetEnvironmentVariable("MUSICSYNC_SCREENSHOTS") != "1") return;
        // Force WinUI to submit the latest composition tree before asking
        // DWM for the full window, including swap chains and video surfaces.
        await CaptureForTest((Microsoft.UI.Xaml.FrameworkElement)window.Content,name+"-XAML");
        var size = window.AppWindow.Size;
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        await Task.Delay(190);
        await Task.Run(() =>
        {
            using var bitmap = new System.Drawing.Bitmap(size.Width,size.Height);
            using var graphics = System.Drawing.Graphics.FromImage(bitmap);
            nint dc = graphics.GetHdc();
            bool captured;
            try { captured = PrintWindow(handle,dc,2); }
            finally { graphics.ReleaseHdc(dc); }
            if (captured) bitmap.Save(Path.Combine(Smoke.Folder,name+".png"),System.Drawing.Imaging.ImageFormat.Png);
        });
    }

    sealed partial class PlayerView
    {
        // Invoke real WinUI buttons so that a broken click handler or detached
        // flyout cannot go unnoticed by the renderer smoke test.
        public async Task CheckBackgrounds()
        {
            if (!Smoke.Enabled || QuickSettings == null) throw new InvalidOperationException();
            var peer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(QuickSettings);
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer).Invoke();
            await Task.Delay(350);
            if (openMenu is not { IsOpen: true } menu || menu.Items.Count < 10 ||
                !menu.Items.OfType<Microsoft.UI.Xaml.Controls.MenuFlyoutSubItem>().Any(s => s.Items.Count == 5))
                throw new Exception("Now Playing quick settings unavailable");
            if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot)
                .Select(p => p.Child).OfType<Microsoft.UI.Xaml.Controls.MenuFlyoutPresenter>().FirstOrDefault() is { } pop)
                await CaptureForTest(pop,"NowPlaying-Settings");
            menu.Hide();
            await Task.Delay(850);
            await GrabWindow(host,"NowPlaying-Cover");
            host.ChangeBackground(1);
            host.ChangeBackground(2);
            if (Colors?.Visibility != Microsoft.UI.Xaml.Visibility.Collapsed) throw new Exception("Plain background failed");
            host.ChangeBackground(3);
            Backdrop?.SelectPreset(MilkDrop.PresetFiles().First(p => p.Contains("infused with the spiral",StringComparison.OrdinalIgnoreCase)));
            for (int i=0;i<60 && Backdrop?.Rendered != true;i++) await Task.Delay(90);
            if (Backdrop?.Rendered != true || Embedded != null || Artwork?.Visibility != Microsoft.UI.Xaml.Visibility.Visible)
                throw new Exception("Visualizer backdrop failed · "+host.status.Text);
            await Task.Delay(1450);
            await SaveFrame(Backdrop,"NowPlaying-Backdrop-GPU");
            await GrabWindow(host,"NowPlaying-Backdrop");
            host.ChangeBackground(4);
            if (Demo.TestVideo != null)
            {
                for (int i=0;i<50 && videoOpen != true;i++) await Task.Delay(90);
                await Task.Delay(1200);
                if (video is not { IsMuted:true } || !videoOpen ||
                    Math.Abs(video.PlaybackSession.Position.TotalSeconds-host.seek.Value) > 1.5)
                    throw new Exception("Server video did not start or follow playback");
                await GrabWindow(host,"NowPlaying-Video");
                host.Pause();
                await Task.Delay(550);
                if (video.PlaybackSession.PlaybackState != Windows.Media.Playback.MediaPlaybackState.Paused)
                    throw new Exception("Video playback did not pause");
                host.Toggle();
                Smoke.Log("Muted server video · follow and pause");
            }
            host.ChangeBackground(0);
            if (Backdrop != null || video != null || host.visualClients != 0) throw new Exception("Background resources retained");
            Smoke.Log("Quick settings, cover colors, plain and blurred visualizer backgrounds");
        }

        public async Task CheckQueueControls()
        {
            if (!Smoke.Enabled || history || !Upcoming.CanReorderItems) throw new InvalidOperationException();
            var before = host.queue.ToArray();
            host.playback.Replace(before[..4],0,false);
            host.QueueGroup([before[6],before[8]],true);
            host.playback.AppendAutoPlay([before[12],before[14]]);
            host.QueueEdited();
            if (!entries.Select(e => e.Header).Where(h => h != "").SequenceEqual(["Playing Next","Continue Playing","AutoPlay"]))
                throw new Exception("Upcoming sections missing");
            var first = entries[0];
            entries.Move(0,1);
            Reordered(first);
            if (host.queue[2] != before[6]) throw new Exception("Queue drop failed");
            entries.Move(1,2);
            Reordered(entries[2]);
            if (entries[1].Song != before[6] || host.queue[2] != before[6]) throw new Exception("Cross-section move was accepted");
            await ClickForTest(QueuePane,"Shuffle upcoming songs");
            if (!host.playback.Shuffled || host.queue[1] != before[8] || host.queue[2] != before[6] ||
                host.queue[^1] != before[14]) throw new Exception("Shuffle moved fixed songs");
            WakeOverlay();
            if (Embedded == null || Math.Abs(Embedded.Surface.ActualWidth + QueuePane.ActualWidth - Root.ActualWidth) > 2)
                throw new Exception("The queue obscures a portion of the visualizer");
            await GrabWindow(host,"NowPlaying-Queue");
            await ClickForTest(QueuePane,"Turn shuffle off");
            if (host.playback.Shuffled || host.queue[3] != before[1]) throw new Exception("Order failed to restore");
            host.playback.Replace(before,0,false);
            host.QueueEdited();
            Smoke.Log("Queue grouping, reorder, cross-section guard and shuffle controls");
        }

        public async Task CheckDisplayOptions()
        {
            if (!Smoke.Enabled || controlsPin == null || Overlay == null) throw new InvalidOperationException();
            var peer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(controlsPin);
            var invoke = (Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer;
            invoke.Invoke();
            Metrics(true);
            await Task.Delay(250);
            LastMove = Environment.TickCount64-5000;
            UpdateOverlay();
            if (Overlay.Opacity == 0 || !host.prefs.KeepVisualControls ||
                performance.Visibility != Microsoft.UI.Xaml.Visibility.Visible ||
                performance.Child is not Microsoft.UI.Xaml.Controls.TextBlock label || !label.Text.Contains("FPS"))
                throw new Exception("Pinned controls or frame statistics failed");
            await GrabVisualizer(Embedded!,"Renderer-Pinned");
            invoke.Invoke();
            Metrics(false);
            await Task.Delay(200);
            if (host.prefs.KeepVisualControls) throw new Exception("Could not unpin the controls");
        }

        public async Task CheckPresetMenu()
        {
            if (!Smoke.Enabled) throw new InvalidOperationException();
            var peer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(presets);
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer).Invoke();
            await Task.Delay(500);
            if (openMenu is not { IsOpen: true } menu || menu.Items.Count < 8 ||
                !menu.Items.OfType<Microsoft.UI.Xaml.Controls.MenuFlyoutSubItem>().Any(s => s.Items.Count >= 4))
                throw new Exception("Preset flyout did not open or is missing rotation options");
            if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot)
                .Select(p => p.Child).OfType<Microsoft.UI.Xaml.Controls.MenuFlyoutPresenter>().FirstOrDefault() is { } pop)
                await CaptureForTest(pop,"Renderer-Menu");
            var browse = menu.Items.OfType<Microsoft.UI.Xaml.Controls.MenuFlyoutItem>().First();
            var choose = new Microsoft.UI.Xaml.Automation.Peers.MenuFlyoutItemAutomationPeer(browse);
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)choose).Invoke();
            await Task.Delay(350);
            if (Browser == null) throw new Exception("Preset flyout did not open the browser");
            for (int i=0;i<20 && menuOpen;i++) await Task.Delay(50);
            if (menuOpen) throw new Exception("Preset flyout did not close");
        }
    }

    async Task CheckControls(MilkDrop viewer)
    {
        await PresetCatalog.Ensure(false);
        var library = MilkDrop.PresetFiles();
        if (library.Count(MilkDrop.IsBuiltIn) != library.Count(p => MilkDrop.IsBuiltIn(p) && PresetCatalog.Flashes(p).HasValue))
            throw new Exception("Missing built-in preset measures");
        prefs.FilterFlashing = true;
        var reduced = MilkDrop.Rotation(prefs);
        if (reduced.Length == 0 || reduced.Length >= library.Length || reduced.Any(file => PresetCatalog.Flashes(file) != false))
            throw new Exception("Flash filtering failed");
        var chosen = PresetCatalog.Match(reduced,null,[.2,.3,.7,.5,.5,.5]);
        if (chosen == null || !reduced.Contains(chosen)) throw new Exception("Mood selection failed");
        Smoke.Log($"Flash checks · {PresetCatalog.Checked}, {PresetCatalog.Flagged} flagged · match selected");
        prefs.FilterFlashing = false;
        var view = new PlayerView(this,false);
        viewer.Settings = prefs;
        view.ShowVisualizer(viewer);
        viewer.SelectPreset(MilkDrop.PresetFiles().First(p => p.Contains("infused with the spiral",StringComparison.OrdinalIgnoreCase)));
        var app = viewer.Host!.AppWindow;
        await Task.Delay(1400);
        view.WakeOverlay();
        await Task.Delay(450);
        await GrabVisualizer(viewer,"Renderer-Controls");
        await view.CheckDisplayOptions();
        await view.CheckPresetMenu();
        var browser = view.Browser!;
        for (int i=0;i<60 && browser.Loaded < 9;i++) await Task.Delay(160);
        await browser.CheckHover();
        await GrabVisualizer(viewer,"Renderer-Presets");
        Smoke.Log($"Browser · {browser.Count} presets, {browser.Loaded} thumbnails");
        if (browser.Loaded < 1) throw new Exception("No preset thumbnails rendered");
        await browser.CheckNavigation();
        Smoke.Log("Pinned controls, metrics, preset keyboard navigation and scroll restoration");
        browser.Query = "dragon science";
        await Task.Delay(500);
        if (browser.Count < 1 || browser.Count > 10) throw new Exception("Preset filter failed");
        browser.Pick(0);
        await Task.Delay(750);
        if (view.Browser != null || viewer.Current?.Contains("Dragon Science") != true) throw new Exception("Preset not selected");
        viewer.Step(1);
        viewer.Step(-1);
        var invalid = Path.Combine(Smoke.Folder,"empty.milk");
        File.WriteAllBytes(invalid,[]);
        viewer.SelectPreset(invalid);
        for (int i=0;i<80 && !viewer.Skipped.Contains(invalid);i++) await Task.Delay(50);
        if (!viewer.Skipped.Contains(invalid) || viewer.Current == invalid || viewer.Host == null)
            throw new Exception("A corrupt preset stopped the renderer");
        viewer.Advance([.3,.6,.2,.1,.4,.7]);
        viewer.Settings.VisualMode = 0;
        captionSong = queue[0];
        captions = new(true,0,[new(-4000,"Meet me at the water"),new(0,"When the evening settles in"),new(4000,"All the lights along the shore")]);
        prefs.VisualLyrics = true;
        app.ResizeClient(new(720,510));
        await Task.Delay(700);
        await GrabVisualizer(viewer,"Renderer-Spectrum");
        viewer.Settings.VisualMode = 1;
        app.ResizeClient(new(450,480));
        view.WakeOverlay();
        await Task.Delay(700);
        await GrabVisualizer(viewer,"Renderer-Scope");
        prefs.VisualLyrics = false;
        viewer.Settings.VisualMode = 2;
        app.ResizeClient(new(980,650));
        view.WakeOverlay();
        await Task.Delay(300);
        viewer.Announce("MusicSync - The Evening Sky",3);
        await Task.Delay(1700);
        await GrabVisualizer(viewer,"Renderer-Title");
        await Task.Delay(1600);
        viewer.Settings.WrapTitles = true;
        viewer.Announce("MusicSync Evening Orchestra - The Long Way Home Along the Shore When All the Lights Are Out",3);
        await Task.Delay(1700);
        await GrabVisualizer(viewer,"Renderer-Title-Wrapped");
        viewer.Settings.WrapTitles = false;
        await Task.Delay(1600);
        using var input = new VisualInput();
        using var testWindow = new MilkDrop(input.Read,s => Smoke.Log(s),() => null,() => null,_ => {}) { Settings = prefs };
        var source = new PlayerView(this,false);
        source.ShowVisualizer(testWindow,input);
        testWindow.Host!.AppWindow.ResizeClient(new(720,460));
        await Task.Delay(1600);
        if (!testWindow.Rendered || input.Active) throw new Exception("Standalone window did not start with live input off.");
        await GrabVisualizer(testWindow,"Renderer-Standalone");
        testWindow.Close();
        Smoke.Log("Modes, title, browser, hover preview, preset stepping and standalone source picker");
    }

    // Optional offline build step. Digests make the measurements independent
    // of installation path and discard entries when preset bytes change.
    static async Task MeasureBuiltIns()
    {
        var all = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory,"Presets"),"*.milk").Order(StringComparer.Ordinal).ToArray();
        var reports = new SortedDictionary<string,double[]>(StringComparer.Ordinal);
        var timer = Stopwatch.StartNew();
        int measured = 0;
        var path = Path.Combine(Smoke.Folder,"PresetMeasures.json");
        foreach (var file in all)
        {
            var report = await PresetPreview.Measure(file,CancellationToken.None);
            if (report is not { Length:7 } || report.Any(v => !double.IsFinite(v)))
                throw new Exception("Could not measure "+Path.GetFileName(file));
            reports[PresetPreview.ContentKey(file)] = report.Select(v => Math.Round(v,6)).ToArray();
            if (++measured % 25 == 0 || measured == all.Length)
            {
                Smoke.Log($"Measured {measured}/{all.Length} in {timer.Elapsed.TotalSeconds:F1} s");
                UserPreferences.Write(path,reports);
            }
        }
        Smoke.Log($"{reports.Count} unique digests, {reports.Values.Count(r => r[6] == 0)} flagged by the flash test");
    }

    static async Task CheckCompiler()
    {
        if (!Smoke.Enabled) throw new InvalidOperationException();
        var library = MilkDrop.PresetFiles();
        var count = library.Length;
        var cache = Path.Combine(Smoke.Folder,"Visualizer","Direct3D-ps5-v1");
        var watch = Stopwatch.StartNew();
        await PresetCompiler.Prepare(false,() => {});
        var files = Directory.GetFiles(cache,"*.dxbc");
        if (count == 0 || PresetCompiler.Done != count || PresetCompiler.Failed != 0 ||
            PresetCompiler.Fallback != 0 || files.Length < 2)
            throw new Exception($"Shader cache invalid · {files.Length} files · "+PresetCompiler.Status);
        Smoke.Log($"Cold compile · {count} presets · {files.Length} shaders · {watch.Elapsed.TotalSeconds:F2}s");
        var path = files[0];
        var bytes = await File.ReadAllBytesAsync(path);
        var damaged = bytes.ToArray();
        damaged[^1] ^= 0x7f;
        await File.WriteAllBytesAsync(path,damaged);
        ulong before = PresetCompiler.ms_shader_hits();
        watch.Restart();
        await PresetCompiler.Prepare(false,() => {});
        ulong delta = PresetCompiler.ms_shader_hits()-before;
        var repaired = await File.ReadAllBytesAsync(path);
        if (delta != (ulong)count*2-1 || !bytes.SequenceEqual(repaired) ||
            PresetCompiler.Done != count || PresetCompiler.Failed > 0) throw new Exception($"Cache recovery · {delta} hits");
        Smoke.Log($"Warm compile · {delta} hits, one repaired · {watch.Elapsed.TotalSeconds:F2}s");
        var stop = PresetCompiler.Prepare(true,() => {});
        while (!stop.IsCompleted && PresetCompiler.Done < 2) await Task.Delay(5);
        PresetCompiler.Stop();
        await stop;
        if (PresetCompiler.Running || !PresetCompiler.Status.StartsWith("Stopped") || Directory.GetFiles(cache,"*.dxbc").Length != files.Length)
            throw new Exception("Stop did not preserve completed work");
        var broken = Path.Combine(Directory.CreateDirectory(MilkDrop.UserPresets).FullName,"malformed.milk");
        await File.WriteAllTextAsync(broken,"");
        await PresetCompiler.Prepare(false,() => {});
        if (PresetCompiler.Failed != 1 || PresetCatalog.Allowed(broken,new UserPreferences()) ||
            !PresetCompiler.ReadFailures().ContainsKey(broken)) throw new Exception("Invalid preset still in rotation");
        File.Copy(library[0],broken,true);
        await PresetCatalog.Ensure(false,true);
        if (!PresetCatalog.Allowed(broken,new UserPreferences())) throw new Exception("Corrected preset remained hidden");
        Smoke.Log("Stop, incompatible preset filtering and retry after correction");
    }

    async Task RendererSmoke()
    {
        string? error = null;
        int n = 0;
        void Signal(float[] stereo)
        {
            for (int i=0; i<stereo.Length; i++)
                stereo[i] = .42f*MathF.Sin(i*.05f+n*.6f+(i%2));
            n++;
        }
        try
        {
            if (Environment.GetCommandLineArgs().Contains("--compile-presets"))
            {
                await CheckCompiler();
                Smoke.Log("PASS");
                return;
            }
            if (Environment.GetCommandLineArgs().Contains("--measure-presets"))
            {
                await MeasureBuiltIns();
                Smoke.Log("PASS");
                return;
            }
            await Connect(new Server("http://127.0.0.1:1","smoke",""));
            playback.Replace([new("1","The Evening Sky","Low Atlas","Night Bus","A")],0,false);
            prefs.VisualLyrics = false;
            using var viewer = new MilkDrop(Signal,message => error = message,() => null,() => null,_ => {});
            if (Environment.GetEnvironmentVariable("MUSICSYNC_RENDERER_CONTROLS") == "1")
                await CheckControls(viewer);
            else viewer.Show();
            for (int i=0; i<120 && !viewer.Rendered && error == null; i++) await Task.Delay(50);
            if (!viewer.Rendered) throw new Exception(error ?? "No visualizer frame rendered");
            await CheckSongPreset(viewer);
            await CheckRenderer(viewer);
            viewer.Close();
            if (error != null) throw new Exception(error);
            Smoke.Log("PASS");
        }
        catch (Exception ex) { Smoke.Log(ex.ToString()); }
        finally { Close(); }
    }
}
