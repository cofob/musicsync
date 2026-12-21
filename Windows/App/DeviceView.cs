using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace MusicSync;

sealed partial class MainWindow
{
    static List<DriveInfo> MusicDevices()
    {
        var devices = new List<DriveInfo>();
        if (Smoke.Enabled) return devices;
        foreach (var disk in DriveInfo.GetDrives())
        {
            try
            {
                if (disk.DriveType is DriveType.Fixed or DriveType.Removable && disk.IsReady &&
                    (File.Exists(Device.Database(disk.Name)) || Directory.Exists(Path.Combine(disk.Name,".rockbox"))))
                    devices.Add(disk);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return devices;
    }

    sealed record MusicDisk(string Root,string Label,string Format,long Total,long Free,bool Stock,bool Rockbox,string? Guid,bool Removable)
    {
        public override string ToString() => Smoke.Enabled ? Label+"   ·   Test device" : Root+"   "+Label;
        public static MusicDisk[] Scan()
        {
            var result = new List<MusicDisk>();
            foreach (var drive in MusicDevices())
            {
                try
                {
                    var path = drive.Name;
                    result.Add(new(path,drive.VolumeLabel,drive.DriveFormat,drive.TotalSize,drive.AvailableFreeSpace,
                        File.Exists(Device.Database(path)),Directory.Exists(Path.Combine(path,".rockbox")),
                        Device.GuidFromDisk(path),drive.DriveType == DriveType.Removable));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            return result.ToArray();
        }
    }

    // Top-level windows receive volume arrival/removal notifications without polling USB drives.
    sealed class VolumeEvents : Forms.NativeWindow,IDisposable
    {
        readonly Action changed;
        public VolumeEvents(nint window,Action handler)
        {
            changed = handler;
            AssignHandle(window);
        }

        protected override void WndProc(ref Forms.Message message)
        {
            if (message.Msg == 0x219 && (message.WParam == 0x8000 || message.WParam == 0x8004))
                changed();
            base.WndProc(ref message);
        }

        public void Dispose() => ReleaseHandle();
    }

    DevicePane? devicePane;
    MusicDisk? testDisk;
    string? selectedDrive;

    async Task DeviceOverview()
    {
        if (page != "iPod" && server != null) Remember();
        await Browse("iPod");
    }

    async Task ShowDevice()
    {
        var rows = list.SelectedItems.Count > 0 ? SelectedSongs() : view.ToArray();
        var pane = new DevicePane(this,rows.Where(s => s is not DeviceSong).ToArray());
        ShowSpecialPage("iPod",pane.Root,pane.Filter,() =>
        {
            pane.Dispose();
            if (devicePane == pane) devicePane = null;
        });
        devicePane = pane;
        await pane.Scan();
    }

    sealed partial class DevicePane : IDisposable
    {
        readonly MainWindow host;
        readonly Song[] selection;
        readonly Grid body = new();
        readonly StackPanel tabs = Row();
        readonly Border navigation;
        readonly ComboBox drives = new() { MinWidth = 128,MaxWidth = 215,Visibility = Visibility.Collapsed };
        readonly VolumeEvents changes;
        readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(550) };
        readonly Button eject;
        readonly Button[] buttons;
        readonly string[] labels = ["Overview","Songs","Albums","Playlists"];
        readonly Button reload;
        int section, generation;
        bool scanning,disposed;
        DeviceLibrary? device;
        MusicDisk? disk;
        DeviceLibrary.Collection? detail;
        public Grid Root { get; }

        public DevicePane(MainWindow window,Song[] songs)
        {
            host = window;
            selection = songs;
            buttons = labels.Select((label,i) =>
            {
                var tab = ActionButton(label,() => Select(i));
                Hint(tab,"iPod "+label);
                tab.CornerRadius = new(7);
                tab.BorderThickness = new(0);
                tab.Padding = new(14,6,14,7);
                tabs.Children.Add(tab);
                return tab;
            }).ToArray();
            tabs.Spacing = 2;
            navigation = new Border { Background = Palette.Control, CornerRadius = new(10), Padding = new(3),
                HorizontalAlignment = HorizontalAlignment.Left, Child = tabs };
            eject = IconButton(Glyph("\uE898"),"Eject device",() => host.Run(Eject));
            reload = IconButton(Glyph("\uE72C"),"Reload iPod",() => host.Run(Scan));
            Hint(drives,"Connected devices");
            drives.SelectionChanged += (_,_) =>
            {
                if (!scanning && drives.SelectedItem is MusicDisk current) host.Run(() => Read(current));
            };
            var bar = Layout(false,(HorizontalStrip(navigation),true),(Row(drives,reload,eject),false));
            bar.Margin = new(0,0,0,6);
            Root = Layout(true,(bar,false),(body,true));
            changes = new VolumeEvents(WinRT.Interop.WindowNative.GetWindowHandle(host),() => host.DispatcherQueue.TryEnqueue(() =>
            {
                if (disposed || Smoke.Enabled) return;
                debounce.Stop();
                debounce.Start();
            }));
            debounce.Tick += (_,_) =>
            {
                if (host.busy) return;
                debounce.Stop();
                if (!disposed) host.Run(Scan);
            };
            ConfigureLists();
        }

        public void Dispose()
        {
            disposed = true;
            generation++;
            changes.Dispose();
            debounce.Stop();
        }

        void Put(FrameworkElement content)
        {
            body.Children.Clear();
            body.Children.Add(content);
        }

        public async Task Scan()
        {
            if (disposed) return;
            int request = ++generation;
            MusicDisk[] all = Smoke.Enabled ? host.testDisk is { } test ? [test] : [] : await Task.Run(MusicDisk.Scan);
            if (disposed || request != generation) return;
            scanning = true;
            drives.ItemsSource = all;
            drives.Visibility = all.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
            drives.SelectedItem = all.FirstOrDefault(d => d.Root == host.selectedDrive) ?? all.FirstOrDefault();
            scanning = false;
            if (drives.SelectedItem is MusicDisk current) await Read(current);
            else
            {
                disk = null;
                device = null;
                navigation.Visibility = eject.Visibility = Visibility.Collapsed;
                host.heading.Text = "iPod";
                host.status.Text = "No device connected";
                Put(EmptyPage("\uE8F1","Connect an iPod","Use disk mode and wait for Windows to assign a drive letter. You can also sync music to a Rockbox device.",
                    CollectionButton("Check again","\uE72C",() => host.Run(Scan))));
            }
        }

        async Task Read(MusicDisk current)
        {
            int request = ++generation;
            host.selectedDrive = current.Root;
            disk = current;
            device = null;
            host.status.Text = "Reading "+current.Root;
            eject.Visibility = current.Removable && !Smoke.Enabled ? Visibility.Visible : Visibility.Collapsed;
            reload.IsEnabled = drives.IsEnabled = false;
            navigation.Visibility = Visibility.Collapsed;
            Put(new ProgressRing { IsActive = true,Width = 36,Height = 36 });
            try
            {
                var data = current.Stock ? await Task.Run(() => DeviceLibrary.Read(current.Root)) : null;
                if (request != generation) return;
                device = data;
                host.heading.Text = data != null ? "iPod" : "Rockbox";
                navigation.Visibility = data != null ? Visibility.Visible : Visibility.Collapsed;
                Select(data == null ? 0 : section);
            }
            catch (Exception ex)
            {
                if (request != generation) return;
                host.heading.Text = "iPod";
                host.status.Text = "Unable to read "+current.Root;
                Put(EmptyPage("\uE7BA","Couldn’t open this iPod",ex.Message,CollectionButton("Try again","\uE72C",() => host.Run(Scan))));
            }
            finally { if (request == generation) reload.IsEnabled = drives.IsEnabled = true; }
        }

        async Task Eject()
        {
            if (disk is not { Removable:true } current || Smoke.Enabled) return;
            if (host.queue.ElementAtOrDefault(host.position) is DeviceSong song && song.DeviceRoot == current.Root &&
                (host.player.Source != null || host.output != null))
            {
                if (await host.Dialog("Stop playback and eject?",Label("MusicSync is playing a song from this iPod."),"Stop and eject")
                    .ShowAsync() != ContentDialogResult.Primary) return;
                host.StopMixer();
                host.player.Source = null;
                host.resume = 0;
            }
            if (disposed || disk != current || !Directory.Exists(current.Root)) return;
            // Windows Explorer handles safe removal, including open file checks.
            var type = Type.GetTypeFromProgID("Shell.Application") ?? throw new IOException("Use Safely Remove Hardware in the taskbar.");
            dynamic shell = Activator.CreateInstance(type)!;
            try
            {
                dynamic? item = shell.NameSpace(17)?.ParseName(current.Root[..2]);
                if (item == null) throw new IOException("Use Safely Remove Hardware in the taskbar.");
                item.InvokeVerb("Eject");
                host.status.Text = "Wait for Windows to confirm safe removal.";
            }
            finally { Marshal.ReleaseComObject(shell); }
        }

        void Select(int index,DeviceLibrary.Collection? group = null)
        {
            section = index;
            if (disk != null) host.heading.Text = section == 0 ? disk.Stock ? "iPod" : "Rockbox" : device?.Name ?? "iPod";
            detail = group;
            for (int i=0;i<buttons.Length;i++)
            {
                buttons[i].Background = section == i ? Palette.Raised : Clear;
                buttons[i].Foreground = section == i ? Accent : Ink;
                buttons[i].FontWeight = section == i ? FontWeights.SemiBold : FontWeights.Normal;
            }
            host.backButton.Visibility = group != null || host.navigation.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            host.bindingPage = true;
            host.search.Text = "";
            host.search.PlaceholderText = group != null ? "Find a song" : "Search this iPod";
            host.bindingPage = false;
            Filter("");
        }

        public void OpenAlbum(Song song)
        {
            var album = device?.Albums.FirstOrDefault(a => a.Songs.Any(s => s.Id == song.Id));
            if (album != null) Select(2,album);
        }

        public bool Back()
        {
            if (detail == null) return false;
            Select(section);
            return true;
        }

        public void Filter(string query)
        {
            if (disposed || disk == null) return;
            if (section == 0 && (query.Length == 0 || device == null))
            {
                host.status.Text = device == null ? "Rockbox" : SongCount(device.Songs.Length);
                Put(Overview(disk));
            }
            else if (device != null)
            {
                if (detail != null || section <= 1) ShowSongs(query);
                else ShowCollections(query);
            }
        }
    }
}
