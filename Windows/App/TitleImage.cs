using System.Drawing;
using System.Drawing.Text;

namespace MusicSync;

/// The white text of a MilkDrop title on a transparent canvas.
static class TitleImage
{
    // Titles wrap a little before the edge, because the title mesh waves.
    const float Column = .94f;

    /// The text lines that stay visible: the title mesh crops a canvas that is nearly square.
    public static int MostLines(int w,int h,float pitch) =>
        Math.Max(1,(int)(.9*Math.Min(h,.75*Math.Max(w,h))/pitch));

    /// The text for a receiver that does not have this font. Above the spectrum and the oscilloscope it is smaller.
    public static byte[] Png(ProjectorState state)
    {
        using var bitmap = new Bitmap(1280,720,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
            Draw(graphics,bitmap.Width,bitmap.Height,state.Caption,state.Wrap || state.Mode != "milkdrop",state.Font,state.Mode == "milkdrop");
        using var stream = new MemoryStream();
        bitmap.Save(stream,System.Drawing.Imaging.ImageFormat.Png);
        return stream.ToArray();
    }

    static Font Create(TitleFont look,bool milkdrop,float size)
    {
        var wanted = (look.Bold(milkdrop) ? FontStyle.Bold : 0) | (look.Italic(milkdrop) ? FontStyle.Italic : 0);
        FontFamily family;
        try { family = new(look.Family.Length > 0 ? look.Family : milkdrop ? "Times New Roman" : "Segoe UI"); }
        catch (ArgumentException) { family = new("Times New Roman"); }
        using (family)
        {
            // Some fonts have only one style.
            var style = new[] { wanted,FontStyle.Regular,FontStyle.Bold,FontStyle.Italic }.FirstOrDefault(family.IsStyleAvailable,wanted);
            return new(family,size,style,GraphicsUnit.Pixel);
        }
    }

    /// wrap: break a title that is wider than the canvas into lines. MilkDrop cuts it, which is the default.
    public static void Draw(Graphics graphics,int w,int h,string text,bool wrap,TitleFont? look = null,bool milkdrop = true)
    {
        look ??= TitleFont.Standard;
        using var font = Create(look,milkdrop,Math.Max(6,w/(milkdrop ? 16f : 32f)*look.Size/100));
        using var family = font.FontFamily;
        using var format = new StringFormat(StringFormat.GenericTypographic) {
            FormatFlags = StringFormatFlags.NoWrap, Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        // The baseline of a single line is in the middle. More lines have their middle there.
        var top = h*.5f-font.Size*family.GetCellAscent(font.Style)/family.GetEmHeight(font.Style);
        if (wrap && graphics.MeasureString(text,font,new SizeF(float.MaxValue,h),format).Width > w)
        {
            format.FormatFlags = StringFormatFlags.LineLimit;
            float pitch = font.GetHeight(graphics), height = (MostLines(w,h,pitch)+.2f)*pitch;
            (int Shown,int Lines) Fit(float width)
            {
                graphics.MeasureString(text,font,new SizeF(width,height),format,out int shown,out int lines);
                return (shown,lines);
            }
            float width = w*Column, least = width/2;
            var full = Fit(width);
            // The narrowest column with as many lines leaves no single word on the last one.
            for (int i = 0; i < 8 && full.Shown >= text.Length; i++)
            {
                float middle = (least+width)/2;
                if (Fit(middle) == full) width = middle; else least = middle;
            }
            graphics.DrawString(text,font,Brushes.White,
                new RectangleF((w-width)/2,top-(full.Lines-1)*pitch/2,width,(full.Lines+.2f)*pitch),format);
            return;
        }
        graphics.DrawString(text,font,Brushes.White,new RectangleF(0,top,w,h),format);
    }
}
