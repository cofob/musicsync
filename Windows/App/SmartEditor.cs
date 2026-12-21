using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace MusicSync;

sealed partial class MainWindow
{
    sealed partial class RuleEditor
    {
        readonly ContentDialog dialog;
        readonly TextBlock preview = Label("Counting…",13,true);
        readonly TextBox name;
        readonly StackPanel rules = new() { Spacing = 6 };
        readonly bool compact;
        readonly SmartMirror mirror;
        readonly HashSet<string> otherNames;
        RuleGroup group;
        RuleLimit limit;
        readonly SmartList original;
        readonly CheckBox live,offline;
        int revision;
        Task previous = Task.CompletedTask;
        string[] matches = [];
        bool finished;
        public ContentDialog Dialog => dialog;
        public FrameworkElement Body { get; }
        public string[] Matches => matches;
        public bool Ready => dialog.IsPrimaryButtonEnabled;

        public RuleEditor(MainWindow host,SmartList draft,bool create)
        {
            original = draft;
            static RuleGroup Copy(RuleGroup source) => new(source.Any,[..source.Rules],source.Groups?.Select(Copy).ToArray());
            group = Copy(draft.Conditions!);
            limit = draft.Selection ?? new();
            mirror = new SmartMirror(host.library!,host.songs);
            otherNames = SmartList.Read(host.library!).Where(r => r.Key != draft.Key).Select(r => r.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            double width = Math.Clamp(host.playerHost.ActualWidth-135,345,680);
            compact = width < 600;
            name = new TextBox { Text = draft.Name,PlaceholderText = "Playlist name",FontWeight = FontWeights.SemiBold,
                FontSize = 17,MaxLength = 180 };
            AutomationProperties.SetName(name,"Smart playlist name");
            var icon = Glyph("\uE713",25);
            icon.Foreground = White;
            var mark = new Border { Background = AccentFill,CornerRadius = new(12),Width = 56,Height = 56,Child = icon };
            var title = Layout(false,(mark,false),(new StackPanel { Spacing = 3,Children = { name,preview } },true));
            live = new CheckBox { Content = "Live updating",IsChecked = draft.LiveUpdating };
            offline = new CheckBox { Content = "Download matches after refresh",IsChecked = draft.Offline };
            ToolTipService.SetToolTip(live,"Turn this off to keep the songs that match when you save.");
            var toggles = compact ? new StackPanel { Children = { live,offline } } : Row(live,offline);
            var contents = new StackPanel { Width = width,Spacing = 14,Children = { title,rules,LimitRow(),toggles } };
            Body = new ScrollViewer { Content = contents,MaxHeight = Math.Clamp(host.playerHost.ActualHeight-240,225,554),
                HorizontalScrollMode = ScrollMode.Disabled,HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            dialog = host.Dialog(create ? "New smart playlist" : "Edit smart playlist",Body,create ? "Create" : "Save");
            dialog.Resources["ContentDialogMaxWidth"] = width+64;
            dialog.CloseButtonText = "Cancel";
            dialog.IsPrimaryButtonEnabled = false;
            dialog.DefaultButton = ContentDialogButton.Primary;
            name.TextChanging += (_,_) => Changed();
            Build();
        }

        FrameworkElement LimitRow()
        {
            var enabled = new CheckBox { Content = "Limit to",IsChecked = limit.IsOn };
            var amount = Number("Limit",limit.Amount,76,n => { limit = limit with { Amount = n }; Changed(); });
            string[] kinds = ["songs","minutes","hours","megabytes","gigabytes"];
            string[] orders = ["random","mostPlayed","leastPlayed","recentlyAdded","recentlyPlayed","highestRated"];
            var unit = Choice("Unit",["songs","minutes","hours","MB","GB"],Array.IndexOf(kinds,limit.Unit),105);
            var order = Choice("Selected by",["Random","Most played","Least played","Recently added","Recently played","Highest rating"],
                Array.IndexOf(orders,limit.By),155);
            void Enable()
            {
                amount.IsEnabled = unit.IsEnabled = order.IsEnabled = limit.IsOn;
            }
            Enable();
            enabled.Click += (_,_) => { limit = limit with { IsOn = enabled.IsChecked == true }; Enable(); Changed(); };
            unit.SelectionChanged += (_,_) => { if (unit.SelectedIndex >= 0) { limit = limit with { Unit = kinds[unit.SelectedIndex] }; Changed(); } };
            order.SelectionChanged += (_,_) => { if (order.SelectedIndex >= 0) { limit = limit with { By = orders[order.SelectedIndex] }; Changed(); } };
            var first = Row(enabled,amount,unit);
            var last = Row(Label("selected by",13,true),order);
            return compact ? new StackPanel { Spacing = 6, Children = { first,last } } : Row(first,last);
        }

        void Build()
        {
            rules.Children.Clear();
            rules.Children.Add(Conditions(group,updated => group = updated));
            Changed();
        }

        Border Conditions(RuleGroup current,Action<RuleGroup> change,Action? remove = null)
        {
            var panel = new StackPanel { Spacing = 6 };
            var choice = Choice("Match",["All","Any"],current.Any ? 1 : 0,87);
            void Commit(RuleGroup next,bool rebuild = false)
            {
                current = next;
                change(current);
                if (rebuild) Build(); else Changed();
            }
            choice.SelectionChanged += (_,_) => Commit(current with { Any = choice.SelectedIndex == 1 });
            var add = IconButton(Glyph("\uE710",14),"Add rule",() =>
                Commit(current with { Rules = [..current.Rules,new("artist","contains")] },true));
            var actions = Row(add);
            if (remove != null) actions.Children.Add(IconButton(Glyph("\uE74D",14),"Remove group",remove));
            else actions.Children.Add(IconButton(Glyph("\uE8B7",16),"Add nested rules",() =>
                Commit(current with { Groups = [..(current.Groups ?? []),new(true,[new("genre","contains")])] },true)));
            var left = Row(Label("Match",13),choice,Label(compact ? "rules" : "of these rules",13,true));
            panel.Children.Add(Layout(false,(left,true),(actions,false)));
            for (int i=0;i<current.Rules.Length;i++)
            {
                int index = i;
                panel.Children.Add(Field(current.Rules[i],value =>
                {
                    current.Rules[index] = value;
                    change(current);
                    Changed();
                },() =>
                {
                    if (current.Rules.Length == 1 && remove != null) { remove(); return; }
                    Commit(current with { Rules = current.Rules.Where((_,n) => n != index).ToArray() },true);
                }));
            }
            for (int i=0;i<(current.Groups?.Length ?? 0);i++)
            {
                int index = i;
                panel.Children.Add(Conditions(current.Groups![index],updated =>
                {
                    current.Groups![index] = updated;
                    change(current);
                },() => Commit(current with { Groups = current.Groups!.Where((_,n) => n != index).ToArray() },true)));
            }
            return new Border { CornerRadius = new(12),Padding = new(12,9,12,10),Child = panel,
                Background = remove == null ? Palette.Control : Palette.Group, BorderBrush = Palette.Line,BorderThickness = new(1) };
        }

        SmartList Draft() => original with { Name = name.Text.Trim(),Conditions = group,Selection = limit,
            Offline = offline.IsChecked == true,LiveUpdating = live.IsChecked == true,Frozen = null };

        async void Changed()
        {
            if (finished) return;
            int version = ++revision;
            dialog.IsPrimaryButtonEnabled = false;
            var draft = Draft();
            if (draft.Name == "" || otherNames.Contains(draft.Name)) { preview.Text = "Choose a unique playlist name."; return; }
            if (limit.IsOn && limit.Amount <= 0) { preview.Text = "Choose a limit above zero."; return; }
            if (group.Rules.Length + (group.Groups?.Length ?? 0) == 0) { preview.Text = "Add at least one rule."; return; }
            preview.Text = "Counting…";
            try
            {
                await Task.Delay(200);
                if (finished || version != revision) return;
                await previous;
                if (finished || version != revision) return;
                // The worker gets a deep snapshot. Only one preview can query
                // the temporary database at a time.
                var copy = System.Text.Json.JsonSerializer.Deserialize<SmartList>(System.Text.Json.JsonSerializer.Serialize(draft))!;
                var result = Task.Run(() => mirror.Evaluate(copy));
                previous = result.ContinueWith(_ => {},TaskScheduler.Default);
                var rows = await result;
                if (finished || version != revision) return;
                matches = rows.Select(s => s.Id).ToArray();
                var seconds = rows.Sum(s => (double)s.Duration);
                var bytes = rows.Sum(s => s.Size ?? 0);
                preview.Text = SongCount(rows.Count)+(seconds > 0 ? "   ·   "+ClockTime(seconds) : "")+
                    (bytes > 0 ? "   ·   "+SettingsWindow.Size(bytes) : "");
                dialog.IsPrimaryButtonEnabled = true;
            }
            catch (Exception ex) { if (!finished && version == revision) preview.Text = ex.Message; }
        }

        public async Task<SmartList?> Open()
        {
            try
            {
                var response = await dialog.ShowAsync();
                if (response != ContentDialogResult.Primary) return null;
                return Draft() with { Frozen = live.IsChecked == true ? null : matches };
            }
            finally
            {
                finished = true;
                await previous;
                mirror.Dispose();
            }
        }
    }
}
