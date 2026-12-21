using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;
using Windows.UI;

namespace MusicSync;

sealed partial class MainWindow
{
    sealed partial class PlayerView
    {
        public PresetBrowser? Browser { get; private set; }

        public void BrowsePresets()
        {
            if (Embedded == null || Browser != null) return;
            host.CheckPresets();
            browsing = Embedded.Held = true;
            WakeOverlay();
            Browser = new PresetBrowser(Embedded,host.ToggleFavoritePreset,() =>
            {
                if (Embedded != null)
                {
                    Embedded.Held = false;
                    Embedded.RestartRotation();
                    if (Embedded != host.standalone && host.display?.State.Asset != null)
                        host.nextPreset = host.prefs.VisualSeconds > 0 ? Environment.TickCount64 + host.prefs.VisualSeconds*1000L : long.MaxValue;
                }
                browsing = false;
                if (Browser != null) Root.Children.Remove(Browser.Panel);
                Browser = null;
                WakeOverlay();
                presets.Focus(FocusState.Programmatic);
            });
            Root.Children.Add(Browser.Panel);
        }
    }

    sealed class PresetBrowser
    {
        record Entry(string Path,string Name,string Category);
        sealed record Card(Grid Container,Button Button,Grid Surface,CancellationTokenSource Cancel);
        public readonly Grid Panel = new() { RequestedTheme = ElementTheme.Dark };
        readonly TextBox search = new() { PlaceholderText = "Search presets", CornerRadius = new(9),
            Padding = new(33,6,9,7), VerticalAlignment = VerticalAlignment.Center };
        readonly ScrollViewer viewport = new() { HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        readonly Canvas grid = new();
        readonly TextBlock empty = PlayerText("No matching presets",15);
        readonly TextBlock summary = PlayerText("",12);
        readonly StackPanel menu = new() { Spacing = 3 };
        readonly ComboBox categoryMenu = new() { MaxWidth = 142,MinWidth = 64,VerticalAlignment = VerticalAlignment.Center };
        readonly Dictionary<string,Button> categories = new();
        readonly Dictionary<string,TextBlock> counts = new();
        readonly Dictionary<int,Card> visible = new();
        readonly MilkDrop renderer;
        readonly Action closed;
        readonly Entry[] entries;
        readonly PresetPreview.Keys keys = new();
        Entry[] shown = [];
        readonly Action<string> toggleFavorite;
        const string All = "All presets", Favorites = "Favorites";
        string category = All;
        int columns;
        int deferredFocus = -1;
        double cellWidth,rowHeight;
        bool disposed;
        MilkDrop? preview;
        Grid? playing;
        int version;
        public int Count => shown.Length;

        public async Task CheckHover()
        {
            if (!Smoke.Enabled || visible.Count == 0) throw new InvalidOperationException();
            var shownBefore = renderer.Current;
            var countBefore = renderer.Frames;
            var cell = visible.First();
            Hover(cell.Value.Surface,shown[cell.Key].Path);
            for (int i=0;i<80 && preview?.Rendered != true;i++) await Task.Delay(60);
            if (preview?.Rendered != true || shownBefore != renderer.Current || renderer.Frames <= countBefore)
                throw new Exception("Hover preview interrupted the main renderer");
            StopPreview(cell.Value.Surface);
        }
        public string Query { get => search.Text; set => search.Text = value; }
        public int Loaded { get; private set; }

        public PresetBrowser(MilkDrop viewer,Action<string> toggleFavorite,Action close)
        {
            this.toggleFavorite = toggleFavorite;
            Panel.TabFocusNavigation = Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Cycle;
            renderer = viewer;
            closed = close;
            string Category(string path) => path.StartsWith(MilkDrop.Packs+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)
                ? Path.GetFileName(Path.GetDirectoryName(path)) ?? "Installed"
                : path.StartsWith(MilkDrop.UserPresets+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase) ? "My presets" : "Built-in";
            entries = MilkDrop.PresetFiles().Select(path => new Entry(path,Path.GetFileNameWithoutExtension(path),Category(path)))
                .OrderBy(e => e.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
            var names = entries.Select(e => e.Category).Append(All).Append(Favorites).Distinct().OrderBy(c => c switch { All => 0,Favorites => 1,"Built-in" => 2,"My presets" => 3,_ => 4 })
                .ThenBy(c => c,StringComparer.CurrentCultureIgnoreCase).ToArray();
            foreach (var name in names)
            {
                var item = ActionButton(name,() => Select(name));
                counts[name] = PlayerText("",12);
                item.Content = Layout(false,(PlayerText(name,13,true),true),(counts[name],false));
                item.HorizontalAlignment = HorizontalAlignment.Stretch;
                item.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                item.Padding = new(11,8,11,8);
                item.CornerRadius = new(8);
                item.BorderThickness = new(0);
                if (name == Favorites) item.Margin = new(0,0,0,10);
                menu.Children.Add(item);
                categories.Add(name,item);
            }
            Hint(categoryMenu,"Preset category");
            categoryMenu.ItemsSource = names;
            categoryMenu.SelectionChanged += (_,_) =>
            {
                if (categoryMenu.SelectedItem is string name && name != category) Select(name);
            };
            var sidebar = new Border { Background = Glass(12), Width = 172, Padding = new(10,12,10,12),
                Child = new ScrollViewer { Content = menu } };
            Hint(search,"Search presets");
            search.TextChanged += (_,_) => Filter(false);
            search.KeyDown += (_,args) =>
            {
                if (args.Key == VirtualKey.Enter && shown.Length != 0) { Pick(0); args.Handled = true; }
                else if (args.Key == VirtualKey.Down && shown.Length != 0)
                {
                    int first = Math.Max(0,(int)Math.Ceiling(viewport.VerticalOffset/Math.Max(1,rowHeight))*columns);
                    FocusCard(Math.Min(first,shown.Length-1));
                    args.Handled = true;
                }
            };
            var lens = Glyph("\uE721",14);
            lens.HorizontalAlignment = HorizontalAlignment.Left;
            lens.Margin = new(11,0,0,0);
            lens.IsHitTestVisible = false;
            lens.Opacity = .7;
            var field = new Grid { Children = { search,lens } };
            var dismiss = PlayerIcon("\uE711","Close preset browser",Close,14,true);
            var toolbar = Layout(false,(categoryMenu,false),(field,true),(dismiss,false));
            toolbar.ColumnSpacing = 8;
            viewport.Content = grid;
            viewport.ViewChanged += (_,_) => Fill();
            viewport.SizeChanged += (_,_) => Resize();
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            empty.VerticalAlignment = VerticalAlignment.Center;
            var results = new Grid { Children = { viewport,empty } };
            var right = Layout(true,(toolbar,false),(results,true),(summary,false));
            right.Padding = new(14,12,14,12);
            var body = Layout(false,(sidebar,false),(right,true));
            body.ColumnSpacing = 0;
            var card = new Border { Background = Paint(31,31,36), BorderBrush = Glass(49), BorderThickness = new(1),
                CornerRadius = new(18), Margin = new(14), MaxHeight = 570, MaxWidth = 823, Child = body };
            card.SizeChanged += (_,args) =>
            {
                bool narrow = args.NewSize.Width < 685;
                sidebar.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
                categoryMenu.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
                bool small = args.NewSize.Width < 390;
                categoryMenu.Width = small ? 118 : 135;
                search.PlaceholderText = small ? "Search" : "Search presets";
                toolbar.ColumnSpacing = small ? 5 : 8;
            };
            var shade = new Border { Background = new SolidColorBrush(Color.FromArgb(153,0,0,0)) };
            shade.Tapped += (_,_) => Close();
            Panel.Children.Add(shade);
            Panel.Children.Add(card);
            Panel.PreviewKeyDown += (_,args) =>
            {
                if (args.Key == VirtualKey.Escape) { args.Handled = true; Close(); }
                else if (args.Key == VirtualKey.F && Microsoft.UI.Input.InputKeyboardSource
                    .GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
                {
                    args.Handled = true;
                    search.Focus(FocusState.Keyboard);
                    search.SelectAll();
                }
            };
            Panel.Loaded += (_,_) =>
            {
                PresetCatalog.Changed += Refresh;
                Select(All);
                search.Focus(FocusState.Programmatic);
                Panel.DispatcherQueue.TryEnqueue(() => Filter(true));
            };
            Panel.Unloaded += (_,_) => Release();
        }

        public void Refresh() { if (!disposed) Filter(false,true); }

        void Select(string name)
        {
            category = name;
            foreach (var (key,item) in categories) item.Background = name == key ? Glass(40) : Clear;
            categoryMenu.SelectedItem = name;
            Filter(true);
        }

        void Filter(bool center,bool preserve = false)
        {
            if (disposed) return;
            int first = rowHeight > 0 ? (int)(viewport.VerticalOffset/rowHeight)*columns : 0;
            string? anchor = preserve ? shown.ElementAtOrDefault(first)?.Path : null;
            double offset = preserve && rowHeight > 0 ? viewport.VerticalOffset%rowHeight : 0;
            string? focused = preserve ? visible.Where(pair => pair.Value.Button.FocusState == FocusState.Keyboard)
                .Select(pair => shown[pair.Key].Path).FirstOrDefault() : null;
            deferredFocus = -1;
            ResetCards();
            string query = search.Text.Trim();
            var available = entries.Where(e => e.Name.Contains(query,StringComparison.CurrentCultureIgnoreCase) &&
                PresetCatalog.Allowed(e.Path,renderer.Settings) && !renderer.Skipped.Contains(e.Path)).ToArray();
            var total = available.GroupBy(e => e.Category).ToDictionary(g => g.Key,g => g.Count());
            total[All] = available.Length;
            var favorites = available.Where(e => renderer.Settings.FavoritePresets.Contains(e.Name)).ToArray();
            total[Favorites] = favorites.Length;
            foreach (var (name,label) in counts) label.Text = total.GetValueOrDefault(name).ToString("N0");
            shown = category == All ? available : category == Favorites ? favorites : available.Where(e => category == e.Category).ToArray();
            empty.Text = renderer.Settings.FilterFlashing && PresetCatalog.Busy && query.Length == 0 ?
                "Checking presets for flashing…" : category == Favorites && query.Length == 0 ?
                "Star a preset to see it here" : "No matching presets";
            empty.Visibility = shown.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            summary.Text = (shown.Length == 1 ? "1 preset" : $"{shown.Length:N0} presets")+
                (shown.Length == 0 || viewport.ActualWidth < 325 ? "" : viewport.ActualWidth < 540 ? "  ·  Hover to preview" : "  ·  Hover or use arrow keys to preview  ·  Enter to select")+
                (renderer.Settings.FilterFlashing ? "  ·  Reduce flashing on" : "");
            Resize();
            int index = center ? Array.FindIndex(shown,x => x.Path == renderer.Current) : -1;
            grid.UpdateLayout();
            if (anchor != null)
            {
                index = Array.FindIndex(shown,x => x.Path == anchor);
                if (index < 0) index = Math.Min(first,shown.Length-1);
            }
            viewport.ChangeView(null,index < 0 ? 0 : Math.Max(0,index/columns*rowHeight+(preserve ? offset : -viewport.ActualHeight*.32)),null,true);
            if (focused != null) FocusCard(Array.FindIndex(shown,x => x.Path == focused));
            Fill();
        }

        void Resize()
        {
            double w = Math.Max(1,viewport.ActualWidth-10);
            columns = Math.Clamp((int)(w/180),1,4);
            cellWidth = w/columns;
            rowHeight = Math.Max(90,Math.Floor((cellWidth-12)*9/16)+59);
            grid.Width = w;
            grid.Height = rowHeight*((shown.Length+columns-1)/columns);
            ResetCards();
            Fill();
        }

        void FocusCard(int index)
        {
            if (index < 0 || index >= shown.Length || rowHeight == 0 || disposed) return;
            deferredFocus = index;
            double start = index/columns*rowHeight, end = start+rowHeight;
            double top = viewport.VerticalOffset, height = viewport.ActualHeight;
            if (start < top || end > top+height)
                viewport.ChangeView(null,start < top ? start : Math.Max(start-height+rowHeight,0),null,true);
            Fill();
        }

        bool NavigateCards(int index,VirtualKey key)
        {
            int page = columns*Math.Max(1,(int)(viewport.ActualHeight/rowHeight));
            if (index < columns && key == VirtualKey.Up)
            {
                search.Focus(FocusState.Keyboard);
                return true;
            }
            int target = key switch {
                VirtualKey.Up => index-columns, VirtualKey.Down => index+columns,
                VirtualKey.Left => index-1, VirtualKey.Right => index+1,
                VirtualKey.Home => 0, VirtualKey.End => shown.Length-1,
                VirtualKey.PageUp => index-page, VirtualKey.PageDown => index+page,
                _ => int.MinValue
            };
            if (target == int.MinValue || shown.Length == 0) return false;
            FocusCard(Math.Clamp(target,0,shown.Length-1));
            return true;
        }

        // Realize only the rows touching the viewport and one look-ahead
        // row. Installed packs can contain many thousands of presets.
        void Fill()
        {
            if (disposed || rowHeight == 0 || cellWidth < 70 || viewport.ActualHeight <= 0) return;
            int first = Math.Max(0,(int)(viewport.VerticalOffset/rowHeight)*columns);
            int after = Math.Min(shown.Length,((int)((viewport.VerticalOffset+viewport.ActualHeight)/rowHeight)+2)*columns);
            foreach (int i in visible.Keys.Where(i => i<first || i>=after).ToArray()) Recycle(i);
            for (int i=first;i<after;i++)
            {
                if (visible.ContainsKey(i)) continue;
                var entry = shown[i];
                var image = new Image { Stretch = Stretch.UniformToFill };
                var wait = new ProgressRing { Width = 19, Height = 19, IsActive = true, Foreground = White };
                var surface = new Grid { Background = Paint(8,8,10), Children = {image,wait} };
                bool current = entry.Path == renderer.Current;
                bool flashes = PresetCatalog.Flashes(entry.Path) == true;
                if (flashes)
                {
                    var icon = Glyph("\uE7BA",13);
                    icon.Foreground = Paint(255,208,99);
                    var badge = new Border { Background = Paint(36,31,24), CornerRadius = new(12),
                        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                        Padding = new(6), Margin = new(6), Child = icon };
                    Hint(badge,"This preset flashes in the preview test.");
                    surface.Children.Add(badge);
                }
                var edge = new Border { Height = rowHeight-59, CornerRadius = new(9),
                    BorderBrush = current ? Accent : Glass(38), BorderThickness = new(current ? 3 : 1), Child = surface };
                var label = PlayerText(entry.Name,12,current);
                label.MaxLines = 2;
                label.TextWrapping = TextWrapping.Wrap;
                int index = i;
                var b = ActionButton("",() => Pick(index));
                b.Content = new StackPanel { Spacing = 5,Children = { edge,label } };
                b.Padding = new(4);
                b.BorderThickness = new(0);
                b.Background = Clear;
                b.CornerRadius = new(10);
                b.Width = cellWidth-3;
                b.Height = rowHeight-3;
                b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                b.VerticalContentAlignment = VerticalAlignment.Top;
                Hint(b,flashes ? entry.Name+" · Flashes in the test clip" : entry.Name);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetPositionInSet(b,index+1);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetSizeOfSet(b,shown.Length);
                if (current) Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(b,"Current");
                b.PreviewKeyDown += (_,args) => { if (!args.Handled) args.Handled = NavigateCards(index,args.Key); };
                b.GotFocus += (_,_) => { if (b.FocusState == FocusState.Keyboard) Hover(surface,entry.Path); };
                b.LostFocus += (_,_) => StopPreview(surface);
                b.PointerEntered += (_,_) => Hover(surface,entry.Path);
                b.PointerExited += (_,_) => StopPreview(surface);
                bool favorite = renderer.Settings.FavoritePresets.Contains(entry.Name);
                var star = Glyph(favorite ? "\uE735" : "\uE734",15);
                star.Foreground = favorite ? Paint(255,209,87) : White;
                var mark = IconButton(star,(favorite ? "Remove from favorites · " : "Add to favorites · ")+entry.Name,() =>
                {
                    toggleFavorite(entry.Name);
                    Refresh();
                });
                mark.HorizontalAlignment = HorizontalAlignment.Left;
                mark.VerticalAlignment = VerticalAlignment.Top;
                mark.Margin = new(10,10,0,0);
                mark.Background = new SolidColorBrush(Color.FromArgb(190,16,16,20));
                mark.Width = mark.Height = 30;
                mark.Padding = new(0);
                mark.CornerRadius = new(15);
                var container = new Grid { Children = { b,mark } };
                Canvas.SetLeft(container,i%columns*cellWidth);
                Canvas.SetTop(container,i/columns*rowHeight);
                var token = new CancellationTokenSource();
                visible[i] = new(container,b,surface,token);
                grid.Children.Add(container);
                _ = Load(entry.Path,image,wait,token.Token);
            }
            if (deferredFocus >= 0 && visible.TryGetValue(deferredFocus,out var target))
            {
                deferredFocus = -1;
                target.Button.Focus(FocusState.Keyboard);
            }
        }

        public async Task CheckNavigation()
        {
            if (!Smoke.Enabled || shown.Length < 10) throw new InvalidOperationException();
            NavigateCards(0,VirtualKey.End);
            await Task.Delay(170);
            if (!visible.ContainsKey(shown.Length-1)) throw new Exception("End did not reach the final preset");
            double before = viewport.VerticalOffset;
            Refresh();
            await Task.Delay(170);
            if (Math.Abs(viewport.VerticalOffset-before) > 2) throw new Exception("Preset checks caused the browser to jump");
            NavigateCards(shown.Length-1,VirtualKey.Home);
            await Task.Delay(170);
            if (!visible.ContainsKey(0)) throw new Exception("Home did not reach the first preset");
        }

        public void Pick(int index)
        {
            if (disposed || index < 0 || index >= shown.Length) return;
            if (!PresetCatalog.Allowed(shown[index].Path,renderer.Settings)) { Refresh(); return; }
            renderer.SelectPreset(shown[index].Path);
            Close();
        }

        async Task Load(string file, Image image, ProgressRing wait, CancellationToken token)
        {
            try
            {
                string? photo = await PresetPreview.Picture(file,keys,token);
                if (token.IsCancellationRequested || disposed) return;
                if (photo != null)
                {
                    image.Source = new BitmapImage(new Uri(photo));
                    Loaded++;
                }
                else ((Grid)image.Parent).Children.Add(PlayerText("Cannot render",12));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Smoke.Trace("Preset preview · "+ex.Message); }
            finally { if (!token.IsCancellationRequested && !disposed) wait.IsActive = false; }
        }

        async void Hover(Grid surface,string file)
        {
            StopPreview(playing);
            int ticket = ++version;
            playing = surface;
            await Task.Delay(230);
            if (disposed || ticket != version || !surface.IsLoaded || !PresetCatalog.Allowed(file,renderer.Settings)) return;
            preview ??= renderer.CreatePreview();
            preview.SelectPreset(file);
            surface.Children.Add(preview.Surface);
        }

        void StopPreview(Grid? surface)
        {
            if (surface == null || surface != playing) return;
            version++;
            if (preview != null) surface.Children.Remove(preview.Surface);
            playing = null;
        }

        void Recycle(int index)
        {
            var card = visible[index];
            StopPreview(card.Surface);
            card.Cancel.Cancel();
            card.Cancel.Dispose();
            grid.Children.Remove(card.Container);
            visible.Remove(index);
        }
        void ResetCards() { foreach (int i in visible.Keys.ToArray()) Recycle(i); }
        void Release()
        {
            if (disposed) return;
            disposed = true;
            PresetCatalog.Changed -= Refresh;
            ResetCards();
            preview?.Dispose();
            preview = null;
        }
        public void Close()
        {
            if (disposed) return;
            Release();
            closed();
        }
    }
}
