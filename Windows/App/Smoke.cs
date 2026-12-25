using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MusicSync;

static class Smoke
{
    public static bool Background => Enabled && !Demo.Public;
    public static bool GpuOnly => Enabled && Environment.GetCommandLineArgs().Contains("--gpu-test");
    public static bool Projectors => Enabled && Environment.GetCommandLineArgs().Contains("--projector-test");
    public static bool Enabled => Environment.GetCommandLineArgs().Contains("--smoke-test");
    public static readonly string Folder = Path.Combine(Path.GetTempPath(),"MusicSync-smoke-" + Environment.ProcessId);
    public static void Trace(string text) { if (Enabled) Log(text); }
    public static void Log(string message)
    {
        Directory.CreateDirectory(Folder);
        File.AppendAllText(Path.Combine(Folder,"result.txt"),message + Environment.NewLine);
    }
}

sealed partial class MainWindow
{
    async Task LibraryScreenshot(string name)
    {
        if (!Smoke.Enabled || Environment.GetEnvironmentVariable("MUSICSYNC_SCREENSHOTS") != "1") return;
        await Task.Delay(350);
        await CaptureForTest(libraryShell,"Library-"+name);
    }

    static IEnumerable<T> TestControls<T>(UIElement panel) where T : UIElement
    {
        if (!Smoke.Enabled) throw new InvalidOperationException();
        var nodes = new Queue<DependencyObject>();
        nodes.Enqueue(panel);
        while (nodes.TryDequeue(out var node))
        {
            if (node is UIElement element && (element.Visibility == Visibility.Collapsed || !element.IsHitTestVisible)) continue;
            if (node is T control) yield return control;
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i=0;i<count;i++) nodes.Enqueue(VisualTreeHelper.GetChild(node,i));
        }
    }

    static async Task ClickForTest(UIElement panel,string name)
    {
        foreach (var button in TestControls<Button>(panel))
        {
            if (button is { IsEnabled:true, ActualWidth:>0, ActualHeight:>0 } && AutomationProperties.GetName(button) == name)
            {
                ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
                await Task.Delay(130);
                return;
            }
        }
        throw new Exception("Unavailable button · "+name);
    }

    async Task SmokeTest()
    {
        try
        {
            Smoke.Log("Window loaded");
            await Connect(new Server("http://127.0.0.1:1","smoke",""));
            songs = [new("1","Windows test","MusicSync","Smoke","A"), new("2","Second","Artist","Album","B")];
            library!.Save(songs);
            foreach (var name in new[] { "Albums","Artists","Genres","Smart playlists","Downloads","Songs" })
            {
                await Browse(name);
                await Task.Delay(150);
                Smoke.Log(name);
            }
            search.Text = "Windows";
            await Task.Delay(250);
            Smoke.Log($"Search {list.Items.Count}, SQLite {library.Load().Count}, group {groups.SelectedItem}");
            if (list.Items.Count != 1 || library.Load().Count != 2) throw new Exception("Search or SQLite failed");
            MiniPlayer();
            await Task.Delay(300);
            mini?.Close();
            var tone = Environment.GetEnvironmentVariable("MUSICSYNC_TEST_AUDIO");
            if (tone != null)
            {
                var deck = await Deck.Decode(tone,1,CancellationToken.None);
                var graph = new Mixer(deck) { Volume = 0 };
                using var sound = new NAudio.Wave.WasapiOut();
                sound.Init(NAudio.Wave.WaveExtensionMethods.ToWaveProvider(graph));
                sound.Play();
                await Task.Delay(500);
                sound.Stop();
                if (graph.Position <= 0) throw new Exception("WASAPI did not consume samples");
                Smoke.Log("FFmpeg and WASAPI");
                if (File.Exists(Path.Combine(AppContext.BaseDirectory,"MusicSyncVisualizer.dll")))
                {
                    string? problem = null;
                    using var gl = new MilkDrop(graph.ReadStereo,message => problem = message,() => null,() => null,_ => {});
                    gl.Show();
                    for (int i=0; i<120 && !gl.Rendered && problem == null; i++) await Task.Delay(50);
                    if (gl.Rendered) await CheckRenderer(gl);
                    bool rendered = gl.Rendered;
                    gl.Close();
                    if (problem != null || !rendered) throw new Exception(problem ?? "No visualizer frame rendered");
                    Smoke.Log("MilkDrop Direct3D frame");
                }
            }
            await Refresh();
            await mirrorJob;
            if (mirrorIssue == null || songs.Count != 2 || library.Load().Count != 2) throw new Exception("Failed mirror lost its offline snapshot");
            demo = new Demo();
            await Connect(await demo.Start());
            await Refresh();
            if (songs.Count != 24) throw new Exception("Demo library failed · "+mirrorIssue);
            await CheckMirror();
            await Browse("Home");
            for (int i=0; i<80 && home.Content is Microsoft.UI.Xaml.Controls.StackPanel { Children.Count: < 2 }; i++) await Task.Delay(50);
            if (home.Content is not Microsoft.UI.Xaml.Controls.StackPanel { Children.Count: >= 2 } || tools.Visibility != Microsoft.UI.Xaml.Visibility.Collapsed)
                throw new Exception("Home view failed");
            await LibraryScreenshot("Home");
            hiddenRows.Add("Podcasts");
            prefs.CompactRows = true;
            prefs.CoverSize = 2;
            ApplyRows();
            ApplyTemplates();
            SavePreferences();
            hiddenRows.Clear();
            LoadPreferences();
            if (!hiddenRows.Contains("Podcasts") || links["Podcasts"].Visibility != Microsoft.UI.Xaml.Visibility.Collapsed ||
                !prefs.CompactRows || prefs.CoverSize != 2) throw new Exception("Appearance persistence failed");
            if (!tiles.CanDragItems || !list.CanDragItems || !links["Playlists"].AllowDrop) throw new Exception("Drag registration failed");
            Smoke.Log("Appearance and drag registration");
            await CheckSettings();
            await CheckSearch();
            await CheckSmartUI();
            await CheckSharing();
            await Browse("Recently Added");
            if (tiles.Items.Count != 6) throw new Exception("Recently Added failed");
            await Browse("Albums");
            sortBy.SelectedIndex = 2;
            if (tiles.Items.Count != 6) throw new Exception("Album sort failed");
            await LibraryScreenshot("Albums");
            OpenGroup(AlbumId(songs[21]),false);
            await Task.Delay(180);
            if (!multipleDiscs || view.Count != 4 ||
                !TestControls<TextBlock>(list).Where(t => t.Name == "DiscHeading").Select(t => t.Text).Order().SequenceEqual(["Disc 1","Disc 2"]))
                throw new Exception("Album disc headings");
            await LibraryScreenshot("Discs");
            await Browse("Albums");
            OpenGroup(AlbumId(songs[0]));
            if (view.Count != 4 || list.Header == null || list.Footer == null) throw new Exception("Album detail failed");
            await LibraryScreenshot("Album");
            SetTheme(2);
            await LibraryScreenshot("Album-Dark");
            SetTheme(1);
            prefs.FavoritesView = 1;
            await Browse("Favorites");
            if (tiles.Items.Count != 2 || !AlbumGrid) throw new Exception("Album favorites failed");
            await StarCollection(songs[0],true);
            if (tiles.Items.Count != 1) throw new Exception("Album favorite removal failed");
            await StarCollection(songs[0],true);
            await LibraryScreenshot("Favorites");
            prefs.FavoritesView = 2;
            await Browse("Favorites");
            if (tiles.Items.Count != 1 || !ArtistGrid) throw new Exception("Artist favorites failed");
            await StarCollection(songs[0],false);
            if (tiles.Items.Count != 2) throw new Exception("Artist favorite edit failed");
            await OpenCategory(songs[0].Artist);
            for (int i=0;i<60 && list.Header is Microsoft.UI.Xaml.Controls.StackPanel { Tag:null };i++) await Task.Delay(50);
            if (list.Header is not Microsoft.UI.Xaml.Controls.StackPanel { Tag: ArtistDetail { Top.Length:8 } artist } ||
                !artist.Biography.Contains("& field") || artist.Biography.Contains("<b>"))
                throw new Exception("Artist page or biography failed");
            await LibraryScreenshot("Artist");
            if (!artistSplit || artistRows.Items.Count != 4 || artistRows.SelectedItem as string != songs[0].Artist)
                throw new Exception("Artists split and navigation · "+artistSplit+" "+artistRows.Items.Count+" "+artistRows.SelectedItem);
            artistIndex.SelectedItem = "P";
            await Task.Delay(150);
            if (artistRows.SelectedItem as string != "Paper Satellites" || view.Count != 4) throw new Exception("Artist initials");
            search.Text = "mirá";
            await Task.Delay(330);
            if (artistRows.Items.Count != 1 || artistRows.SelectedItem as string != "Mira Vale" || view.Count != 8)
                throw new Exception("Artist browser filter");
            await LibraryScreenshot("ArtistFilter");
            search.Text = "";
            await Task.Delay(260);
            await ClickForTest(libraryShell,"Show artists as a grid");
            if (artistSplit || tiles.Items.Count != 4) throw new Exception("Artist grid option");
            await LibraryScreenshot("ArtistGrid");
            await ClickForTest(libraryShell,"Show artist list and details");
            if (!artistSplit || artistRows.SelectedItem as string != "Mira Vale") throw new Exception("Artist selection restore");
            prefs.FavoritesView = 0;
            Smoke.Log("Artist details, top songs and album and artist favorites");
            await Browse("Songs");
            await Task.Delay(150);
            if (list.ContainerFromIndex(0) is not Microsoft.UI.Xaml.Controls.ListViewItem { ContentTemplateRoot: Microsoft.UI.Xaml.Controls.Grid { Name: "TrackRow", Children.Count: > 4 } })
                throw new Exception("Song cells were not generated");
            await LibraryScreenshot("Songs");
            SetTheme(2);
            await LibraryScreenshot("Songs-Dark");
            SetTheme(1);
            SortSongs("plays");
            if (view[0].Plays != songs.Max(s => s.Plays)) throw new Exception("Numeric column sort failed");
            MoveColumn("artist",1);
            if (prefs.SongColumns[1] != "artist") throw new Exception("Column reorder failed");
            list.SelectRange(new Microsoft.UI.Xaml.Data.ItemIndexRange(0,2));
            if (!SelectedSongs().SequenceEqual(view.Take(2))) throw new Exception("Extended selection failed");
            await SetRating(view[0],4);
            var rated = view[0];
            await SetFavorite(rated);
            if (view[0].Rating != 4 || view[0].Favorite == rated.Favorite) throw new Exception("Inline metadata edits failed");
            SetColumns(TrackColumns.Defaults);
            SortSongs("title");
            Smoke.Log("Song cells, sorting, column order, selection and rating");

            await Browse("Playlists");
            if (tiles.Items.Count != 2 || playlistLinks.Children.Count != 2 || view.Count > 0) throw new Exception("Playlist grid failed");
            await LibraryScreenshot("Playlists");
            await OpenCategory("1");
            if (view.Count != 5 || CurrentPlaylist?.Name != "Late train") throw new Exception("Playlist loading failed");
            await LibraryScreenshot("Playlist");
            if (library!.SavedTracks("1") is not { Length:5 } || library.SavedPlaylists()?.Length != 2)
                throw new Exception("Playlist caching failed");
            list.SelectedIndex = 0;
            await MovePlaylistSelection(1);
            if (view[0].Id != "6" || view[1].Id != "1") throw new Exception("Playlist reorder failed");
            await MovePlaylistSelection(-1);
            var expected = songs.Concat(songs.Take(3)).ToArray();
            await CreatePlaylist("Repeated tracks",expected);
            var repeated = CurrentPlaylist!;
            if (repeated?.Name != "Repeated tracks" || !view.Select(s => s.Id).SequenceEqual(expected.Select(s => s.Id)))
                throw new Exception("Playlist creation or repeated entries failed");
            await repeated.ChangeOrder(server!,expected,Enumerable.Range(1,expected.Length-1).ToArray());
            if (!(await repeated.Tracks(server!)).Select(s => s.Id).SequenceEqual(expected.Skip(1).Select(s => s.Id)))
                throw new Exception("Playlist position removal failed");
            bool refused = false;
            try { await repeated.ChangeOrder(server!,expected,Enumerable.Range(0,expected.Length).Reverse().ToArray()); }
            catch (InvalidOperationException) { refused = true; }
            if (!refused) throw new Exception("Stale playlist write accepted");
            await server!.Call("deletePlaylist",("id",repeated.Id));
            await ReadPlaylists();
            if (playlists.Length != 2) throw new Exception("Playlist deletion failed");
            Smoke.Log("Playlist grid, lazy detail, cache, reorder, duplicates, concurrent edit protection");
            await Browse("Listening stats");
            if (list.Header == null || statsPeriod.IsEnabled) throw new Exception("Server stats failed");
            await LibraryScreenshot("Stats-Server");
            for (int i=0;i<24;i++) library!.Record(new(songs[i].Id,DateTimeOffset.UtcNow.AddDays(-i-1).ToUnixTimeSeconds(),(i*87)%211+55,80));
            await Browse("Listening stats");
            if (list.Header is not Microsoft.UI.Xaml.Controls.StackPanel { Children.Count: >= 5 } || !statsPeriod.IsEnabled)
                throw new Exception("Local stats failed");
            await LibraryScreenshot("Stats");
            Smoke.Log("Home, album detail and listening stats");
            var song = songs[0];
            if (tone != null)
            {
                volume.Value = .002;
                await CheckQueueHandoff();
                await CheckRadio();
                await CheckPodcasts();
                await CheckDeviceBrowser(tone);
                try
                {
                    SetQueue(songs,0);
                    ToggleTrayPlayer();
                    await Task.Delay(525);
                    if (trayPlayer == null || trayPlayer.AppWindow.Size.Height < 400) throw new Exception("Tray player layout · "+status.Text);
                    var app = trayPlayer.AppWindow;
                    var work = System.Windows.Forms.Screen.FromHandle(WinRT.Interop.WindowNative.GetWindowHandle(trayPlayer)).WorkingArea;
                    var bounds = new System.Drawing.Rectangle(app.Position.X,app.Position.Y,app.Size.Width,app.Size.Height);
                    if (!work.Contains(bounds)) throw new Exception("Tray player outside work area");
                    await CaptureForTest((FrameworkElement)trayPlayer.Content,"TrayPlayer");
                    await ClickForTest(trayPlayer.Content,"Play "+songs[4].Title);
                    if (position != 4) throw new Exception("Tray queue jump");
                    trayPlayer.Close();
                    Smoke.Log("Tray player, bounds and queue jump");
                    SetQueue(songs,0);
                    OpenMilkDrop();
                    bool detected = false;
                    for (int i=0; i<100; i++)
                    {
                        await Task.Delay(80);
                        detected |= VisualSamples(false).Any(sample => Math.Abs(sample) > 0);
                        if (detected && milk?.Rendered == true) break;
                    }
                    if (!detected || milk?.Rendered != true || mixer != null)
                        throw new Exception($"Default stream visualizer failed · audio {detected}, rendered {milk?.Rendered}, {status.Text}");
                    Smoke.Log("Windows player HTTP stream driving MilkDrop");
                    milk.Close();
                    await ClickForTest(libraryShell,"Now Playing");
                    await Task.Delay(350);
                    if (now?.Cover.Source == null || now.Scrub.Maximum < 30) throw new Exception("Now Playing not synchronized");
                    await now.CheckBackgrounds();
                    now.Panel(true);
                    await Task.Delay(500);
                    if (now.Lines.Content is not Microsoft.UI.Xaml.Controls.StackPanel { Children.Count: 5 }) throw new Exception("Lyrics panel failed");
                    await ClickForTest(now.Root,"Visualizer");
                    if (now.ShowingLyrics) throw new Exception("Visualizer did not close the old lyrics panel");
                    await ClickForTest(now.Root,"Lyrics");
                    await Task.Delay(1600);
                    if (now.Frames == 0) throw new Exception("Embedded visualizer failed " + status.Text);
                    now.WakeOverlay();
                    await SaveFrame(now.Embedded!,"WindowsNowPlaying");
                    await GrabWindow(this,"WindowsNowPlaying-Lyrics");
                    await ClickForTest(now.Root,"Lyrics");
                    await Task.Delay(350);
                    await GrabWindow(this,"WindowsNowPlaying-Visualizer");
                    var elapsed = player.PlaybackSession.Position.TotalSeconds;
                    await SwitchCurrentTrackToMixer();
                    if (mixer == null || !Playing || mixer.Position < elapsed-.05 || player.Source != null)
                        throw new Exception("Playing projector handoff lost position or playback · "+status.Text);
                    Smoke.Log("Projector handoff during playback · "+elapsed.ToString("F1")+" s");
                    ChangePresetSchedule(3);
                    for (int i=0;i<80 && !matchedPart;i++) await Task.Delay(100);
                    if (sectionAnalysis == null || !matchedPart)
                        throw new Exception("Live song analysis failed · "+analysisStatus);
                    Smoke.Log("Live mood selection · "+analysisStatus);
                    ChangePresetSchedule(1);
                    now.WakeOverlay();
                    await ClickForTest(now.Root,"Up Next");
                    if (now.Upcoming.Items.Count != 23) throw new Exception("Now Playing queue");
                    MoveUpcoming(2,-1);
                    if (queue[1].Id != songs[2].Id || now.Upcoming.Items.Count != 23) throw new Exception("Queue panel failed");
                    MoveUpcoming(1,1);
                    await now.CheckQueueControls();
                    await ClickForTest(now.Root,"MiniPlayer");
                    await Task.Delay(400);
                    if (small?.Cover.Source == null || AppWindow.IsVisible) throw new Exception("MiniPlayer handoff failed");
                    if (now.Embedded != null || small.Embedded != null) throw new Exception("MiniPlayer inherited a hidden renderer");
                    await ClickForTest(small.Root,"Visualizer");
                    await ClickForTest(small.Root,"Up Next");
                    await Task.Delay(1500);
                    if (small.Frames == 0 || mini!.AppWindow.ClientSize.Height <= mini.AppWindow.ClientSize.Width)
                        throw new Exception("MiniPlayer visualization or queue size failed");
                    await SaveFrame(small.Embedded!,"WindowsMini");
                    await GrabWindow(mini,"WindowsMini-Visualizer");
                    small.WakeOverlay();
                    await small.CheckPresetMenu();
                    await GrabWindow(mini,"WindowsMini-Presets");
                    await ClickForTest(small.Root,"Close preset browser");
                    if (small.Browser != null) throw new Exception("MiniPlayer preset browser did not close");
                    small.Scrub.Value = 11;
                    await Task.Delay(600);
                    if (small.Scrub.Value < 10 || small.Upcoming.Items.Count != 23) throw new Exception("MiniPlayer seek or queue failed");
                    Play(1);
                    await Task.Delay(600);
                    if (small.Upcoming.Items.Count != 22) throw new Exception("MiniPlayer next failed");
                    Pause();
                    elapsed = player.PlaybackSession.Position.TotalSeconds;
                    await SwitchCurrentTrackToMixer();
                    if (mixer == null || Playing || Math.Abs(mixer.Position-elapsed) > .4)
                        throw new Exception("Paused projector handoff failed · "+status.Text);
                    Toggle();
                    await Task.Delay(300);
                    if (!Playing || mixer.Position <= elapsed) throw new Exception("Projector handoff resume failed");
                    Smoke.Log("Projector handoff while paused and resume");
                    small.WakeOverlay();
                    await ClickForTest(small.Root,"Return to main window");
                    for (int i=0;i<50 && now.Frames == 0;i++) await Task.Delay(80);
                    if (!AppWindow.IsVisible || now.Upcoming.Items.Count != 22 || now.Frames == 0 || visualClients != 1)
                        throw new Exception("Now Playing renderer was not restored");
                    now.WakeOverlay();
                    await ClickForTest(now.Root,"MiniPlayer");
                    for (int i=0;i<50 && !(small?.Frames > 0);i++) await Task.Delay(80);
                    if (small == null || small.Frames == 0 || visualClients != 1) throw new Exception("MiniPlayer lost its visualizer choice");
                    await ClickForTest(small.Root,"Visualizer");
                    if (prefs.MiniVisualizer || small.Embedded != null) throw new Exception("MiniPlayer did not disable the visualizer");
                    await ClickForTest(small.Root,"Return to main window");
                    await ClickForTest(now.Root,"Visualizer");
                    if (now.Embedded != null || visualClients != 0) throw new Exception("Visualizers still running");
                    Smoke.Log("Album art, visualizer controls, mini presets and return through WinUI buttons");
                    HideNow();
                    Smoke.Log("Now Playing, MiniPlayer, seek, queue, next and return");
                }
                finally
                {
                    Pause();
                    StopMixer();
                    milk?.Close();
                    player.Source = null;
                    playback.Reset();
                    volume.Value = .8;
                }
            }
            await Local(song);
            await Browse("Downloads");
            if (view.Count != 1) throw new Exception("Offline view failed");
            await CheckDownloadsUI();
            playback.Replace(songs.ToArray(),0,false);
            await Browse("Up Next");
            list.SelectedIndex = 2;
            EditUpcoming(-1);
            if (queue[1].Id != songs[2].Id) throw new Exception("Queue reorder failed");
            list.SelectedIndex = 1;
            EditUpcoming(0);
            if (queue.Count != 23 || queue[1].Id != songs[1].Id) throw new Exception("Queue removal failed");
            Smoke.Log("Queue reorder and removal");
            ShowTrack(song);
            UpdateMediaKeys();
            if (transport?.DisplayUpdater.MusicProperties.Title != song.Title) throw new Exception("Media controls failed");
            Smoke.Log("Demo downloads, artwork and Windows media controls");
            if (File.Exists(Path.Combine(AppContext.BaseDirectory,"MusicSyncCore.dll")))
            {
                await CheckMixUI();
                await CheckAdvancedUI();
                await StartRemote(System.Net.IPAddress.Loopback,0);
                using var browser = new HttpClient { BaseAddress = new Uri(address!) };
                using var denied = await browser.GetAsync("api/state");
                if ((int)denied.StatusCode != 401) throw new Exception("Anonymous remote accepted");
                var code = Swift.Run("pairing",[]).Code;
                using var pairing = await browser.PostAsync("api/pair?code="+code,null);
                pairing.EnsureSuccessStatusCode();
                var state = await browser.GetStringAsync("api/state");
                if (!state.Contains(song.Title)) throw new Exception("Remote missing current track");
                using var command = await browser.PostAsync("api/command/repeat?mode=one",null);
                command.EnsureSuccessStatusCode();
                if (repeat.SelectedIndex != 2) throw new Exception("Repeat one failed");
                var original = queue.ToArray();
                foreach (string value in new[] {"on","true","off"})
                {
                    using var shuffle = await browser.PostAsync("api/command/shuffle?on="+value,null);
                    shuffle.EnsureSuccessStatusCode();
                    bool on = value != "off";
                    var remote = System.Text.Json.Nodes.JsonNode.Parse(await browser.GetStringAsync("api/state"));
                    if (playback.Shuffled != on || remote?["shuffle"]?.GetValue<bool>() != on)
                        throw new Exception("Remote shuffle state mismatch");
                }
                if (!queue.SequenceEqual(original)) throw new Exception("Remote unshuffle lost the order");
                await DisconnectRemote();
                Smoke.Log("Loopback browser pairing, state, repeat one and reversible shuffle");
            }
            Smoke.Log("PASS");
        }
        catch (Exception ex) { Smoke.Log(ex.ToString()); }
        finally { Close(); }
    }
}
