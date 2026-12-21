using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI;

namespace MusicSync;

sealed partial class MainWindow
{
    SettingsWindow? preferences;
    SettingsPage lastSettingsPage = SettingsPage.General;

    // Settings must remain available while library requests are in flight.
    void OpenPreferences(SettingsPage? page = null)
    {
        if (closed) return;
        try
        {
            if (preferences == null)
            {
                preferences = new SettingsWindow(this,page ?? lastSettingsPage);
                preferences.Closed += (_,_) => preferences = null;
            }
            else if (page.HasValue) preferences.Select(page.Value);
            if (preferences.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
                presenter.Restore();
            if (Smoke.Background) preferences.AppWindow.Show(false);
            else preferences.Activate();
        }
        catch (Exception ex) { status.Text = "Settings · "+ex.Message; Smoke.Trace(ex.ToString()); }
    }

    sealed partial class SettingsWindow : Window
    {
        readonly MainWindow host;
        readonly TextBox search = new() { PlaceholderText = "Search settings", Padding = new(32,7,9,7), CornerRadius = new(8) };
        readonly Dictionary<SettingsPage,Button> links = [];
        readonly StackPanel menu = new() { Spacing = 2 };
        readonly StackPanel content = new() { Spacing = 20 };
        readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        readonly TextBlock title = Label("",27);
        readonly InfoBar notice = new() { IsClosable = true, Visibility = Visibility.Collapsed, CornerRadius = new(8) };
        readonly Grid root;

        public void ApplyTheme()
        {
            root.RequestedTheme = host.playerHost.RequestedTheme;
            PlayerCaption(this,false);
        }
        readonly bool sharing = !Demo.Public;
        readonly CancellationTokenSource lifetime = new();
        readonly DispatcherTimer pulse = new() { Interval = TimeSpan.FromSeconds(1) };
        Action? update;
        Discovery? projectorBrowse;
        int revision;
        bool disposed, working;
        ContentDialog? modal;

        public SettingsPage Selected { get; private set; }
        public string Query { get => search.Text; set => search.Text = value; }
        public bool HasResults => links.Values.Any(b => b.Visibility == Visibility.Visible);
        public FrameworkElement Body => content;
        public double Offset => scroll.VerticalOffset;
        public void ScrollTo(double y) => scroll.ChangeView(null,y,null,true);

        public SettingsWindow(MainWindow host,SettingsPage page)
        {
            this.host = host;
            Title = "MusicSync · Settings";
            var sidebar = Sidebar();
            var app = Layout(true,(title,false),(notice,false),(scroll,true));
            app.RowSpacing = 12;
            title.FontWeight = FontWeights.Bold;
            title.Margin = new(28,24,24,0);
            notice.Margin = new(28,0,24,0);
            notice.Closed += (_,_) => { if (!notice.IsOpen) notice.Visibility = Visibility.Collapsed; };
            content.Margin = new(28,0,24,28);
            content.MaxWidth = 740;
            content.HorizontalAlignment = HorizontalAlignment.Stretch;
            scroll.Content = content;
            root = Layout(false,(sidebar,false),(app,true));
            root.ColumnSpacing = 0;
            root.Background = Palette.Preferences;
            Content = root;
            ApplyTheme();
            AppWindow.SetIcon(Microsoft.UI.Win32Interop.GetIconIdFromIcon(host.tray.Icon!.Handle));
            var area = DisplayArea.GetFromWindowId(host.AppWindow.Id,DisplayAreaFallback.Nearest).WorkArea;
            double scale = host.Content.XamlRoot?.RasterizationScale ?? 1;
            var size = host.AppWindow.Size;
            var origin = host.AppWindow.Position;
            int w = Math.Min((int)(888*scale),area.Width);
            int h = Math.Min((int)(716*scale),area.Height);
            AppWindow.MoveAndResize(new(
                Math.Clamp(origin.X+(size.Width-w)/2,area.X,area.X+area.Width-w),
                Math.Clamp(origin.Y+(size.Height-h)/2,area.Y,area.Y+area.Height-h),w,h));
            if (AppWindow.Presenter is OverlappedPresenter p)
            {
                p.PreferredMinimumWidth = Math.Min(w,(int)(636*scale));
                p.PreferredMinimumHeight = Math.Min(h,(int)(420*scale));
            }
            root.SizeChanged += (_,e) =>
            {
                var narrow = e.NewSize.Width < 790;
                sidebar.Width = narrow ? 190 : 222;
                var pad = narrow ? 16 : 28;
                content.Margin = new(pad,0,pad,28);
                title.Margin = new(pad,20,pad,0);
                notice.Margin = new(pad,0,pad,0);
            };
            AutomationProperties.SetAcceleratorKey(search,"Ctrl+F");
            BindWindowKey(root,VirtualKey.F,() => { search.Focus(FocusState.Keyboard); search.SelectAll(); },VirtualKeyModifiers.Control);
            root.PreviewKeyDown += RecordKey;
            Activated += (_,e) =>
            {
                if (e.WindowActivationState == WindowActivationState.Deactivated) EndRecording();
            };
            root.KeyDown += (_,args) =>
            {
                if (args.Key != VirtualKey.Escape || modal != null || args.Handled) return;
                args.Handled = true;
                if (search.Text.Length > 0) search.Text = "";
                else Close();
            };
            pulse.Tick += (_,_) => { if (!disposed) update?.Invoke(); };
            pulse.Start();
            Closed += (_,_) =>
            {
                EndRecording();
                disposed = true;
                pulse.Stop();
                lifetime.Cancel();
                lifetime.Dispose();
                projectorBrowse?.Dispose();
                update = null;
                if (secret != null) secret.Password = "";
            };
            Select(page);
        }

        void UpdateTab(Button button, SettingsPage page)
        {
            button.Background = page == Selected || button.IsPressed ? Palette.PanelSelection :
                button.IsPointerOver ? Palette.PanelHover : Clear;
        }

        Grid Sidebar()
        {
            var glass = Glyph("\uE721",14);
            glass.Margin = new(11,0,0,0);
            glass.HorizontalAlignment = HorizontalAlignment.Left;
            glass.Foreground = Muted;
            glass.IsHitTestVisible = false;
            var field = new Grid { Margin = new(4,0,4,0), Children = { search,glass } };
            AutomationProperties.SetName(search,"Search settings");
            search.TextChanged += (_,_) => FilterMenu();
            search.KeyDown += (_,args) =>
            {
                if (args.Key is VirtualKey.Down or VirtualKey.Enter && HasResults)
                {
                    links[Selected].Focus(FocusState.Keyboard);
                    args.Handled = true;
                }
            };
            // Keep the content stationary. The stock button template animates
            // its presenter and overrides the selected background on hover.
            var tabTemplate = (ControlTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load("""
                <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Button">
                    <ContentPresenter Content="{TemplateBinding Content}"
                        Background="{TemplateBinding Background}" CornerRadius="{TemplateBinding CornerRadius}"
                        Padding="{TemplateBinding Padding}" HorizontalContentAlignment="Left"
                        VerticalContentAlignment="Center"/>
                </ControlTemplate>
                """);
            foreach (var item in SettingsIndex.Search("",sharing))
            {
                var (symbol,r,g,b) = item.Page switch {
                    SettingsPage.General => ("\uE713",110,117,131),
                    SettingsPage.Appearance => ("\uE790",92,85,204),
                    SettingsPage.Playback => ("\uE768",230,39,75),
                    SettingsPage.Visualizer => ("\uE9D2",213,58,150),
                    SettingsPage.Projector => ("\uE95E",89,89,204),
                    SettingsPage.Server => ("\uE753",34,126,222),
                    SettingsPage.Library => ("\uE8F1",233,132,21),
                    SettingsPage.Downloads => ("\uE896",34,160,91),
                    SettingsPage.Sync => ("\uE8EA",25,148,169),
                    SettingsPage.Shortcuts => ("\uE765",108,116,132),
                    SettingsPage.Remote => ("\uE8EA",156,75,204),
                    SettingsPage.Sharing => ("\uE72D",34,126,222),
                    _ => ("\uE90F",104,112,127)
                };
                var icon = Glyph(symbol,14);
                icon.Foreground = White;
                var tile = new Border { CornerRadius = new(6), Background = Paint((byte)r,(byte)g,(byte)b),
                    Height = 24, Width = 24, Child = icon };
                var label = Label(item.Title);
                var button = ActionButton("",() => Switch(item.Page));
                button.Template = tabTemplate;
                button.UseSystemFocusVisuals = true;
                button.RegisterPropertyChangedCallback(ButtonBase.IsPointerOverProperty, (sender,_) => UpdateTab((Button)sender,item.Page));
                button.RegisterPropertyChangedCallback(ButtonBase.IsPressedProperty, (sender,_) => UpdateTab((Button)sender,item.Page));
                button.Padding = new(10,6,6,6);
                button.Background = Clear;
                button.BorderThickness = new(0);
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                button.CornerRadius = new(8);
                button.Content = Row(tile,label);
                AutomationProperties.SetName(button,item.Title);
                AutomationProperties.SetAutomationId(button,"settings."+item.Page);
                button.KeyDown += (_,args) =>
                {
                    if (args.Key is not (VirtualKey.Down or VirtualKey.Up)) return;
                    var visible = links.Where(pair => pair.Value.Visibility == Visibility.Visible).Select(pair => pair.Key).ToList();
                    int index = visible.IndexOf(item.Page)+(args.Key == VirtualKey.Down ? 1 : -1);
                    args.Handled = true;
                    if (index < 0) { search.Focus(FocusState.Keyboard); return; }
                    if (index >= visible.Count) return;
                    Switch(visible[index]);
                    links[visible[index]].Focus(FocusState.Keyboard);
                };
                links.Add(item.Page,button);
                menu.Children.Add(button);
            }
            var navigation = new ScrollViewer { Content = menu };
            var sidebar = Layout(true,(field,false),(navigation,true));
            sidebar.Width = 222;
            sidebar.Padding = new(12,21,12,16);
            sidebar.RowSpacing = 16;
            sidebar.Background = Palette.Panel;
            sidebar.BorderBrush = Palette.Line;
            sidebar.BorderThickness = new(0,0,1,0);
            return sidebar;
        }

        public void Select(SettingsPage page)
        {
            search.Text = "";
            foreach (var button in links.Values) button.Visibility = Visibility.Visible;
            Switch(links.ContainsKey(page) ? page : SettingsPage.General);
        }

        int filterVersion;
        void FilterMenu()
        {
            int requested = ++filterVersion;
            var items = SettingsIndex.Search(search.Text,sharing).Select(entry => entry.Page).ToArray();
            foreach (var (page,button) in links) button.Visibility = items.Contains(page) ? Visibility.Visible : Visibility.Collapsed;
            if (items.Length == 0)
            {
                ClearPage();
                title.Text = "No matching settings";
                content.Children.Add(Paragraph("Try a different search, such as “equalizer”, “downloads” or “Android”."));
            }
            else if (!items.Contains(Selected) || title.Text != SettingsIndex.Entries[(int)Selected].Title)
                Switch(items[0]);
            if (items.Length == 0) return;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,() =>
            {
                if (requested != filterVersion || disposed) return;
                JumpToSearch();
            });
        }

        // Bring a matching section into view, including sections below the fold
        // such as Equalizer and Streaming.
        void JumpToSearch()
        {
            string query = search.Text.Trim();
            if (query == "") { ScrollTo(0); return; }
            static IEnumerable<string> Labels(DependencyObject node)
            {
                if (node is TextBlock text) { yield return text.Text; yield break; }
                if (node is Control) yield break;
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                    foreach (var value in Labels(VisualTreeHelper.GetChild(node,i))) yield return value;
            }
            root.UpdateLayout();
            scroll.UpdateLayout();
            int best = 0;
            double offset = 0;
            var terms = query.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            foreach (var group in content.Children.OfType<StackPanel>())
            {
                var labels = Labels(group).ToArray();
                int score = terms.Sum(term => labels.Select((label,i) =>
                    label.Contains(term,StringComparison.OrdinalIgnoreCase) ? (i == 0 ? 4 : 1) : 0).DefaultIfEmpty().Max());
                if (score <= best) continue;
                best = score;
                offset = group.TransformToVisual(content).TransformPoint(new(0,0)).Y;
            }
            ScrollTo(offset);
        }

        void ClearPage()
        {
            EndRecording();
            revision++;
            projectorBrowse?.Dispose();
            projectorBrowse = null;
            if (secret != null) { secret.Password = ""; secret = null; }
            notice.IsOpen = false;
            notice.Visibility = Visibility.Collapsed;
            update = null;
            content.Children.Clear();
            scroll.ChangeView(null,0,null,true);
        }

        void Switch(SettingsPage page)
        {
            if (!links.ContainsKey(page)) return;
            ClearPage();
            Selected = host.lastSettingsPage = page;
            foreach (var (key,b) in links)
            {
                bool active = key == page;
                UpdateTab(b,key);
                ((TextBlock)((StackPanel)b.Content).Children[1]).FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
                AutomationProperties.SetItemStatus(b,active ? "Selected" : "");
            }
            title.Text = SettingsIndex.Entries[(int)page].Title;
            try
            {
                switch (page)
                {
                    case SettingsPage.General: General(); break;
                    case SettingsPage.Appearance: Appearance(); break;
                    case SettingsPage.Playback: Playback(); break;
                    case SettingsPage.Visualizer: Visualizer(); break;
                    case SettingsPage.Projector: ProjectorPage(); break;
                    case SettingsPage.Server: ServerPage(); break;
                    case SettingsPage.Library: LibraryPage(); break;
                    case SettingsPage.Downloads: Downloads(); break;
                    case SettingsPage.Sync: Sync(); break;
                    case SettingsPage.Shortcuts: Shortcuts(); break;
                    case SettingsPage.Remote: RemotePage(); break;
                    case SettingsPage.Sharing: Sharing(); break;
                    case SettingsPage.Advanced: Advanced(); break;
                }
                update?.Invoke();
            }
            catch (Exception ex) { Error(ex); }
            int current = revision;
            DispatcherQueue.TryEnqueue(() => { if (Active(current) && search.Text.Length == 0) scroll.ChangeView(null,0,null,true); });
        }

        public void AccountChanged()
        {
            if (!disposed && HasResults && !working) Switch(Selected);
        }

        bool Active(int version) => !disposed && version == revision;

        void Message(string text,InfoBarSeverity severity = InfoBarSeverity.Informational)
        {
            if (disposed) return;
            notice.Severity = severity;
            notice.Message = text;
            notice.Visibility = Visibility.Visible;
            notice.IsOpen = true;
        }

        public void Error(Exception ex)
        {
            Smoke.Trace(ex.ToString());
            Message(ex is TaskCanceledException ? "The request timed out. Check the server and try again." : ex.Message,InfoBarSeverity.Error);
        }
    }
}
