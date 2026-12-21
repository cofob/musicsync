using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MusicSync;

sealed partial class MainWindow
{
    const string MixPage = "Made for You";
    string mixSalt = "";
    Swift.Mix[] mixInfo = [];
    string playSource = "other", autoReason = "", stationReason = "";
    readonly HashSet<string> suggested = [];

    void ResetSuggestions()
    {
        mixSalt = autoReason = stationReason = "";
        playSource = "other";
        mixInfo = [];
        suggested.Clear();
    }

    async Task<Swift.Response> MakeMixes(Library db,Song[] tracks,Library.Listen[]? history = null)
    {
        var salt = mixSalt;
        var response = await Task.Run(() => Swift.Run("mixes",tracks,history:history ?? ListeningHistory(db),
            suggestions:db.Suggestions(salt)));
        if (library == db && response.Groups != null)
            foreach (var group in response.Groups.Values) suggested.UnionWith(group);
        return response;
    }

    async Task<Swift.Response> Station(Library db,Song[] tracks,string[] ids,bool more = false)
    {
        var related = new Dictionary<string,string[]>();
        var seed = more ? ids.LastOrDefault() : ids.FirstOrDefault();
        if (seed != null && !privateSession && server is { } account)
            related[seed] = await account.SimilarSongs(seed);
        return await Task.Run(() => Swift.Run(more ? "continue" : "radio",tracks,
            !more && ids.Length == 1 ? ids[0] : null,history:ListeningHistory(db),playlistKeys:ids,
            suggestions:db.Suggestions(similar:related)));
    }

    async Task CreateStation(Song[] items)
    {
        RequireServerItems(items);
        var db = library!;
        var tracks = songs.ToArray();
        var result = await Station(db,tracks,items.Select(s => s.Id).ToArray());
        if (library != db) return;
        var map = tracks.ToDictionary(s => s.Id);
        var ids = result.Groups!["Radio"];
        if (ids.Length == 0) { status.Text = "No similar songs were found in this library."; return; }
        suggested.UnionWith(ids);
        SetQueue(ids.Where(map.ContainsKey).Select(id => map[id]),0,shuffle:false,source:"radio");
        stationReason = result.Note ?? "";
        await Browse("Up Next");
        if (stationReason != "") status.Text += "   ·   "+stationReason;
    }

    async Task RefreshMixes()
    {
        mixSalt = Guid.NewGuid().ToString("N");
        if (page == "Home")
        {
            restoreOffset = home.VerticalOffset;
            ShowHome();
        }
        else await Browse(MixPage);
    }

    string? FeedbackText(Song? song)
    {
        if (song == null || song is DeviceSong || song.EpisodeId != "" || song == broadcast || library == null) return null;
        return library.Rejected(song.Id) ? "Undo Not for Me" : suggested.Contains(song.Id) ? "Not for Me" : null;
    }

    void FeedbackMenu(MenuFlyout menu)
    {
        var item = new MenuFlyoutItem { Visibility = Visibility.Collapsed };
        menu.Items.Add(item);
        Song? target = null;
        menu.Opening += (_,_) =>
        {
            target = list.SelectedItems.Count == 1 ? list.SelectedItem as Song : null;
            var text = FeedbackText(target);
            item.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
            item.Text = text ?? "";
        };
        item.Click += (_,_) => { if (target != null) Run(() => ToggleFeedback(target)); };
    }

    async Task ToggleFeedback(Song song)
    {
        if (library is not { } db || FeedbackText(song) == null) return;
        bool reject = !db.Rejected(song.Id);
        db.SetRejected(song.Id,reject);
        if (transfers?.Rules.Mixes.IsOn == true) DownloadRules();
        if (page == MixPage)
        {
            var id = inDetail ? mixInfo.FirstOrDefault(x => x.Key == groups.SelectedItem as string)?.Id : null;
            await Browse(MixPage);
            if (db != library) return;
            if (id != null && mixInfo.FirstOrDefault(x => x.Id == id) is { } mix) OpenMix(mix.Key,false);
        }
        else if (page == "Home")
        {
            restoreOffset = home.VerticalOffset;
            ShowHome();
        }
        status.Text = reject ? "Removed from recommendations · "+song.Title : "Restored to recommendations · "+song.Title;
    }
}
