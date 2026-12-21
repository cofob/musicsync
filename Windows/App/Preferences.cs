using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;

namespace MusicSync;

sealed partial class MainWindow
{
    UserPreferences prefs = new();
    bool privateSession;
    IEnumerable<Library.Listen> ListeningHistory(Library db) => prefs.ServerStats ? [] : db.History();
    static readonly string[] editableRows = ["Home","Recently Added","Artists","Albums","Songs","Genres","Favorites","Downloads","Internet radio","Podcasts","Playlists",SmartPage,"Made for You","Listening stats"];
    HashSet<string> hiddenRows = [];
    string LaunchPage => prefs.StartPage == "Last opened page" ? prefs.LastPage : prefs.StartPage;
    string[] visibleShelves => prefs.ShelfOrder.Where(prefs.Shelves.Contains).ToArray();
    static string PreferencePath => Path.Combine(Root,"preferences.json");

    void LoadPreferences()
    {
        try
        {
            prefs = UserPreferences.Read(PreferencePath);
            prefs.Shelves = prefs.Shelves.Intersect(shelfNames).ToArray();
            if (prefs.Shelves.Length == 0) prefs.Shelves = shelfNames.ToArray();
            prefs.ShelfOrder = prefs.ShelfOrder.Intersect(shelfNames).Union(prefs.Shelves).Union(shelfNames).ToArray();
            sortBy.SelectedIndex = prefs.Sort;
            autoPlay = prefs.AutoPlay;
            if (!editableRows.Contains(prefs.LastPage)) prefs.LastPage = "Home";
            hiddenRows = editableRows.Intersect(prefs.HiddenRows).ToHashSet();
            SetAccent(prefs.Accent);
            SetKeys(prefs.GlobalKeys);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (prefs.ShelfOrder.Length == 0) prefs.Shelves = prefs.ShelfOrder = shelfNames.ToArray();
            status.Text = "Settings · "+ex.Message;
        }
    }

    void SuspendKeys()
    {
        keys?.Dispose();
        keys = null;
    }

    void SetKeys(bool enabled)
    {
        SuspendKeys();
        prefs.GlobalKeys = enabled;
        if (enabled && !closed && !Smoke.Enabled)
        {
            keys = new Hotkeys(prefs.Bindings,GlobalCommand);
            if (keys.Taken.Count > 0) status.Text = "Shortcut unavailable · See Settings → Shortcuts";
        }
    }

    void GlobalCommand(string name)
    {
        if (closed) return;
        switch (name)
        {
            case "play": Toggle(); break;
            case "previous": Play(position-1); break;
            case "next": Play(position+1); break;
            case "favorite" when NowTrack is { } song && song.EpisodeId.Length == 0: Run(() => SetFavorite(song)); break;
            case "louder": volume.Value = Math.Min(1,volume.Value+.05); break;
            case "quieter": volume.Value = Math.Max(0,volume.Value-.05); break;
            case "show":
                if (AppWindow.IsVisible && foreground) AppWindow.Hide();
                else ShowMain();
                break;
        }
    }

    void SavePreferences()
    {
        try
        {
            prefs.Sort = sortBy.SelectedIndex;
            prefs.AutoPlay = autoPlay;
            prefs.HiddenRows = hiddenRows.ToArray();
            UserPreferences.Write(PreferencePath,prefs);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            status.Text = "Could not save settings · "+ex.Message;
            preferences?.Error(ex);
        }
    }

    void ApplyRows()
    {
        UpdatePlaylistLinks();
        foreach (var name in editableRows)
            links[name].Visibility = hiddenRows.Contains(name) ? Visibility.Collapsed : Visibility.Visible;
    }
}
