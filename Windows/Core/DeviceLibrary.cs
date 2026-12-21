using System.Text.RegularExpressions;

namespace MusicSync;

public sealed record DeviceSong : Song
{
    public string DeviceRoot => Device.Root;
    internal DeviceLibrary Device { get; }
    public uint Number { get; }
    public uint ImageId { get; }
    public string ImageKey => Device.Key+"-"+ImageId;
    public string? AudioFile => Device.Media(Location);

    internal DeviceSong(DeviceLibrary device,Swift.DeviceTrack row) :
        base("ipod-"+device.Key+"-"+row.Id,row.Title,row.Artist,row.Album,
            row.AlbumArtist.Length > 0 ? row.AlbumArtist : row.Artist,row.Genre,
            (int)Math.Min(int.MaxValue,row.Duration),(int)Math.Min(int.MaxValue,row.Track),
            (int)Math.Min(9999,row.Year),(int)Math.Min(5,row.Rating),(int)Math.Min(int.MaxValue,row.Plays),
            Suffix:Path.GetExtension(row.Location).TrimStart('.'),Location:row.Location,Size:row.Size,
            AlbumArtist:row.AlbumArtist,Disc:(int)Math.Min(int.MaxValue,row.Disc),BitRate:(int)Math.Min(int.MaxValue,row.Bitrate))
    {
        Device = device;
        Number = row.Id;
        ImageId = row.Cover;
    }

    public DeviceLibrary.Image? ReadArtwork() => Device.Artwork(ImageId);
    public override string ToString() => Title+", "+Artist;
}

public sealed class DeviceLibrary
{
    public record Collection(string Name,DeviceSong[] Songs);
    public record Image(int Width,int Height,byte[] Bgra);
    public string Root { get; }
    public string Key { get; }
    public string Name { get; }
    public DeviceSong[] Songs { get; }
    public Collection[] Albums { get; }
    public Collection[] Playlists { get; }
    readonly Dictionary<uint,Swift.DevicePicture> pictures = [];

    static readonly HashSet<string> extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3",".m4a",".m4b",".aac",".alac",".aif",".aiff",".wav",".flac",".ogg",".opus" };

    // Device metadata is untrusted. Do not follow links, alternate streams,
    // absolute paths or parent components into another location on the PC.
    internal static string? Local(string root,string relative)
    {
        try
        {
            if (string.IsNullOrEmpty(relative) || relative.Contains('\\') || !Path.IsPathFullyQualified(root)) return null;
            var path = root;
            foreach (var part in relative.Split('/'))
            {
                if (part is "" or "." or ".." || part.EndsWith(' ') || part.EndsWith('.') ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.Contains(':') ||
                    Regex.IsMatch(part,@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",RegexOptions.IgnoreCase)) return null;
                path = Path.Combine(path,part);
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;
            }
            return File.Exists(path) ? path : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return null; }
    }

    public string? Media(string? path)
    {
        if (path == null || !Regex.IsMatch(path,@"\AiPod_Control/Music/F[0-9]{2,3}/[^/]+\z",RegexOptions.IgnoreCase)
            || !extensions.Contains(Path.GetExtension(path))) return null;
        return Local(Root,path);
    }

    public static DeviceLibrary Read(string root)
    {
        root = Path.GetFullPath(root);
        var path = Local(root,"iPod_Control/iTunes/iTunesDB") ?? throw new IOException("Unable to read the iPod database.");
        var file = new FileInfo(path);
        if (file.Length is <= 0 or > 268435456) throw new InvalidDataException("Unexpected iPod database size.");
        var data = File.ReadAllBytes(path);
        return new DeviceLibrary(root,Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(data))[..16],
            Swift.Run("browseDevice",[],database:data));
    }

    DeviceLibrary(string root,string key,Swift.Response library)
    {
        Root = root;
        Key = key;
        Name = string.IsNullOrWhiteSpace(library.DeviceName) ? "iPod" : library.DeviceName;
        Songs = (library.DeviceTracks ?? []).Select(row => new DeviceSong(this,row)).ToArray();
        var byId = new Dictionary<uint,DeviceSong>();
        foreach (var song in Songs)
            if (!byId.TryAdd(song.Number,song)) throw new InvalidDataException("Duplicate entries in the iPod database.");
        Playlists = (library.DeviceLists ?? []).Select(list =>
            new Collection(list.Name,list.Ids.Where(byId.ContainsKey).Select(id => byId[id]).ToArray())).ToArray();
        Albums = Songs.GroupBy(s => (Name:s.Album,Artist:s.AlbumId)).OrderBy(g => g.Key.Name).ThenBy(g => g.Key.Artist)
            .Select(g => new Collection(g.Key.Name.Length == 0 ? "Unknown album" : g.Key.Name,
                g.OrderBy(s => s.Disc).ThenBy(s => s.Track).ThenBy(s => s.Title).ToArray())).ToArray();
        var art = Local(root,"iPod_Control/Artwork/ArtworkDB");
        try
        {
            if (art != null && new FileInfo(art).Length is > 0 and <= 67108864)
                foreach (var image in Swift.Run("deviceArtwork",[],database:File.ReadAllBytes(art)).DevicePictures ?? [])
                    pictures[image.Id] = image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { /* Audio remains available without a readable artwork index. */ }
    }

    internal Image? Artwork(uint id)
    {
        if (!pictures.TryGetValue(id,out var info) || info.Width is <= 0 or > 320 || info.Height is <= 0 or > 320 ||
            !Regex.IsMatch(info.File,@"\AF[0-9]+_[0-9]+\.ithmb\z",RegexOptions.IgnoreCase)) return null;
        var path = Local(Root,"iPod_Control/Artwork/"+info.File);
        if (path == null) return null;
        int n = info.Width*info.Height;
        var raw = new byte[n*2];
        using (var file = File.OpenRead(path))
        {
            if (file.Length - info.Offset < raw.Length) return null;
            file.Position = info.Offset;
            file.ReadExactly(raw);
        }
        var rgba = new byte[n*4];
        for (int i=0;i<n;i++)
        {
            int v = raw[2*i] | raw[2*i+1]<<8;
            int r = v>>11, g = (v>>5)&63, b = v&31;
            rgba[4*i] = (byte)((b<<3) | (b>>2));
            rgba[4*i+1] = (byte)((g<<2) | (g>>4));
            rgba[4*i+2] = (byte)((r<<3) | (r>>2));
            rgba[4*i+3] = 255;
        }
        return new(info.Width,info.Height,rgba);
    }
}
