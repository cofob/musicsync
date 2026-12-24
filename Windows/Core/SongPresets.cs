namespace MusicSync;

/// Songs that have a preset of their own. Every automatic choice takes it while such a song plays.
/// It must pass the filters, and a preset that the user selects stays.
public static class SongPresets
{
    const string Caramelldansen = "Caramelldansen";

    public static string? Name(Song? song) => song != null && new[] { song.Title,song.Album,song.Artist }
        .Any(text => text?.Contains(Caramelldansen,StringComparison.OrdinalIgnoreCase) == true) ? Caramelldansen : null;

    public static string? Find(Song? song,IEnumerable<string> eligible) => Name(song) is not {} name ? null :
        eligible.FirstOrDefault(file => Path.GetFileNameWithoutExtension(file).Equals(name,StringComparison.OrdinalIgnoreCase));
}
