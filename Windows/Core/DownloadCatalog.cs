namespace MusicSync;

public sealed partial class Transfers
{
    void Save()
    {
        UserPreferences.Write(file,index);
        Changed();
    }

    public OfflineRules Rules { get { lock (gate) return index.Rules; } }
    public bool HasRules { get { lock (gate) return index.Rules.Enabled || index.Managed.Count != 0 || index.Matches.Count != 0; } }
    public DateTimeOffset? LastUpdate { get { lock (gate) return index.LastUpdate; } }
    public OfflinePin[] Pins { get { lock (gate) return index.Pins.Values.ToArray(); } }
    public bool Pinned(string id) { lock (gate) return index.Pins.ContainsKey(id); }
    public Dictionary<string,int> RuleCounts
    {
        get { lock (gate) return index.Matches.ToDictionary(p => p.Key,p => p.Value.Length); }
    }

    public void Configure(OfflineRules rules)
    {
        lock (gate)
        {
            index.Rules = rules;
            Save();
        }
    }

    public Task Pin(string id,string title,Song[] tracks,OfflineOptions options,IProgress<string>? progress = null)
    {
        lock (gate)
        {
            index.Pins[id] = new(id,title,tracks.Select(s => s.Id).Distinct().ToArray());
            return Fetch(tracks,progress,options);
        }
    }

    public void Unpin(string id)
    {
        lock (gate)
        {
            if (index.Pins.Remove(id)) Save();
        }
    }

    public OfflineRow[] Rows(IEnumerable<Song> source)
    {
        Song[] known;
        HashSet<string> managed;
        OfflinePin[] pins;
        KeyValuePair<string,string[]>[] groups;
        lock (gate)
        {
            known = index.Known.Values.ToArray();
            managed = [..index.Managed];
            pins = Pins;
            groups = index.Matches.ToArray();
        }
        var songs = source.Concat(known).DistinctBy(s => s.Id).ToArray();
        var sizes = library.DownloadSizes(songs);
        var byRule = groups.SelectMany(group => group.Value.Select(id => (id,group.Key))).ToLookup(p => p.id,p => p.Key);
        var byPin = pins.SelectMany(pin => pin.SongIds.Select(id => (id,pin.Id))).ToLookup(p => p.id,p => p.Id);
        return songs.Where(s => sizes.ContainsKey(s.Id)).Select(s => new OfflineRow(s,sizes[s.Id],
            !managed.Contains(s.Id),byRule[s.Id].ToArray(),byPin[s.Id].ToArray())).ToArray();
    }

    public void Remove(IEnumerable<Song> selection)
    {
        lock (gate)
        {
            var tracks = selection.DistinctBy(s => s.Id).ToArray();
            var ids = tracks.Select(s => s.Id).ToHashSet();
            foreach (var id in ids) Stop(id);
            library.RemoveDownloads(tracks);
            foreach (var id in ids)
            {
                index.Managed.Remove(id);
                index.Known.Remove(id);
            }
            foreach (var pin in Pins.Where(pin => pin.SongIds.Any(ids.Contains))) index.Pins.Remove(pin.Id);
            foreach (var group in index.Matches.ToArray()) index.Matches[group.Key] = group.Value.Where(id => !ids.Contains(id)).ToArray();
            Save();
            Pump();
        }
    }

    // Run on a worker. Obtain every source successfully before changing any
    // ownership or evicting old rule results. A failed refresh leaves them intact.
    public void Refresh(Song[] source,Library.Listen[] history,HashSet<string> favoriteAlbums,
        Dictionary<string,Song[]> playlists,OfflineOptions options,string? current,CancellationToken cancel)
    {
        var settings = Rules;
        var candidates = settings.Candidates(source,history,favoriteAlbums,playlists,DateTimeOffset.Now,
            settings.Mixes.IsOn ? library.Suggestions() : null);
        var local = SmartList.Read(library).Where(p => p.Offline).ToArray();
        var rows = Rows(source);
        var byId = source.Concat(playlists.Values.SelectMany(s => s)).Concat(rows.Select(r => r.Song))
            .DistinctBy(s => s.Id).ToDictionary(s => s.Id);
        var sizes = rows.ToDictionary(r => r.Song.Id,r => r.ByUser ? 0L : r.Bytes);
        var costs = candidates.Values.SelectMany(ids => ids).Distinct().Where(byId.ContainsKey)
            .ToDictionary(id => id,id => sizes.TryGetValue(id,out var bytes) ? bytes : OfflineRules.Estimate(byId[id],options));
        var last = history.GroupBy(e => e.Id).ToDictionary(g => g.Key,g => g.Max(e => e.Time));
        long? free = null;
        try { free = new DriveInfo(library.Folder).AvailableFreeSpace; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        cancel.ThrowIfCancellationRequested();
        var chosen = settings.Enabled ? settings.Select(candidates,costs,last,free,sizes.Values.Sum()) : new Dictionary<string,string[]>();
        if (local.Length > 0)
        {
            using var mirror = new SmartMirror(library,source,history);
            foreach (var rule in local) chosen["smart:"+rule.Name] = mirror.Evaluate(rule).Select(s => s.Id).ToArray();
        }
        var keep = chosen.Values.SelectMany(ids => ids).Where(byId.ContainsKey).ToHashSet();
        lock (gate)
        {
            cancel.ThrowIfCancellationRequested();
            if (settings != index.Rules) return;
            foreach (var id in index.Managed.Where(id => !keep.Contains(id)).ToArray())
            {
                if (jobs.GetValueOrDefault(id)?.Automatic == true) Stop(id);
                if (id == current) continue;
                if (index.Known.TryGetValue(id,out var song))
                {
                    try { library.RemoveDownloads([song]); }
                    catch (IOException) { continue; }
                    index.Known.Remove(id);
                }
                index.Managed.Remove(id);
            }
            index.Matches = chosen;
            index.LastUpdate = DateTimeOffset.Now;
            foreach (var id in keep)
            {
                var song = byId[id];
                if (!index.Known.ContainsKey(id) && !sizes.ContainsKey(id) && !File.Exists(library.FileFor(song)))
                    index.Managed.Add(id);
                index.Known[id] = song;
                if (!sizes.ContainsKey(id)) Enqueue(song,options,true);
            }
            Save();
            Pump();
        }
    }
}
