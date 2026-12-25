using System.Runtime.InteropServices;
using System.Text.Json;

namespace MusicSync;

sealed partial class MainWindow
{
    // One background job per library window. Closing Settings leaves work
    // running, so the browser and the player can use newly prepared presets.
    internal static class PresetCompiler
    {
        [DllImport("MusicSyncVisualizer",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern void ms_shader_cache(string path,string installed);
        [DllImport("MusicSyncVisualizer")]
        internal static extern ulong ms_shader_hits();

        static string Folder => Path.Combine(Root,"Visualizer","Direct3D-ps5-v1");
        // Files of the preset cache. The renderer only reads them.
        static string Installed => Path.Combine(Root,"Visualizer","Direct3D-installed");
        static string Index => Path.Combine(Root,"Visualizer","Incompatible-v1.json");
        static readonly StringComparer comparer = StringComparer.OrdinalIgnoreCase;
        static Dictionary<string,string> incompatible = new(comparer);
        static CancellationTokenSource? active;
        public static int Done { get; private set; }
        public static int Total { get; private set; }
        public static int Failed { get; private set; }
        public static int Fallback { get; private set; }
        public static bool Running => active != null;
        public static string Status { get; private set; } = "Prepare the shaders and check the equations before playback.";
        public static bool Broken(string file) => incompatible.ContainsKey(file);

        public static void Initialize()
        {
            try
            {
                Directory.CreateDirectory(Folder);
                Directory.CreateDirectory(Installed);
                ms_shader_cache(Folder,Installed);
                _ = Task.Run(() =>
                {
                    Trim(Folder,"*.dxbc",192L<<20);
                    Trim(Installed,"*.dxbc",256L<<20);
                    Trim(Path.Combine(Root,"Visualizer","Previews"),"*.jpg",384L<<20);
                });
            }
            catch (Exception ex) { Smoke.Trace("Visualizer cache unavailable · "+ex.Message); }
        }

        static void Trim(string folder,string pattern,long limit)
        {
            try
            {
                long size = 0;
                var dir = new DirectoryInfo(folder);
                if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
                foreach (var file in dir.EnumerateFiles(pattern).OrderByDescending(f => f.LastWriteTimeUtc))
                {
                    if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    if ((size += file.Length) > limit) file.Delete();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        // Retry rejected files after editing or upgrading the renderer.
        public static Dictionary<string,string> ReadFailures()
        {
            var result = new Dictionary<string,string>(comparer);
            try
            {
                if (!File.Exists(Index) || File.GetLastWriteTimeUtc(Index) <
                    File.GetLastWriteTimeUtc(Path.Combine(AppContext.BaseDirectory,"MilkDropCore.dll"))) return result;
                var saved = JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(Index));
                if (saved == null || saved.Count == 0) return result;
                foreach (var file in MilkDrop.PresetFiles())
                {
                    if (!saved.TryGetValue(file,out var key)) continue;
                    try { if (Key(file) == key) result[file] = key; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            return result;
        }

        static string Key(string file) => new FileInfo(file).Length <= 1048576 ? PresetPreview.ContentKey(file) : "too-large";
        public static void Restore(Dictionary<string,string> old)
        {
            if (!Running) incompatible = old;
        }

        public static void Stop() => active?.Cancel();

        // Presets with their shaders and pictures from the preset cache. Returns their measurements, or null when the cache cannot be
        // reached or has nothing for this version. The app then downloads the pack and prepares it itself.
        public static async Task<Dictionary<string,double[]>?> Fetch(string folder,string[] categories,IProgress<double> progress,CancellationToken cancel)
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            var cache = new PresetCache(http);
            var keys = new PresetPreview.Keys();
            try
            {
                if (await cache.Read(cancel) is not { } catalog) return null;
                return await cache.Install(catalog,categories,new(folder,Installed,Path.Combine(AppContext.BaseDirectory,"Presets"),
                    file => PresetPreview.PicturePath(file,keys)),progress,cancel);
            }
            catch (Exception ex) when (!cancel.IsCancellationRequested &&
                ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or JsonException)
            {
                Smoke.Trace("Preset cache unavailable · "+ex.Message);
                return null;
            }
        }

        public static async Task Prepare(bool pictures,Action refresh)
        {
            if (Running) return;
            using var job = active = new CancellationTokenSource();
            var token = job.Token;
            Status = "Reading presets…";
            Done = Total = Failed = Fallback = 0;
            var failures = new Dictionary<string,string>(comparer);
            try
            {
                var files = await Task.Run(MilkDrop.PresetFiles,token);
                Total = files.Length;
                foreach (var file in files)
                {
                    token.ThrowIfCancellationRequested();
                    int result = await PresetPreview.Validate(file,token);
                    if (result < 0) throw new InvalidOperationException("The Direct3D compiler is unavailable.");
                    if (result == 0)
                    {
                        Failed++;
                        try { failures[file] = await Task.Run(() => Key(file),token); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    }
                    if (result == 2) Fallback++;
                    Status = $"Compiling {++Done:N0} of {Total:N0}  ·  {Failed:N0} unavailable";
                }
                token.ThrowIfCancellationRequested();
                await Task.Run(() => UserPreferences.Write(Index,failures),token);
                incompatible = failures;
                refresh();
                int ready = Total-Failed;
                if (pictures)
                {
                    var keys = new PresetPreview.Keys();
                    Done = 0;
                    Total = ready;
                    foreach (var file in files.Where(f => !Broken(f)))
                    {
                        token.ThrowIfCancellationRequested();
                        Status = $"Making previews  ·  {Done:N0} of {Total:N0}";
                        try { await PresetPreview.Picture(file,keys,token); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                        Done++;
                    }
                }
                Status = $"{ready:N0} ready  ·  {Fallback:N0} using fallback shaders  ·  {Failed:N0} unavailable";
            }
            catch (OperationCanceledException) { Status = $"Stopped at {Done:N0} of {Total:N0}. Prepared shaders are saved."; }
            catch (Exception ex) { Status = "Compilation stopped · "+ex.Message; }
            finally { active = null; }
        }
    }
}
