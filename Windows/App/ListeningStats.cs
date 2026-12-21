using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace MusicSync;

sealed partial class MainWindow
{
    static readonly string[] periods = ["Last 4 Weeks","Last 6 Months","All Time"];
    readonly ComboBox statsPeriod = new() { ItemsSource = periods, Visibility = Visibility.Collapsed };

    static string ListeningTime(double seconds)
    {
        long minutes = (long)(seconds/60);
        return minutes >= 60 ? $"{minutes/60:N0} hr {minutes%60} min" :
            minutes == 0 && seconds > 0 ? $"{seconds:N0} sec" : $"{minutes:N0} min";
    }

    void ShowStats(Swift.Statistics stats)
    {
        statsPeriod.IsEnabled = !stats.FromServer;
        statsPeriod.SelectedIndex = stats.FromServer ? 2 : prefs.StatsPeriod;
        AutomationProperties.SetName(statsPeriod,"Listening period");
        var stack = new StackPanel { Spacing = 22, Margin = new(0,0,14,10) };
        list.Header = stack;
        if (stats.FromServer)
        {
            var note = Label(server!.PublicDemo ? "These all-time play counts come from the shared demo server." :
                "These totals use server play counts. Play a song in MusicSync to start your listening history.",13,true);
            note.TextWrapping = TextWrapping.Wrap;
            stack.Children.Add(note);
        }
        if (stats.Plays == 0)
        {
            stack.Children.Add(new StackPanel { Margin = new(12,48,12,25), Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center,
                Children = { Glyph("\uE9D2",36),SectionLabel("No listening yet"),Label("Play a song or try another period.",14,true) } });
            return;
        }
        var cards = new Grid { ColumnSpacing = 13 };
        void Metric(string title,string value,string icon)
        {
            var symbol = Glyph(icon,20);
            symbol.Foreground = Accent;
            var number = Label(value,23);
            number.FontWeight = FontWeights.SemiBold;
            var copy = new StackPanel { Children = { Label(title,13,true),number } };
            var content = Layout(false,(symbol,false),(copy,true));
            var card = new Border { Padding = new(16,14,14,14), CornerRadius = new(13),
                Background = Palette.Card, Child = content };
            Hint(card,title+" · "+value);
            card.SizeChanged += (_,e) =>
            {
                bool narrow = e.NewSize.Width < 205;
                symbol.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
                number.FontSize = narrow ? 18 : 23;
            };
            Grid.SetColumn(card,cards.ColumnDefinitions.Count);
            cards.ColumnDefinitions.Add(new ColumnDefinition());
            cards.Children.Add(card);
        }
        Metric("Listening time",ListeningTime(stats.Seconds),"\uE917");
        Metric("Plays",stats.Plays.ToString("N0"),"\uE768");
        Metric("Top artist",stats.Artists.FirstOrDefault()?.Key ?? "—","\uE716");
        stack.Children.Add(cards);
        if (stats.Bars.Length > 0) stack.Children.Add(ListeningChart(stats.Bars));
        var artists = songs.ToLookup(s => s.Artist);
        var albums = songs.Where(s => s.AlbumId.Length > 0).ToLookup(s => s.AlbumId);
        Shelf(stack,"Top Artists",stats.Artists.Where(item => artists.Contains(item.Key))
            .Select(item => new Card(item.Key,item.Plays == 1 ? "1 play" : $"{item.Plays:N0} plays",artists[item.Key].ToArray(),
                () => Navigate("Artists",item.Key),Round:true)));
        Shelf(stack,"Top Albums",stats.Albums.Where(item => albums.Contains(item.Key))
            .Select(item => AlbumCard(albums[item.Key].OrderBy(s => s.Disc).ThenBy(s => s.Track).ToArray())));
        if (stats.Songs.Length > 0) stack.Children.Add(SectionLabel("Top Songs"));
    }

    Border ListeningChart(Swift.PeriodBar[] bars)
    {
        var summary = Label("",13,true);
        summary.HorizontalAlignment = HorizontalAlignment.Right;
        var title = Layout(false,(SectionLabel("Minutes Listened"),true),(summary,false));
        var chart = new Grid { Height = 162, Margin = new(0,6,0,0) };
        var baseline = Palette.Line;
        const int steps = 4;
        double max = bars.Max(b => b.Seconds)/60;
        double unit = max <= 20 ? 1 : Math.Pow(10,Math.Floor(Math.Log10(max/steps)));
        double peak = Math.Max(steps,Math.Ceiling(max/steps/unit)*steps*unit);
        for (int i=0;i<=steps;i++)
        {
            var number = Label((peak*i/steps).ToString("N0"),11,true);
            number.TextAlignment = TextAlignment.Right;
            number.Width = 42;
            var line = new Border { Background = baseline, Height = 1 };
            var row = Layout(false,(number,false),(line,true));
            row.VerticalAlignment = VerticalAlignment.Bottom;
            row.Height = 18;
            row.Margin = new(0,0,0,144d*i/steps);
            chart.Children.Add(row);
        }
        var grid = new Grid { Height = 144, Margin = new(54,0,0,0), ColumnSpacing = bars.Length > 60 ? 1 : 4 };
        chart.Children.Add(grid);
        var dates = new Grid { Margin = new(54,-6,0,0) };
        string Stamp(long epoch) => DateTimeOffset.FromUnixTimeSeconds(epoch).LocalDateTime.ToString(prefs.StatsPeriod == 2 ? "MMM yyyy" : "MMM d");
        for (int i=0;i<bars.Length;i++)
        {
            var bar = bars[i];
            var shape = new Rectangle { VerticalAlignment = VerticalAlignment.Bottom, RadiusX = 3, RadiusY = 3,
                Height = bar.Seconds == 0 ? 0 : Math.Max(2,144*bar.Seconds/60/peak), Fill = Accent, Opacity = .87 };
            var hit = new Grid { Background = Clear, Children = { shape } };
            string detail = Stamp(bar.Start)+"  ·  "+ListeningTime(bar.Seconds);
            Hint(hit,detail);
            hit.PointerEntered += (_,_) => { summary.Text = detail; shape.Opacity = 1; };
            hit.PointerExited += (_,_) => { summary.Text = ""; shape.Opacity = .87; };
            Grid.SetColumn(hit,i);
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.Children.Add(hit);
        }
        dates.Children.Add(Label(Stamp(bars[0].Start),11,true));
        if (bars.Length > 1)
        {
            var end = Label(Stamp(bars[^1].Start),11,true);
            end.HorizontalAlignment = HorizontalAlignment.Right;
            dates.Children.Add(end);
        }
        return new Border { Background = Palette.Card, CornerRadius = new(13), Padding = new(16,14,16,12),
            Child = new StackPanel { Spacing = 5,Children = { title,chart,dates } } };
    }
}
