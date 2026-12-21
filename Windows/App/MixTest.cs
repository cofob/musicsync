using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MusicSync;

sealed partial class MainWindow
{
    async Task CheckMixUI()
    {
        if (!Smoke.Enabled || demo == null || library == null) throw new InvalidOperationException();
        await Browse(MixPage);
        var original = mixSalt;
        await LibraryScreenshot("Mixes");
        if (mixInfo.Length == 0 || tiles.Items.Count != mixInfo.Length || newPlaylist.Visibility != Visibility.Visible)
            throw new Exception("Mix groups unavailable");
        await ClickForTest(libraryShell,"New mixes");
        for (int i=0;i<60 && newPlaylist.IsEnabled == false;i++) await Task.Delay(50);
        if (original == mixSalt) throw new Exception("Mixes did not refresh");
        var chosen = mixInfo.First(item => item.Kind == "because");
        await OpenCategory(chosen.Key);
        await LibraryScreenshot("MixDetail");
        if (view.Count < 8 || list.Header == null || list.Visibility != Visibility.Visible ||
            !TestControls<TextBlock>(list).Any(text => text.Text == MixTitle(chosen)))
            throw new Exception("Mix detail header or songs missing");
        var target = view[0];
        var favorites = songs.Where(s => s.Favorite).ToArray();
        if (FeedbackText(target) != "Not for Me") throw new Exception("Missing feedback action");
        await ToggleFeedback(target);
        var restored = new Library(Root,server!);
        if (!library.Rejected(target.Id) || !restored.Rejected(target.Id) ||
            sections.Values.Any(group => group.Any(track => track.Id == target.Id)) ||
            FeedbackText(target) != "Undo Not for Me")
            throw new Exception("Not for Me did not persist or filter the mix");
        var seed = songs.First(s => s.Id != target.Id);
        if ((await server!.SimilarSongs(seed.Id)).Length == 0) throw new Exception("Server suggestions missing");
        foreach (bool more in new[] { false,true })
        {
            var response = await Station(library,songs.ToArray(),[seed.Id],more);
            var ids = response.Groups![more ? "AutoPlay" : "Radio"];
            if (ids.Length == 0 || ids.Contains(target.Id) || response.Note == null)
                throw new Exception("Rejected song in radio or AutoPlay");
        }
        await ToggleFeedback(target);
        if (library.Rejected(target.Id) || !sections.Values.Any(g => g.Any(t => t.Id == target.Id)) ||
            !favorites.SequenceEqual(songs.Where(s => s.Favorite))) throw new Exception("Feedback undo");
        await Browse("Home");
        for (int i=0; i<80 && home.Content is StackPanel { Children.Count: < 2 }; i++) await Task.Delay(50);
        await Task.Delay(200);
        home.ChangeView(null,Math.Min(420,home.ScrollableHeight),null,true);
        await LibraryScreenshot("Stations");
        Smoke.Log("Swift recommendations, mix detail, local feedback, undo, radio and AutoPlay");
    }
}
