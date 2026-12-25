using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace MusicSync;

sealed partial class MainWindow
{
    static class PresetPreview
    {
        static readonly SemaphoreSlim pending = new(1,1);
        static readonly string textures = Path.Combine(AppContext.BaseDirectory,"Textures");
        [DllImport("MusicSyncVisualizer",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int ms_preview(string textures,string file,[Out] byte[]? pixels,[Out] double[]? report);

        public static string ContentKey(string file)
        {
            using var stream = File.OpenRead(file);
            return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));
        }

        // A preset can reference any texture in either search folder,
        // including a random choice. Enumerate once per catalog/browser.
        public sealed class Keys
        {
            readonly System.Collections.Concurrent.ConcurrentDictionary<string,Lazy<string>> folders =
                new(StringComparer.OrdinalIgnoreCase);

            static string Stamp(string parent)
            {
                var files = new List<string>();
                foreach (var path in new[] { parent,Path.Combine(parent,"Textures") })
                {
                    if (!Directory.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) continue;
                    foreach (var file in new DirectoryInfo(path).EnumerateFiles())
                    {
                        if (file.Extension.ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".tga" or ".dds") ||
                            (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) continue;
                        files.Add($"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}");
                    }
                }
                files.Sort(StringComparer.Ordinal);
                return Server.Hash(string.Join("\n",files));
            }

            public string For(string file)
            {
                var info = new FileInfo(file);
                if (info.Length is < 1 or > 1048576) throw new InvalidDataException("Preset size is outside the supported range.");
                string stamp = MilkDrop.IsBuiltIn(file) ? "" :
                    folders.GetOrAdd(info.DirectoryName!,path => new Lazy<string>(() => Stamp(path))).Value;
                return Server.Hash(file+"|"+ContentKey(file)+"|"+stamp+"|4");
            }
        }
        public static string PicturePath(string file,Keys keys) => Path.Combine(Root,"Visualizer","Previews",keys.For(file)+".jpg");

        public static async Task<string?> Picture(string file,Keys keys,CancellationToken cancel)
        {
            string path = await Task.Run(() => PicturePath(file,keys),cancel);
            if (File.Exists(path)) return path;
            await pending.WaitAsync(cancel);
            try
            {
                return await Task.Run(() =>
                {
                    if (File.Exists(path)) return path;
                    var pixels = new byte[960*540*4];
                    if (ms_preview(textures,file,pixels,null) != 1) return null;
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using var frame = new Bitmap(960,540,PixelFormat.Format32bppRgb);
                    var data = frame.LockBits(new Rectangle(0,0,960,540),ImageLockMode.WriteOnly,frame.PixelFormat);
                    try { Marshal.Copy(pixels,0,data.Scan0,pixels.Length); }
                    finally { frame.UnlockBits(data); }
                    using var thumbnail = new Bitmap(384,216,PixelFormat.Format24bppRgb);
                    using (var g = Graphics.FromImage(thumbnail))
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.DrawImage(frame,new Rectangle(0,0,384,216));
                    }
                    var temp = path+"."+Guid.NewGuid().ToString("N");
                    try
                    {
                        thumbnail.Save(temp,ImageFormat.Jpeg);
                        File.Move(temp,path,true);
                    }
                    finally { File.Delete(temp); }
                    return path;
                },cancel);
            }
            finally { pending.Release(); }
        }

        public static async Task<int> Validate(string file,CancellationToken cancel)
        {
            await pending.WaitAsync(cancel);
            try { return await Task.Run(() => ms_preview(textures,file,null,null),cancel); }
            finally { pending.Release(); }
        }

        public static async Task<double[]?> Measure(string file,CancellationToken cancel)
        {
            await pending.WaitAsync(cancel);
            try
            {
                return await Task.Run(() =>
                {
                    var values = new double[7];
                    return ms_preview(textures,file,null,values) == 1 ? values : null;
                },cancel);
            }
            finally { pending.Release(); }
        }
    }
}
