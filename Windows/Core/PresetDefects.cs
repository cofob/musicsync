using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace MusicSync;

// Presets damaged in the file itself, from the list shipped with the app.
// Entries match by content. Names only limit which files have to be hashed.
public sealed class PresetDefects
{
    sealed record Entry(string? Name,string[]? Reasons);
    sealed record Report(Dictionary<string,Entry?>? Presets);

    static readonly Dictionary<string,string> texts = new() {
        ["code"] = "Part of its code is damaged",
        ["shader"] = "A shader is missing or does not compile",
        ["image"] = "It needs an image that is not included",
        ["blank"] = "It shows an empty picture" };

    readonly Dictionary<string,string> reasons = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string,(long Size,DateTime Written,string? Reason)> files = new(StringComparer.OrdinalIgnoreCase);

    public PresetDefects(string list)
    {
        try
        {
            if (!File.Exists(list)) return;
            var report = JsonSerializer.Deserialize<Report>(File.ReadAllText(list),JsonSerializerOptions.Web);
            foreach (var (digest,entry) in report?.Presets ?? [])
            {
                if (entry?.Name is not { } name) continue;
                var known = (entry.Reasons ?? []).Where(texts.ContainsKey).Select(r => texts[r]).ToArray();
                reasons[digest] = known.Length > 0 ? string.Join(" · ",known) : "The file is damaged";
                names.Add(name);
                names.Add(Short(name));
                names.Add(Short(Unnumbered(name)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    // PresetPack installs "00012 - name" and cuts the name at 145 characters.
    static string Short(string name) => name[..Math.Min(name.Length,145)];
    static string Unnumbered(string name) =>
        name.Length > 8 && name.AsSpan(5,3).SequenceEqual(" - ") && name.Take(5).All(char.IsAsciiDigit) ? name[8..] : name;

    bool Listed(string file)
    {
        if (names.Count == 0) return false;
        string name = Path.GetFileNameWithoutExtension(file);
        return names.Contains(name) || names.Contains(Unnumbered(name));
    }

    // A file with a listed name stays out of the way until Check has read it.
    public bool Suspect(string file) => files.TryGetValue(file,out var known) ? known.Reason != null : Listed(file);
    public string? Reason(string file) => files.TryGetValue(file,out var known) ? known.Reason : null;

    public void Check(string file)
    {
        if (!Listed(file)) return;
        try
        {
            var info = new FileInfo(file);
            if (files.TryGetValue(file,out var known) && known.Size == info.Length && known.Written == info.LastWriteTimeUtc) return;
            using var stream = info.OpenRead();
            string digest = Convert.ToHexStringLower(SHA256.HashData(stream))[..16];
            files[file] = (info.Length,info.LastWriteTimeUtc,reasons.GetValueOrDefault(digest));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
