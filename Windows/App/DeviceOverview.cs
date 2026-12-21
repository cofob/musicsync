using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace MusicSync;

sealed partial class MainWindow
{
    sealed partial class DevicePane
    {
        FrameworkElement Overview(MusicDisk info)
        {
            var content = new StackPanel { Spacing = 18,Padding = new(0,0,14,100) };
            var title = SectionLabel(device?.Name ?? (info.Label.Length > 0 ? info.Label : "Rockbox player"));
            var deviceIcon = new Border { CornerRadius = new(13),Padding = new(8),
                Background = Palette.Line,Child = new StackPanel { Spacing = 7, Children =
                {
                    Art(device?.Songs ?? [],70),
                    new Grid { Width = 51,Height = 51,Background = Palette.Raised,CornerRadius = new(26),
                        Children = { new Ellipse { Width = 21,Height = 21,Fill = Palette.Line } } }
                } } };
            string type = info.Stock ? info.Rockbox ? "iPod with Rockbox" : "iPod" : "Rockbox";
            var details = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center,
                Children = { title,Label($"{type}   ·   {(Smoke.Enabled ? "Test device" : info.Root)}   ·   {info.Format}",14,true) } };
            if (info.Stock)
            {
                var guid = Label("FireWire GUID    "+(info.Guid ?? "Unavailable"),13,true);
                guid.IsTextSelectionEnabled = true;
                details.Children.Add(guid);
            }
            var settings = CollectionButton("Sync settings","\uE713",() => host.OpenPreferences(SettingsPage.Sync));
            var actions = Row(settings);
            if (host.server != null && !Smoke.Enabled)
            {
                var sync = CollectionButton("Sync…","\uE895",() => host.Run(async () =>
                {
                    await host.SyncDialog(info.Root,selection);
                    await Scan();
                }));
                sync.Background = AccentFill;
                sync.Foreground = White;
                actions.Children.Insert(0,sync);
            }
            actions.Margin = new(0,7,0,0);
            details.Children.Add(actions);
            var summary = Layout(false,(deviceIcon,false),(details,true));
            summary.ColumnSpacing = 23;
            summary.Background = Palette.Card;
            summary.Padding = new(24,18,24,18);
            summary.CornerRadius = new(16);
            content.Children.Add(summary);

            if (device != null)
            {
                var counts = new Grid { ColumnSpacing = 12 };
                int[] totals = [device.Songs.Length,device.Albums.Length,device.Playlists.Length];
                for (int i=0;i<3;i++)
                {
                    int section = i+1;
                    var value = SectionLabel(totals[i].ToString("N0"));
                    var label = Label(labels[section],13,true);
                    var icon = Glyph(new[] { "\uE8D6","\uE93C","\uE90B" }[i],20);
                    icon.Foreground = Accent;
                    var button = ActionButton(labels[section],() => Select(section));
                    button.Content = Row(icon,new StackPanel { Children = { value,label } });
                    button.HorizontalAlignment = HorizontalAlignment.Stretch;
                    button.Background = Palette.Card;
                    button.BorderBrush = Clear;
                    button.CornerRadius = new(12);
                    button.Padding = new(6,14,6,14);
                    Hint(button,"Browse "+labels[section].ToLowerInvariant()+" on iPod");
                    counts.ColumnDefinitions.Add(new ColumnDefinition { Width = new(1,GridUnitType.Star) });
                    Grid.SetColumn(button,i);
                    counts.Children.Add(button);
                }
                content.Children.Add(counts);
            }
            content.Children.Add(Storage(info));
            string instruction = selection.Length > 0 && !Smoke.Enabled ?
                $"Review {SongCount(selection.Length)} from your library before syncing. " :
                "Drag songs, an album or a playlist to iPod in the sidebar to review a transfer. ";
            if (info.Rockbox && info.Stock) instruction += "The library shown here belongs to the stock iPod firmware.";
            var hint = Label(instruction,14,true);
            hint.TextWrapping = TextWrapping.Wrap;
            content.Children.Add(hint);
            return new ScrollViewer { Content = content,HorizontalContentAlignment = HorizontalAlignment.Stretch };
        }

        FrameworkElement Storage(MusicDisk info)
        {
            var total = Label(TrackColumns.Size(info.Total)+" total",14,true);
            var title = Layout(false,(SectionLabel("Storage"),true),(total,false));
            var bar = new Grid { Height = 14,CornerRadius = new(7),Background = Palette.Line };
            var legend = Row();
            legend.Spacing = 22;
            void Segment(long size,string name,SolidColorBrush brush)
            {
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new((double)size/Math.Max(1,info.Total),GridUnitType.Star) });
                var piece = new Border { Background = brush };
                Grid.SetColumn(piece,bar.ColumnDefinitions.Count-1);
                bar.Children.Add(piece);
                legend.Children.Add(Row(new Ellipse { Fill = brush,Width = 9,Height = 9 },Label(name+"  "+TrackColumns.Size(size),13,true)));
            }
            var used = Math.Max(0,info.Total-info.Free);
            var music = Math.Min(used,device?.Songs.Sum(s => s.Size ?? 0L) ?? 0L);
            if (device != null) Segment(music,"Music",Accent);
            Segment(used-music,device != null ? "Other" : "Used",Paint(140,145,165));
            Segment(info.Free,"Free",Palette.Line);
            return new StackPanel { Spacing = 13,Margin = new(0,5,0,0),Children = { title,bar,HorizontalStrip(legend) } };
        }
    }
}
