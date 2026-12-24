namespace MusicSync;

sealed partial class MainWindow
{
    string? manualFile;
    bool manualPreset;
    long replacementAfter;
    string HistoryKey => $"MilkDropKit.1:{projection.Name}:{quality}";
    string[]? presetFiles;

    void ChoosePreset(string? selected)
    {
        if (display == null || selected != null && !PresetCatalog.Allowed(selected,prefs)) return;
        modeIndex = projection.Mode = 2;
        SaveProjection();
        manualFile = selected;
        nextPreset = 0;
        UpdateDisplay();
    }

    // The preset of the present song.
    string? SongPreset => SongPresets.Name(queue.ElementAtOrDefault(position)) == null ? null :
        SongPresets.Find(queue[position],presetFiles ??= MilkDrop.EligiblePresets(prefs));
    string? songPreset, presetBefore;

    void FollowSongPreset()
    {
        var own = SongPreset;
        if (own == songPreset || PlaybackVisuals().Any(v => v.Held)) return;
        var last = songPreset;
        songPreset = own;
        if (display == null) return;
        if (own != null)
        {
            if (last == null) presetBefore = preset;
        }
        // The user can have another preset by now.
        else if (preset != last) return;
        else if (prefs.VisualSeconds == 0 && presetBefore != last) manualFile = presetBefore;
        nextPreset = 0;
        if (modeIndex == 2) UpdateDisplay();
    }

    void SkipBrokenPreset(string path)
    {
        if (display == null || path != preset) return;
        slow.Add(path);
        nextPreset = 0;
        UpdateDisplay();
    }

    sealed record Plan(Projector Display, string[] Files, string? Current, string? Song,
        int Part, bool Shuffle, bool Favorites, string History, bool AvoidSlow, int Schedule);
    Plan? projectorPlan;
    string? queuedFile;
    double[]? queuedMood;

    void PlanRotation(Projector receiver)
    {
        if (!receiver.CanPrepare || receiver.State.VideoWidth != 0 || modeIndex != 2 || prefs.VisualSeconds == 0 || preset == null || SongPreset != null)
        {
            receiver.Preload = null;
            queuedFile = null;
            projectorPlan = null;
            return;
        }
        var files = presetFiles ??= MilkDrop.EligiblePresets(prefs);
        var request = new Plan(receiver,files,preset,analysisKey,lastPart,prefs.VisualShuffle,
            prefs.RotateFavorites,HistoryKey,projection.AvoidSlow,prefs.VisualChange);
        if (request == projectorPlan) return;
        projectorPlan = request;
        queuedFile = null;
        receiver.Preload = null;
        queuedMood = prefs.VisualMood && sectionAnalysis is {} analysis && lastPart >= 0 &&
            lastPart < analysis.Sections.Length ? analysis.Target(analysis.Sections[lastPart]) : null;
        var choices = prefs.PresetRotation(files.Where(f => !slow.Contains(f)).ToArray());
        if (prefs.VisualShuffle) Random.Shared.Shuffle(choices);
        else if (Array.IndexOf(choices,preset) is int index && index >= 0)
            choices = [..choices[(index+1)..],..choices[..(index+1)]];
        if (queuedMood != null && PresetCatalog.Match(choices,preset,queuedMood) is {} match)
            choices = [match,..choices.Where(f => f != match)];
        _ = LoadAhead(request,choices);
    }

    async Task LoadAhead(Plan request,string[] choices)
    {
        foreach (var file in choices)
        {
            if (file == request.Current) continue;
            try
            {
                var asset = await Task.Run(() => PresetAsset.Load(file,MilkDrop.UserPresets,ProjectorTexture));
                if (!ReferenceEquals(projectorPlan,request) || closed || display != request.Display) return;
                if (asset.Id == display.State.Id || request.AvoidSlow &&
                    projection.Exclusions.GetValueOrDefault(request.History)?.Contains(asset.Id) == true) continue;
                queuedFile = file;
                display.Preload = asset;
                return;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                if (!ReferenceEquals(projectorPlan,request)) return;
                slow.Add(file);
            }
        }
    }

    PresetAsset? Rotate()
    {
        presetFiles ??= MilkDrop.EligiblePresets(prefs);
        var skip = display?.Connected == true && projection.AvoidSlow ? projection.Exclusions.GetValueOrDefault(HistoryKey) : null;
        if (manualFile != null && !PresetCatalog.Allowed(manualFile,prefs)) manualFile = null;
        if (manualFile == null && SongPreset is {} own && !slow.Contains(own))
        {
            try
            {
                var asset = own == preset && display?.State.Asset is {} same ? same : PresetAsset.Load(own,MilkDrop.UserPresets,ProjectorTexture);
                if (skip?.Contains(asset.Id) != true)
                {
                    (manualPreset,projectorMood,preset) = (false,null,own);
                    nextPreset = prefs.VisualSeconds > 0 ? Environment.TickCount64 + prefs.VisualSeconds*1000L : long.MaxValue;
                    return asset;
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
            slow.Add(own);
        }
        if (manualFile == null && queuedFile is {} fileAhead && display?.Preload is {} next &&
            projectorPlan?.Display == display && projectorPlan.Files == presetFiles && projectorPlan.Current == preset &&
            projectorPlan.Shuffle == prefs.VisualShuffle && projectorPlan.Favorites == prefs.RotateFavorites &&
            (projectorMood == null || queuedMood?.SequenceEqual(projectorMood) == true) &&
            !slow.Contains(fileAhead) && skip?.Contains(next.Id) != true && PresetCatalog.Allowed(fileAhead,prefs))
        {
            manualPreset = false;
            projectorMood = null;
            preset = fileAhead;
            nextPreset = prefs.VisualSeconds > 0 ? Environment.TickCount64 + prefs.VisualSeconds*1000L : long.MaxValue;
            return next;
        }
        var candidates = manualFile != null ? new[] { manualFile } :
            prefs.PresetRotation(presetFiles.Where(file => !slow.Contains(file)).ToArray());
        manualPreset = manualFile != null;
        manualFile = null;
        if (prefs.VisualShuffle) Random.Shared.Shuffle(candidates);
        else if (!manualPreset && Array.IndexOf(candidates,preset) is int index && index >= 0)
            candidates = [..candidates[(index+1)..],..candidates[..(index+1)]];
        if (!manualPreset && projectorMood != null &&
            PresetCatalog.Match(candidates.Where(f => !slow.Contains(f)),preset,projectorMood) is { } match)
            candidates = [match,..candidates.Where(f => f != match)];
        projectorMood = null;
        nextPreset = prefs.VisualSeconds > 0 ? Environment.TickCount64 + prefs.VisualSeconds*1000L : long.MaxValue;
        foreach (var file in candidates)
        {
            if (!manualPreset && (slow.Contains(file) || (file == preset && candidates.Length > 1))) continue;
            try
            {
                var asset = PresetAsset.Load(file,MilkDrop.UserPresets,ProjectorTexture);
                if (!manualPreset && skip?.Contains(asset.Id) == true) { slow.Add(file); continue; }
                preset = file;
                return asset;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                slow.Add(file);
                if (manualPreset) status.Text = e.Message;
            }
        }
        // Keep the sole remaining eligible asset instead of alternating it with Spectrum.
        if (!manualPreset && preset != null && PresetCatalog.Allowed(preset,prefs) && !slow.Contains(preset) && display?.State.Asset is {} last &&
            skip?.Contains(last.Id) != true) return last;
        preset = null;
        return null;
    }

    void RecordPerformance(Projector instance,string id,bool heavy,string text)
    {
        if (display != instance || id.Length == 0 || id != instance.State.Id) return;
        metrics = text;
        if (!heavy || !projection.AvoidSlow || preset == null) return;
        if (!projection.Exclusions.TryGetValue(HistoryKey,out var excluded))
            projection.Exclusions[HistoryKey] = excluded = [];
        if (excluded.Add(id)) SaveProjection();
        slow.Add(preset);
        if (!manualPreset)
        {
            nextPreset = Math.Min(nextPreset,Math.Max(Environment.TickCount64,replacementAfter));
            if (nextPreset <= Environment.TickCount64)
            {
                replacementAfter = Environment.TickCount64 + 10000;
                UpdateDisplay();
            }
        }
    }
}
