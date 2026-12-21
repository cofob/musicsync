using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace MusicSync;

sealed partial class MainWindow
{
    async Task CheckSearch(bool device = false)
    {
        if (!Smoke.Enabled) throw new InvalidOperationException();
        await Browse("Search");
        await Task.Delay(80);
        if (device) await ClickForTest(libraryShell,"Search iPod");
        search.Focus(FocusState.Programmatic);
        search.Text = "Obsolete search";
        await Task.Delay(20);
        search.Text = device ? "Clóck LOW" : "Mira";
        await Task.Delay(40);
        for (int i=0;i<60 && suggestionItems.Count == 0;i++) await Task.Delay(40);
        if (home.Content is not StackPanel { Children.Count: >= 2 } || suggestionItems.Count < 2)
            throw new Exception("Search results failed · "+status.Text);
        if (suggestions.Visibility == Visibility.Collapsed) HandleSearchKey(VirtualKey.Down);
        HandleSearchKey(VirtualKey.Down);
        if (highlighted != 0 || suggestions.Visibility != Visibility.Visible) throw new Exception("Suggestion selection");
        await LibraryScreenshot(device ? "Search-Device" : "Suggestions");
        HandleSearchKey(VirtualKey.Up);
        if (highlighted != -1) throw new Exception("Clearing search selection");
        if (device)
        {
            if (!deviceScope || searchDisk == null || status.Text != "2 songs") throw new Exception("iPod search source · "+status.Text);
            await ClickForTest(libraryShell,"Search Library");
            if (deviceScope || searchDisk != null) throw new Exception("Switch to library");
        }
        else
        {
            HandleSearchKey(VirtualKey.Down);
            HandleSearchKey(VirtualKey.Enter);
            await Task.Delay(360);
            if (search.Text != "mira vale" || suggestions.Visibility == Visibility.Visible ||
                home.Content is not StackPanel { Children.Count: >= 2 })
                throw new Exception("Query completion · "+search.Text+" · "+suggestions.Visibility);
            await LibraryScreenshot("Search");
            HandleSearchKey(VirtualKey.Down);
            HandleSearchKey(VirtualKey.Escape);
            if (suggestions.Visibility == Visibility.Visible) throw new Exception("Dismiss search");
        }
        Smoke.Log((device ? "Device" : "Library")+" search, latest query, completions, keyboard and suggestions");
    }
}
