using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace MusicSync;

sealed partial class MilkDrop
{
    sealed record Announcement(string Text,double Seconds,bool Lyric = false);
    Announcement? announcement;
    public void Announce(string text,double seconds = 4,bool lyric = false) =>
        Interlocked.Exchange(ref announcement,new(text,seconds,lyric));

    static void UploadTitle(nint context,int width,int height,Announcement title,bool wrap,TitleFont? font)
    {
        if (string.IsNullOrWhiteSpace(title.Text) || title.Seconds <= 0)
        {
            ms_title(context,null,0,0,0);
            return;
        }
        // Only rasterize on a song or lyric change. The shared title mesh
        // animates this mask on the GPU and feeds its final frame into the warp.
        double scale = Math.Min(1,2048d/Math.Max(width,height));
        int w = Math.Max(16,(int)(width*scale)), h = Math.Max(16,(int)(height*scale));
        using var bitmap = new Bitmap(w,h,PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        TitleImage.Draw(graphics,w,h,title.Text,wrap,font);
        graphics.Flush();
        var raw = bitmap.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,bitmap.PixelFormat);
        var bytes = new byte[w*h*4];
        try { Marshal.Copy(raw.Scan0,bytes,0,bytes.Length); }
        finally { bitmap.UnlockBits(raw); }
        if (ms_title(context,bytes,w,h,title.Seconds) == 0) throw NativeError(context);
    }
}
