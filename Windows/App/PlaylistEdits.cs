using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MusicSync;

sealed partial class MainWindow
{
    void AddPlaylistMenu(MenuFlyout menu,ServerPlaylist item)
    {
        AppLinkItems(menu,"playlist",item.Id,item.Name);
        if (!item.CanEdit(server!)) return;
        menu.Items.Add(new MenuFlyoutSeparator());
        AddMenu(menu,"Edit playlist…","\uE70F",() => Run(() => RenamePlaylist(item)));
        AddMenu(menu,"Delete playlist…","\uE74D",() => Run(() => DeletePlaylist(item)));
    }

    async Task PlaylistChanged(string? id,string message)
    {
        if (page == "Playlists")
        {
            await Browse("Playlists");
            if (id != null && playlists.FirstOrDefault(p => p.Id == id) is { } updated)
                await OpenPlaylist(updated,false);
        }
        else await ReadPlaylists();
        status.Text = message;
    }

    async Task RenamePlaylist(ServerPlaylist item)
    {
        if (!item.CanEdit(server!)) return;
        var name = new TextBox { Header = "Name", Text = item.Name, Width = 340 };
        var description = new TextBox { Header = "Description", Text = item.Comment, AcceptsReturn = true, Height = 96, TextWrapping = TextWrapping.Wrap };
        var shared = new CheckBox { Content = "Visible to other users on this server", IsChecked = item.Public };
        var dialog = Dialog("Edit playlist",new StackPanel { Spacing = 12, Children = { name,description,shared } },"Save");
        name.TextChanged += (_,_) => dialog.IsPrimaryButtonEnabled = name.Text.Trim() != "";
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var changes = new List<(string,string)> { ("playlistId",item.Id) };
        if (name.Text.Trim() != item.Name) changes.Add(("name",name.Text.Trim()));
        if (description.Text != item.Comment) changes.Add(("comment",description.Text));
        if (shared.IsChecked != item.Public) changes.Add(("public",shared.IsChecked == true ? "true" : "false"));
        if (changes.Count == 1) return;
        await server!.Call("updatePlaylist",changes.ToArray());
        await PlaylistChanged(CurrentPlaylist?.Id,"Playlist updated");
    }

    async Task DeletePlaylist(ServerPlaylist item)
    {
        if (!item.CanEdit(server!)) return;
        var text = new TextBlock { Text = $"Delete “{item.Name}” from {server!.HostName}? The songs will stay in your library.",
            TextWrapping = TextWrapping.Wrap };
        if (await Dialog("Delete playlist?",text,"Delete").ShowAsync() != ContentDialogResult.Primary) return;
        await server.Call("deletePlaylist",("id",item.Id));
        await PlaylistChanged(CurrentPlaylist?.Id == item.Id ? null : CurrentPlaylist?.Id,"Playlist deleted");
    }

    async Task CreatePlaylist(string name,Song[] tracks)
    {
        if (server?.PublicDemo != false || name.Trim() == "") return;
        var result = await server.Call("createPlaylist",[("name",name.Trim()),..tracks.Select(s => ("songId",s.Id))]);
        var created = result["playlist"]?.Str("id");
        await PlaylistChanged(created,"Created "+name.Trim());
    }

    async Task NewPlaylist(Song[] tracks,string suggestedName = "")
    {
        RequireServerItems(tracks);
        if (server?.PublicDemo != false) return;
        var name = new TextBox { Header = "Playlist name", Width = 328 };
        var dialog = Dialog(tracks.Length > 0 ? "Save "+SongCount(tracks.Length) : "New playlist",name,"Create");
        name.Text = suggestedName;
        dialog.IsPrimaryButtonEnabled = name.Text.Trim().Length != 0;
        name.TextChanged += (_,_) => dialog.IsPrimaryButtonEnabled = name.Text.Trim().Length != 0;
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await CreatePlaylist(name.Text,tracks);
    }

    async Task AddToPlaylist(Song[] tracks)
    {
        RequireServerItems(tracks);
        if (server?.PublicDemo != false || tracks.Length == 0) return;
        await ReadPlaylists();
        var editable = playlists.Where(p => p.CanEdit(server)).ToArray();
        if (editable.Length == 0) { await NewPlaylist(tracks); return; }
        var picker = new ComboBox { Header = "Playlist", ItemsSource = new[] { "New playlist…" }
            .Concat(editable.Select(p => $"{p.Name}  ·  {SongCount(p.Count)}")).ToArray(), Width = 340 };
        var name = new TextBox { Header = "Playlist name", Visibility = Visibility.Collapsed };
        var dialog = Dialog("Add "+SongCount(tracks.Length),new StackPanel { Spacing = 12, Children = { picker,name } },"Add");
        void Validate()
        {
            name.Visibility = picker.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            dialog.IsPrimaryButtonEnabled = picker.SelectedIndex > 0 || picker.SelectedIndex == 0 && name.Text.Trim() != "";
        }
        picker.SelectionChanged += (_,_) => Validate();
        name.TextChanged += (_,_) => Validate();
        Validate();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        if (picker.SelectedIndex == 0) await CreatePlaylist(name.Text,tracks);
        else await AppendPlaylist(editable[picker.SelectedIndex-1],tracks);
    }

    async Task AppendPlaylist(ServerPlaylist item,Song[] tracks)
    {
        if (!item.CanEdit(server!) || tracks.Length == 0) return;
        var existing = (await item.Tracks(server!)).Select(s => s.Id).ToHashSet();
        var fresh = tracks.Where(t => existing.Add(t.Id)).ToArray();
        int duplicates = tracks.Length-fresh.Length;
        if (duplicates > 0)
        {
            var text = new TextBlock { Text = $"Adding these tracks to “{item.Name}” would create {duplicates:N0} duplicate entries.",
                TextWrapping = TextWrapping.Wrap };
            var dialog = Dialog("Repeated songs",text,"Add anyway");
            if (fresh.Length > 0) dialog.SecondaryButtonText = "Skip duplicates";
            var choice = await dialog.ShowAsync();
            if (choice == ContentDialogResult.None) return;
            if (choice == ContentDialogResult.Secondary) tracks = fresh;
        }
        await server!.Call("updatePlaylist",[("playlistId",item.Id),..tracks.Select(s => ("songIdToAdd",s.Id))]);
        await PlaylistChanged(CurrentPlaylist?.Id,$"Added {SongCount(tracks.Length)} to {item.Name}");
    }

    MenuFlyout PlaylistRowMenu(ServerPlaylist item)
    {
        var menu = new MenuFlyout();
        AddMenu(menu,"Song info","\uE946",() => Run(() => ShowInfo(Selection())));
        AddMenu(menu,"Play next","\uE893",() => Enqueue(true));
        AddMenu(menu,"Play last","\uE90B",() => Enqueue(false));
        AddMenu(menu,"Download selection","\uE896",() => Run(() => { DownloadSongs(SelectedSongs()); return Task.CompletedTask; }));
        if (server?.PublicDemo == false) AddMenu(menu,"Add to playlist…","\uE710",() => Run(() => AddToPlaylist(SelectedSongs())));
        FeedbackMenu(menu);
        if (!item.CanEdit(server!) || savedTracks) return menu;
        menu.Items.Add(new MenuFlyoutSeparator());
        AddMenu(menu,"Move up","\uE74A",() => Run(() => MovePlaylistSelection(-1)));
        AddMenu(menu,"Move down","\uE74B",() => Run(() => MovePlaylistSelection(1)));
        AddMenu(menu,"Remove from playlist…","\uE74D",() => Run(RemovePlaylistSelection));
        return menu;
    }

    async Task RemovePlaylistSelection()
    {
        if (CurrentPlaylist is not { } item || !item.CanEdit(server!) || savedTracks) return;
        var tracks = sections[item.Id].ToArray();
        string query = search.Text.Trim();
        var filtered = Enumerable.Range(0,tracks.Length).Where(i => Matches(tracks[i],query)).ToArray();
        var selected = SelectedRows().Select(i => filtered[i]).ToArray();
        if (selected.Length == 0) return;
        var text = new TextBlock { Text = $"Remove {SongCount(selected.Length)} from “{item.Name}”? They’ll stay in your library.",
            TextWrapping = TextWrapping.Wrap };
        if (await Dialog("Remove from playlist?",text,"Remove").ShowAsync() != ContentDialogResult.Primary) return;
        await item.ChangeOrder(server!,tracks,Enumerable.Range(0,tracks.Length).Except(selected).ToArray());
        await PlaylistChanged(item.Id,"Removed "+SongCount(selected.Length));
        search.Text = query;
    }

    async Task MovePlaylistSelection(int direction,int? drop = null,int[]? rows = null)
    {
        if (CurrentPlaylist is not { } item || !item.CanEdit(server!) || savedTracks) return;
        if (search.Text.Trim() != "") { status.Text = "Clear the search before reordering songs."; return; }
        var tracks = sections[item.Id].ToArray();
        int[] selected = rows ?? SelectedRows();
        if (selected.Length == 0) return;
        int target = drop ?? (direction < 0 ? selected[0]-1 : selected[^1]+2);
        if (target < 0 || target > tracks.Length) return;
        var order = ServerPlaylist.Move(tracks.Length,selected,target);
        if (order.SequenceEqual(Enumerable.Range(0,tracks.Length))) return;
        await item.ChangeOrder(server!,tracks,order);
        await PlaylistChanged(item.Id,"Playlist order updated");
        if (CurrentPlaylist?.Id != item.Id || view.Count != order.Length) return;
        int first = Array.IndexOf(order,selected[0]);
        list.SelectRange(new Microsoft.UI.Xaml.Data.ItemIndexRange(first,(uint)selected.Length));
        list.ScrollIntoView(view[first]);
    }
}
