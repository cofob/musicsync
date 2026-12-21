using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Windows.Security.Credentials;

namespace MusicSync;

sealed partial class MainWindow
{
    Projector? display;
    int displayOutput, modeIndex, quality, projectorPalette;
    long nextPreset;
    readonly HashSet<string> slow = [];
    string metrics = "";
    string? preset;
    static readonly string[] Modes = ["spectrum","scope","milkdrop"];

    async Task<Deck> DecodeSong(Song song,string file,CancellationToken cancel)
    {
        if (File.Exists(file)) return await Task.Run(() => Deck.Decode(file,Gain(song),cancel),cancel);
        if (song is DeviceSong) throw new IOException("Reconnect the iPod to play this track.");
        string temporary = Path.Combine(library!.Folder,Guid.NewGuid() + ".tmp");
        try
        {
            await server!.Download(song,temporary,cancel,ConvertedStream(song));
            return await Task.Run(() => Deck.Decode(temporary,Gain(song),cancel),cancel);
        }
        finally { File.Delete(temporary); }
    }

    static X509Certificate2 Identity()
    {
        const string resource = "MusicSync.Projector.v1";
        var vault = new PasswordVault();
        var path = Path.Combine(Root,"projector.pfx");
        if (!File.Exists(path))
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=MusicSync Projector",key,HashAlgorithmName.SHA256);
            using var identity = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddYears(10));
            string password = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            vault.Add(new PasswordCredential(resource,"identity",password));
            File.WriteAllBytes(path,identity.Export(X509ContentType.Pfx,password));
        }
        var credential = vault.Retrieve(resource,"identity");
        credential.RetrievePassword();
        return X509CertificateLoader.LoadPkcs12FromFile(path,credential.Password,X509KeyStorageFlags.UserKeySet);
    }

    async Task StopDisplay()
    {
        if (display == null) return;
        projectorPlan = null;
        queuedFile = null;
        videoSender?.Dispose();
        videoSender = null;
        var old = display;
        display = null;
        nextPreset = 0;
        projectedSong = preset = manualFile = null;
        projectorPalette = 0;
        slow.Clear();
        hooks = new();
        if (mixer != null)
        {
            mixer.Display = null;
            mixer.ProjectorOnly = false;
        }
        else if (!closed && player.Source != null && loading != null) StopMixer();
        await old.DisposeAsync();
    }

    void UpdateDisplay()
    {
        if (display == null) return;
        var asset = display.State.Asset;
        bool playing = Playing && mixer != null;
        PlaybackHook(playing);
        bool due = playing && Environment.TickCount64 >= nextPreset && !PlaybackVisuals().Any(v => v.Held) &&
            (!following || !manualPreset && preset != null && slow.Contains(preset));
        // Give a late GPU a bounded grace period on timed changes only.
        if (due && nextPreset > 0 && display.Preload is {} next && display.PreparedId != next.Id &&
            Environment.TickCount64 - nextPreset < 2000) due = false;
        if (modeIndex == 2 && (nextPreset == 0 || due)) asset = Rotate();
        var mode = modeIndex == 2 && asset == null ? "spectrum" : Modes[modeIndex];
        var caption = Caption();
        display.State = new(playing,caption.Text,mode,quality-1,displayOutput != 0,asset, Idle:projection.Idle, Awake:projection.Awake,
            Limit:prefs.ReduceFlashing,Blend:prefs.BlendPresets ? prefs.BlendSeconds : 0,
            Peaks:prefs.VisualPeaks,Segmented:prefs.VisualSegments,Falloff:prefs.VisualFalloff,
            CaptionSeconds:caption.Seconds,Palette:projectorPalette,VideoWidth:VideoWidth(playing));
        PlanRotation(display);
    }

    void EnableDisplay(string address)
    {
        var instance = new Projector(Identity());
        instance.Connection += connected => DispatcherQueue.TryEnqueue(() =>
        {
            if (display != instance) return;
            slow.Clear();
            if (connected)
            {
                projection.Host = instance.ReceiverHost;
                projection.Fingerprint = instance.Fingerprint;
                projection.Name = instance.ReceiverName;
                SaveProjection();
                _ = SwitchCurrentTrackToMixer();
            }
            status.Text = connected ? "Projector connected" : "Waiting for projector";
        });
        instance.PresetPerformance += (id,heavy,text) => DispatcherQueue.TryEnqueue(() =>
            RecordPerformance(instance,id,heavy,text));
        CheckPresets();
        display = instance;
        modeIndex = Math.Clamp(projection.Mode,0,2);
        quality = Math.Clamp(projection.Quality,0,6);
        displayOutput = Math.Clamp(projection.Output,0,2);
        if (mixer != null) mixer.ProjectorOnly = displayOutput == 2;
        instance.Start(address,projection.Fingerprint);
        if (mixer != null) mixer.Display = display;
    }
}
