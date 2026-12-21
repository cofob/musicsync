namespace MusicSync;

public enum ExportFormat { Original, MP3, AAC, FLAC, Opus }

public static class SongFiles
{
    static readonly HashSet<string> extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp3","mp2","mpa","m4a","m4b","m4p","aac","flac","alac","aif","aiff","aifc","wav","wave","wma","ape","mpc",
        "ogg","oga","opus","wv","dsf","dff","ac3","alac","au","caf","mp4","mka","webm","tak","tta","amr","dts"
    };

    public static string FileName(Song song,ExportFormat format)
    {
        var ext = format switch
        {
            ExportFormat.Original => extensions.Contains(song.Suffix) ? song.Suffix.ToLowerInvariant() : "audio",
            ExportFormat.MP3 => "mp3",ExportFormat.AAC => "m4a",ExportFormat.FLAC => "flac",ExportFormat.Opus => "opus",
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };
        var description = string.Join(" - ",new[] { song.Artist.Trim(),song.Title.Trim() }.Where(s => s != ""));
        var clean = new string(description.Select(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c) ? '-' : c).ToArray());
        if (clean.Length > 156) clean = clean[..(char.IsHighSurrogate(clean[155]) ? 155 : 156)];
        clean = clean.Trim(' ','.');
        if (clean == "") clean = "Track";
        var stem = clean.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (stem is "CON" or "NUL" or "PRN" or "AUX" or "CONIN$" or "CONOUT$" ||
            stem.Length == 4 && (stem[..3] == "COM" || stem[..3] == "LPT") && "0123456789¹²³".Contains(stem[^1])) clean = "_"+clean;
        return clean+"."+ext;
    }

    static string Finish(string staged,string folder,string file)
    {
        for (int n=1;;n++)
        {
            var name = n == 1 ? file : $"{Path.GetFileNameWithoutExtension(file)} {n}{Path.GetExtension(file)}";
            string target = Path.Combine(folder,name);
            if (Directory.Exists(target)) continue;
            try { File.Move(staged,target,false); return target; }
            catch (IOException) when (File.Exists(target) || Directory.Exists(target)) { }
        }
    }

    public static async Task<string[]> Save(Song[] songs,Library db,Server account,string folder,ExportFormat format,
        IProgress<(int Count,string Title)>? progress,CancellationToken cancel)
    {
        var files = new List<string>();
        foreach (var song in songs)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Report((files.Count,song.Title));
            var name = FileName(song,format);
            var temporary = Path.Combine(folder,".MusicSync-"+Guid.NewGuid().ToString("N")+Path.GetExtension(name));
            string? download = null;
            try
            {
                string input = song is DeviceSong local ? local.AudioFile ?? "" : db.OriginalFor(song);
                if (!File.Exists(input))
                {
                    if (song is DeviceSong) throw new IOException("Reconnect the iPod to export "+song.Title);
                    download = Path.Combine(db.Folder,Guid.NewGuid().ToString("N")+".part");
                    await account.Download(song,download,cancel).ConfigureAwait(false);
                    input = download;
                }
                if (format == ExportFormat.Original)
                {
                    await using var source = File.OpenRead(input);
                    await using var output = new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,
                        65536,FileOptions.Asynchronous|FileOptions.SequentialScan);
                    await source.CopyToAsync(output,cancel).ConfigureAwait(false);
                }
                else await Device.ConvertFile(input,temporary,song,cancel:cancel).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                files.Add(Finish(temporary,folder,name));
            }
            finally
            {
                if (download != null) File.Delete(download);
                File.Delete(temporary);
            }
        }
        return files.ToArray();
    }
}
