using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Markup;

namespace MusicSync;

sealed partial class MainWindow
{
    readonly HashSet<string> playedEpisodes = [];
    PodcastChannel? podcastDetail;
    PodcastEpisode[] shownEpisodes = [];
    bool editPodcasts;

    async Task Podcasts(string? id = null)
    {
        const string pageName = "Podcasts";
        var account = server!;
        var body = new Grid();
        var refresh = IconButton(Glyph("\uE72C"),"Reload podcasts",() => Run(() => Podcasts(id)));
        var add = CollectionButton("Add podcast","\uE710",() => Run(AddPodcast));
        var check = CollectionButton("Check for new episodes","\uE72C",() => Run(async () =>
        {
            await account.Call("refreshPodcasts");
            await Podcasts(id);
        }));
        add.Visibility = check.Visibility = Visibility.Collapsed;
        var controls = HorizontalStrip(Row(check,add,refresh));
        controls.HorizontalAlignment = HorizontalAlignment.Right;
        var panel = Layout(true,(controls,false),(body,true));
        var episodes = new ListView { SelectionMode = ListViewSelectionMode.None,Padding = new(0,0,10,96),
            ItemTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <Grid HorizontalAlignment="Stretch"/>
            </DataTemplate>
            """) };
        episodes.ContainerContentChanging += (_,args) =>
        {
            if (args.InRecycleQueue || args.Item is not PodcastEpisode item || args.ItemContainer.ContentTemplateRoot is not Grid root) return;
            root.Children.Clear();
            root.Children.Add(EpisodeRow(item));
            AutomationProperties.SetName(args.ItemContainer,item.Title);
        };
        PodcastLibrary? data = null;
        PodcastChannel? channel = null;
        void FilterEpisodes(string query)
        {
            if (data == null && channel == null) return;
            bool Matches(string text) => text.Contains(query,StringComparison.CurrentCultureIgnoreCase);
            var active = channel?.Episodes ?? data!.Latest;
            var channels = data?.Channels.Where(c => Matches(c.Name)).ToArray() ?? [];
            shownEpisodes = active.Where(e => Matches(e.Title+" "+e.Song?.Album+" "+e.Description)).ToArray();
            var header = new StackPanel { Spacing = 16,Margin = new(0,0,4,8) };
            if (channel != null) header.Children.Add(ChannelHeader(channel));
            else if (channels.Length > 0) header.Children.Add(AdaptiveGrid(channels.Select(ChannelCard),5,157));
            if (shownEpisodes.Length > 0)
            {
                var label = SectionLabel(channel == null ? "Latest Episodes" : "Episodes");
                label.Margin = new(0,9,0,0);
                header.Children.Add(label);
            }
            else if (channel != null) header.Children.Add(Label(query.Length == 0 ? "No episodes yet." : "No matching episodes.",14,true));
            body.Children.Clear();
            if (header.Children.Count == 0) body.Children.Add(EmptyPage("\uE720",
                query.Length > 0 ? "No matches" : "No podcasts",query.Length > 0 ? "Try a different title." :
                editPodcasts ? "Add a podcast using its feed address." : "This server has no podcast subscriptions."));
            else
            {
                episodes.Header = header;
                episodes.ItemsSource = shownEpisodes;
                body.Children.Add(episodes);
            }
            status.Text = channel == null ? $"{channels.Length:N0} podcasts" : $"{shownEpisodes.Length:N0} episodes";
        }
        ShowSpecialPage(pageName,panel,FilterEpisodes,() =>
        {
            podcastDetail = null;
            shownEpisodes = [];
        });
        search.PlaceholderText = id == null ? "Find a podcast or episode" : "Find an episode";
        body.Children.Add(new ProgressRing { Width = 32,Height = 32,IsActive = true });
        try
        {
            var roles = ServerRoles.Read(account);
            if (string.IsNullOrEmpty(id)) data = await PodcastLibrary.Read(account);
            else channel = await PodcastLibrary.Open(account,id);
            var access = await roles;
            await loadingBookmarks;
            if (closed || server != account || !specialPage.Children.Contains(panel)) return;
            editPodcasts = access.Podcasts;
            podcastDetail = channel;
            add.Visibility = editPodcasts && channel == null ? Visibility.Visible : Visibility.Collapsed;
            check.Visibility = editPodcasts ? Visibility.Visible : Visibility.Collapsed;
            refresh.Visibility = editPodcasts ? Visibility.Collapsed : Visibility.Visible;
            if (channel != null)
            {
                heading.Visibility = Visibility.Collapsed;
                backButton.Visibility = Visibility.Visible;
            }
            FilterEpisodes(search.Text.Trim());
        }
        catch (Exception ex)
        {
            body.Children.Clear();
            body.Children.Add(EmptyPage("\uE720","Podcasts unavailable",ex.Message,
                CollectionButton("Try again","\uE72C",() => Run(() => Podcasts(id)))));
            status.Text = "Couldn’t load podcasts";
        }
    }

    async Task AddPodcast()
    {
        if (!editPodcasts || server?.PublicDemo != false) return;
        var url = new TextBox { Header = "Feed URL",Width = 390,PlaceholderText = "https://example.com/feed.xml" };
        var note = Label("Your music server will fetch episodes from this address.",13,true);
        note.TextWrapping = TextWrapping.Wrap;
        var dialog = Dialog("Add podcast",new StackPanel { Spacing = 12,Children = { url,note } },"Add");
        dialog.IsPrimaryButtonEnabled = false;
        url.TextChanged += (_,_) => dialog.IsPrimaryButtonEnabled = RadioStation.Web(url.Text.Trim()) != null;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await PodcastLibrary.Subscribe(server,url.Text.Trim());
        await Podcasts();
    }

    async Task DeletePodcast(PodcastChannel channel)
    {
        if (!editPodcasts) return;
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap,MaxWidth = 360,
            Text = "This removes the subscription and all downloaded episodes from the server for everyone." };
        if (await Dialog($"Delete “{channel.Name}”?",note,"Delete").ShowAsync() != ContentDialogResult.Primary) return;
        await server!.Call("deletePodcastChannel",("id",channel.Id));
        await Podcasts();
    }

    Grid PodcastArt(string cover,int size)
    {
        var art = Mosaic(cover == "" ? [] : [cover],size);
        ((FontIcon)art.Children[0]).Glyph = "\uE720";
        return art;
    }

    FrameworkElement ChannelCard(PodcastChannel channel)
    {
        var open = ActionButton(channel.Name,() => Run(() => Podcasts(channel.Id)));
        var title = Label(channel.Name);
        title.FontWeight = FontWeights.SemiBold;
        var art = PodcastArt(channel.Cover,166);
        art.Width = art.Height = double.NaN;
        art.SizeChanged += (_,e) => { if (Math.Abs(e.NewSize.Width-e.NewSize.Height) > .5) art.Height = e.NewSize.Width; };
        open.Content = new StackPanel { Spacing = 8,Children = { art,title } };
        open.HorizontalAlignment = open.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        open.CornerRadius = new(13);
        open.Padding = new(4);
        open.BorderThickness = new(0);
        open.Background = Clear;
        Hint(open,"Open podcast "+channel.Name);
        var menu = new MenuFlyout();
        AddMenu(menu,"Open","\uE8A7",() => Run(() => Podcasts(channel.Id)));
        if (editPodcasts) AddMenu(menu,"Delete podcast…","\uE74D",() => Run(() => DeletePodcast(channel)));
        open.ContextFlyout = menu;
        return open;
    }

    FrameworkElement ChannelHeader(PodcastChannel channel)
    {
        var title = SectionLabel(channel.Name);
        title.FontSize = 26;
        var description = Label(channel.Error != "" ? channel.Error : channel.Description,14,true);
        description.TextWrapping = TextWrapping.Wrap;
        description.MaxLines = 4;
        description.Tapped += (_,_) => description.MaxLines = description.MaxLines == 4 ? 0 : 4;
        var controls = Row();
        if (channel.Episodes.FirstOrDefault(e => e.Song != null) is { } latest)
            controls.Children.Add(CollectionButton("Play latest","\uE768",() => PlayEpisode(latest,channel.Episodes)));
        if (editPodcasts) controls.Children.Add(IconButton(Glyph("\uE74D",16),"Delete podcast",() => Run(() => DeletePodcast(channel))));
        var copy = new StackPanel { Spacing = 10,VerticalAlignment = VerticalAlignment.Center,Children = { title,description,controls } };
        var card = Layout(false,(PodcastArt(channel.Cover,162),false),(copy,true));
        card.ColumnSpacing = 23;
        return card;
    }
}
