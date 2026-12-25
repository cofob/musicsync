using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.Text;

namespace MusicSync;

sealed partial class MainWindow
{
    // Keep karaoke text out of the GPU feedback pass for Spectrum and Scope.
    // In MilkDrop the same lyric is instead fed through the animated title mesh.
    sealed class VisualizerLyrics : Grid
    {
        readonly TextBlock[] labels = new TextBlock[3];
        readonly StackPanel rows = new() { VerticalAlignment = VerticalAlignment.Center };
        readonly TranslateTransform move = new();
        readonly Border shade;
        bool controls;
        double offset;
        bool compact;
        TitleFont look = TitleFont.Standard;

        public VisualizerLyrics()
        {
            IsHitTestVisible = false;
            Visibility = Visibility.Collapsed;
            shade = new Border {
                Background = Shade((0,Color.FromArgb(0,0,0,0)),(.48,Color.FromArgb(165,0,0,0)),(1,Color.FromArgb(0,0,0,0))),
                VerticalAlignment = VerticalAlignment.Center, RenderTransform = move };
            rows.RenderTransform = move;
            for (int i=0;i<3;i++)
            {
                var label = labels[i] = PlayerText("",20,true);
                label.TextAlignment = TextAlignment.Center;
                label.TextWrapping = TextWrapping.Wrap;
                label.MaxLines = 2;
                label.FontWeight = FontWeights.Bold;
                label.Opacity = i == 1 ? 1 : i == 0 ? .42 : .52;
                rows.Children.Add(label);
            }
            Children.Add(shade);
            Children.Add(rows);
            SizeChanged += (_,_) => Place();
            rows.SizeChanged += (_,_) => Place();
        }

        public void Use(TitleFont value)
        {
            if (look == value) return;
            look = value;
            foreach (var label in labels) ApplyFont(label,look,label.FontSize,FontWeights.Bold);
            Place();
        }

        public void Update(Verses? verses,int row)
        {
            if (verses == null || row < 0)
            {
                Visibility = Visibility.Collapsed;
                return;
            }
            for (int i=0;i<3;i++)
            {
                string? value = verses.Line.ElementAtOrDefault(row+i-1)?.Value;
                labels[i].Text = string.IsNullOrWhiteSpace(value) ? " " : value;
            }
            Visibility = Visibility.Visible;
        }

        public void Layout(bool small,bool visible,double right,double panelHeight)
        {
            if (Visibility == Visibility.Collapsed) return;
            if (compact == small && controls == visible && Margin.Right == right && offset == panelHeight) return;
            compact = small;
            controls = visible;
            Margin = new(0,0,right,0);
            offset = panelHeight;
            Place();
        }

        void Place()
        {
            if (ActualHeight <= 0 || ActualWidth <= 0) return;
            double size = Math.Clamp(ActualWidth/24,compact ? 17 : 22,56)*look.Size/100;
            rows.Margin = new(compact ? 14 : 35,0,compact ? 14 : 35,0);
            rows.Spacing = size*.38;
            labels[0].FontSize = labels[2].FontSize = Math.Max(12,size*.55);
            labels[1].FontSize = size;
            double available = ActualHeight - (controls ? offset : 0);
            var side = available > size*6 ? Visibility.Visible : Visibility.Collapsed;
            labels[0].Visibility = labels[2].Visibility = side;
            double height = rows.ActualHeight;
            shade.Height = height+size*2;
            double y = Math.Min(ActualHeight*.72,available-height*.5-size*.55);
            move.Y = Math.Max(height*.5+size,y)-ActualHeight*.5;
        }
    }

    static void ApplyFont(TextBlock text,TitleFont look,double size,FontWeight weight)
    {
        text.FontFamily = look.Family.Length > 0 ? new(look.Family) : FontFamily.XamlAutoFontFamily;
        text.FontSize = size*look.Size/100;
        text.FontWeight = look.Look == TitleLook.Standard ? weight : look.Bold(false) ? FontWeights.Bold : FontWeights.Normal;
        text.FontStyle = look.Italic(false) ? FontStyle.Italic : FontStyle.Normal;
    }

    static double CaptionDuration(Verses lines,int row)
    {
        double start = lines.Seconds(lines.Line[row]) ?? 0;
        double end = row+1 < lines.Line.Length ? lines.Seconds(lines.Line[row+1]) ?? start+4 : start+4;
        return Math.Clamp(end-start-.2,2,10);
    }
}
