using System.Collections.Concurrent;
using System.Text.Json;

namespace MusicSync;

// The work of each preset, measured on this PC in the background before the projector needs it.
sealed class ProjectorCosts
{
    sealed class Saved
    {
        public long Engine { get; set; }
        public Dictionary<string,PresetCost> Presets { get; set; } = [];
    }
    readonly string path;
    // The measurements of another renderer version are not comparable.
    readonly long engine = File.GetLastWriteTimeUtc(Path.Combine(AppContext.BaseDirectory,"MilkDropCore.dll")).Ticks;
    readonly ConcurrentDictionary<string,PresetCost> found = [];
    readonly ConcurrentDictionary<string,byte> asked = [];
    volatile bool running;
    public int Count => found.Count;
    public bool Running => running;

    public ProjectorCosts(string root)
    {
        path = Path.Combine(root,"Visualizer","Costs-v1.json");
        try
        {
            if (JsonSerializer.Deserialize<Saved>(File.ReadAllText(path)) is { } saved && saved.Engine == engine)
                foreach (var (id,cost) in saved.Presets) if (cost != null) found[id] = cost;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
    }

    public PresetCost? Find(string id) => found.GetValueOrDefault(id);

    /// Measures one preset at once. The answer is there at the next update.
    public void Ask(PresetAsset asset)
    {
        if (!found.ContainsKey(asset.Id) && asked.TryAdd(asset.Id,0)) _ = Task.Run(() => Add(asset));
    }

    void Add(PresetAsset asset)
    {
        if (found.ContainsKey(asset.Id)) return;
        if (PresetCost.Measure(asset) is { } cost) found[asset.Id] = cost;
    }

    /// All presets, in the order of the files, on one quiet thread. Thousands need some minutes, so it also saves on
    /// the way. It continues without the projector, because each preset only needs this once.
    public void Prepare(string[] files,Func<string,PresetAsset> load)
    {
        if (running) return;
        running = true;
        new Thread(() =>
        {
            try
            {
                int saved = found.Count;
                void Save()
                {
                    if (found.Count != saved) UserPreferences.Write(path,new Saved { Engine = engine,Presets = new(found) });
                    saved = found.Count;
                }
                foreach (var file in files)
                {
                    try { Add(load(file)); }
                    catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { }
                    if (found.Count >= saved+500) Save();
                }
                Save();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Smoke.Trace("Preset costs · "+e.Message); }
            finally { running = false; }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "MusicSync preset costs" }.Start();
    }
}
