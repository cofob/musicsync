using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace MusicSync;

sealed partial class MainWindow
{
    CollectionIndex collections = CollectionIndex.Empty;
    readonly StackPanel favoritesPicker = Row();
    int collectionVersion;
    bool ArtistGrid => page == "Artists" || page == "Favorites" && prefs.FavoritesView == 2;
    bool AlbumGrid => AlbumPage || page == "Favorites" && prefs.FavoritesView == 1;

    void BuildFavoritesPicker()
    {
        favoritesPicker.Visibility = Visibility.Collapsed;
        favoritesPicker.CornerRadius = new(18);
        favoritesPicker.Background = Palette.Control;
        favoritesPicker.Padding = new(3);
        favoritesPicker.Spacing = 2;
        for (int i=0;i<3;i++)
        {
            int index = i;
            var button = ActionButton(new[] { "Songs","Albums","Artists" }[i],() =>
            {
                if (prefs.FavoritesView == index) return;
                prefs.FavoritesView = index;
                SavePreferences();
                Run(() => Browse("Favorites"));
            });
            button.Padding = new(14,5,14,5);
            button.CornerRadius = new(16);
            button.FontSize = 13;
            button.BorderThickness = new(0);
            favoritesPicker.Children.Add(button);
        }
    }

    void PickFavoriteView()
    {
        favoritesPicker.Visibility = page == "Favorites" ? Visibility.Visible : Visibility.Collapsed;
        foreach (var b in favoritesPicker.Children.OfType<Button>())
        {
            bool selected = favoritesPicker.Children.IndexOf(b) == prefs.FavoritesView;
            b.Background = selected ? Palette.Raised : Clear;
            b.Foreground = selected ? Accent : Muted;
            b.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            AutomationProperties.SetItemStatus(b,selected ? "Selected" : "");
        }
    }

    void SaveCollections()
    {
        try { library!.SaveCollections(collections); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Smoke.Trace(ex.Message); }
    }

    async Task ReadCollections(bool portraits,bool syncSongs)
    {
        var account = server!;
        var db = library!;
        int version = ++collectionVersion;
        bool Current() => !closed && version == collectionVersion && account == server;
        if (portraits)
        {
            try
            {
                var images = await CollectionIndex.ReadPortraits(account);
                if (!Current()) return;
                collections = collections with { Portraits = images };
                if (ArtistGrid && !inDetail) Filter();
            }
            catch (Exception ex) { Smoke.Trace("Artist portraits · "+ex.Message); }
        }
        try
        {
            var favorites = await CollectionIndex.Starred(account);
            if (!Current()) return;
            collections = collections with { Albums = favorites.Albums,Artists = favorites.Artists };
            if (syncSongs)
            {
                var changed = new List<Song>();
                for (int i=0;i<songs.Count;i++)
                {
                    bool favorite = favorites.Songs.Contains(songs[i].Id);
                    if (songs[i].Favorite == favorite) continue;
                    changed.Add(songs[i] = songs[i] with { Favorite = favorite });
                }
                for (int i=0;i<queue.Count;i++) queue[i] = queue[i] with { Favorite = favorites.Songs.Contains(queue[i].Id) };
                if (changed.Count > 0) db.Save(changed);
            }
        }
        catch (Exception ex) { Smoke.Trace("Collection favorites · "+ex.Message); }
        if (Current()) SaveCollections();
    }

    Dictionary<string,List<Song>> FavoriteGroups()
    {
        if (prefs.FavoritesView == 0) return new() { ["Favorites"] = songs.Where(s => s.Favorite).ToList() };
        bool albums = prefs.FavoritesView == 1;
        return songs.Where(s => albums ? collections.Albums.Contains(s.AlbumId) : collections.Artists.Contains(s.ArtistId))
            .GroupBy(s => albums ? AlbumId(s) : s.Artist).OrderBy(g => g.Key)
            .ToDictionary(g => g.Key,g => g.OrderBy(s => s.Album).ThenBy(s => s.Disc).ThenBy(s => s.Track).ToList());
    }

    string Portrait(Song song) => collections.Portraits.GetValueOrDefault(song.ArtistId) ??
        collections.Portraits.GetValueOrDefault("name:"+song.Artist) ?? song.Cover;

    bool CollectionFavorite(Song song,bool album) => album ? collections.Albums.Contains(song.AlbumId) :
        collections.Artists.Contains(song.ArtistId);

    async Task StarCollection(Song song,bool album)
    {
        var id = album ? song.AlbumId : song.ArtistId;
        if (server?.PublicDemo != false || id.Length == 0) return;
        bool starred = CollectionFavorite(song,album);
        collectionVersion++;
        await server.Call(starred ? "unstar" : "star",(album ? "albumId" : "artistId",id));
        var entries = album ? collections.Albums : collections.Artists;
        if (starred) entries.Remove(id);
        else entries.Add(id);
        SaveCollections();
        if (album && transfers?.Rules.Favorites.IsOn == true) DownloadRules(250);
        if (page == "Favorites") { sections = FavoriteGroups(); Filter(); }
        status.Text = starred ? "Removed from Favorites" : "Added to Favorites";
    }

    void FavoriteMenu(MenuFlyout menu,Song song,bool album)
    {
        if (server?.PublicDemo != false || (album ? song.AlbumId : song.ArtistId).Length == 0) return;
        bool selected = CollectionFavorite(song,album);
        AddMenu(menu,selected ? "Remove from Favorites" : "Add to Favorites",selected ? "\uEB52" : "\uEB51",
            () => Run(() => StarCollection(song,album)));
    }

    Button FavoriteButton(Song song,bool album)
    {
        var icon = Glyph("\uEB51",18);
        var button = IconButton(icon,"Favorite",() => {});
        void Sync()
        {
            bool selected = CollectionFavorite(song,album);
            icon.Foreground = selected ? Accent : Muted;
            icon.Glyph = selected ? "\uEB52" : "\uEB51";
            Hint(button,selected ? "Remove from Favorites" : "Add to Favorites");
        }
        button.Click += (_,_) => Run(async () => { await StarCollection(song,album); Sync(); });
        Sync();
        return button;
    }
}
