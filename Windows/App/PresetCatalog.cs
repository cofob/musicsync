using System.Runtime.InteropServices;
using System.Text.Json;

namespace MusicSync;

sealed partial class MainWindow
{
    // One catalog for playback, the projector, the browser, and standalone
    // windows. IO and D3D measurement are done off the UI thread.
    internal static class PresetCatalog
    {
        [DllImport("MilkDropCore", CallingConvention=CallingConvention.Cdecl)]
        static extern int md_match(double[] candidates,int count,double[] target,double random);

        static readonly Dictionary<string,double[]> reports = new(StringComparer.OrdinalIgnoreCase);
        static string Cache => Path.Combine(Root,"Visualizer","Measurements-v1.json");
        static CancellationTokenSource? active;
        static Task? running;
        static bool measuring;
        static readonly PresetDefects defects = new(Path.Combine(AppContext.BaseDirectory,"Presets","BrokenPresets.json"));
        public static int Revision { get; private set; }
        public static event Action? Changed;
        public static int Total { get; private set; }
        public static int Checked => reports.Count;
        public static int Flagged => reports.Values.Count(m => m[6] == 0);
        public static int Errors { get; private set; }
        public static bool Busy => active != null;
        public static bool? Flashes(string file) => reports.TryGetValue(file,out var v) ? v[6] == 0 : null;
        public static bool Damaged(string file,UserPreferences settings) => !settings.ShowBrokenPresets && defects.Suspect(file);
        public static string? Defect(string file) => defects.Reason(file);
        public static void Inspect(string file) => defects.Check(file);
        public static bool Allowed(string file,UserPreferences settings) => !PresetCompiler.Broken(file) && !Damaged(file,settings) &&
            (!settings.FilterFlashing || Flashes(file) == false);

        public static string Unavailable(string file) => PresetCompiler.Broken(file) ?
            "The preset could not compile. Edit the file and run Compile all presets again." :
            defects.Suspect(file) ? (Defect(file) ?? "The file is damaged")+
                ". Review Include broken presets and Reduce flashing in Visualizer settings." :
            "Reduce flashing is on. Choose a checked preset or change Visualizer settings.";

        public static string? Match(IEnumerable<string> files,string? current,double[] target)
        {
            var known = files.Where(file => file != current && reports.ContainsKey(file)).ToArray();
            if (known.Length == 0 || target.Length != 6) return null;
            var moods = new double[known.Length*3];
            for (int i=0;i<known.Length;i++) Array.Copy(reports[known[i]],0,moods,3*i,3);
            int index = md_match(moods,known.Length,target,Random.Shared.NextDouble());
            return index >= 0 && index < known.Length ? known[index] : null;
        }

        static bool Complete(double[]? data) => data is { Length:7 } && data.All(double.IsFinite) &&
            data.Take(3).All(v => v is >= 0 and <= 1) && data[6] is 0 or 1;

        static Dictionary<string,double[]> Read(string path)
        {
            try
            {
                if (File.Exists(path)) return JsonSerializer.Deserialize<Dictionary<string,double[]>>(File.ReadAllText(path)) ?? [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            return [];
        }

        public static void Cancel()
        {
            active?.Cancel();
            active = null;
            running = null;
        }

        // Measurements of the preset cache, for the next Ensure.
        public static Task Add(Dictionary<string,double[]> measures)
        {
            Cancel();
            return Task.Run(() =>
            {
                var cache = Read(Cache);
                var keys = new PresetPreview.Keys();
                foreach (var (file,data) in measures)
                    if (Complete(data) && !MilkDrop.IsBuiltIn(file)) cache[keys.For(file)] = data;
                UserPreferences.Write(Cache,cache);
            });
        }

        public static Task Ensure(bool measure,bool reload = false)
        {
            if (!reload && running != null && (!measure || measuring)) return running;
            Cancel();
            var job = active = new CancellationTokenSource();
            measuring = measure;
            return running = Load(job,measure);
        }

        static async Task Load(CancellationTokenSource job,bool measure)
        {
            var token = job.Token;
            var found = new Dictionary<string,double[]>(StringComparer.OrdinalIgnoreCase);
            var missing = new List<(string File,string Key)>();
            var custom = new Dictionary<string,double[]>();
            Dictionary<string,string>? failed = null;
            try
            {
                await Task.Run(() =>
                {
                    failed = PresetCompiler.ReadFailures();
                    var builtIns = Read(Path.Combine(AppContext.BaseDirectory,"Presets","PresetMeasures.json"));
                    var cache = Read(Cache);
                    var keys = new PresetPreview.Keys();
                    foreach (var file in MilkDrop.PresetFiles())
                    {
                        token.ThrowIfCancellationRequested();
                        defects.Check(file);
                        try
                        {
                            if (new FileInfo(file) is not { Exists:true,Length: > 0 and <= 1048576 }) continue;
                            if (MilkDrop.IsBuiltIn(file) && builtIns.TryGetValue(PresetPreview.ContentKey(file),out var info) && Complete(info))
                                found[file] = info;
                            else
                            {
                                string key = keys.For(file);
                                if (cache.TryGetValue(key,out info) && Complete(info)) custom[key] = found[file] = info;
                                else missing.Add((file,key));
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    }
                },token);
                token.ThrowIfCancellationRequested();
                if (failed != null) PresetCompiler.Restore(failed);
                Total = found.Count + missing.Count;
                Errors = 0;
                reports.Clear();
                foreach (var item in found) reports.Add(item.Key,item.Value);
                Revision++;
                Changed?.Invoke();
                if (!measure || missing.Count == 0) return;
                int processed = 0;
                foreach (var (file,key) in missing)
                {
                    token.ThrowIfCancellationRequested();
                    var data = await PresetPreview.Measure(file,token);
                    token.ThrowIfCancellationRequested();
                    if (Complete(data)) custom[key] = reports[file] = data!;
                    else Errors++;
                    if (++processed % 20 == 0 || processed == missing.Count || reports.Count == 1)
                    {
                        Changed?.Invoke();
                        var save = new Dictionary<string,double[]>(custom);
                        await Task.Run(() => UserPreferences.Write(Cache,save),token);
                    }
                    // Let visible thumbnail requests go first.
                    await Task.Delay(25,token);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                {
                    Errors++;
                    Smoke.Trace("Preset measurements · "+ex.Message);
                    running = null;
                }
            }
            finally
            {
                if (active == job) active = null;
                job.Dispose();
            }
        }
    }

    bool NeedsMeasurements => prefs.FilterFlashing || prefs.VisualMood;

    void CheckPresets(bool refresh = false) => _ = PresetCatalog.Ensure(NeedsMeasurements,refresh);

    void MeasurementsChanged()
    {
        if (closed) return;
        RefreshRotation();
        var gone = Rotations.Where(r => r.Preset == null || !PresetCatalog.Allowed(r.Preset,prefs)).ToArray();
        if (gone.Length > 0)
        {
            foreach (var rotation in gone) rotation.Next = 0;
            UpdateDisplay();
        }
    }
}
