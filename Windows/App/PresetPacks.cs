using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace MusicSync;

sealed partial class MainWindow
{
    static byte[]? ProjectorTexture(string path)
    {
        try
        {
            using var image = System.Drawing.Image.FromFile(path);
            if (image.Width > 8192 || image.Height > 8192 || image.Width*(long)image.Height > 16777216) return null;
            double scale = Math.Min(1,512d/Math.Max(image.Width,image.Height));
            using var png = new System.Drawing.Bitmap(Math.Max(1,(int)Math.Round(image.Width*scale)),
                Math.Max(1,(int)Math.Round(image.Height*scale)));
            using (var graphics = System.Drawing.Graphics.FromImage(png))
            {
                graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                graphics.DrawImage(image,0,0,png.Width,png.Height);
            }
            using var stream = new MemoryStream();
            png.Save(stream,System.Drawing.Imaging.ImageFormat.Png);
            return stream.ToArray();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or OutOfMemoryException or
            UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException) { return null; }
    }

    async Task<int> ImportPresets(Window window)
    {
        var picker = new FileOpenPicker();
        foreach (var type in new[] { ".milk",".png",".jpg",".jpeg",".bmp" }) picker.FileTypeFilter.Add(type);
        WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(window));
        var selection = await picker.PickMultipleFilesAsync();
        if (selection.Count == 0 || closed) return -1;
        var folder = Directory.CreateDirectory(MilkDrop.UserPresets);
        int imported = 0;
        foreach (var file in selection)
        {
            var source = new FileInfo(file.Path);
            if ((source.Attributes & FileAttributes.ReparsePoint) != 0 || source.Length <= 0) continue;
            var type = source.Extension.ToLowerInvariant();
            if (type == ".milk" ? source.Length > 1048576 :
                type is not (".png" or ".jpg" or ".jpeg" or ".bmp") || source.Length > 16777216) continue;
            var target = Path.Combine(folder.FullName,source.Name);
            if (File.Exists(target)) continue;
            source.CopyTo(target,false);
            imported++;
        }
        ReloadPresets();
        if (imported > 0) _ = PreparePresets(false);
        return imported;
    }

    Task PreparePresets(bool pictures) => PresetCompiler.Prepare(pictures,() =>
    {
        if (!closed) ReloadPresets();
    });

    sealed partial class SettingsWindow
    {
        static string[]? fonts;
        static string[] Fonts()
        {
            if (fonts != null) return fonts;
            using var installed = new System.Drawing.Text.InstalledFontCollection();
            return fonts = installed.Families.Select(f => f.Name).Where(n => n.Length > 0).Distinct().Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        }

        void Lettering(string title,string text,TitleFont font,Action<TitleFont> save)
        {
            // A font that was removed stays in the list, so that opening this page does not change the setting.
            var names = font.Family.Length > 0 && !Fonts().Contains(font.Family) ? [font.Family,..Fonts()] : Fonts();
            var sample = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center };
            void Change(TitleFont value)
            {
                font = value;
                save(value);
                // As MilkDrop shows it.
                ApplyFont(sample,value with { Family = value.Family.Length > 0 ? value.Family : "Times New Roman" },24,Microsoft.UI.Text.FontWeights.Normal);
                if (value.Look == TitleLook.Standard) sample.FontStyle = Windows.UI.Text.FontStyle.Italic;
            }
            Change(font);
            Section(title,
                Options("Font",["Default",..names],font.Family.Length == 0 ? 0 : Array.IndexOf(names,font.Family)+1,
                    i => Change(font with { Family = i == 0 ? "" : names[i-1] }),"Any TrueType font of this PC, also on a projector. Default is Times New Roman in MilkDrop. Applies from the next text.",230),
                Options("Size",TitleFont.Sizes.Select(n => n+"%").ToArray(),Array.IndexOf(TitleFont.Sizes,font.Size),i => Change(font with { Size = TitleFont.Sizes[i] }),"MilkDrop cuts large text sooner, unless long titles and lyrics wrap."),
                Options("Style",TitleFont.Looks,(int)font.Look,i => Change(font with { Look = (TitleLook)i })),
                Inset(sample));
        }

        void Visualizer()
        {
            host.CheckPresets();
            var times = UserPreferences.PresetIntervals.Where(s => s > 0).ToArray();
            bool reflecting = false;
            var rates = UserPreferences.VisualFrameRates;
            var scales = UserPreferences.VisualScales;
            var blends = UserPreferences.VisualBlendTimes;
            var live = Paragraph("");
            update = () =>
            {
                var active = host.milk ?? host.standalone ?? host.now?.Embedded ?? host.small?.Embedded ?? host.now?.Backdrop;
                live.Text = active?.Statistics ?? "Open the visualizer to see the frame rate, resolution and graphics adapter.";
            };
            var style = Choice("Style",MilkDrop.Styles,Prefs.VisualMode,i => { if (!reflecting) host.VisualStyle(i); });
            var lyrics = ToggleControl("Show synced lyrics",Prefs.VisualLyrics,on => Prefs.VisualLyrics = on);
            var wrap = ToggleControl("Wrap long titles and lyrics",Prefs.WrapTitles,on => Prefs.WrapTitles = on);
            var pin = ToggleControl("Keep controls visible",Prefs.KeepVisualControls,on => Prefs.KeepVisualControls = on);
            var metrics = ToggleControl("Show frame rate",Prefs.VisualMetrics,on => Prefs.VisualMetrics = on);
            var announce = ToggleControl("Announce songs",Prefs.AnnounceSongs,on => Prefs.AnnounceSongs = on);
            var limit = ToggleControl("Limit brightness changes",Prefs.ReduceFlashing,on => Prefs.ReduceFlashing = on);
            Section("Visualizer",Setting("Style",style),
                Setting("Show synced lyrics",lyrics),Setting("Announce songs",announce),
                Setting("Wrap long titles and lyrics",wrap,"MilkDrop shows long text on several lines, here and on a projector. The original MilkDrop cuts it with “…”. Applies from the next title or line."),
                Setting("Keep controls visible",pin,"Move the pointer to reveal controls. Press P to pin them or right-click MilkDrop for presets."),
                Setting("Limit brightness changes",limit,"Ease sudden changes in brightness with a short fade."),
                Setting("Separate window",Button("Open visualizer",host.OpenMilkDrop),
                    "Ctrl+T opens the visualizer. B browses presets, R picks a random one, arrow keys step through them and F toggles full screen."),
                Setting("Standalone visualizer",Button("Choose audio…",host.OpenStandalone),
                    "Ctrl+Shift+T opens a separate window for system audio or a microphone. Choose a device to start."));
            Lettering("Lyrics text","A line of the lyrics",Prefs.LyricFont,font => Prefs.LyricFont = font);
            Lettering("Announcement text","Artist – Song title",Prefs.AnnouncementFont,font => Prefs.AnnouncementFont = font);
            Section("Rendering",
                Setting("Show frame rate",metrics,"Press I to show or hide resolution and frame rate while rendering."),
                Options("Frame rate",rates.Select(f => f == 0 ? "Match display" : f+" FPS").ToArray(),
                    Array.IndexOf(rates,Prefs.VisualFrameRate),i => Prefs.VisualFrameRate = rates[i],
                    "Match display follows the monitor’s refresh rate."),
                Options("Effect rate",UserPreferences.VisualEffectRates.Select(f => f+" steps per second").ToArray(),
                    Array.IndexOf(UserPreferences.VisualEffectRates,Prefs.VisualEffectRate),i => Prefs.VisualEffectRate = UserPreferences.VisualEffectRates[i],
                    "Sets how fast and strong MilkDrop effects are, the same on this screen and on a projector. The frame rate does not change them. Most presets are made for 30 to 60."),
                Options("Render resolution",scales.Select(s => s == 100 ? "100% · Native" : s+"%").ToArray(),
                    Array.IndexOf(scales,Prefs.VisualScale),i => Prefs.VisualScale = scales[i],
                    "Lower the scale to reduce GPU use."),
                Inset(live));
            var duration = Options("Blend time",blends.Select(n => $"{n:0.#} seconds").ToArray(),
                Array.IndexOf(blends,Prefs.BlendSeconds),i => Prefs.BlendSeconds = blends[i]);
            Enable(duration,Prefs.BlendPresets);
            var cadence = Choice("Interval",times.Select(s => s+" seconds").ToArray(),
                Array.IndexOf(times,Prefs.VisualSeconds == 0 ? 20 : Prefs.VisualSeconds),i =>
                { if (!reflecting) host.ChangeInterval(times[i]); });
            var timing = Setting("Interval",cadence,"Also used while a song is being analyzed or has no clear sections.");
            var change = Choice("Change preset",UserPreferences.VisualChanges,Prefs.VisualChange,i =>
            {
                if (reflecting) return;
                host.ChangePresetSchedule(i);
                Enable(timing,i != 0);
            });
            var reduce = ToggleControl("Reduce flashing",Prefs.FilterFlashing,on => { if (!reflecting) host.FilterPresets(on); });
            var broken = ToggleControl("Include broken presets",Prefs.ShowBrokenPresets,on => { if (!reflecting) host.IncludeBroken(on); });
            var report = Paragraph("");
            var processing = Paragraph("");
            update += () =>
            {
                reflecting = true;
                try
                {
                    if (!style.IsDropDownOpen) style.SelectedIndex = Prefs.VisualMode;
                    pin.IsOn = Prefs.KeepVisualControls;
                    metrics.IsOn = Prefs.VisualMetrics;
                    lyrics.IsOn = Prefs.VisualLyrics;
                    announce.IsOn = Prefs.AnnounceSongs;
                    wrap.IsOn = Prefs.WrapTitles;
                    limit.IsOn = Prefs.ReduceFlashing;
                    reduce.IsOn = Prefs.FilterFlashing;
                    broken.IsOn = Prefs.ShowBrokenPresets;
                    if (!change.IsDropDownOpen) change.SelectedIndex = Prefs.VisualChange;
                    if (!cadence.IsDropDownOpen) cadence.SelectedIndex = Array.IndexOf(times,Prefs.VisualSeconds > 0 ? Prefs.VisualSeconds : 20);
                    Enable(timing,Prefs.VisualSeconds > 0);
                }
                finally { reflecting = false; }
                processing.Text = Prefs.VisualParts ? host.analysisStatus : "";
                processing.Visibility = processing.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                report.Text = $"{PresetCatalog.Checked:N0} of {PresetCatalog.Total:N0} presets checked  ·  {PresetCatalog.Flagged:N0} flagged";
                if (PresetCatalog.Errors != 0) report.Text += $"  ·  {PresetCatalog.Errors} unavailable";
            };
            Section("Preset changes",
                Setting("Change preset",change,"Song parts and mood use local analysis. On unmetered connections, a streamed song may be downloaded temporarily."),
                timing,
                Options("Next preset",["Random","Alphabetical"],Prefs.VisualShuffle ? 0 : 1,
                    i => Prefs.VisualShuffle = i == 0),
                ToggleRow("Blend between presets",Prefs.BlendPresets,on =>
                {
                    Prefs.BlendPresets = on;
                    Enable(duration,on);
                }),duration);
            Section("MilkDrop",
                Options("Compatibility",UserPreferences.CompatModes,Prefs.MilkDropCompat,host.ChangeCompat,
                    "projectM shows presets as projectM 4 does, and Butterchurn as they look in a browser."),
                Setting("Reduce flashing",reduce,"Skip unchecked presets and ones that flash during the test clip. Results can vary with the music."),
                Inset(new StackPanel { Spacing = 6, Children = { report,processing } }),
                Setting("Include broken presets",broken,"Show presets with damaged code, missing shaders or images, or an empty picture."),
                ToggleRow("Include built-in presets",Prefs.VisualBuiltIn,on =>
                {
                    Prefs.VisualBuiltIn = on;
                    host.RefreshRotation();
                },"Built-in presets stay available if your personal collection is empty."));
            var fall = new Slider { Minimum = .4, Maximum = 4, StepFrequency = .1, Value = Prefs.VisualFalloff, Width = 172 };
            fall.ValueChanged += (_,e) => { Prefs.VisualFalloff = e.NewValue; host.SavePreferences(); };
            Section("Spectrum",ToggleRow("Peak caps",Prefs.VisualPeaks,on => Prefs.VisualPeaks = on),
                ToggleRow("Segmented bars",Prefs.VisualSegments,on => Prefs.VisualSegments = on),
                Setting("Bar fall speed",fall));
            var query = new TextBox { PlaceholderText = "Filter presets", CornerRadius = new(7) };
            AutomationProperties.SetName(query,"Filter presets");
            var list = new ListView { Height = 190, CornerRadius = new(7), Background = Palette.Card };
            var files = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            var count = Label("",13,true);
            void Filter()
            {
                string text = query.Text.Trim();
                var matches = files.Keys.Where(name => name.Contains(text,StringComparison.OrdinalIgnoreCase))
                    .Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
                list.ItemsSource = matches;
                count.Text = $"{matches.Length:N0} presets";
            }
            void Load()
            {
                files.Clear();
                foreach (var path in MilkDrop.PresetFiles().Where(path => !PresetCatalog.Damaged(path,Prefs)))
                    files[Path.GetFileNameWithoutExtension(path)] = path;
                Filter();
            }
            void Show()
            {
                if (list.SelectedItem is not string title || !files.TryGetValue(title,out var path)) return;
                if (!PresetCatalog.Allowed(path,Prefs))
                {
                    Message(PresetCatalog.Unavailable(path),InfoBarSeverity.Warning);
                    return;
                }
                host.VisualStyle(2);
                if (host.milk != null) { host.milk.SelectPreset(path); host.milk.Activate(); return; }
                host.ShowMain();
                host.OpenNow();
                if (host.now!.Embedded == null) host.now.ToggleVisuals();
                host.now.Embedded?.SelectPreset(path);
            }
            var open = Button("Show preset",Show,true);
            var project = Button("Show on projector",() =>
            {
                if (list.SelectedItem is string title && files.TryGetValue(title,out var path))
                    SendProjectorPreset(path);
            });
            open.IsEnabled = project.IsEnabled = false;
            list.SelectionChanged += (_,_) => open.IsEnabled = project.IsEnabled = list.SelectedIndex >= 0;
            list.DoubleTapped += (_,_) => Show();
            query.TextChanged += (_,_) => Filter();
            var load = Command("Import…",async () =>
            {
                int imported = await host.ImportPresets(this);
                if (disposed || imported < 0) return;
                Load();
                Message($"Imported {imported} files. Existing files are kept.");
            });
            Section("Preset library",Inset(new StackPanel { Spacing = 10, Children = {
                Paragraph("Select .milk presets and any matching PNG, JPEG or BMP textures together."),
                query,list,Layout(false,(count,true),(load,false),(open,false)),project } }));
            Load();
            var listed = (PresetCatalog.Revision,Prefs.ShowBrokenPresets);
            update += () =>
            {
                var state = (PresetCatalog.Revision,Prefs.ShowBrokenPresets);
                if (state == listed) return;
                listed = state;
                Load();
            };
            var precompile = Button("Compile all presets",() =>
            {
                if (PresetCompiler.Running) PresetCompiler.Stop();
                else _ = host.PreparePresets(true);
            });
            var progress = new ProgressBar { Height = 4, Maximum = 1 };
            var details = Paragraph("");
            void UpdateCompiler()
            {
                bool active = PresetCompiler.Running;
                string label = active ? "Stop" : "Compile all presets";
                if (!Equals(precompile.Content,label)) precompile.Content = label;
                AutomationProperties.SetName(precompile,label);
                details.Text = PresetCompiler.Status;
                progress.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                progress.Value = Math.Clamp(PresetCompiler.Done/(double)Math.Max(1,PresetCompiler.Total),0,1);
            }
            UpdateCompiler();
            update += UpdateCompiler;
            Section("Compile ahead",Setting("Shaders and previews",precompile,
                "Prepare every installed preset. Incompatible presets are skipped during rotation."),
                Inset(new StackPanel { Spacing = 6, Children = { details,progress } }));
            PresetPacks(() => { host.ReloadPresets(); Load(); });
        }

        void PresetPacks(Action refresh)
        {
            var folder = MilkDrop.Packs;
            var panel = new StackPanel { Spacing = 5 };
            var note = Paragraph("Download categories of the Cream of the Crop collection, with compiled shaders and previews. Installed presets join rotation immediately.");
            var selected = new HashSet<string>();
            var cancel = Button("Cancel",() => {});
            var buttons = Row();
            CancellationTokenSource? active = null;
            Button install = null!;
            install = Command("Download",Download);
            buttons.Children.Add(install);
            buttons.Children.Add(cancel);
            cancel.Click += (_,_) => active?.Cancel();
            cancel.Visibility = Visibility.Collapsed;
            void Update()
            {
                panel.Children.Clear();
                selected.Clear();
                install.IsEnabled = false;
                int available = 0;
                foreach (var category in PresetPack.Categories)
                {
                    int count = PresetPack.Files(folder,category).Count();
                    if (count == 0)
                    {
                        var item = new CheckBox { Content = category };
                        item.Checked += (_,_) => { selected.Add(category); install.IsEnabled = true; };
                        item.Unchecked += (_,_) => { selected.Remove(category); install.IsEnabled = selected.Count > 0; };
                        panel.Children.Add(item);
                        available++;
                    }
                    else
                    {
                        var remove = Command("Remove…",async () =>
                        {
                            if (!await Confirm("Remove "+category+"?","This deletes the downloaded presets in this category.","Remove")) return;
                            foreach (var file in PresetPack.Files(folder,category)) File.Delete(file);
                            Directory.Delete(Path.Combine(folder,category));
                            refresh();
                            Update();
                        });
                        panel.Children.Add(Layout(false,(Label($"{category}   ·   {count}"),true),(remove,false)));
                    }
                }
                if (available > 0) panel.Children.Insert(0,Button("Select all",() =>
                {
                    foreach (var item in panel.Children.OfType<CheckBox>()) item.IsChecked = true;
                }));
                buttons.Visibility = available > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            async Task Download()
            {
                if (selected.Count == 0) return;
                if (Prefs.PresetAccess == ServiceRule.Deny)
                    throw new InvalidOperationException("Preset downloads are disabled in Advanced settings.");
                if (Prefs.PresetAccess == ServiceRule.Ask && !await Confirm("Download presets?",
                    "Connect to musicsync-cache.cfb.wtf to download the selected categories. If it is unavailable, the app downloads the Cream of the Crop archive from codeload.github.com.","Download")) return;
                var categories = selected.ToArray();
                cancel.Visibility = Visibility.Visible;
                panel.IsHitTestVisible = false;
                note.Text = "Reading the preset cache…";
                using var token = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                active = token;
                var progress = new Progress<int>(n => { if (!disposed && active == token) note.Text = $"Read {n:N0} presets"; });
                try
                {
                    var share = new Progress<double>(part => { if (!disposed && active == token) note.Text = $"Downloading  ·  {part:P0}"; });
                    var measures = await Task.Run(() => PresetCompiler.Fetch(folder,categories,share,token.Token));
                    if (measures != null) await PresetCatalog.Add(measures);
                    else
                    {
                        if (!disposed) note.Text = "Reading archive from GitHub…";
                        await Task.Run(() => PresetPack.Download(folder,categories,progress,token.Token));
                    }
                    host.presetFiles = null;
                    if (disposed) return;
                    refresh();
                    Update();
                    note.Text = "Preset packs installed.";
                    _ = host.PreparePresets(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                { if (!disposed) note.Text = "Download cancelled."; }
                finally
                {
                    active = null;
                    if (!disposed)
                    {
                        cancel.Visibility = Visibility.Collapsed;
                        panel.IsHitTestVisible = true;
                        DispatcherQueue.TryEnqueue(() => install.IsEnabled = selected.Count > 0);
                    }
                }
            }
            Update();
            Section("Get more presets",Inset(new StackPanel { Spacing = 12, Children = { note,panel,buttons } }));
        }
    }
}
