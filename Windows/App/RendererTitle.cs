using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace MusicSync;

sealed partial class MilkDrop
{
    sealed record Announcement(string Text,double Seconds);
    Announcement? announcement;
    public void Announce(string text,double seconds = 4) =>
        Interlocked.Exchange(ref announcement,new(text,seconds));

    static void UploadTitle(nint context,Viewport target,Announcement title)
    {
        if (string.IsNullOrWhiteSpace(title.Text) || title.Seconds <= 0)
        {
            ms_title(context,null,0,0,0);
            return;
        }
        // Only rasterize on a song or lyric change. The shared title mesh
        // animates this mask on the GPU and feeds its final frame into the warp.
        double scale = Math.Min(1,2048d/Math.Max(target.Width,target.Height));
        int w = Math.Max(16,(int)(target.Width*scale)), h = Math.Max(16,(int)(target.Height*scale));
        using var bitmap = new Bitmap(w,h,PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        using var font = new Font("Times New Roman",Math.Max(6,w/16f),FontStyle.Italic,GraphicsUnit.Pixel);
        using var family = font.FontFamily;
        using var format = new StringFormat(StringFormat.GenericTypographic) {
            FormatFlags = StringFormatFlags.NoWrap, Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
        graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        var top = h*.5f-font.Size*family.GetCellAscent(font.Style)/family.GetEmHeight(font.Style);
        graphics.DrawString(title.Text,font,Brushes.White,new RectangleF(0,top,w,h),format);
        graphics.Flush();
        var raw = bitmap.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,bitmap.PixelFormat);
        var bytes = new byte[w*h*4];
        try { Marshal.Copy(raw.Scan0,bytes,0,bytes.Length); }
        finally { bitmap.UnlockBits(raw); }
        if (ms_title(context,bytes,w,h,title.Seconds) == 0) throw NativeError(context);
    }
}
