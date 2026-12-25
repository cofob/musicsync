namespace MusicSync;

sealed partial class MainWindow
{
    CancellationTokenSource? analysisJob;
    TrackAnalysis? sectionAnalysis;
    string? analysisKey;
    double lastElapsed;
    long lastFollow;
    int lastPart = -1;
    bool matchedPart, following;
    string analysisStatus = "";

    IEnumerable<MilkDrop> PlaybackVisuals()
    {
        if (milk != null) yield return milk;
        if (now?.Embedded is { } large) yield return large;
        if (small?.Embedded is { } miniView) yield return miniView;
        if (now?.Backdrop is { } backdrop) yield return backdrop;
    }

    static string ReportFile(Library db,Song song) => Path.Combine(db.Folder,"Analysis",
        Server.Hash($"{TrackAnalysis.Version}-{song.Id}-{song.Size}-{song.Duration}")+".json");

    static void SaveReport(string file,TrackAnalysis report)
    {
        try { UserPreferences.Write(file,report); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        { Smoke.Trace("Song analysis cache · "+ex.Message); }
    }

    static TrackAnalysis? AnalyzeDeck(string file,Deck deck)
    {
        var cached = TrackAnalysis.Read(file);
        var report = deck.AnalyzeTrack(cached);
        if (cached == null && report != null) SaveReport(file,report);
        return report;
    }

    void CancelAnalysis()
    {
        analysisJob?.Cancel();
        analysisJob = null;
        analysisKey = null;
        sectionAnalysis = null;
        analysisStatus = "";
        lastPart = -1;
        following = matchedPart = false;
        EachRotation(r => r.Mood = null);
        foreach (var visual in PlaybackVisuals()) visual.FollowsParts = false;
    }

    async Task ReadSections(Song song,Library db,Server account,Deck? deck,string key,CancellationTokenSource job)
    {
        string? temporary = null;
        var token = job.Token;
        try
        {
            analysisStatus = "Analyzing "+song.Title+"…";
            var report = await Task.Run(() => TrackAnalysis.Read(key),token);
            if (report == null)
            {
                if (deck != null)
                {
                    await deck.Completed.WaitAsync(token);
                    report = await Task.Run(() => AnalyzeDeck(key,deck),token);
                }
                else
                {
                    token.ThrowIfCancellationRequested();
                    string file = db.FileFor(song);
                    if (!File.Exists(file))
                    {
                        if (song is DeviceSong || IsMetered() || song.Size > 256L*1024*1024 || song.Duration > TrackAnalysis.MaxSeconds)
                        {
                            analysisStatus = "Using the timer. This song is unavailable for analysis on this connection.";
                            return;
                        }
                        file = temporary = Path.Combine(db.Folder,Guid.NewGuid()+".analysis.tmp");
                        await account.Download(song,file,token,ConvertedStream(song),256L*1024*1024);
                    }
                    report = await Task.Run(() => TrackAnalysis.FromFile(file,token),token);
                    if (report != null) SaveReport(key,report);
                }
            }
            if (token.IsCancellationRequested || db != library || closed) return;
            sectionAnalysis = report;
            analysisStatus = report?.Sections.Length > 0
                ? $"{song.Title} · {report.Sections.Length+1} parts"
                : "This song has no clear sections. Presets will change on the timer.";
            lastPart = -1;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                analysisStatus = "Using the timer. This song couldn’t be analyzed.";
                Smoke.Trace("Analysis · "+ex.Message);
            }
        }
        finally
        {
            if (temporary != null)
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Smoke.Trace(ex.Message); }
            }
            if (analysisJob == job) analysisJob = null;
            job.Dispose();
        }
    }

    void ChangePresetSchedule(int selection)
    {
        prefs.VisualParts = selection >= 2;
        prefs.VisualMood = selection == 3;
        CancelAnalysis();
        ChangeInterval(selection == 0 ? 0 : prefs.VisualSeconds > 0 ? prefs.VisualSeconds : 20);
        CheckPresets();
    }

    void FilterPresets(bool enabled)
    {
        prefs.FilterFlashing = enabled;
        FiltersChanged();
    }

    void IncludeBroken(bool enabled)
    {
        prefs.ShowBrokenPresets = enabled;
        FiltersChanged();
    }

    void FiltersChanged()
    {
        CheckPresets();
        MeasurementsChanged();
        foreach (var visual in PlaybackVisuals()) visual.Changed?.Invoke();
        visualWindow?.Browser?.Refresh();
        now?.Browser?.Refresh();
        small?.Browser?.Refresh();
        SavePreferences();
    }

    // One observer drives every surface, including the projector. A seek
    // over a boundary is not a musical transition. Missing analysis falls
    // back to the configured interval.
    void FollowMusic()
    {
        if (closed) return;
        long tick = Environment.TickCount64;
        if (tick-lastFollow < 85) return;
        double wall = (tick-lastFollow)/1000d;
        lastFollow = tick;
        var song = queue.ElementAtOrDefault(position);
        FollowSongPreset();
        if (!prefs.VisualParts || (display == null && !PlaybackVisuals().Any()) ||
            song == null || library == null || server == null)
        {
            if (analysisKey != null) CancelAnalysis();
            return;
        }
        var key = ReportFile(library,song);
        double time = mixer?.Position ?? player.PlaybackSession.Position.TotalSeconds;
        if (key != analysisKey)
        {
            if (mixer == null && loading != null) return;
            bool nextSong = analysisKey != null;
            CancelAnalysis();
            analysisKey = key;
            lastElapsed = time;
            if (nextSong && !prefs.VisualMood) AdvancePart(null);
            if (song.Duration > TrackAnalysis.MaxSeconds)
            {
                analysisStatus = "Songs longer than 20 minutes use the timer.";
                return;
            }
            var job = analysisJob = new CancellationTokenSource();
            _ = ReadSections(song,library,server,mixer?.Active,key,job);
        }
        if (sectionAnalysis is not { } analysis) return;
        int part = analysis.Part(time);
        following = analysis.Sections.Length > 0;
        foreach (var visual in PlaybackVisuals()) visual.FollowsParts = following;
        bool moved = lastPart >= 0 && part == lastPart+1 && Playing &&
            time >= lastElapsed && time-lastElapsed <= Math.Max(.7,wall*2.35);
        if (lastPart < 0 && prefs.VisualMood && analysis.Mood != null) matchedPart = false;
        var target = prefs.VisualMood ? analysis.Target(time) : null;
        if (moved || !matchedPart && target != null && PresetCatalog.Checked > 0)
        {
            AdvancePart(target);
            matchedPart = true;
        }
        lastPart = part;
        lastElapsed = time;
    }

    void AdvancePart(double[]? mood)
    {
        if (display != null)
        {
            if (PlaybackVisuals().Any(v => v.Held)) return;
            if (modeIndex == 2)
            {
                EachRotation(r => (r.Mood,r.Next) = (mood,0));
                UpdateDisplay();
            }
            else projectorPalette++;
            foreach (var viewer in PlaybackVisuals()) viewer.Palette = projectorPalette;
        }
        else foreach (var viewer in PlaybackVisuals()) viewer.Advance(mood);
    }
}
