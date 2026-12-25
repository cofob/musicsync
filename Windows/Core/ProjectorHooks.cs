using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace MusicSync;

/// Playback transitions are independent of receiver connectivity. A new deck
/// replacing another playing deck is not a new wake event.
public sealed class ProjectorHooks
{
    readonly ConcurrentDictionary<string,byte> running = new(StringComparer.OrdinalIgnoreCase);
    bool active;
    string? paused;
    public const string Start = "playback_started", Resume = "playback_resumed",
        Pause = "playback_paused", Stop = "playback_stopped";

    public string? Transition(bool playing,string? track,bool loading)
    {
        if (loading) return null;
        if (playing && track != null)
        {
            if (active) return null;
            active = true;
            var action = paused == track ? Resume : Start;
            paused = null;
            return action;
        }
        if (track == null && (active || paused != null))
        {
            paused = null;
            active = false;
            return Stop;
        }
        if (!active) return null;
        active = false;
        paused = track;
        return Pause;
    }

    public async Task<string> Run(string path,string action,string address,string name,int seconds,
        string id = "",string[]? all = null)
    {
        // The same script may run for several projectors at once.
        string job = path+"|"+address;
        if (!running.TryAdd(job,0)) return "Already running";
        try
        {
            var info = new ProcessStartInfo {
                FileName = path, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            if (OperatingSystem.IsWindows() && path.EndsWith(".ps1",StringComparison.OrdinalIgnoreCase))
            {
                info.FileName = Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe");
                foreach (var arg in new[] { "-NoProfile","-NonInteractive","-File",path })
                    info.ArgumentList.Add(arg);
            }
            info.Environment["MUSICSYNC_EVENT"] = action;
            info.Environment["MUSICSYNC_RECEIVER_HOST"] = address;
            info.Environment["MUSICSYNC_RECEIVER_NAME"] = name;
            info.Environment["MUSICSYNC_RECEIVER_ID"] = id;
            info.Environment["MUSICSYNC_RECEIVER_HOSTS"] = string.Join(",",all ?? [address]);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Clamp(seconds,1,120)));
            using var proc = Process.Start(info) ?? throw new IOException("Unable to start script");
            async Task<string> Read(StreamReader stream)
            {
                var text = new StringBuilder();
                char[] buffer = new char[1024];
                int n;
                while ((n = await stream.ReadAsync(buffer.AsMemory(),timeout.Token).ConfigureAwait(false)) > 0)
                {
                    text.Append(buffer,0,n);
                    if (text.Length > 1024) text.Remove(0,text.Length-1024);
                }
                return text.ToString();
            }
            var output = Read(proc.StandardOutput);
            var errors = Read(proc.StandardError);
            try
            {
                await proc.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                var logs = await Task.WhenAll(output,errors).ConfigureAwait(false);
                return $"Exit {proc.ExitCode} {string.Join(" ",logs).Trim()}";
            }
            catch (OperationCanceledException)
            {
                if (!proc.HasExited) proc.Kill(entireProcessTree:true);
                return "Timed out";
            }
        }
        catch (Exception e) { return e.Message; }
        finally { running.TryRemove(job,out _); }
    }
}

/// What several projectors show. Picture: the same frames, drawn once. Preset: the same preset, drawn by each one.
public enum ProjectorGroup { Picture, Preset, Separate }

public sealed class PairedProjector
{
    public string Id { get; set; } = "";
    public string Host { get; set; } = "";
    public string Name { get; set; } = "";
    /// Names its history of slow presets. Projectors of one model have the same name.
    public string Key { get; set; } = "";
    /// Connect at startup, if that is on.
    public bool Enabled { get; set; } = true;
    public bool Sound { get; set; } = true;
}

public sealed class ProjectorPreferences
{
    public List<PairedProjector> Receivers { get; set; } = [];
    public ProjectorGroup Group { get; set; }

    /// One spelling for one address: 10.0.0.5 instead of ::ffff:10.0.0.5.
    public static string Plain(string host) =>
        System.Net.IPAddress.TryParse(host,out var ip) && ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4().ToString() : host.Trim();

    /// Adds a projector or updates its address.
    public PairedProjector Remember(string id,string host,string name)
    {
        var known = Receivers.FirstOrDefault(p => p.Id == id);
        if (known == null)
            Receivers.Add(known = new() { Id = id, Key = Receivers.Any(p => p.Key == name) ? name+" "+id[..Math.Min(8,id.Length)] : name });
        (known.Host,known.Name,known.Enabled) = (Plain(host),name,true);
        return known;
    }
    public Dictionary<string,string> Paths { get; set; } = [];
    public int Timeout { get; set; } = 30;
    public bool AutoConnect { get; set; }
    /// The random identifier of this computer. The next three are the first projector, for older versions.
    public string Identity { get; set; } = "";
    public string Receiver { get; set; } = "";
    public string Host { get; set; } = "";
    public string Name { get; set; } = "";
    public int Mode { get; set; } = 2;
    public int VideoWidth { get; set; }
    public bool Compute { get; set; }
    /// Auto chooses between the three places. Compute and VideoWidth keep the manual choice.
    public bool Auto { get; set; }
    public int Priority { get; set; }
    /// Of the video in kbit/s. 0: automatic.
    public int Bitrate { get; set; }
    /// Where a preset worked last time, for each projector, resolution and priority.
    public Dictionary<string,Dictionary<string,int>> Places { get; set; } = [];
    public int Quality { get; set; }
    /// How close the projector comes to MilkDrop Original: 0 performance, 1 its mesh and the order of its operations,
    /// 2 every pixel. Direct3D 11 has one profile, which gives every pixel.
    public int RenderProfile { get; set; }
    public const int ExactProfile = 2;
    public int Output { get; set; }
    public bool Awake { get; set; } = true;
    public int Idle { get; set; } = 60;
    public bool AvoidSlow { get; set; } = true;
    public Dictionary<string,HashSet<string>> Exclusions { get; set; } = [];
    public static ProjectorPreferences Read(string root)
    {
        try
        {
            var prefs = JsonSerializer.Deserialize<ProjectorPreferences>(File.ReadAllText(Path.Combine(root,"projector.json"))) ?? new();
            prefs.Receivers ??= [];
            prefs.Receivers.RemoveAll(p => p is not { Id.Length: 64, Host.Length: > 0 });
            if (prefs.Receivers.Count == 0 && prefs.Receiver.Length == 64 && prefs.Host.Length > 0) prefs.Remember(prefs.Receiver,prefs.Host,prefs.Name);
            if (!Enum.IsDefined(prefs.Group)) prefs.Group = ProjectorGroup.Picture;
            if (prefs.RenderProfile is < 0 or > ExactProfile) prefs.RenderProfile = 0;
            return prefs;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }
    public void Save(string root)
    {
        var first = Receivers.FirstOrDefault();
        (Receiver,Host,Name) = (first?.Id ?? "",first?.Host ?? "",first?.Name ?? "");
        var path = Path.Combine(root,"projector.json");
        File.WriteAllText(path+".tmp",JsonSerializer.Serialize(this));
        File.Move(path+".tmp",path,true);
    }
}
