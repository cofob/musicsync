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

    public async Task<string> Run(string path,string action,string address,string name,int seconds)
    {
        if (!running.TryAdd(path,0)) return "Already running";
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
        finally { running.TryRemove(path,out _); }
    }
}

public sealed class ProjectorPreferences
{
    public Dictionary<string,string> Paths { get; set; } = [];
    public int Timeout { get; set; } = 30;
    public bool AutoConnect { get; set; }
    public string Fingerprint { get; set; } = "";
    public string Host { get; set; } = "";
    public string Name { get; set; } = "";
    public int Mode { get; set; } = 2;
    public int VideoWidth { get; set; }
    public int Quality { get; set; }
    public int Output { get; set; }
    public bool Awake { get; set; } = true;
    public int Idle { get; set; } = 60;
    public bool AvoidSlow { get; set; } = true;
    public Dictionary<string,HashSet<string>> Exclusions { get; set; } = [];
    public static ProjectorPreferences Read(string root)
    {
        try { return JsonSerializer.Deserialize<ProjectorPreferences>(File.ReadAllText(Path.Combine(root,"projector.json"))) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }
    public void Save(string root)
    {
        var path = Path.Combine(root,"projector.json");
        File.WriteAllText(path+".tmp",JsonSerializer.Serialize(this));
        File.Move(path+".tmp",path,true);
    }
}
