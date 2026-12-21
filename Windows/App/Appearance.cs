using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace MusicSync;

sealed partial class MainWindow
{
    // Keep references held by virtualized rows and open windows valid on a theme change.
    static class Palette
    {
        static readonly List<(SolidColorBrush Brush, Color Light, Color Dark)> colors = [];
        public static Color Rgb(int rgb) => Color.FromArgb(255,(byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb);

        static SolidColorBrush Pair(int light,int dark)
        {
            var brush = new SolidColorBrush(Rgb(light));
            colors.Add((brush,brush.Color,Rgb(dark)));
            return brush;
        }

        public static readonly SolidColorBrush Text = Pair(0x1d1d27,0xf5f4f8);
        public static readonly SolidColorBrush Secondary = Pair(0x656676,0xb7b6c3);
        public static readonly SolidColorBrush Page = Pair(0xffffff,0x1b1b1f);
        public static readonly SolidColorBrush Sidebar = Pair(0xf6f6f9,0x232327);
        public static readonly SolidColorBrush Selection = Pair(0xe4e4e9,0x414147);
        public static readonly SolidColorBrush Card = Pair(0xf7f6f9,0x27272c);
        public static readonly SolidColorBrush Raised = Pair(0xffffff,0x38383f);
        public static readonly SolidColorBrush Control = Pair(0xf3f2f6,0x303036);
        public static readonly SolidColorBrush Rule = Pair(0xecebf0,0x39393f);
        public static readonly SolidColorBrush Line = Pair(0xe2e1e8,0x44444a);
        public static readonly SolidColorBrush Placeholder = Pair(0xeeedf2,0x35353c);
        public static readonly SolidColorBrush EmptyCover = Pair(0xfde7ec,0x44333e);
        public static readonly SolidColorBrush Preferences = Pair(0xf8f8fa,0x202024);
        public static readonly SolidColorBrush Panel = Pair(0xefeff4,0x29292e);
        public static readonly SolidColorBrush PanelHover = Pair(0xe5e5ec,0x37373d);
        public static readonly SolidColorBrush PanelSelection = Pair(0xdadae3,0x48484e);
        public static readonly SolidColorBrush Group = Pair(0xffffff,0x2d2d32);
        public static readonly SolidColorBrush Tray = Pair(0xfcfcfd,0x303037);
        public static readonly SolidColorBrush Progress = Pair(0xd0cfd5,0x65656c);

        public static bool Dark { get; private set; }

        public static void Apply(bool dark)
        {
            Dark = dark;
            foreach (var color in colors) color.Brush.Color = dark ? color.Dark : color.Light;
        }
    }

    static SolidColorBrush Ink => Palette.Text;
    static SolidColorBrush Muted => Palette.Secondary;
    static readonly SolidColorBrush AccentFill = new();
    static readonly int[] darkAccents = [0xff6389,0x6ab7ff,0xb4a1ff,0x54d6cd,0x71d288,0xffa45f];
    readonly AcrylicBrush playerSurface = new() { TintOpacity = .73 };
    readonly SolidColorBrush playerOutline = new();
    readonly LinearGradientBrush footerFade = Shade((0,default),(.56,default),(1,default));

    void SetTheme(int index)
    {
        prefs.Theme = index;
        playerHost.RequestedTheme = (ElementTheme)index;
        ApplyTheme();
    }

    void ApplyTheme()
    {
        if (closed) return;
        bool dark = playerHost.ActualTheme == ElementTheme.Dark;
        Palette.Apply(dark);
        SetAccent(prefs.Accent);
        playerSurface.TintColor = Palette.Rgb(dark ? 0x292932 : 0xfbfafd);
        playerSurface.FallbackColor = Palette.Rgb(dark ? 0x2b2b30 : 0xf5f5f9);
        playerOutline.Color = dark ? Color.FromArgb(31,255,255,255) : Color.FromArgb(36,87,66,79);
        var bg = Palette.Page.Color;
        footerFade.GradientStops[0].Color = Color.FromArgb(0,bg.R,bg.G,bg.B);
        footerFade.GradientStops[1].Color = Color.FromArgb(220,bg.R,bg.G,bg.B);
        footerFade.GradientStops[2].Color = bg;
        if (now == null) PlayerCaption(this,false);
        preferences?.ApplyTheme();
    }
}
