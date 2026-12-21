using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace MusicSync;

sealed partial class MainWindow
{
    // Keep the song IDs inside the process. A drop from another app cannot
    // cause a server write or submit a file path for playback.
    sealed record DragPayload(Library Account,Song[] Tracks,string? Playlist,int[] Rows);
    DragPayload? dragging;

    void EnableDrag(Button upNext)
    {
        void Source(ListViewBase source)
        {
            source.CanDragItems = true;
            source.DragItemsStarting += (_,args) =>
            {
                var tracks = args.Items.SelectMany(item => item switch {
                    Tile tile => sections.GetValueOrDefault(tile.Key) ?? new List<Song>(),
                    Song song => new List<Song> { song },
                    _ => new List<Song>()
                }).ToArray();
                if (tracks.Length == 0 || library == null) { args.Cancel = true; return; }
                var item = source == list && !savedTracks && search.Text.Trim() == "" && CurrentPlaylist is { } playlist &&
                    playlist.CanEdit(server!) ? playlist : null;
                var rows = item == null ? [] : SelectedRows();
                if (item != null && !rows.Select(i => view[i]).SequenceEqual(tracks)) rows = [];
                dragging = new DragPayload(library,tracks,item?.Id,rows);
                args.Data.RequestedOperation = rows.Length > 0 ? DataPackageOperation.Copy | DataPackageOperation.Move : DataPackageOperation.Copy;
                args.Data.SetText(tracks.Length == 1 ? tracks[0].Title : $"{tracks.Length} songs");
            };
            source.DragItemsCompleted += (_,_) => dragging = null;
        }
        Source(list);
        Source(tiles);
        list.AllowDrop = true;
        int? Insertion(DragEventArgs args)
        {
            if (dragging is not { Playlist: not null, Rows.Length: > 0 } drag || drag.Account != library ||
                CurrentPlaylist?.Id != drag.Playlist || search.Text.Trim() != "" || busy) return null;
            var node = args.OriginalSource as DependencyObject;
            while (node != null && node is not ListViewItem && node != list) node = VisualTreeHelper.GetParent(node);
            if (node is not ListViewItem row) return null;
            int index = list.IndexFromContainer(row);
            return index < 0 ? null : index + (args.GetPosition(row).Y > row.ActualHeight*.5 ? 1 : 0);
        }
        list.DragOver += (_,args) =>
        {
            if (Insertion(args) is not int target) return;
            args.AcceptedOperation = DataPackageOperation.Move;
            args.DragUIOverride.Caption = target >= view.Count ? "Move to end" : "Move before "+view[target].Title;
            args.Handled = true;
        };
        list.Drop += (_,args) =>
        {
            if (Insertion(args) is not int target) return;
            var rows = dragging!.Rows;
            dragging = null;
            args.AcceptedOperation = DataPackageOperation.Move;
            args.Handled = true;
            Run(() => MovePlaylistSelection(0,target,rows));
        };
        Target(upNext,"Add to queue",tracks => QueueGroup(tracks,false));
        Target(links["Downloads"],"Download",DownloadSongs);
        Target(links["iPod"],"Review iPod sync",tracks => Run(() => SyncDialog(null,tracks)));
        Target(links["Playlists"],"Add to playlist",tracks => Run(() => AddToPlaylist(tracks)));
    }

    void Target(Button button,string title,Action<Song[]> action)
    {
        button.AllowDrop = true;
        button.DragOver += (_,args) =>
        {
            if (dragging?.Account != library || dragging == null || server?.PublicDemo == true && button == links["Playlists"]) return;
            args.AcceptedOperation = DataPackageOperation.Copy;
            args.DragUIOverride.Caption = title;
            args.Handled = true;
        };
        button.Drop += (_,args) =>
        {
            if (dragging == null || dragging.Account != library) return;
            args.Handled = true;
            var tracks = dragging.Tracks;
            dragging = null;
            action(tracks);
        };
    }
}
