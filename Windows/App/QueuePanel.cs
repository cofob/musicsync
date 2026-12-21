using Microsoft.UI.Xaml;
using System.Collections.ObjectModel;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace MusicSync;

sealed partial class MainWindow
{
    sealed partial class PlayerView
    {
        public sealed record QueueEntry(int Index,Song Song,string Header = "")
        {
            public Visibility HeaderVisibility => Header.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            public string Title => Song.Title;
            public string Artist => Song.Artist;
            public string Length => Song.Length;
            public override string ToString() => Title + ", " + Artist;
        }
        readonly TextBlock mixBadge = PlayerText("AutoMix",12,true);
        readonly StackPanel queueTools = Row();
        Button automatic = null!, historyButton = null!, clear = null!, queueShuffle = null!;
        ObservableCollection<QueueEntry> entries = [];
        bool history;
        QueueEntry? Selected => Upcoming.SelectedItem is QueueEntry row &&
            (history || host.queue.ElementAtOrDefault(row.Index) == row.Song) ? row : null;

        void SetupQueue()
        {
            void Tool(Button b) => queueTools.Children.Add(b);
            historyButton = PlayerIcon("\uE81C","History",() => { history = !history; RefreshQueue(); },15,true);
            automatic = PlayerIcon("\uE8EE","AutoPlay similar songs",() =>
            {
                host.SetAutoPlay(!host.autoPlay);
            },15,true);
            clear = PlayerIcon("\uE74D","Clear upcoming songs",() =>
            {
                host.playback.ClearUpcoming();
                host.QueueEdited();
            },15,true);
            Tool(historyButton);
            Tool(queueShuffle = PlayerIcon("\uE8B1","Shuffle upcoming songs",host.ShuffleUpcoming,15,true));
            Tool(automatic);
            Tool(clear);
            queueTools.Children.Add(mixBadge);
            Upcoming.ItemTemplate = (DataTemplate)XamlReader.Load("""
                <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                  <StackPanel>
                    <TextBlock Text="{Binding Header}" Visibility="{Binding HeaderVisibility}" FontSize="13"
                        Margin="0,10,0,6" FontWeight="SemiBold" Opacity=".76" TextTrimming="CharacterEllipsis"/>
                    <Grid Padding="0,6" ColumnSpacing="10">
                    <Grid.ColumnDefinitions>
                      <ColumnDefinition Width="40"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/>
                    </Grid.ColumnDefinitions>
                    <Border Background="#22FFFFFF" CornerRadius="5" Width="40" Height="40">
                      <Image Name="QueueCover" Stretch="UniformToFill"/>
                    </Border>
                    <StackPanel Grid.Column="1" VerticalAlignment="Center">
                      <TextBlock Text="{Binding Title}" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/>
                      <TextBlock Text="{Binding Artist}" FontSize="12" Opacity=".7" TextTrimming="CharacterEllipsis"/>
                    </StackPanel>
                    <TextBlock Grid.Column="2" Text="{Binding Length}" FontSize="12" Opacity=".7" VerticalAlignment="Center"/>
                    </Grid>
                  </StackPanel>
                </DataTemplate>
                """);
            Upcoming.ContainerContentChanging += (_,args) =>
            {
                if (args.InRecycleQueue || args.Item is not QueueEntry row) return;
                if (args.ItemContainer.ContentTemplateRoot is FrameworkElement root && root.FindName("QueueCover") is Image img)
                    img.Source = host.Cover(row.Song);
            };
            Upcoming.AllowDrop = true;
            QueueEntry? moving = null;
            long revision = -1;
            int first = -1;
            Upcoming.DragItemsStarting += (_,args) =>
            {
                moving = args.Items.OfType<QueueEntry>().FirstOrDefault();
                if (history || moving == null) { args.Cancel = true; return; }
                revision = host.playback.Revision;
                first = host.position;
                args.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
            };
            Upcoming.DragItemsCompleted += (_,_) =>
            {
                if (moving != null && !history && revision == host.playback.Revision && first == host.position)
                    Reordered(moving);
                moving = null;
            };
            void PlaySelected()
            {
                if (Selected is not {} row) return;
                if (!history) host.Play(row.Index);
                else if (host.position >= 0)
                {
                    host.playback.Insert([row.Song],true);
                    host.Play(host.position+1);
                    host.QueueEdited();
                }
                else host.SetQueue([row.Song],0);
            }
            void Move(int delta)
            {
                if (Selected is not {} row || history) return;
                if (delta != 0 && !CanReorder(row.Index,row.Index+delta)) return;
                host.MoveUpcoming(row.Index,delta);
                if (Upcoming.Items.Count > 0) Upcoming.SelectedIndex = Math.Clamp(row.Index-host.position-1+delta,0,Upcoming.Items.Count-1);
            }
            Upcoming.DoubleTapped += (_,_) => PlaySelected();
            Upcoming.KeyDown += (_,args) =>
            {
                if (args.Key == VirtualKey.Enter) PlaySelected();
                else if (args.Key is VirtualKey.Delete or VirtualKey.Back) Move(0);
                else return;
                args.Handled = true;
            };
            Upcoming.RightTapped += (_,args) =>
            {
                var node = args.OriginalSource as DependencyObject;
                while (node != null && node is not ListViewItem) node = VisualTreeHelper.GetParent(node);
                if (node is not ListViewItem item || item.Content is not QueueEntry row) return;
                Upcoming.SelectedItem = row;
                var menu = new MenuFlyout();
                void Add(string name,Action action)
                {
                    var entry = new MenuFlyoutItem { Text = name };
                    entry.Click += (_,_) => { if (Selected == row) action(); };
                    menu.Items.Add(entry);
                }
                Add("Play",PlaySelected);
                Add("Play Next",() =>
                {
                    if (!history) host.playback.Remove(row.Index);
                    host.QueueGroup([row.Song],true);
                });
                if (!history)
                {
                    if (CanReorder(row.Index,row.Index-1)) Add("Move up",() => Move(-1));
                    if (CanReorder(row.Index,row.Index+1)) Add("Move down",() => Move(1));
                    Add("Remove from Queue",() => Move(0));
                }
                if (host.FeedbackText(row.Song) is { } feedback)
                    Add(feedback,() => host.Run(() => host.ToggleFeedback(row.Song)));
                Add("Go to Album",() => host.Navigate("Albums",AlbumId(row.Song)));
                Add("Go to Artist",() => host.Navigate("Artists",row.Song.Artist));
                menu.ShowAt(item);
                args.Handled = true;
            };
        }

        bool CanReorder(int from,int to) => from > host.position && to > host.position &&
            from < host.queue.Count && to < host.queue.Count && host.playback.Origin(from) == host.playback.Origin(to);

        void Reordered(QueueEntry moved)
        {
            int destination = entries.IndexOf(moved)+host.position+1;
            if (destination == moved.Index) return;
            if (!CanReorder(moved.Index,destination)) { RefreshQueue(); return; }
            host.playback.Move(moved.Index,destination);
            host.QueueEdited();
            Upcoming.SelectedIndex = destination-host.position-1;
        }

        public void RefreshQueue()
        {
            if (QueuePane.Visibility != Visibility.Visible || ShowingLyrics) return;
            var played = host.playback.History;
            QueueEntry Entry(Song song,int i)
            {
                int index = i+host.position+1;
                var origin = host.playback.Origin(index);
                bool first = i == 0 || origin != host.playback.Origin(index-1);
                string header = !first ? "" : origin switch
                {
                    QueueOrigin.User => "Playing Next",
                    QueueOrigin.AutoPlay => "AutoPlay",
                    _ => "Continue Playing"
                };
                var reason = origin == QueueOrigin.AutoPlay ? host.autoReason : origin == QueueOrigin.Source ? host.stationReason : "";
                if (first && reason != "") header += "   ·   "+reason;
                return new QueueEntry(index,song,header);
            }
            var rows = history ? played.Take(Math.Max(0,played.Count-1)).Select((s,i) => new QueueEntry(i,s)).Reverse().ToArray()
                : host.queue.Skip(host.position+1).Select(Entry).ToArray();
            Upcoming.CanDragItems = Upcoming.CanReorderItems = !history && rows.Length > 1;
            Upcoming.ItemsSource = entries = new ObservableCollection<QueueEntry>(rows);
            historyButton.Foreground = history ? Paint(255,108,148) : White;
            ApplyShuffle(queueShuffle,host.playback.Shuffled,true);
            automatic.Foreground = host.autoPlay ? Paint(255,108,148) : White;
            clear.IsEnabled = !history && rows.Any(row => host.playback.Origin(row.Index) != QueueOrigin.AutoPlay);
            queueTitle.Text = history ? $"History   ·   {rows.Length}" : rows.Length == 0 ? "Queue is empty" : $"Up Next   ·   {rows.Length}";
        }
    }
}
