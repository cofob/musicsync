using System.Runtime.InteropServices;

namespace MusicSync;

sealed class PlaybackTap : IDisposable
{
    [DllImport("MusicSyncVisualizer")] static extern int ms_tap_open(out nint tap);
    [DllImport("MusicSyncVisualizer")] static extern int ms_tap_stereo(nint tap,[Out] float[] samples);
    [DllImport("MusicSyncVisualizer")] static extern void ms_tap_close(nint tap);
    [DllImport("ole32")] static extern int CoInitializeEx(nint reserved,uint flags);
    [DllImport("ole32")] static extern void CoUninitialize();

    readonly CancellationTokenSource stop = new();
    readonly float[] waveform = new float[4096];
    public PlaybackTap(Action<string> error)
    {
        new Thread(() =>
        {
            try
            {
                Marshal.ThrowExceptionForHR(CoInitializeEx(0,0));
                try { Capture(); }
                finally { CoUninitialize(); }
            }
            catch (Exception ex) { if (!stop.IsCancellationRequested) error(ex.Message); }
            finally { stop.Dispose(); }
        }) { IsBackground = true, Name = "MusicSync playback meter" }.Start();
    }

    void Capture()
    {
        Marshal.ThrowExceptionForHR(ms_tap_open(out var tap));
        try
        {
            var samples = new float[4096];
            while (!stop.Token.WaitHandle.WaitOne(12))
            {
                Marshal.ThrowExceptionForHR(ms_tap_stereo(tap,samples));
                lock (waveform) samples.CopyTo(waveform,0);
            }
        }
        finally { ms_tap_close(tap); }
    }

    public void Read(float[] destination)
    {
        lock (waveform) waveform.CopyTo(destination,0);
    }

    public void Dispose()
    {
        try { stop.Cancel(); }
        catch (ObjectDisposedException) { }
    }
}

sealed partial class MainWindow
{
    MilkDrop? milk;
    PlayerView? visualWindow;
    PlaybackTap? tap;
    int visualClients;

    void StartVisuals()
    {
        if (visualClients++ > 0) return;
        CheckPresets();
        tap = new PlaybackTap(message => DispatcherQueue.TryEnqueue(() =>
        {
            if (mixer == null && !closed) status.Text = "Visualizer audio unavailable · " + message;
        }));
    }

    void StopVisuals()
    {
        if (--visualClients != 0) return;
        tap?.Dispose();
        tap = null;
    }

    // Renderer threads never access a XAML element or MediaPlaybackSession.
    void ReadVisualStereo(float[] samples)
    {
        if (Volatile.Read(ref mixer) is { } graph) graph.ReadStereo(samples);
        else if (Volatile.Read(ref tap) is { } loopback) loopback.Read(samples);
        else Array.Clear(samples);
    }

    float[] VisualSamples(bool spectrum)
    {
        var samples = new float[4096];
        ReadVisualStereo(samples);
        return Mixer.Mono(samples,spectrum);
    }

    void OpenMilkDrop()
    {
        if (milk != null)
        {
            milk.Activate();
            return;
        }
        try
        {
            milk = new MilkDrop(ReadVisualStereo,message => status.Text = message,
                () => display?.State.Mode, () => preset, ChoosePreset) { Settings = prefs, Preferred = () => SongPreset, Warning = message => status.Text = message, Rejected = SkipBrokenPreset };
            StartVisuals();
            milk.Closed += () => { milk = null; visualWindow = null; StopVisuals(); };
            visualWindow = new PlayerView(this,false);
            visualWindow.ShowVisualizer(milk);
        }
        catch (Exception ex)
        {
            if (milk != null) { milk.Dispose(); milk = null; StopVisuals(); }
            status.Text = "MilkDrop · " + ex.Message;
        }
    }
}
