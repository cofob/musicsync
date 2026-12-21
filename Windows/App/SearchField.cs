using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace MusicSync;

sealed partial class MainWindow
{
    readonly StackPanel scopePicker = Row();
    readonly Border suggestions = new() {
        Visibility = Visibility.Collapsed, Background = Palette.Group,BorderBrush = Palette.Line,
        BorderThickness = new(1),CornerRadius = new(14),Padding = new(6),VerticalAlignment = VerticalAlignment.Top,
        HorizontalAlignment = HorizontalAlignment.Center,Translation = new(0,0,20),Shadow = new ThemeShadow() };
    readonly StackPanel completions = new() { Spacing = 2 };
    readonly ScrollViewer suggestionScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly List<(Button Button,Action Pick)> suggestionItems = [];
    bool deviceScope,suggesting;
    int highlighted = -1;
    string? acceptedQuery;
    CancellationTokenSource? searchJob;
    DeviceLibrary? searchDisk;

    void BuildSearch()
    {
        suggestionScroll.Content = completions;
        suggestions.Child = suggestionScroll;
        AutomationProperties.SetName(search,"Search");
        search.CornerRadius = new(17);
        search.Resources["TextControlBorderBrushFocused"] = Accent;
        search.PreviewKeyDown += SearchKey;
        search.TextChanged += (_,_) =>
        {
            if (!bindingPage && page == "Search")
            {
                suggesting = acceptedQuery != search.Text && search.FocusState != FocusState.Unfocused && !restoring;
                acceptedQuery = null;
            }
            Filter();
        };
        search.LostFocus += (_,_) => DispatcherQueue.TryEnqueue(() =>
        {
            if (closed || search.XamlRoot == null) return;
            DependencyObject? focus = FocusManager.GetFocusedElement(search.XamlRoot) as DependencyObject;
            while (focus != null && focus != suggestions && focus != search) focus = VisualTreeHelper.GetParent(focus);
            if (focus == null) HideSuggestions();
        });
        scopePicker.Spacing = 2;
        scopePicker.CornerRadius = new(18);
        scopePicker.Background = Palette.Control;
        scopePicker.Padding = new(3);
        foreach (var name in new[] { "Library","iPod" })
        {
            var button = ActionButton(name,() =>
            {
                bool local = name == "iPod";
                if (local == deviceScope) return;
                StopSearch();
                deviceScope = local;
                PickScope();
                SearchPage();
                search.Focus(FocusState.Programmatic);
            });
            button.BorderThickness = new(0);
            button.CornerRadius = new(16);
            button.Padding = new(15,5,15,5);
            button.FontSize = 13;
            AutomationProperties.SetName(button,"Search "+name);
            scopePicker.Children.Add(button);
        }
        scopePicker.Visibility = Visibility.Collapsed;
    }

    void PickScope()
    {
        scopePicker.Visibility = page == "Search" ? Visibility.Visible : Visibility.Collapsed;
        if (page != "Search") return;
        foreach (var button in scopePicker.Children.Cast<Button>())
        {
            bool selected = (button.Content as string == "iPod") == deviceScope;
            button.Foreground = selected ? Accent : Muted;
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            button.Background = selected ? Palette.Raised : Clear;
            AutomationProperties.SetItemStatus(button,selected ? "Selected" : "");
        }
        search.PlaceholderText = deviceScope ? "Search this iPod" : "Search artists, albums and songs";
    }

    void SizeSuggestions(double width,double height)
    {
        suggestions.MaxHeight = Math.Max(72,height-147);
        suggestions.Width = Math.Clamp(width-38,160,440);
        suggestions.Margin = new(width < 880 ? 6 : 12,53,0,0);
    }

    void HideSuggestions()
    {
        suggesting = false;
        suggestions.Visibility = Visibility.Collapsed;
        Highlight(-1);
    }

    void StopSearch()
    {
        searchJob?.Cancel();
        searchJob?.Dispose();
        searchJob = null;
        acceptedQuery = null;
        searchDisk = null;
        scopePicker.Visibility = Visibility.Collapsed;
        HideSuggestions();
        completions.Children.Clear();
        suggestionItems.Clear();
    }

    void Highlight(int index)
    {
        highlighted = index >= 0 && index < suggestionItems.Count ? index : -1;
        for (int i=0;i<suggestionItems.Count;i++)
        {
            var b = suggestionItems[i].Button;
            b.Background = i == highlighted ? Palette.Selection : Clear;
            if (i == highlighted) b.StartBringIntoView();
        }
    }

    bool HandleSearchKey(VirtualKey key)
    {
        if (page != "Search" || string.IsNullOrWhiteSpace(search.Text)) return false;
        if (key == VirtualKey.Escape) { HideSuggestions(); return true; }
        if (key == VirtualKey.Enter)
        {
            if (highlighted >= 0) suggestionItems[highlighted].Pick();
            else { HideSuggestions(); SearchPage(true); }
            return true;
        }
        if (key is not (VirtualKey.Down or VirtualKey.Up)) return false;
        suggesting = true;
        if (suggestionItems.Count == 0) return true;
        if (suggestions.Visibility != Visibility.Visible) suggestions.Visibility = Visibility.Visible;
        else Highlight(key == VirtualKey.Down ? highlighted+1 : highlighted < 0 ? suggestionItems.Count-1 : highlighted-1);
        return true;
    }

    void SearchKey(object sender,KeyRoutedEventArgs args)
    {
        if (HandleSearchKey(args.Key)) args.Handled = true;
    }

    void ShowSuggestions(LibrarySearch matches)
    {
        void Add(FrameworkElement content,string name,Action pick)
        {
            int index = suggestionItems.Count;
            void Accept() { HideSuggestions(); pick(); }
            var b = ActionButton(name,Accept);
            b.Content = content;
            b.IsTabStop = false;
            b.AllowFocusOnInteraction = false;
            b.HorizontalAlignment = b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            b.Background = Clear;
            b.BorderThickness = new(0);
            b.CornerRadius = new(8);
            b.Padding = new(9,4,9,4);
            AutomationProperties.SetName(b,name);
            b.PointerEntered += (_,_) => Highlight(index);
            suggestionItems.Add((b,Accept));
            completions.Children.Add(b);
        }
        foreach (string text in matches.Completions)
        {
            var icon = Glyph("\uE721",14);
            icon.Foreground = Muted;
            Add(Layout(false,(icon,false),(Label(text),true)),text,() =>
            {
                if (text == search.Text) { SearchPage(true); return; }
                acceptedQuery = text;
                search.Text = text;
                search.SelectionStart = text.Length;
            });
        }
        if (matches.Completions.Length > 0) completions.Children.Add(new Border { Background = Palette.Rule,Height = 1,Margin = new(6,3,6,3) });
        foreach (var item in matches.Top(deviceScope ? 8 : 7,deviceScope))
            Add(HitLabel(item,37),item.Title+" · "+item.Subtitle,() => PickHit(item));
        suggestionScroll.ChangeView(null,0,null,true);
        suggestions.Visibility = suggesting && suggestionItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    async void SearchPage(bool immediate = false)
    {
        searchJob?.Cancel();
        searchJob?.Dispose();
        searchJob = new();
        var token = searchJob.Token;
        highlighted = -1;
        completions.Children.Clear();
        suggestionItems.Clear();
        suggestions.Visibility = Visibility.Collapsed;
        var query = search.Text.Trim();
        var results = new StackPanel { Spacing = 25,Margin = new(0,0,12,100) };
        home.Content = results;
        home.ChangeView(null,0,null,true);
        if (query == "")
        {
            if (deviceScope) results.Children.Add(EmptyPage("\uE721","Search your iPod","Find albums and songs on a connected device."));
            else SearchShelves(results,"");
            status.Text = deviceScope ? "iPod" : SongCount(songs.Count);
            return;
        }
        try
        {
            if (!immediate) await Task.Delay(85,token);
            bool local = deviceScope;
            if (local && searchDisk == null)
            {
                var disk = Smoke.Enabled ? testDisk : await Task.Run(() =>
                {
                    var all = MusicDisk.Scan().Where(d => d.Stock).ToArray();
                    return all.FirstOrDefault(d => d.Root == selectedDrive) ?? all.FirstOrDefault();
                },token);
                token.ThrowIfCancellationRequested();
                if (disk == null) throw new IOException("Connect an iPod in disk mode and try again.");
                var data = await Task.Run(() => DeviceLibrary.Read(disk.Root),token);
                token.ThrowIfCancellationRequested();
                searchDisk = data;
                selectedDrive = disk.Root;
            }
            Song[] snapshot = local ? searchDisk!.Songs : songs.ToArray();
            if (snapshot.Length == 0 && !local && server is { } account)
            {
                var lookup = await account.Call("search3",("query",query),("songCount","200"),("songOffset","0"),("albumCount","0"),("artistCount","0"));
                token.ThrowIfCancellationRequested();
                snapshot = lookup["searchResult3"]?["song"].Rows().Select(Song.Parse).ToArray() ?? [];
            }
            var found = await Task.Run(() => LibrarySearch.Find(snapshot,query,local,token),token);
            if (closed || token.IsCancellationRequested || page != "Search") return;
            ShowSuggestions(found);
            SearchResults(results,found,query);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (closed || token.IsCancellationRequested) return;
            results.Children.Clear();
            results.Children.Add(EmptyPage("\uE721","Search unavailable",ex.Message,
                CollectionButton("Try again","\uE72C",() => SearchPage(true))));
        }
    }
}
