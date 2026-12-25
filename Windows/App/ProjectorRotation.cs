namespace MusicSync;

sealed partial class MainWindow
{
    // Presets too slow for the projector alone can be fast when this PC computes them.
    string HistoryKey(ProjectorLink link) => $"MilkDropKit.1:{link.Saved?.Key}:{quality}"+(projection.Auto ? ":auto" : link.Computes ? ":pc" : "")+ModeKey;
    // A preset that one projector cannot draw would leave a gap on it, so that all of a group skip it.
    HashSet<string> Excluded(Rotation rotation) => !projection.AvoidSlow ? [] : projectors.Where(l => l.Rotation == rotation && l.Display.Connected)
        .SelectMany(l => projection.Exclusions.GetValueOrDefault(HistoryKey(l)) ?? []).ToHashSet();
    string[]? presetFiles;

    void ChoosePreset(string? selected)
    {
        if (display == null || selected != null && !PresetCatalog.Allowed(selected,prefs)) return;
        modeIndex = projection.Mode = 2;
        SaveProjection();
        foreach (var rotation in chosen is { } one ? [one.Rotation] : Rotations) (rotation.ManualFile,rotation.Next) = (selected,0);
        UpdateDisplay();
    }

    // The preset of the present song, on all displays.
    string? SongPreset => SongPresets.Name(queue.ElementAtOrDefault(position)) == null ? null :
        SongPresets.Find(queue[position],presetFiles ??= MilkDrop.EligiblePresets(prefs));
    string? songPreset;

    void FollowSongPreset()
    {
        var own = SongPreset;
        if (own == songPreset || PlaybackVisuals().Any(v => v.Held)) return;
        var last = songPreset;
        songPreset = own;
        foreach (var rotation in Rotations)
        {
            if (own != null)
            {
                if (last == null) rotation.Before = rotation.Preset;
                rotation.Next = 0;
            }
            // The user can have another preset by now.
            else if (rotation.Preset == last)
            {
                if (prefs.VisualSeconds == 0 && rotation.Before != last) rotation.ManualFile = rotation.Before;
                rotation.Next = 0;
            }
        }
        if (modeIndex == 2) UpdateDisplay();
    }

    void SkipBrokenPreset(string path)
    {
        var broken = Rotations.Where(r => r.Preset == path).ToArray();
        foreach (var rotation in broken) { rotation.Slow.Add(path); rotation.Next = 0; }
        if (broken.Length > 0) UpdateDisplay();
    }

    sealed record Plan(string[] Files, string? Current, string? Song,
        int Part, bool Shuffle, bool Favorites, string History, int Schedule);

    void PlanRotation(Rotation rotation)
    {
        var members = projectors.Where(l => l.Rotation == rotation).ToArray();
        // Video has no use for a prepared preset.
        void Offer(PresetAsset? asset) { foreach (var link in members) link.Display.Preload = link.Display.CanPrepare && link.Display.State.VideoWidth == 0 ? asset : null; }
        if (!members.Any(l => l.Display.CanPrepare && l.Display.State.VideoWidth == 0) || modeIndex != 2 || prefs.VisualSeconds == 0 || rotation.Preset == null || SongPreset != null)
        {
            Offer(null);
            (rotation.Queued,rotation.QueuedFile,rotation.Plan) = (null,null,null);
            return;
        }
        var files = presetFiles ??= MilkDrop.EligiblePresets(prefs);
        var request = new Plan(files,rotation.Preset,analysisKey,lastPart,prefs.VisualShuffle,
            prefs.RotateFavorites,string.Join("|",members.Select(HistoryKey))+projection.AvoidSlow,prefs.VisualChange);
        if (request == rotation.Plan) { Offer(rotation.Queued); return; }
        (rotation.Plan,rotation.Queued,rotation.QueuedFile) = (request,null,null);
        Offer(null);
        rotation.QueuedMood = prefs.VisualMood && sectionAnalysis is {} analysis && lastPart >= 0 &&
            lastPart < analysis.Sections.Length ? analysis.Target(analysis.Sections[lastPart]) : null;
        var choices = prefs.PresetRotation(files.Where(f => !rotation.Slow.Contains(f)).ToArray());
        if (prefs.VisualShuffle) Random.Shared.Shuffle(choices);
        else if (Array.IndexOf(choices,rotation.Preset) is int index && index >= 0)
            choices = [..choices[(index+1)..],..choices[..(index+1)]];
        if (rotation.QueuedMood != null && PresetCatalog.Match(choices,rotation.Preset,rotation.QueuedMood) is {} match)
            choices = [match,..choices.Where(f => f != match)];
        _ = LoadAhead(rotation,request,choices);
    }

    async Task LoadAhead(Rotation rotation,Plan request,string[] choices)
    {
        foreach (var file in choices)
        {
            if (file == request.Current || Elsewhere(rotation,file)) continue;
            try
            {
                var asset = await Task.Run(() => PresetAsset.Load(file,MilkDrop.UserPresets,ProjectorTexture));
                if (!ReferenceEquals(rotation.Plan,request) || closed || !projectors.Any(l => l.Rotation == rotation)) return;
                if (asset.Id == rotation.Asset?.Id || Excluded(rotation).Contains(asset.Id)) continue;
                (rotation.Queued,rotation.QueuedFile) = (asset,file);
                PlanRotation(rotation);
                return;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                if (!ReferenceEquals(rotation.Plan,request)) return;
                rotation.Slow.Add(file);
            }
        }
    }

    // Projectors with separate presets never show the same one by chance.
    bool Elsewhere(Rotation rotation,string file) => !SamePreset && Rotations.Any(r => r != rotation && r.Preset == file);

    PresetAsset? Rotate(Rotation rotation)
    {
        presetFiles ??= MilkDrop.EligiblePresets(prefs);
        var skip = Excluded(rotation);
        if (rotation.ManualFile != null && !PresetCatalog.Allowed(rotation.ManualFile,prefs)) rotation.ManualFile = null;
        if (rotation.ManualFile == null && SongPreset is {} own && !rotation.Slow.Contains(own))
        {
            try
            {
                var asset = own == rotation.Preset && rotation.Asset is {} same ? same : PresetAsset.Load(own,MilkDrop.UserPresets,ProjectorTexture);
                if (!skip.Contains(asset.Id))
                {
                    (rotation.Manual,rotation.Mood,rotation.Preset,rotation.Next) = (false,null,own,NextChange());
                    return asset;
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
            rotation.Slow.Add(own);
        }
        if (rotation.ManualFile == null && rotation.QueuedFile is {} fileAhead && rotation.Queued is {} next && !Elsewhere(rotation,fileAhead) &&
            rotation.Plan is {} projectorPlan && projectorPlan.Files == presetFiles && projectorPlan.Current == rotation.Preset &&
            projectorPlan.Shuffle == prefs.VisualShuffle && projectorPlan.Favorites == prefs.RotateFavorites &&
            (rotation.Mood == null || rotation.QueuedMood?.SequenceEqual(rotation.Mood) == true) &&
            !rotation.Slow.Contains(fileAhead) && !skip.Contains(next.Id) && PresetCatalog.Allowed(fileAhead,prefs))
        {
            rotation.Manual = false;
            rotation.Mood = null;
            rotation.Preset = fileAhead;
            rotation.Next = NextChange();
            return next;
        }
        var candidates = rotation.ManualFile != null ? new[] { rotation.ManualFile } :
            prefs.PresetRotation(presetFiles.Where(file => !rotation.Slow.Contains(file)).ToArray());
        rotation.Manual = rotation.ManualFile != null;
        rotation.ManualFile = null;
        if (prefs.VisualShuffle) Random.Shared.Shuffle(candidates);
        else if (!rotation.Manual && Array.IndexOf(candidates,rotation.Preset) is int index && index >= 0)
            candidates = [..candidates[(index+1)..],..candidates[..(index+1)]];
        if (!rotation.Manual && rotation.Mood != null &&
            PresetCatalog.Match(candidates.Where(f => !rotation.Slow.Contains(f)),rotation.Preset,rotation.Mood) is { } match)
            candidates = [match,..candidates.Where(f => f != match)];
        rotation.Mood = null;
        rotation.Next = NextChange();
        foreach (var file in candidates)
        {
            if (!rotation.Manual && (rotation.Slow.Contains(file) || (file == rotation.Preset || Elsewhere(rotation,file)) && candidates.Length > 1)) continue;
            try
            {
                var asset = PresetAsset.Load(file,MilkDrop.UserPresets,ProjectorTexture);
                if (!rotation.Manual && skip.Contains(asset.Id)) { rotation.Slow.Add(file); continue; }
                rotation.Preset = file;
                return asset;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                rotation.Slow.Add(file);
                if (rotation.Manual) status.Text = e.Message;
            }
        }
        // Keep the sole remaining eligible asset instead of alternating it with Spectrum.
        if (!rotation.Manual && rotation.Preset != null && PresetCatalog.Allowed(rotation.Preset,prefs) && !rotation.Slow.Contains(rotation.Preset) && rotation.Asset is {} last &&
            !skip.Contains(last.Id)) return last;
        rotation.Preset = null;
        return null;
    }

    void RecordPerformance(ProjectorLink link,PresetReport report)
    {
        var (instance,auto,rotation) = (link.Display,link.Auto,link.Rotation);
        string id = report.Id;
        if (!projectors.Contains(link) || id.Length == 0 || id != instance.State.Id) return;
        link.Metrics = report.Text;
        if (projection.Auto) LearnFrom(link,report);
        if (link.Place == RenderPlace.Video && !report.Failed) return; // Only until the video is ready.
        if (projection.Auto)
        {
            if (auto.Report(report,instance.CanCompute && CanComputeMode,instance.CanStream,Environment.TickCount64))
            {
                RememberPlace(link,id);
                UpdateDisplay();
                return;
            }
            // Heat passes. A slow preset has just moved, or there is nowhere left for it.
            if (report.Heavy && (report.Heat > 0 || link.Place == RenderPlace.Video || link.Moves)) return;
        }
        if (!report.Heavy && !report.Failed || !projection.AvoidSlow || rotation.Preset == null) return;
        if (!projection.Exclusions.TryGetValue(HistoryKey(link),out var excluded))
            projection.Exclusions[HistoryKey(link)] = excluded = [];
        if (excluded.Add(id)) SaveProjection();
        rotation.Slow.Add(rotation.Preset);
        if (!rotation.Manual)
        {
            rotation.Next = Math.Min(rotation.Next,Math.Max(Environment.TickCount64,rotation.ReplacementAfter));
            if (rotation.Next <= Environment.TickCount64)
            {
                rotation.ReplacementAfter = Environment.TickCount64 + 10000;
                UpdateDisplay();
            }
        }
    }
}
