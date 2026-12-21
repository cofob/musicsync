using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace MusicSync;

sealed partial class MainWindow
{
    OfflineRow[] downloaded = [];
    long downloadRevision;
    bool readingDownloads;
    string? downloadRule;
    StackPanel? transferPanel;
    int transferPage;
    readonly Dictionary<string,(ProgressRing Ring,TextBlock Status)> transferControls = [];

    Button PinButton(string id,string title,Func<Song[]> songs)
    {
        var active = transfers!;
        var icon = Glyph("\uE896");
        var button = IconButton(icon,"Download",() => {});
        void Update()
        {
            bool pinned = active.Pinned(id);
            icon.Glyph = pinned ? "\uE73E" : "\uE896";
            button.Foreground = pinned ? Accent : Ink;
            Hint(button,pinned ? "Unpin and keep downloaded songs" : "Download and pin "+title);
        }
        button.Click += async (_,_) =>
        {
            if (active != transfers || !button.IsEnabled) return;
            button.IsEnabled = false;
            try
            {
                if (active.Pinned(id))
                {
                    active.Unpin(id);
                    status.Text = "Unpinned · Your downloads are still available";
                }
                else
                {
                    var tracks = songs();
                    RequireServerItems(tracks);
                    var progress = DownloadProgress(active);
                    var options = Offline;
                    await Task.Run(() => active.Pin(id,title,tracks,options,progress));
                }
            }
            catch (Exception ex) { if (transfers == active) status.Text = ex.Message; }
            finally { button.IsEnabled = true; Update(); }
        };
        Update();
        return button;
    }

    async Task ReloadDownloads()
    {
        if (readingDownloads || page != "Downloads" || transfers is not { } active) return;
        readingDownloads = true;
        try
        {
            var revision = active.Revision;
            var snapshot = songs.ToArray();
            var fresh = await Task.Run(() => active.Rows(snapshot));
            if (page != "Downloads" || closed || active != transfers) return;
            downloadRevision = revision;
            if (fresh.Length == downloaded.Length && fresh.Zip(downloaded).All(p => p.First.Song == p.Second.Song &&
                p.First.Manual == p.Second.Manual && p.First.Bytes == p.Second.Bytes &&
                p.First.Rules.SequenceEqual(p.Second.Rules) && p.First.Pins.SequenceEqual(p.Second.Pins)))
            {
                UpdateTransfers(active,true);
                return;
            }
            var selected = list.SelectedItems.OfType<Song>().Select(s => s.Id).ToHashSet();
            downloaded = fresh;
            Filter();
            if (selected.Count > 0) foreach (var song in view.Where(s => selected.Contains(s.Id))) list.SelectedItems.Add(song);
        }
        catch (Exception ex) { if (!closed && active == transfers) status.Text = ex.Message; }
        finally { readingDownloads = false; }
    }

    StackPanel DownloadFilters()
    {
        downloadRule = null;
        transferPage = 0;
        var panel = Row();
        panel.Spacing = 2;
        panel.CornerRadius = new(18);
        panel.Padding = new(3);
        panel.Background = Palette.Control;
        void Sync()
        {
            foreach (var button in panel.Children.OfType<Button>())
            {
                bool on = panel.Children.IndexOf(button) == prefs.DownloadsView;
                button.Background = on ? Palette.Raised : Clear;
                button.Foreground = on ? Accent : Muted;
                button.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
                AutomationProperties.SetItemStatus(button,on ? "Selected" : "");
            }
        }
        foreach (var title in new[] { "All","Downloaded by you","Smart" })
        {
            int index = panel.Children.Count;
            var button = ActionButton(title,() =>
            {
                prefs.DownloadsView = index;
                downloadRule = null;
                SavePreferences();
                Sync();
                Filter();
            });
            Hint(button,title+" downloads");
            button.Padding = new(14,5,14,5);
            button.CornerRadius = new(16);
            button.FontSize = 13;
            button.BorderThickness = new(0);
            panel.Children.Add(button);
        }
        Sync();
        return panel;
    }

    static string RuleTitle(string key) => OfflineRules.Labels.GetValueOrDefault(key) ??
        (key.StartsWith("smart:") ? key[6..] : key);

    List<Song> DownloadSections(string query)
    {
        var active = transfers!;
        var header = new StackPanel { Spacing = 18, Margin = new(0,6,12,10) };
        list.Header = header;
        transferPanel = new StackPanel { Spacing = 8 };
        header.Children.Add(transferPanel);
        UpdateTransfers(active,true);
        var all = downloaded.Where(r => Matches(r.Song,query) && prefs.DownloadsView switch
        {
            1 => r.ByUser, 2 => r.Rules.Length > 0, _ => true
        }).ToArray();
        if (prefs.DownloadsView == 2 && all.Length > 0)
        {
            var rules = all.SelectMany(row => row.Rules).Distinct().OrderBy(RuleTitle).ToArray();
            if (downloadRule != null && !rules.Contains(downloadRule)) downloadRule = null;
            var combo = new ComboBox { ItemsSource = new[] { "All rules" }.Concat(rules.Select(RuleTitle)).ToArray(),
                SelectedIndex = Array.IndexOf(rules,downloadRule)+1, Width = 198 };
            combo.SelectionChanged += (_,_) =>
            {
                if (combo.SelectedIndex < 0) return;
                downloadRule = combo.SelectedIndex == 0 ? null : rules[combo.SelectedIndex-1];
                Filter();
            };
            AutomationProperties.SetName(combo,"Smart download rule");
            header.Children.Add(Layout(false,(SectionLabel("Smart downloads"),true),(combo,false),
                (IconButton(Glyph("\uE713"),"Smart download settings",() => OpenPreferences(SettingsPage.Downloads)),false)));
            if (downloadRule != null) all = all.Where(r => r.Rules.Contains(downloadRule)).ToArray();
        }
        else
        {
            var byId = all.ToDictionary(row => row.Song.Id,row => row.Song);
            var cards = new List<Card>();
            foreach (var pin in active.Pins.Where(p => p.Id.StartsWith("playlist:")))
            {
                var entries = pin.SongIds.Where(byId.ContainsKey).Select(id => byId[id]).ToArray();
                if (entries.Length > 0) cards.Add(new(pin.Title,SongCount(entries.Length),entries,() => SetQueue(entries,0),true));
            }
            Shelf(header,"Pinned playlists",cards);
            var albums = all.Select(r => r.Song).Where(s => s.Album.Length > 0).GroupBy(AlbumId)
                .OrderByDescending(group => active.Pinned("album:"+group.Key)).ThenBy(g => g.First().Album)
                .Select(g => g.OrderBy(s => s.Disc).ThenBy(s => s.Track).ToArray());
            Shelf(header,"Albums",albums.Select(items => new Card(items[0].Album,AlbumArtist(items),items,
                () => Navigate("Albums",AlbumId(items[0])))));
        }
        if (all.Length == 0)
        {
            var prompt = query != "" ? "No downloads match “"+query+"”" :
                prefs.DownloadsView == 2 ? "No smart downloads" : "No downloaded songs";
            var note = query != "" ? "Try another song, artist or album." :
                prefs.DownloadsView == 2 ? "Choose which music to keep offline automatically." :
                "Use the download button on an album or playlist to save it on this PC.";
            var hint = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center,Spacing = 9,Margin = new(0,48,0,48) };
            foreach (var item in new FrameworkElement[] { Glyph("\uE896",34),SectionLabel(prompt),Label(note,14,true),
                ActionButton("Download settings",() => OpenPreferences(SettingsPage.Downloads)) })
            {
                item.HorizontalAlignment = HorizontalAlignment.Center;
                hint.Children.Add(item);
            }
            header.Children.Add(hint);
        }
        else header.Children.Add(Layout(false,(SectionLabel("Songs"),true),
            (Label(SongCount(all.Length)+"   ·   "+SettingsWindow.Size(all.Sum(r => r.Bytes)),13,true),false)));
        return all.Select(r => r.Song).ToList();
    }

    void UpdateTransfers(Transfers active,bool rebuild = false)
    {
        if (transferPanel == null) return;
        var jobs = active.Snapshot();
        if (rebuild)
        {
            transferPanel.Children.Clear();
            transferControls.Clear();
            transferPanel.Visibility = jobs.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (jobs.Length == 0) return;
            const int count = 6;
            transferPage = Math.Clamp(transferPage,0,(jobs.Length-1)/count);
            var actions = Row();
            if (jobs.Length > count)
            {
                void Move(int step) { transferPage += step; UpdateTransfers(active,true); }
                var previous = IconButton(Glyph("\uE76B",12),"Previous transfers",() => Move(-1));
                var next = IconButton(Glyph("\uE76C",12),"More transfers",() => Move(1));
                previous.IsEnabled = transferPage > 0;
                next.IsEnabled = (transferPage+1)*count < jobs.Length;
                actions.Children.Add(previous);
                actions.Children.Add(next);
            }
            if (jobs.Any(j => j.Problem != null)) actions.Children.Add(ActionButton("Retry failed",() => active.Retry(Offline)));
            actions.Children.Add(ActionButton("Cancel all",StopDownloads));
            transferPanel.Children.Add(Layout(false,(SectionLabel("Transfers · "+jobs.Length),true),(actions,false)));
            foreach (var job in jobs.Skip(transferPage*count).Take(count))
            {
                var ring = new ProgressRing { Width = 26, Height = 26, IsActive = job.State == "Downloading", IsIndeterminate = true };
                AutomationProperties.SetName(ring,"Download "+job.Song.Title);
                var state = Label("",13,true);
                transferControls.Add(job.Song.Id,(ring,state));
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center,Children = { Label(job.Song.Title),state } };
                var buttons = Row();
                if (job.Problem != null) buttons.Children.Add(IconButton(Glyph("\uE72C"),"Retry "+job.Song.Title,
                    () => active.Retry(Offline,job.Song.Id)));
                buttons.Children.Add(IconButton(Glyph("\uE711",13),"Cancel "+job.Song.Title,() => active.Cancel(job.Song.Id)));
                var icon = new Grid { Width = 32,Children = { ring } };
                if (!ring.IsActive) icon.Children.Add(Glyph(job.Problem != null ? "\uE7BA" : "\uE823",18));
                var row = Layout(false,(icon,false),(text,true),(buttons,false));
                row.ColumnSpacing = 12;
                row.Padding = new(9,5,8,5);
                row.Background = Palette.Group;
                row.CornerRadius = new(9);
                transferPanel.Children.Add(row);
            }
        }
        foreach (var job in jobs)
        {
            if (!transferControls.TryGetValue(job.Song.Id,out var control)) continue;
            var state = job.Problem ?? job.State;
            if (job.State == "Downloading" && job.Bytes > 0)
            {
                state = SettingsWindow.Size(job.Bytes);
                if (job.Total is > 0)
                {
                    control.Ring.IsIndeterminate = false;
                    control.Ring.Value = Math.Clamp(job.Bytes*100d/job.Total.Value,0,100);
                    state += " of "+SettingsWindow.Size(job.Total.Value);
                }
            }
            control.Status.Text = (job.Automatic ? "Smart   ·   " : "")+state;
            if (job.Problem != null) Hint(control.Status,state);
        }
    }
}
