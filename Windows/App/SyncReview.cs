using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MusicSync;

sealed partial class MainWindow
{
    Task SyncDialog() => SyncDialog(null);

    async Task SyncDialog(string? chosenDrive,Song[]? dropped = null,string? playlist = null)
    {
        if (server == null || library == null) throw new InvalidOperationException("Connect to a library before syncing.");
        var selected = dropped ?? view.ToArray();
        RequireServerItems(selected);
        var all = await Task.Run(MusicDisk.Scan);
        var devices = all.Where(d => chosenDrive == null || d.Root == chosenDrive).ToArray();
        if (devices.Length == 0) throw new IOException("Connect an iPod in disk mode or a Rockbox device.");
        var review = new SyncReview(this,devices,selected,playlist ?? (dropped == null ? CurrentPlaylist?.Name : null));
        await review.Open();
    }

    sealed class SyncReview
    {
        readonly MainWindow host;
        readonly Library db;
        readonly Server account;
        readonly Song[] catalog,selection;
        readonly string? listName;
        readonly SyncPolicy policy;
        readonly ContentDialog dialog;
        readonly ComboBox drive = new() { Header = "Device",HorizontalAlignment = HorizontalAlignment.Stretch };
        readonly TextBox guid = new() { Header = "FireWire GUID",MaxLength = 16,PlaceholderText = "16 hexadecimal digits" };
        readonly ComboBox format = new() { Header = "Format",HorizontalAlignment = HorizontalAlignment.Stretch };
        readonly CheckBox favorites = new() { Content = "Include favorite songs and a Favorites playlist" };
        readonly CheckBox fill = new() { Content = "Fill free space with most played albums" };
        readonly CheckBox plays = new() { Content = "Send iPod plays to the server" };
        readonly TextBlock add = Label(""), remaining = Label(""), details = Label("",13,true);
        readonly ProgressBar bar = new() { Maximum = 1 };
        readonly StackPanel summary;
        MusicDisk Current => (MusicDisk)drive.SelectedItem;
        string Format => format.SelectedIndex switch { 0 => "m4a",1 => "flac", _ => "opus" };
        bool stock => Format == "m4a";
        DeviceSelection Choice => new(favorites.IsChecked == true,fill.IsChecked == true);
        DevicePlan? plan;
        bool changing,disposed;
        int revision;
        string? identity;
        (string Key,string[] Titles)? existing;

        public SyncReview(MainWindow window,MusicDisk[] disks,Song[] songs,string? playlist)
        {
            host = window;
            db = host.library!;
            account = host.server!;
            catalog = host.songs.ToArray();
            selection = songs;
            listName = playlist;
            policy = host.prefs.DevicePolicy;
            var options = new StackPanel { Children = { favorites,fill,plays } };
            details.TextWrapping = TextWrapping.Wrap;
            summary = new StackPanel { Spacing = 6,Padding = new(12),CornerRadius = new(9),
                Background = Palette.Card,Children = { add,bar,remaining,details } };
            var warning = Label("Back up the device and close iTunes first. Sync is experimental and only adds music.",13,true);
            warning.TextWrapping = TextWrapping.Wrap;
            format.ItemsSource = new[] { $"Stock AAC · {policy.Aac} kbps","Rockbox FLAC",$"Rockbox Opus · {policy.Opus} kbps" };
            drive.ItemsSource = disks;
            drive.SelectedIndex = 0;
            plays.IsChecked = host.prefs.SyncPlays && !account.PublicDemo;
            var panel = new StackPanel { Width = 420,Spacing = 11,
                Children = { drive,format,guid,options,summary,warning } };
            dialog = host.Dialog("Review sync",panel,"Sync");
            dialog.IsPrimaryButtonEnabled = false;
            drive.SelectionChanged += (_,_) => SelectDevice();
            format.SelectionChanged += (_,_) => Preview();
            guid.TextChanged += (_,_) => CanSync();
            foreach (var toggle in new[] { favorites,fill,plays }) toggle.Click += (_,_) => Preview();
            SelectDevice();
        }

        void SelectDevice()
        {
            if (drive.SelectedIndex < 0) return;
            changing = true;
            var disk = Current;
            guid.Text = disk.Guid ?? "";
            int choice = host.prefs.SyncFormat-1;
            format.SelectedIndex = choice switch { 0 when disk.Stock => 0,1 or 2 when disk.Rockbox => choice, _ => disk.Stock ? 0 : 1 };
            identity = !string.IsNullOrEmpty(disk.Guid) ? Path.Combine(db.Folder,Server.Hash(disk.Guid.ToUpperInvariant())+".sync.json") : null;
            var previous = new DeviceSelection();
            if (identity != null && File.Exists(identity))
            {
                try { previous = System.Text.Json.JsonSerializer.Deserialize<DeviceSelection>(File.ReadAllText(identity)) ?? previous; }
                catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException or UnauthorizedAccessException) { }
            }
            favorites.IsChecked = previous.Favorites;
            fill.IsChecked = previous.FillMostPlayed;
            changing = false;
            Preview();
        }

        void CanSync()
        {
            var validGuid = guid.Text.Length == 16 && guid.Text.All(char.IsAsciiHexDigit);
            dialog.IsPrimaryButtonEnabled = plan is { Fits:true } ready && (!stock || validGuid) &&
                (ready.Add.Length > 0 || !string.IsNullOrWhiteSpace(listName) || ready.Favorites.Length > 0 ||
                    stock && plays.IsEnabled && plays.IsChecked == true);
        }

        async void Preview()
        {
            if (changing || disposed) return;
            int request = ++revision;
            var disk = Current;
            var ext = Format;
            var choice = Choice;
            plan = null;
            bar.IsIndeterminate = true;
            add.Text = "Checking the device…";
            remaining.Text = details.Text = "";
            dialog.IsPrimaryButtonEnabled = false;
            plays.IsEnabled = stock && !account.PublicDemo;
            guid.Visibility = stock ? Visibility.Visible : Visibility.Collapsed;
            try
            {
                if (stock && (!disk.Stock || disk.Format != "FAT32"))
                    throw new IOException("Stock sync needs a FAT32 volume with an iTunesDB.");
                if (!stock && !disk.Rockbox) throw new IOException("Rockbox isn’t installed on this device.");
                string key = disk.Root+"|"+ext;
                var titles = existing is { } cached && cached.Key == key ? cached.Titles :
                    await Task.Run(() => Device.Existing(disk.Root,ext,catalog.Concat(selection)));
                if (disposed || request != revision) return;
                existing = (key,titles);
                var result = await Task.Run(() => DevicePlan.Create(selection,catalog,titles,ext,policy,choice,disk.Free));
                if (disposed || request != revision) return;
                plan = result;
                add.Text = $"{result.Add.Length:N0} to add  ·  About {TrackColumns.Size(result.Bytes)}";
                remaining.Text = result.Fits ? $"About {TrackColumns.Size(Math.Max(0,result.Remaining))} free after sync" :
                    $"Needs {TrackColumns.Size(result.Reserve-result.Remaining)} more space";
                var text = new List<string>();
                if (result.AlreadyThere != 0) text.Add($"{result.AlreadyThere:N0} already on device");
                if (result.Filled > 0) text.Add($"{result.Filled:N0} from Most Played");
                if (result.Reserve > 0) text.Add($"{TrackColumns.Size(result.Reserve)} reserved");
                if (listName != null) text.Add("Playlist · "+listName);
                if (result.Chosen.Length == 0) text.Add("Select songs in your library or choose favorites or most played albums above.");
                else if (result.Add.Length == 0) text.Add("Your music is up to date.");
                details.Text = string.Join("  ·  ",text);
                bar.Value = Math.Clamp(1-result.Remaining/(double)Math.Max(1,disk.Total),0,1);
                CanSync();
            }
            catch (Exception ex)
            {
                if (disposed || request != revision) return;
                add.Text = "Sync unavailable";
                details.Text = ex.Message;
                bar.Value = 0;
            }
            finally { if (request == revision) bar.IsIndeterminate = false; }
        }

        public async Task CheckPreview(int expected)
        {
            if (!Smoke.Enabled) throw new InvalidOperationException();
            ((StackPanel)dialog.Content).Background = Palette.Group;
            var shown = dialog.ShowAsync();
            try
            {
                for (int i=0;i<80 && bar.IsIndeterminate;i++) await Task.Delay(50);
                await Task.Delay(230);
                if (plan?.Add.Length != expected || !dialog.IsPrimaryButtonEnabled)
                    throw new Exception("iPod sync preview · "+add.Text+" "+details.Text);
                await CaptureForTest((FrameworkElement)dialog.Content,"Device-SyncReview");
            }
            finally { disposed = true; dialog.Hide(); await shown; }
        }

        public async Task Open()
        {
            var result = await dialog.ShowAsync();
            disposed = true;
            if (result != ContentDialogResult.Primary || plan == null || db != host.library) return;
            if (identity != null) UserPreferences.Write(identity,Choice);
            var lists = new Dictionary<string,string[]>();
            if (listName != null) lists[listName] = selection.Select(s => s.Key).ToArray();
            if (plan.Favorites.Length > 0) lists.TryAdd("Favorites",plan.Favorites.Select(s => s.Key).ToArray());
            await host.TransferDevice(Current,plan,guid.Text,Format,lists,policy,plays.IsEnabled && plays.IsChecked == true);
        }
    }
}
