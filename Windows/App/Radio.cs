using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Media.Core;
using Windows.System;

namespace MusicSync;

sealed partial class MainWindow
{
    RadioStation? station;
    Song? broadcast;
    Song? NowTrack => broadcast ?? queue.ElementAtOrDefault(position);
    bool manageRadio;
    readonly HashSet<string> allowedRadioHosts = new(StringComparer.OrdinalIgnoreCase);
    readonly StackPanel live = Row();
    Grid progressBar = null!;
    RadioStation[] stations = [];
    static readonly int[] radioColors = [0x206DAB,0x6463BC,0x078971,0xA63B79,0xB66529,0x326999];

    static Grid RadioImage(RadioStation source,int size = 50)
    {
        int value = radioColors[Convert.ToInt32(Server.Hash(source.Name)[..2],16)%radioColors.Length];
        var icon = Glyph("\uE95A",size*.44);
        icon.Foreground = White;
        return new Grid { Height = size,Width = size,CornerRadius = new(size*.18),Children = { icon },
            Background = Shade((0,Palette.Rgb(value)),(1,Palette.Rgb((value&0xfefefe)>>1))) };
    }

    async Task InternetRadio()
    {
        const string title = "Internet radio";
        var account = server!;
        var content = new StackPanel { Spacing = 2,Margin = new(0,0,10,100) };
        var body = new Grid();
        var refresh = IconButton(Glyph("\uE72C"),"Refresh stations",() => Run(InternetRadio));
        var add = CollectionButton("Add station","\uE710",() => Run(() => EditStation(null)));
        add.Visibility = Visibility.Collapsed;
        var note = Label("MusicSync plays streams directly from each station.",13,true);
        var bar = Layout(false,(note,true),(add,false),(refresh,false));
        var screen = Layout(true,(bar,false),(body,true));
        var scroll = new ScrollViewer { Content = content };
        bool ready = false;
        void FilterStations(string query)
        {
            if (!ready) return;
            var rows = stations.Where(s => (s.Name+" "+s.Host).Contains(query,StringComparison.CurrentCultureIgnoreCase)).ToArray();
            content.Children.Clear();
            body.Children.Clear();
            if (rows.Length == 0) body.Children.Add(EmptyPage("\uE95A",query.Length > 0 ? "No matches" : "No radio stations",
                query.Length > 0 ? "Try a station name or address." : manageRadio ?
                    "Add a station using its stream address." : "This server has no stations for your account."));
            else
            {
                foreach (var item in rows) content.Children.Add(StationRow(item));
                body.Children.Add(scroll);
            }
            status.Text = rows.Length == 1 ? "1 station" : $"{rows.Length:N0} stations";
        }
        ShowSpecialPage(title,screen,FilterStations);
        search.PlaceholderText = "Find a station";
        body.Children.Add(new ProgressRing { IsActive = true,Width = 32, Height = 32 });
        try
        {
            var roles = ServerRoles.Read(account);
            var results = await RadioStation.Read(account);
            var access = await roles;
            if (account != server || page != title || closed) return;
            stations = results;
            manageRadio = access.Admin;
            add.Visibility = manageRadio ? Visibility.Visible : Visibility.Collapsed;
            ready = true;
            FilterStations(search.Text.Trim());
        }
        catch (Exception ex)
        {
            body.Children.Clear();
            body.Children.Add(EmptyPage("\uE95A","Radio unavailable",ex.Message,
                CollectionButton("Try again","\uE72C",() => Run(InternetRadio))));
            status.Text = "Couldn’t load stations";
        }
    }

    FrameworkElement StationRow(RadioStation item)
    {
        bool selected = station?.Stream == item.Stream;
        void Play() => Run(() => StartStation(item));
        var title = Label(item.Name,15);
        title.FontWeight = FontWeights.SemiBold;
        if (selected) title.Foreground = Accent;
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center,Spacing = 2,
            Children = { title,Label(item.Host,13,true) } };
        var play = IconButton(Glyph(selected ? "\uE767" : "\uE768",15),"Play "+item.Name,Play);
        play.Foreground = Accent;
        play.Background = Palette.Control;
        var more = IconButton(Glyph("\uE712",16),"Options for "+item.Name,() => {});
        more.Click += (_,_) => StationMenu(item).ShowAt(more);
        var row = Layout(false,(RadioImage(item),false),(info,true),(play,false),(more,false));
        row.DoubleTapped += (_,args) => { if (!args.Handled) Play(); };
        row.ContextFlyout = StationMenu(item);
        row.Padding = new(5,9,5,9);
        row.BorderBrush = Palette.Rule;
        row.BorderThickness = new(0,0,0,1);
        return row;
    }

    MenuFlyout StationMenu(RadioStation item)
    {
        var menu = new MenuFlyout();
        AddMenu(menu,"Play","\uE768",() => Run(() => StartStation(item)));
        if (item.Website is { } website)
            AddMenu(menu,"Open home page","\uE774",() => Run(async () => await Launcher.LaunchUriAsync(website)));
        if (manageRadio && item.Id.Length > 0)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            AddMenu(menu,"Edit station…","\uE70F",() => Run(() => EditStation(item)));
            AddMenu(menu,"Delete station…","\uE74D",() => Run(async () =>
            {
                var confirm = new TextBlock { Text = "This removes the station from the server for everyone.",TextWrapping = TextWrapping.Wrap };
                if (await Dialog($"Delete “{item.Name}”?",confirm,"Delete").ShowAsync() != ContentDialogResult.Primary) return;
                await item.Delete(server!);
                if (page == "Internet radio") await InternetRadio();
            }));
        }
        return menu;
    }

    async Task EditStation(RadioStation? item)
    {
        if (!manageRadio || server?.PublicDemo != false) return;
        var name = new TextBox { Header = "Name",Text = item?.Name ?? "",MaxLength = 200 };
        var url = new TextBox { Header = "Stream URL",Text = item?.Stream ?? "",PlaceholderText = "https://example.com/stream" };
        var home = new TextBox { Header = "Home page",Text = item?.Home ?? "",PlaceholderText = "Optional" };
        var panel = new StackPanel { Spacing = 14,Width = 400,Children = { name,url,home } };
        var dialog = Dialog(item == null ? "Add station" : "Edit station",panel,"Save");
        RadioStation Updated() => new(item?.Id ?? "",name.Text.Trim(),url.Text.Trim(),home.Text.Trim());
        foreach (var field in new[] { name,url,home }) field.TextChanged += (_,_) => dialog.IsPrimaryButtonEnabled = Updated().Valid;
        dialog.IsPrimaryButtonEnabled = Updated().Valid;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await Updated().Save(server);
        if (page == "Internet radio") await InternetRadio();
    }

    async Task StartStation(RadioStation item)
    {
        var stream = item.Url ?? throw new InvalidDataException("This station needs an HTTP or HTTPS stream address.");
        bool external = !string.Equals(stream.IdnHost,server?.HostName,StringComparison.OrdinalIgnoreCase);
        if (external && prefs.RadioAccess == ServiceRule.Deny)
            throw new InvalidOperationException("External radio streams are disabled in Advanced settings.");
        if (external && prefs.RadioAccess == ServiceRule.Ask && !allowedRadioHosts.Contains(stream.Authority))
        {
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap,MaxWidth = 360,
                Text = "Playing this station connects your PC directly to "+stream.Authority+"." };
            if (await Dialog("Connect to this station?",text,"Play").ShowAsync() != ContentDialogResult.Primary) return;
            allowedRadioHosts.Add(stream.Authority);
        }
        HideOffer();
        SavePlayback();
        FinishHistory();
        StopMixer();
        playback.Reset(false);
        station = item;
        broadcast = new Song("radio-"+Server.Hash(item.Id+item.Stream),item.Name,item.Host,"Live radio");
        resume = 0;
        QueueEdited();
        ShowTrack(broadcast);
        player.Source = MediaSource.CreateFromUri(stream);
        player.Play();
        if (page == "Internet radio") Filter();
        UpdateTimeline();
    }

    void ClearRadio()
    {
        if (station == null) return;
        station = null;
        broadcast = null;
        current.Text = "Not playing";
        artist.Text = "Select a song";
        miniText.Text = "MusicSync";
        if (page == "Internet radio") Filter();
    }

    void UpdateLiveLabel()
    {
        bool active = station != null;
        live.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        progressBar.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        if (active && live.Children.Last() is TextBlock title) title.Text = Playing ? "LIVE" : "RADIO";
    }
}
