namespace MusicSync;

sealed partial class MainWindow
{
    async Task CheckPodcasts()
    {
        if (!Smoke.Enabled || demo == null) throw new InvalidOperationException();
        await Browse("Podcasts");
        if (!editPodcasts || shownEpisodes.Length != 6 || bookmarks!.Resume(shownEpisodes[0].Song!) != 14.5)
            throw new Exception("Podcast index, role or bookmark · "+status.Text);
        await LibraryScreenshot("Podcasts");
        await ClickForTest(specialPage,"Open podcast Studio Notes");
        for (int i=0;i<60 && podcastDetail == null;i++) await Task.Delay(50);
        if (shownEpisodes.Length != 2 || podcastDetail?.Id != "studio" || !IsPlayed(shownEpisodes[1]))
            throw new Exception("Podcast detail");
        await LibraryScreenshot("Podcast");
        var first = shownEpisodes[0];
        await ClickForTest(specialPage,"Play episode "+first.Title);
        for (int i=0;i<80 && (!Playing || player.PlaybackSession.Position.TotalSeconds < 14);i++) await Task.Delay(65);
        if (!Playing || player.PlaybackSession.Position.TotalSeconds < 14 || playback.Shuffled) throw new Exception("Episode resume");
        player.PlaybackSession.Position = TimeSpan.FromSeconds(19);
        await Task.Delay(250);
        UpdateTimeline();
        Pause();
        await bookmarks.Pending;
        var loaded = new Bookmarks(server!,library!);
        await loaded.Load();
        if (loaded.Resume(first.Song!) < 18) throw new Exception("Saved bookmark · "+loaded.Resume(first.Song!));
        await MarkEpisode(first);
        await bookmarks.Pending;
        if (!IsPlayed(first) || bookmarks.Resume(first.Song!) > 0) throw new Exception("Mark episode played");
        player.Source = null;
        StopMixer();
        FinishHistory();
        playback.Reset();
        await Podcasts();
        var missing = shownEpisodes.Single(e => e.Song == null);
        await ChangeEpisode(missing,false);
        if (!shownEpisodes.Any(e => e.Id == missing.Id && e.Song != null)) throw new Exception("Server episode download");
        await server!.Call("deletePodcastEpisode",("id",missing.Id));
        await PodcastLibrary.Subscribe(server,"https://example.invalid/feed");
        var index = await PodcastLibrary.Read(server);
        if (index.Channels.Length != 4 || index.Latest.Length != 5) throw new Exception("Podcast editor");
        await server.Call("deletePodcastChannel",("id",index.Channels.Single(c => c.Name == "New podcast").Id));
        await Browse("Songs");
        Smoke.Log("Podcast listing, edit, episode transfer, Swift bookmark resume, save and clearing");
    }
}
