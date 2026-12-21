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

    void SkipBrokenPreset(string path)
    {
        if (display == null || path != preset) return;
        slow.Add(path);
        nextPreset = 0;
        UpdateDisplay();
    }

    PresetAsset? Rotate()
    {
        presetFiles ??= MilkDrop.Rotation(prefs);
        var skip = display?.Connected == true && projection.AvoidSlow ? projection.Exclusions.GetValueOrDefault(HistoryKey) : null;
        if (manualFile != null && !PresetCatalog.Allowed(manualFile,prefs)) manualFile = null;
        var candidates = manualFile != null ? new[] { manualFile } : presetFiles.ToArray();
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
