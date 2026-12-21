using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Forms = System.Windows.Forms;

namespace MusicSync;

sealed partial class MainWindow
{
    readonly ProjectorPreferences projection = ProjectorPreferences.Read(Root);
    ProjectorHooks hooks = new();

    void SaveProjection()
    {
        try { projection.Save(Root); }
        catch (Exception e) { status.Text = e.Message; }
    }

    async void PlaybackHook(bool playing)
    {
        var song = position >= 0 && position < queue.Count && (mixer != null || player.Source != null)
            ? queue[position].Id : null;
        var action = hooks.Transition(playing,song,loading != null && mixer == null);
        if (action == null || !projection.Paths.TryGetValue(action,out var path)) return;
        var host = projection.Host;
        var name = projection.Name;
        var runner = hooks;
        var result = await Task.Run(() => runner.Run(path,action,host,name,projection.Timeout));
        status.Text = $"{action} · {result}";
    }
}
