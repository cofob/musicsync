using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;

namespace MusicSync;

// Like ArtworkBackground on macOS, reduce the cover to a 3×3 color mesh
// and slowly drift the five non-corner points. The gradient varies slowly
// in space. A small texture lets the compositor interpolate at display DPI.
sealed class CoverField : Grid
{
    const int WidthInPixels = 86, HeightInPixels = 56;
    readonly WriteableBitmap texture = new(WidthInPixels,HeightInPixels);
    readonly byte[] pixels = new byte[WidthInPixels*HeightInPixels*4];
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1d/30) };
    readonly bool motion = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
    static Vector3[] Neutral() => Enumerable.Repeat(new Vector3(42,40,52),9).ToArray();
    Vector3[] from = Neutral(), to = Neutral();
    long transition;
    bool animate, active;

    public CoverField()
    {
        IsHitTestVisible = false;
        Visibility = Visibility.Collapsed;
        Children.Add(new Image { Source = texture, Stretch = Stretch.Fill });
        timer.Tick += (_,_) => Draw();
        Unloaded += (_,_) => timer.Stop();
        Loaded += (_,_) => { if (active) Draw(); };
        Draw();
    }

    public static Vector3[] Sample(string file)
    {
        using var bitmap = new System.Drawing.Bitmap(file);
        using var small = new System.Drawing.Bitmap(3,3);
        using (var graphics = System.Drawing.Graphics.FromImage(small))
        {
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(bitmap,0,0,3,3);
        }
        var colors = new Vector3[9];
        for (int i=0;i<9;i++)
        {
            var c = small.GetPixel(i%3,i/3);
            colors[i] = new Vector3(c.R,c.G,c.B);
        }
        return colors;
    }

    public void SetColors(Vector3[]? colors)
    {
        from = to;
        to = colors ?? Neutral();
        transition = Environment.TickCount64;
        Draw();
    }

    public void Show(bool visible,bool moving)
    {
        if (active == visible && animate == moving) return;
        active = visible;
        animate = moving;
        Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible) Draw(); else timer.Stop();
    }

    static float Coordinate(float value,float middle)
    {
        float s = value < middle ? value/middle : (value-middle)/(1-middle);
        return (value < middle ? 0 : 1) + s*s*(3-2*s);
    }

    void Draw()
    {
        long now = Environment.TickCount64;
        float progress = motion ? Math.Clamp((now-transition)/800f,0,1) : 1;
        Span<Vector3> colors = stackalloc Vector3[9];
        for (int i=0;i<9;i++) colors[i] = Vector3.Lerp(from[i],to[i],progress*progress*(3-2*progress));
        double t = motion && animate ? now*.001 : 0;
        float X(int phase) => (float)(.12*(Math.Sin(t/7+phase)-Math.Sin(phase)));
        float Y(int phase) => (float)(.12*(Math.Cos(t/9+phase)-Math.Cos(phase)));
        float top = .5f+X(1), middleX = .55f+X(3), bottom = .5f+X(5);
        float left = .5f+Y(2), middleY = .45f+Y(3), right = .5f+Y(4);
        int k = 0;
        for (int row=0;row<HeightInPixels;row++)
        {
            float y = row/(HeightInPixels-1f);
            float midX = y < .5f ? float.Lerp(top,middleX,y*2) : float.Lerp(middleX,bottom,2*y-1);
            // Preserve contrast behind the cover, track information and transport.
            float strength = .67f-.32f*y*y;
            for (int col=0;col<WidthInPixels;col++)
            {
                float x = col/(WidthInPixels-1f);
                float midY = x < .5f ? float.Lerp(left,middleY,x*2) : float.Lerp(middleY,right,2*x-1);
                float u = Coordinate(x,midX), v = Coordinate(y,midY);
                int ix = Math.Min(1,(int)u), iy = Math.Min(1,(int)v);
                int i = iy*3+ix;
                var a = Vector3.Lerp(colors[i],colors[i+1],u-ix);
                var b = Vector3.Lerp(colors[i+3],colors[i+4],u-ix);
                var c = Vector3.Lerp(a,b,v-iy)*strength + new Vector3(8,7,12);
                pixels[k++] = (byte)c.Z;
                pixels[k++] = (byte)c.Y;
                pixels[k++] = (byte)c.X;
                pixels[k++] = 255;
            }
        }
        using (var buffer = texture.PixelBuffer.AsStream()) buffer.Write(pixels);
        texture.Invalidate();
        if (active && IsLoaded && motion && (animate || progress < 1)) timer.Start();
        else timer.Stop();
    }
}
