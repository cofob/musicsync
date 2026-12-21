using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace MusicSync;

sealed partial class MainWindow
{
    Task Export() => SaveFiles(SelectedSongs(),false);

    async Task SaveFiles(Song[] tracks,bool share)
    {
        if (tracks.Length == 0) throw new InvalidOperationException("Choose songs to export.");
        var db = library!;
        var account = server!;
        var format = new ComboBox { Header = "Format",ItemsSource = new[] { "Original","MP3","AAC in M4A","FLAC","Opus" },
            SelectedIndex = 0,HorizontalAlignment = HorizontalAlignment.Stretch };
        var note = Label(share ? "Choose an app in Windows to share these files." :
            "Existing files are kept. Copies with the same name get a number.",13,true);
        note.TextWrapping = TextWrapping.Wrap;
        var title = tracks.Length == 1 ? tracks[0].Title : SongCount(tracks.Length);
        var chooser = new StackPanel { Width = 352,Spacing = 12,Children = { Label(title,16),format,note } };
        var dialog = Dialog(share ? "Share music files" : "Save to folder",chooser,share ? "Prepare files" : "Choose folder");
        dialog.CloseButtonText = "Cancel";
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || db != library) return;
        var encoding = (ExportFormat)format.SelectedIndex;
        string folder;
        if (share)
            folder = Directory.CreateDirectory(Path.Combine(Root,"Share files",Guid.NewGuid().ToString("N"))).FullName;
        else
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary };
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));
            var selected = await picker.PickSingleFolderAsync();
            if (selected == null) return;
            if (selected.Path.Length == 0) throw new IOException("Choose a local or network folder.");
            folder = selected.Path;
        }
        var exported = await ExportTracks(tracks,db,account,folder,encoding);
        if (exported.Length == 0 || closed) return;
        if (share)
        {
            var package = await WindowsShare.Files(title,exported);
            if (!closed) ShareSheet.Show(package);
        }
        else status.Text = "Saved "+SongCount(exported.Length)+" to "+folder;
    }

    async Task<string[]> ExportTracks(Song[] tracks,Library db,Server account,string folder,ExportFormat format)
    {
        using var stop = new CancellationTokenSource();
        var progress = new ProgressBar { Maximum = tracks.Length,Value = 0 };
        var item = Label("Starting…",15);
        var detail = Label("",13,true);
        var body = new StackPanel { Width = 360,Spacing = 10,Children = { item,progress,detail } };
        var dialog = Dialog("Preparing "+SongCount(tracks.Length),body,"");
        dialog.CloseButtonText = "Stop";
        var done = false;
        void Halt()
        {
            item.Text = "Stopping…";
            stop.Cancel();
        }
        void Closing(AppWindow _,AppWindowClosingEventArgs args)
        {
            if (!done) { args.Cancel = true; Halt(); }
        }
        dialog.Closing += (_,args) => { if (!done) { args.Cancel = true; Halt(); } };
        AppWindow.Closing += Closing;
        var visible = dialog.ShowAsync();
        var updates = new Progress<(int Count,string Title)>(current =>
        {
            if (done || stop.IsCancellationRequested) return;
            item.Text = current.Title;
            detail.Text = $"{current.Count+1:N0} of {tracks.Length:N0}   ·   {format}";
            progress.Value = current.Count;
        });
        try
        {
            return await Task.Run(() => SongFiles.Save(tracks,db,account,folder,format,updates,stop.Token));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { status.Text = "Export stopped"; return []; }
        finally
        {
            done = true;
            AppWindow.Closing -= Closing;
            dialog.Hide();
            await visible;
        }
    }

    // A receiving app can read lazily from a share package. Keep the staging
    // files beyond handoff and retire old MusicSync batches on a later launch.
    static void ClearOldShares()
    {
        try
        {
            var root = new DirectoryInfo(Path.Combine(Root,"Share files"));
            if (!root.Exists || root.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
            foreach (var dir in root.EnumerateDirectories())
            {
                if (!Guid.TryParseExact(dir.Name,"N",out _) || dir.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                    dir.LastWriteTimeUtc > DateTime.UtcNow.AddDays(-1)) continue;
                foreach (var file in dir.EnumerateFiles())
                    if (!file.Attributes.HasFlag(FileAttributes.ReparsePoint)) file.Delete();
                if (!dir.EnumerateFileSystemInfos().Any()) dir.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
