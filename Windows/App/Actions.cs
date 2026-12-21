using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace MusicSync;

sealed partial class MainWindow
{
    DateTime? sleepAt;
    PlayRecorder? recorder;
    Bookmarks? bookmarks;
    Task loadingBookmarks = Task.CompletedTask;
    Song? positionTrack;
    double checkpoint;

    void SaveBookmark(bool finished = false)
    {
        if (privateSession || positionTrack == null || bookmarks == null) return;
        var song = positionTrack;
        if (finished)
        {
            bookmarks.Clear(song.Id);
            if (song.EpisodeId.Length > 0) playedEpisodes.Add(song.EpisodeId);
            positionTrack = null;
        }
        else if (!playedEpisodes.Contains(song.EpisodeId)) bookmarks.Observe(song,checkpoint);
    }
    int saveTicks;

    void StartHistory(Song song,double seconds)
    {
        FinishHistory();
        playback.RecordStart();
        checkpoint = seconds;
        positionTrack = !privateSession && song is not DeviceSong ? song : null;
        if (!privateSession && library != null && song is not DeviceSong && song.Id != "")
        {
            var source = position >= 0 && position < queue.Count ? playback.Origin(position) switch {
                QueueOrigin.AutoPlay => "radio", QueueOrigin.User => "other", _ => playSource } : "other";
            recorder = new PlayRecorder(song,seconds,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),source);
        }
    }

    void FinishHistory()
    {
        SaveBookmark();
        positionTrack = null;
        var entry = recorder?.History;
        recorder = null;
        if (privateSession || entry == null || library == null) return;
        try { library.Record(entry); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { status.Text = ex.Message; }
    }

    void ObserveHistory(double seconds)
    {
        if (recorder == null || privateSession || !Playing) return;
        recorder.Observe(seconds,playbackSpeed);
        if (recorder.TakeScrobble() is { } play && prefs.Scrobble && server?.PublicDemo == false)
            _ = Scrobble(server,play.Id,play.Time);
    }
    double resume;

    void SavePlayback()
    {
        if (library == null || queue.Count == 0 || queue.ElementAtOrDefault(position) is DeviceSong) return;
        try { library.SaveQueue(queue, position, mixer?.Position ?? (player.Source == null ? resume : player.PlaybackSession.Position.TotalSeconds),playback.State(repeat.SelectedIndex)); }
        catch (IOException e) { status.Text = e.Message; }
    }

    void RestorePlayback()
    {
        var state = library!.Restore();
        if (state == null) return;
        var lookup = songs.ToDictionary(s => s.Id);
        playback.Restore(state,lookup);
        repeat.SelectedIndex = Math.Clamp(state.Layout?.Repeat ?? 0,0,2);
        UpdateShuffle();
        if (position < 0) return;
        art.Source = Cover(queue[position]);
        current.Text = queue[position].Title;
        miniText.Text = current.Text + " · " + queue[position].Artist;
        UpdateTray();
        artist.Text = queue[position].Label;
        resume = state.Seconds;
    }

    void Tick()
    {
        if (sleepAt <= DateTime.Now) { Pause(); sleepAt = null; }
        if (position < 0 || position >= queue.Count || !Playing) return;
        if (++saveTicks >= 30) { saveTicks = 0; SavePlayback(); SaveBookmark(); }
    }

    async Task Scrobble(Server account, string id, long time)
    {
        try { await account.Call("scrobble", ("id",id), ("time",(time*1000).ToString()), ("submission","true")); }
        catch (Exception) { status.Text = "Play saved locally. Server scrobble failed."; }
    }

    async Task Rate()
    {
        var s = Selection();
        var rating = new Slider { Minimum = 0, Maximum = 5, StepFrequency = 1, Value = s.Rating, Width = 260 };
        if (await Dialog("Rating · 0 to 5",rating,"Save").ShowAsync() != ContentDialogResult.Primary) return;
        await SetRating(s,(int)rating.Value);
    }

    async Task SetRating(Song song,int value)
    {
        if (song is DeviceSong || value == song.Rating || server?.PublicDemo != false) return;
        try
        {
            await server.Call("setRating", ("id",song.Id), ("rating",value.ToString()));
            UpdateSong(song with { Rating = value },"rating");
        }
        catch
        {
            RefreshVisibleSong(song);
            throw;
        }
    }

    void UpdateSong(Song updated,string field)
    {
        library!.Save([updated]);
        foreach (var source in sections.Values.Append(songs).Append(queue).Append(view))
            for (int i=0;i<source.Count;i++)
                if (source[i].Id == updated.Id) source[i] = updated;
        if (field == "star" && transfers?.Rules.Favorites.IsOn == true) DownloadRules(250);
        if (page == "Songs" && prefs.SongSort != field) RefreshVisibleSong(updated);
        else Filter();
    }

    void RefreshVisibleSong(Song song)
    {
        if (page != "Songs") return;
        if (list.ItemsSource is System.Collections.ObjectModel.ObservableCollection<Song> rows)
        {
            int index = view.FindIndex(s => s.Id == song.Id);
            if (index < 0 || index >= rows.Count) return;
            rows[index] = song;
            if (list.ContainerFromIndex(index) is ListViewItem { ContentTemplateRoot: Grid row }) BindTrack(row,song);
        }
    }

    async Task ShowInfo(Song song)
    {
        if (mini != null) ShowMain();
        var body = new StackPanel { Width = 400, Spacing = 10 };
        var art = new Border { Width = 92, Height = 92, CornerRadius = new(8), Background = Palette.Placeholder,
            Child = new Image { Source = Cover(song), Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill } };
        var summary = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center,
            Children = { SectionLabel(song.Title),Label(song.Artist),Label(song.Album,14,true) } };
        var header = Layout(false,(art,false),(summary,true));
        header.Margin = new(0,0,0,10);
        body.Children.Add(header);
        void Row(string title,string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var caption = Label(title,13,true);
            caption.Width = 108;
            caption.VerticalAlignment = VerticalAlignment.Top;
            var copy = Label(value,13);
            copy.TextWrapping = TextWrapping.Wrap;
            copy.IsTextSelectionEnabled = true;
            body.Children.Add(Layout(false,(caption,false),(copy,true)));
        }
        Row("Album artist",song.AlbumArtist);
        Row("Genre",song.Genre);
        foreach (var key in new[] { "year","track","time","bitRate","size","added" })
            Row(TrackColumns.All.First(c => c.Key == key).Name,TrackColumns.Display(song,key));
        Row("Format",song.Suffix.ToUpperInvariant());
        Row("Play count",song.Plays.ToString("N0"));
        if (DateTimeOffset.TryParse(song.LastPlayed,out var played)) Row("Last played",played.LocalDateTime.ToString("g"));
        Row("Server path",song.ServerPath);
        if (song is DeviceSong device) Row("On iPod",device.Location);
        else Row("On this PC",File.Exists(library!.FileFor(song)) ? "Downloaded" : "Streaming");
        var stars = new RatingControl { Caption = "Rating", Value = song.Rating > 0 ? song.Rating : -1,
            IsReadOnly = song is DeviceSong || server?.PublicDemo != false, IsClearEnabled = true };
        body.Children.Add(stars);
        var dialog = Dialog("Song info",new ScrollViewer { Content = body },stars.IsReadOnly ? "" : "Save");
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await SetRating(song,Math.Clamp((int)stars.Value,0,5));
    }

    async Task Sleep()
    {
        var minutes = new NumberBox { Header = "Minutes · 0 to disable", Value = 30, Minimum = 0, Maximum = 1440 };
        if (await Dialog("Sleep timer",minutes,"Set").ShowAsync() == ContentDialogResult.Primary)
        {
            stopAfterSong = false;
            sleepAt = minutes.Value > 0 ? DateTime.Now.AddMinutes(minutes.Value) : null;
            QueueEdited();
        }
    }

    async Task Jukebox()
    {
        RequireServerItems(view);
        var actions = new ComboBox { ItemsSource = new[] { "Replace server queue with this list and play", "Start", "Stop", "Shuffle", "Clear" } };
        if (await Dialog("Server jukebox",actions,"Apply").ShowAsync() != ContentDialogResult.Primary || actions.SelectedIndex < 0) return;
        if (actions.SelectedIndex == 0)
        {
            if (view.Count == 0) return;
            var action = "set";
            foreach (var batch in view.Chunk(30))
            {
                await server!.Call("jukeboxControl", [("action",action), .. batch.Select(s => ("id",s.Id))]);
                action = "add";
            }
        }
        var command = new[] { "start","start","stop","shuffle","clear" }[actions.SelectedIndex];
        await server!.Call("jukeboxControl", ("action",command));
        if (command == "start") Pause();
        status.Text = "Jukebox · " + command;
    }
}
