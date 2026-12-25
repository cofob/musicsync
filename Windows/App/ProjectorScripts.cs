using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Forms = System.Windows.Forms;

namespace MusicSync;

sealed partial class MainWindow
{
    readonly ProjectorPreferences projection = ProjectorPreferences.Read(Root);

    void SaveProjection()
    {
        try { projection.Save(Root); }
        catch (Exception e) { status.Text = e.Message; }
    }

    async void PlaybackHook(ProjectorLink link,bool playing)
    {
        var song = position >= 0 && position < queue.Count && (mixer != null || player.Source != null)
            ? queue[position].Id : null;
        var action = link.Hooks.Transition(playing,song,loading != null && mixer == null);
        if (action == null || !projection.Paths.TryGetValue(action,out var path)) return;
        // Once for each projector, so that a script can wake the right one. A new projector has no name before pairing.
        var (host,name,id) = (link.Saved?.Host ?? link.Address,link.Saved?.Name ?? "",link.Saved?.Id ?? "");
        var all = projectors.Select(l => l.Saved?.Host ?? l.Address).ToArray();
        var result = await Task.Run(() => link.Hooks.Run(path,action,host,name,projection.Timeout,id,all));
        status.Text = (all.Length > 1 ? ProjectorTitle(link)+" · " : "")+$"{action} · {result}";
    }
}
