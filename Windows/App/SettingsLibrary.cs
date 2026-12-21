using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace MusicSync;

sealed partial class MainWindow
{
    sealed partial class SettingsWindow
    {
        void RedrawHome()
        {
            if (host.page == "Home" && host.library != null)
            {
                host.restoreOffset = host.home.VerticalOffset;
                host.ShowHome();
            }
        }

        void LibraryPage()
        {
            if (host.library != null) LibraryProgress();
            else HasAccount();

            Section("Listening history",
                ToggleRow("Private session",host.privateSession,on =>
                {
                    host.privateSession = on;
                    if (on) { host.recorder = null; host.positionTrack = null; host.HideOffer(); }
                },"Pause play history, bookmarks and scrobbling until you turn this off or restart MusicSync."),
                ToggleRow("Send plays to the server",Prefs.Scrobble,on => Prefs.Scrobble = on,
                    Demo.Public ? "The public demo never writes to the server." : "Scrobble once per track after half the song or four minutes."),
                Options("Listening stats and mixes",["Local first","Server only"],Prefs.ServerStats ? 1 : 0,i =>
                {
                    Prefs.ServerStats = i == 1;
                    RedrawHome();
                    if (host.page is "Listening stats" or "Made for You") host.Run(() => host.Browse(host.page));
                },"Local first uses server play counts when this computer has no history."));
            var external = ToggleRow("Search LRCLIB automatically",Prefs.UseLyricsService,on =>
            {
                Prefs.UseLyricsService = on;
                Prefs.LyricAccess = on ? ServiceRule.Allow : ServiceRule.Ask;
            },Prefs.LyricAccess == ServiceRule.Deny ? "Blocked in Advanced settings." :
                "When server lyrics are missing, send the artist, song title, album and duration to lrclib.net.");
            Enable(external,Prefs.LyricAccess != ServiceRule.Deny);
            Section("Lyrics",external);

            var shelves = new StackPanel();
            void RenderShelves()
            {
                shelves.Children.Clear();
                foreach (string shelf in Prefs.ShelfOrder)
                {
                    int index = Array.IndexOf(Prefs.ShelfOrder,shelf);
                    void Move(int delta)
                    {
                        int target = index + delta;
                        var order = Prefs.ShelfOrder;
                        if (target < 0 || target >= order.Length) return;
                        (order[index],order[target]) = (order[target],order[index]);
                        host.SavePreferences();
                        RenderShelves();
                        RedrawHome();
                    }
                    var up = IconButton(Glyph("\uE70E",12),"Move "+shelf+" up",() => Move(-1));
                    var down = IconButton(Glyph("\uE70D",12),"Move "+shelf+" down",() => Move(1));
                    up.IsEnabled = index > 0;
                    down.IsEnabled = index < Prefs.ShelfOrder.Length-1;
                    var visible = ToggleControl("Show "+shelf,Prefs.Shelves.Contains(shelf),on =>
                    {
                        if (!on && Prefs.Shelves.Length < 2) throw new InvalidOperationException("Keep at least one Home shelf visible.");
                        Prefs.Shelves = on ? Prefs.Shelves.Union([shelf]).ToArray() : Prefs.Shelves.Except([shelf]).ToArray();
                        RedrawHome();
                    });
                    shelves.Children.Add(Setting(shelf,Row(up,down,visible)));
                }
            }
            RenderShelves();
            Section("Home shelves",shelves,Setting("Original order and visibility",Button("Restore",() =>
            {
                Prefs.Shelves = shelfNames.ToArray();
                Prefs.ShelfOrder = shelfNames.ToArray();
                host.SavePreferences();
                RenderShelves();
                RedrawHome();
            })));
        }

        public static string Size(long bytes) => bytes switch
        {
            >= 1_000_000_000 => $"{bytes/1e9:0.##} GB",
            >= 1_000_000 => $"{bytes/1e6:0.#} MB",
            >= 1_000 => $"{bytes/1e3:0.#} KB",
            _ => $"{bytes:N0} B"
        };

        async void StorageSummary(Library db,Action<StorageUsage> loaded)
        {
            int version = revision;
            try
            {
                var usage = await Task.Run(db.Measure);
                if (Active(version) && db == host.library) loaded(usage);
            }
            catch (Exception ex) { if (Active(version)) Error(ex); }
        }

        void Downloads()
        {
            var rate = Rate(Prefs.OfflineBitrate,b => Prefs.OfflineBitrate = b);
            Enable(rate,Prefs.OfflineFormat != 0);
            var format = Options("Audio format",formats,Prefs.OfflineFormat,i =>
            {
                Prefs.OfflineFormat = i;
                Enable(rate,i != 0);
            },"Applies to new downloads. AAC and MP3 require server conversion.");
            var limits = UserPreferences.Limits;
            Section("Save for offline playback",format,rate,
                Options("Download limit",limits.Select(n => n == 0 ? "Unlimited" : n+" GB").ToArray(),
                    Array.IndexOf(limits,Prefs.OfflineLimitGB),i => Prefs.OfflineLimitGB = limits[i],
                    "Stops new downloads at the limit. Existing songs stay on this computer."));
            if (!HasAccount()) return;
            var db = host.library!;
            var usage = Paragraph("Calculating…",false,16);
            var stats = new StackPanel { Spacing = 6, Children = { usage,Paragraph("Offline music in this account") } };
            var clear = Command("Remove…",async () =>
            {
                if (!await Confirm("Remove downloads?","Remove saved music in this library from the computer? The current track, artwork, playlists and server files will be kept.","Remove")) return;
                if (db != host.library) return;
                var active = host.transfers!;
                host.StopDownloads();
                var current = host.queue.ElementAtOrDefault(host.position)?.Id;
                var source = host.songs.ToArray();
                await Task.Run(() => active.Remove(active.Rows(source).Select(r => r.Song).Where(s => s.Id != current)));
                if (host.page == "Downloads") host.Run(() => host.Browse("Downloads"));
                if (Selected == SettingsPage.Downloads && !disposed) Switch(Selected);
            });
            clear.IsEnabled = false;
            Section("Storage",Inset(stats),
                Setting("View saved music",Button("Downloads",() => OpenLibrary("Downloads"))),
                Setting("Remove downloads",clear,"Offline smart playlists may download matches again on refresh."));
            StorageSummary(db,data =>
            {
                usage.Text = $"{data.Songs:N0} songs   ·   {Size(data.AudioBytes)}";
                clear.IsEnabled = data.Songs > 0;
            });
            SmartDownloadSettings();
        }

        void Sync()
        {
            Section("Transfer defaults",Options("Format",["Automatic","Stock AAC","Rockbox FLAC","Rockbox Opus"],
                Prefs.SyncFormat,i => Prefs.SyncFormat = i,"Automatic chooses AAC for an iPod database and FLAC for Rockbox."),
                ToggleRow("Send iPod plays to the server",Prefs.SyncPlays,on => Prefs.SyncPlays = on,
                    "Applies to stock firmware. Disabled on the read-only public demo."));
            var policy = Prefs.DevicePolicy;
            var workers = Enumerable.Range(1,SyncPolicy.MaxWorkers).ToArray();
            Section("Converter",
                Options("AAC bitrate",SyncPolicy.AacRates.Select(n => n+" kbps").ToArray(),Array.IndexOf(SyncPolicy.AacRates,policy.Aac),
                    i => Prefs.DevicePolicy = Prefs.DevicePolicy with { Aac = SyncPolicy.AacRates[i] }),
                Options("Opus bitrate",SyncPolicy.OpusRates.Select(n => n+" kbps").ToArray(),Array.IndexOf(SyncPolicy.OpusRates,policy.Opus),
                    i => Prefs.DevicePolicy = Prefs.DevicePolicy with { Opus = SyncPolicy.OpusRates[i] }),
                Options("Concurrent conversions",workers.Select(i => i.ToString()).ToArray(),policy.Workers-1,
                    i => Prefs.DevicePolicy = Prefs.DevicePolicy with { Workers = i+1 },
                    "Convert several files at a time with FFmpeg. Use fewer workers on a slow USB connection."));
            Section("On this iPod",
                Options("Sound Check",["Album gain","Track gain","Off"],policy.SoundCheck,
                    i => Prefs.DevicePolicy = Prefs.DevicePolicy with { SoundCheck = i },
                    "Use ReplayGain metadata for new AAC tracks."),
                ToggleRow("Add server lyrics",policy.Lyrics,on => Prefs.DevicePolicy = Prefs.DevicePolicy with { Lyrics = on },
                    "Include lyrics from your server in new songs when available."),
                ToggleRow("Include whole albums",policy.FullAlbums,on => Prefs.DevicePolicy = Prefs.DevicePolicy with { FullAlbums = on },
                    "Add the rest of each album while preserving the original playlist order."),
                Options("Keep free",SyncPolicy.Reserves.Select(n => n == 0 ? "No reserve" : TrackColumns.Size(n)).ToArray(),
                    Array.IndexOf(SyncPolicy.Reserves,policy.KeepFree),
                    i => Prefs.DevicePolicy = Prefs.DevicePolicy with { KeepFree = SyncPolicy.Reserves[i] },
                    "The review screen estimates converted sizes before a transfer."));
            var devices = new StackPanel { Spacing = 10, Children = { Paragraph("Looking for connected devices…") } };
            var open = Button("Browse device",() =>
            {
                host.ShowMain();
                host.Run(host.DeviceOverview);
            });
            open.IsEnabled = false;
            async Task Scan()
            {
                var version = revision;
                var drives = await Task.Run(MusicDevices);
                if (!Active(version)) return;
                devices.Children.Clear();
                if (drives.Count == 0) devices.Children.Add(Copy("No device connected",
                    "Connect an iPod in disk mode or a Rockbox device. Windows needs to assign it a drive letter."));
                foreach (var drive in drives)
                    devices.Children.Add(Copy(drive.Name+"  "+drive.VolumeLabel,$"{Size(drive.AvailableFreeSpace)} free of {Size(drive.TotalSize)}  ·  {drive.DriveFormat}"));
                open.IsEnabled = drives.Count > 0;
            }
            Section("Devices",Inset(devices),Inset(Row(Command("Scan again",Scan),open)));
            Section("Add music",Inset(Paragraph("Back up the device and close iTunes before syncing. Drag an album or songs to iPod in the sidebar, then review the format and the FireWire GUID. Stock sync is experimental and needs FAT32. Conversion uses FFmpeg.")));
            _ = FirstScan();
            async Task FirstScan() { try { await Scan(); } catch (Exception ex) { if (Selected == SettingsPage.Sync) Error(ex); } }
        }

        void Advanced()
        {
            Section("Network",Options("Server timeout",UserPreferences.Timeouts.Select(t => t+" seconds").ToArray(),
                Array.IndexOf(UserPreferences.Timeouts,Prefs.Timeout),i =>
                {
                    Prefs.Timeout = UserPreferences.Timeouts[i];
                    if (host.server != null) host.server.RequestSeconds = Prefs.Timeout;
                },"Applies to new library and metadata requests."));
            ServicePermissions();
            if (host.library is {} db)
            {
                var art = Label("…",13,true);
                var lyrics = Label("…",13,true);
                void Update() => StorageSummary(db,s =>
                {
                    art.Text = Size(s.ArtworkBytes);
                    lyrics.Text = Size(s.LyricBytes);
                });
                async Task Clear(bool covers)
                {
                    if (!await Confirm(covers ? "Clear saved artwork?" : "Clear saved lyrics?",
                        "This data will be fetched the next time it is needed. It will be unavailable offline until then.","Clear")) return;
                    await Task.Run(() => db.ClearCache(covers));
                    if (covers) host.images.Clear();
                    Update();
                }
                var limits = UserPreferences.CoverLimits;
                async Task Trim(long limit)
                {
                    try
                    {
                        await Task.Run(() => db.TrimArtwork(limit));
                        if (!disposed && Selected == SettingsPage.Advanced) Update();
                    }
                    catch (Exception ex) { if (!disposed) Error(ex); }
                }
                Section("Local data",
                    Options("Artwork cache limit",limits.Select(n => n == 0 ? "Unlimited" : Size(n*1_000_000L)).ToArray(),
                        Array.IndexOf(limits,Prefs.CoverCacheMB),i =>
                        {
                            Prefs.CoverCacheMB = limits[i];
                            db.ArtworkLimit = limits[i]*1_000_000L;
                            _ = Trim(db.ArtworkLimit);
                        },"The oldest cached covers are removed first."),
                    Setting("Album artwork",Row(art,Command("Clear…",() => Clear(true)))),
                    Setting("Cached lyrics",Row(lyrics,Command("Clear…",() => Clear(false)))),
                    Setting("Clear listening history",Command("Clear…",async () =>
                    {
                        if (!await Confirm("Clear local history?","This permanently removes play history for this server from this computer. Server play counts stay intact.","Clear")) return;
                        host.recorder = null;
                        File.Delete(Path.Combine(db.Folder,"plays.jsonl"));
                        RedrawHome();
                        if (host.page == "Listening stats") host.Run(() => host.Browse(host.page));
                        Message("Local listening history cleared.");
                    })));
                Update();
            }
            Section("Troubleshooting",Setting("Export diagnostics",Command("Save report…",SaveReport),
                "Includes system version, player settings, library counts and component availability. Excludes accounts, song titles and paths."),
                Setting("Restore defaults",Command("Reset settings…",ConfirmReset),
                    "Keep your account, library, downloads and paired devices."));
        }

        async Task SaveReport()
        {
            var picker = new FileSavePicker { SuggestedFileName = "MusicSync diagnostics" };
            picker.FileTypeChoices.Add("Text",[".txt"]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSaveFileAsync();
            if (file == null) return;
            var details = new List<string> {
                "MusicSync for Windows "+typeof(MainWindow).Assembly.GetName().Version,
                Environment.OSVersion.VersionString, ".NET "+Environment.Version,
                $"Library · {host.songs.Count} songs", $"Queue · {host.queue.Count} songs",
                $"Playback mode · {host.mixMode}", $"Equalizer · {host.eqOn}", $"Playback rate · {host.playbackSpeed}",
                $"Metered network · {IsMetered()}", $"Projector · {host.display != null}" };
            foreach (var component in new[] {"MusicSyncCore.dll","MusicSyncVisualizer.dll","ffmpeg.exe"})
                details.Add(component+" · "+(File.Exists(Path.Combine(AppContext.BaseDirectory,component)) ? "installed" : "missing"));
            await File.WriteAllLinesAsync(file.Path,details);
            Message("Diagnostics saved.",InfoBarSeverity.Success);
        }
    }
}
