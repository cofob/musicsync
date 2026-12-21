using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MusicSync;

sealed partial class MainWindow
{
    void PlayEpisode(PodcastEpisode episode,IEnumerable<PodcastEpisode> entries)
    {
        if (episode.Song == null) return;
        var playable = entries.Select(e => e.Song).OfType<Song>().ToArray();
        int at = Array.IndexOf(playable,episode.Song);
        if (at >= 0) SetQueue(playable,at,shuffle:false);
    }

    bool IsPlayed(PodcastEpisode episode) => playedEpisodes.Contains(episode.Id) || episode.Song?.Plays > 0;

    async Task MarkEpisode(PodcastEpisode episode)
    {
        if (episode.Song == null || server?.PublicDemo != false || privateSession) return;
        await server.Call("scrobble",("id",episode.Song.Id),("submission","true"));
        playedEpisodes.Add(episode.Id);
        bookmarks?.Clear(episode.Song.Id);
        if (page == "Podcasts") Filter();
    }

    async Task ChangeEpisode(PodcastEpisode episode,bool remove)
    {
        if (!editPodcasts || server?.PublicDemo != false) return;
        if (remove)
        {
            var note = new TextBlock { TextWrapping = TextWrapping.Wrap,Text = "Remove this episode from the server for everyone?" };
            if (await Dialog("Delete “"+episode.Title+"”?",note,"Delete").ShowAsync() != ContentDialogResult.Primary) return;
        }
        await server.Call(remove ? "deletePodcastEpisode" : "downloadPodcastEpisode",("id",episode.Id));
        await Podcasts(podcastDetail?.Id);
        status.Text = remove ? "Deleted episode" : "Requested download on the server";
    }

    MenuFlyout EpisodeMenu(PodcastEpisode episode)
    {
        var menu = new MenuFlyout();
        if (episode.Song is { } song)
        {
            AddMenu(menu,"Play","\uE768",() => PlayEpisode(episode,shownEpisodes));
            AddMenu(menu,"Play next","\uE893",() => QueueGroup([song],true));
            AddMenu(menu,"Add to queue","\uE90B",() => QueueGroup([song],false));
            if (!IsPlayed(episode) && !privateSession && server?.PublicDemo == false)
                AddMenu(menu,"Mark as played","\uE73E",() => Run(() => MarkEpisode(episode)));
        }
        if (podcastDetail == null && episode.Channel != "")
            AddMenu(menu,"Show podcast","\uE720",() => Run(() => Podcasts(episode.Channel)));
        if (editPodcasts)
        {
            if (episode.Song == null && episode.Status != "downloading")
                AddMenu(menu,"Download to server","\uE896",() => Run(() => ChangeEpisode(episode,false)));
            AddMenu(menu,"Delete from server…","\uE74D",() => Run(() => ChangeEpisode(episode,true)));
        }
        return menu;
    }

    FrameworkElement EpisodeRow(PodcastEpisode item)
    {
        var track = item.Song;
        bool played = IsPlayed(item);
        var title = Label(item.Title,15);
        title.FontWeight = FontWeights.SemiBold;
        if (track != null && NowTrack?.Id == track.Id) title.Foreground = Accent;
        var copy = new StackPanel { Spacing = 4,VerticalAlignment = VerticalAlignment.Center,Children = { title } };
        if (item.Description.Length > 0)
        {
            var lines = Label(item.Description,13,true);
            lines.TextWrapping = TextWrapping.Wrap;
            lines.MaxLines = 2;
            lines.Tapped += (_,_) => lines.MaxLines = lines.MaxLines == 2 ? 0 : 2;
            copy.Children.Add(lines);
        }
        double resumeAt = track == null || played ? 0 : bookmarks?.Resume(track) ?? 0;
        var summary = new List<string>();
        if (track != null && podcastDetail == null && track.Album != "") summary.Add(track.Album);
        if (item.Published is { } date) summary.Add(date.LocalDateTime.ToString("d MMM yyyy"));
        if (track == null) summary.Add(item.Status switch {
            "downloading" => "Downloading", "error" => "Download failed", _ => "Not on server"
        });
        else if (resumeAt > 0) summary.Add(ClockTime(track.Duration-resumeAt)+" left");
        else if (track.Duration > 0) summary.Add(track.Length);
        if (played) summary.Add("Played");
        copy.Children.Add(Label(string.Join("  ·  ",summary),12,true));
        if (track != null && resumeAt > 0)
            copy.Children.Add(new ProgressBar { Width = 112,HorizontalAlignment = HorizontalAlignment.Left,Maximum = track.Duration,Value = resumeAt,Foreground = Accent });
        var controls = Row();
        if (track != null)
        {
            var play = IconButton(Glyph(NowTrack?.Id == track.Id && Playing ? "\uE767" : "\uE768",15),
                "Play episode "+item.Title,() => PlayEpisode(item,shownEpisodes));
            play.Foreground = Accent;
            play.Background = Palette.Control;
            controls.Children.Add(play);
        }
        else if (editPodcasts && item.Status != "downloading")
            controls.Children.Add(IconButton(Glyph("\uE896",16),"Download to server",() => Run(() => ChangeEpisode(item,false))));
        var more = IconButton(Glyph("\uE712",16),"Options for "+item.Title,() => {});
        more.Click += (_,_) => EpisodeMenu(item).ShowAt(more);
        var menu = EpisodeMenu(item);
        if (menu.Items.Count > 0) controls.Children.Add(more);
        var row = podcastDetail == null ? Layout(false,(PodcastArt(item.Cover,64),false),(copy,true),(controls,false)) :
            Layout(false,(copy,true),(controls,false));
        row.DoubleTapped += (_,args) => { if (!args.Handled) PlayEpisode(item,shownEpisodes); };
        row.ContextFlyout = menu;
        row.Padding = new(0,12,0,12);
        row.BorderBrush = Palette.Rule;
        row.BorderThickness = new(0,0,0,1);
        return row;
    }
}
