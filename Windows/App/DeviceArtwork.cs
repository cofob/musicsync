using Microsoft.UI.Xaml.Media.Imaging;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace MusicSync;

sealed partial class MainWindow
{
    static void RequireServerItems(IEnumerable<Song> tracks)
    {
        if (tracks.Any(t => t is DeviceSong)) throw new InvalidOperationException("Choose songs from the server library for this action.");
    }

    static readonly SemaphoreSlim deviceReads = new(2);
    static async Task<string?> DeviceCoverFile(DeviceSong song)
    {
        if (song.ImageId == 0) return null;
        string folder = Path.Combine(Root,"Device covers");
        string path = Path.Combine(folder,song.ImageKey+".png");
        await deviceReads.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                if (File.Exists(path)) return path;
                if (song.ReadArtwork() is not { } image) return null;
                using var bitmap = new Bitmap(image.Width,image.Height,PixelFormat.Format32bppArgb);
                var pixels = bitmap.LockBits(new Rectangle(0,0,image.Width,image.Height),ImageLockMode.WriteOnly,bitmap.PixelFormat);
                try { Marshal.Copy(image.Bgra,0,pixels.Scan0,image.Bgra.Length); }
                finally { bitmap.UnlockBits(pixels); }
                Directory.CreateDirectory(folder);
                var temp = path+"."+Guid.NewGuid().ToString("N");
                try
                {
                    bitmap.Save(temp,ImageFormat.Png);
                    File.Move(temp,path,true);
                }
                finally { File.Delete(temp); }
                return path;
            });
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or ExternalException or OutOfMemoryException)
        { return null; }
        finally { deviceReads.Release(); }
    }

    BitmapImage? DeviceCover(DeviceSong song)
    {
        if (song.ImageId == 0) return null;
        string key = "device:"+song.ImageKey;
        if (images.TryGetValue(key,out var existing)) return existing;
        var image = new BitmapImage();
        if (images.Count >= 180) images.Clear();
        images[key] = image;
        async Task Load()
        {
            var path = await DeviceCoverFile(song);
            if (!closed && path != null) image.UriSource = new Uri(path);
        }
        _ = Load();
        return image;
    }
}
