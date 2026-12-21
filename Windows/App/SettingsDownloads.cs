using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MusicSync;

sealed partial class MainWindow
{
    sealed partial class SettingsWindow
    {
        void SmartDownloadSettings()
        {
            var active = host.transfers!;
            var rules = active.Rules;
            void Apply(OfflineRules changed)
            {
                if (active != host.transfers) return;
                active.Configure(changed);
                rules = changed;
                host.DownloadRules(1250);
            }

            var summary = Paragraph("");
            var counts = new Dictionary<string,TextBlock>();
            var rows = new List<FrameworkElement>();
            double[] sizes = [.25,.5,1,2,5,10,20,50,100];
            string[] labels = sizes.Select(n => n < 1 ? n*1000+" MB" : n+" GB").ToArray();
            foreach (var (key,name) in OfflineRules.Labels)
            {
                var current = rules.Get(key);
                var budget = Choice(name+" budget",labels,Array.IndexOf(sizes,current.BudgetGB),
                    i => Apply(rules.With(key,rules.Get(key) with { BudgetGB = sizes[i] })),108);
                budget.IsEnabled = current.IsOn;
                var toggle = ToggleControl(name,current.IsOn,on =>
                {
                    Apply(rules.With(key,rules.Get(key) with { IsOn = on }));
                    budget.IsEnabled = on;
                });
                var count = counts[key] = Label("",12,true);
                var row = Setting(name,Row(budget,toggle));
                ((StackPanel)row.Children[0]).Children.Add(count);
                rows.Add(row);
            }
            rows.Add(Setting("All smart downloads",Choice("Total smart budget",labels,Array.IndexOf(sizes,rules.BudgetGB),
                i => Apply(rules with { BudgetGB = sizes[i] }),120),"Rules can remove their own older matches. Downloads you keep stay on this PC."));
            rows.Add(Inset(Layout(false,(summary,true),(Button("Update now",() => host.DownloadRules()),false))));
            Section("Smart downloads",rows.ToArray());
            void Status()
            {
                var stats = active.RuleCounts;
                foreach (var (key,label) in counts)
                {
                    label.Visibility = rules.Get(key).IsOn ? Visibility.Visible : Visibility.Collapsed;
                    label.Text = SongCount(stats.GetValueOrDefault(key));
                }
                var queued = active.Snapshot().Count(job => job.Automatic && job.Problem == null);
                summary.Text = host.downloadProblem ?? (host.plan != null ? "Checking for new matches…" :
                    queued > 0 ? (active.Waiting ?? "Downloading")+" · "+SongCount(queued) :
                    active.LastUpdate is { } time ? "Last checked "+time.LocalDateTime.ToString("g") :
                    "Choose a rule to keep music offline.");
            }
            update += Status;
            Status();

            int[] amounts = [25,50,100,200,500,1000,2000];
            int[] days = [7,14,30,60,90,180,365];
            var selection = Button("Select…",() => {});
            void Count() => selection.Content = rules.PlaylistIDs.Length == 0 ? "Select…" : rules.PlaylistIDs.Length+" selected";
            Count();
            selection.Click += async (_,_) =>
            {
                try
                {
                    var choices = new StackPanel { Spacing = 3 };
                    var selected = rules.PlaylistIDs.ToHashSet();
                    var items = host.playlists;
                    foreach (var playlist in items)
                    {
                        var check = new CheckBox { Content = playlist.Name, IsChecked = selected.Contains(playlist.Id) };
                        check.Checked += (_,_) => selected.Add(playlist.Id);
                        check.Unchecked += (_,_) => selected.Remove(playlist.Id);
                        choices.Children.Add(check);
                    }
                    if (items.Length == 0) choices.Children.Add(Paragraph("Open Playlists to load your server playlists."));
                    if (await ShowDialog("Keep playlists offline",new ScrollViewer { MaxHeight = 340,Content = choices },"Save")
                        != ContentDialogResult.Primary) return;
                    Apply(rules with { PlaylistIDs = items.Select(p => p.Id).Where(selected.Contains).ToArray() });
                    Count();
                }
                catch (Exception ex) { Error(ex); }
            };
            Section("What to keep",Options("Most played",amounts.Select(SongCount).ToArray(),Array.IndexOf(amounts,rules.MostPlayedCount),
                i => Apply(rules with { MostPlayedCount = amounts[i] }),width:140),
                Options("Albums added in the last",days.Select(n => n+" days").ToArray(),Array.IndexOf(days,rules.RecentDays),
                    i => Apply(rules with { RecentDays = days[i] }),width:140),
                Setting("Server playlists",selection,"Turn on Selected playlists above to include them."),
                Setting("Smart playlists",Button("Manage",() => OpenLibrary("Smart playlists")),"Select Download matches after refresh in a local playlist."));
            Section("When to download",
                ToggleRow("Unmetered connections only",rules.UnmeteredOnly,on => Apply(rules with { UnmeteredOnly = on })),
                ToggleRow("Only when plugged in",rules.PowerOnly,on => Apply(rules with { PowerOnly = on })),
                ToggleRow("Pause while streaming",rules.PauseWhileStreaming,on => Apply(rules with { PauseWhileStreaming = on }),
                    "These conditions only apply to automatic downloads."));
        }
    }
}
