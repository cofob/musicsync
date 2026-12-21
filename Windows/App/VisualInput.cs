using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MusicSync;

// Live input is opt-in and belongs exclusively to the standalone window.
// It never enters the playback queue, mixer, recording or projector path.
sealed class VisualInput : IDisposable
{
    public sealed record Device(string Id,string Name);
    WasapiCapture? capture;
    MMDevice? endpoint;
    VisualizerSamples? samples;
    public Action<string>? Failed;
    public bool Active => capture != null;

    public static List<Device> Devices(bool microphone)
    {
        var devices = new List<Device>();
        using var endpoints = new MMDeviceEnumerator();
        foreach (var device in endpoints.EnumerateAudioEndPoints(microphone ? DataFlow.Capture : DataFlow.Render,DeviceState.Active))
            using (device) devices.Add(new(device.ID,device.FriendlyName));
        return devices;
    }

    public void Read(float[] stereo)
    {
        if (Volatile.Read(ref samples) is { } input) input.Read(stereo);
        else Array.Clear(stereo);
    }

    public void Start(bool microphone,Device? device)
    {
        Stop();
        try
        {
            using var devices = new MMDeviceEnumerator();
            endpoint = device == null ? devices.GetDefaultAudioEndpoint(microphone ? DataFlow.Capture : DataFlow.Render,Role.Multimedia)
                                      : devices.GetDevice(device.Id);
            var active = capture = microphone ? new WasapiCapture(endpoint,true,25) : new WasapiLoopbackCapture(endpoint);
            var ring = new VisualizerSamples(active.WaveFormat);
            Volatile.Write(ref samples,ring);
            active.DataAvailable += (_,e) => ring.Add(e.Buffer.AsSpan(0,e.BytesRecorded));
            active.RecordingStopped += (_,e) =>
            {
                if (active == capture) Failed?.Invoke(e.Exception?.Message ?? "The audio device disconnected.");
            };
            active.StartRecording();
        }
        catch
        {
            Stop();
            throw;
        }
    }

    public void Stop()
    {
        var active = capture;
        capture = null;
        try { active?.Dispose(); }
        finally
        {
            endpoint?.Dispose();
            endpoint = null;
            Interlocked.Exchange(ref samples,null)?.Clear();
        }
    }

    public void Dispose()
    {
        Failed = null;
        Stop();
    }
}

sealed partial class MainWindow
{
    MilkDrop? standalone;
    void OpenStandalone()
    {
        if (standalone != null) { standalone.Activate(); return; }
        CheckPresets();
        var input = new VisualInput();
        try
        {
            var viewer = standalone = new MilkDrop(input.Read,s => status.Text = s,() => null,() => null,_ => {}) {
                Settings = prefs, Warning = message => status.Text = message };
            viewer.Closed += () =>
            {
                standalone = null;
                input.Dispose();
            };
            new PlayerView(this,false).ShowVisualizer(viewer,input);
        }
        catch (Exception ex)
        {
            standalone?.Dispose();
            standalone = null;
            input.Dispose();
            status.Text = ex.Message;
        }
    }

    sealed partial class PlayerView
    {
        VisualInput? external;
        Button? systemAudio,microphone,stopInput,activeMic;
        TextBlock? deviceName;
        bool capturingMicrophone;

        void SetupInput(VisualInput input)
        {
            external = input;
            Detail.Visibility = Controls.Visibility = overlayLyrics.Visibility = Visibility.Collapsed;
            systemAudio = VisualButton("System audio","\uE767",() => InputMenu(false));
            microphone = VisualButton("Microphone","\uE720",() => InputMenu(true));
            stopInput = PlayerIcon("\uE71A","Stop listening",() => StopInput(),14);
            // The input remains obvious and can be stopped even after the
            // dock fades, including in borderless full-screen mode.
            activeMic = VisualButton("Stop microphone","\uE720",() => StopInput());
            activeMic.Background = PlayerChrome;
            activeMic.Margin = new(0,20,22,0);
            activeMic.HorizontalAlignment = HorizontalAlignment.Right;
            activeMic.VerticalAlignment = VerticalAlignment.Top;
            var picker = Row(systemAudio,microphone,stopInput);
            picker.Spacing = 2;
            picker.HorizontalAlignment = HorizontalAlignment.Center;
            deviceName = PlayerText("",12);
            deviceName.HorizontalAlignment = HorizontalAlignment.Center;
            deviceName.TextAlignment = TextAlignment.Center;
            deviceName.TextWrapping = TextWrapping.Wrap;
            deviceName.MaxLines = 3;
            var panel = (StackPanel)PlaybackPanel.Child;
            panel.Children.Insert(0,new StackPanel { Spacing = 5,Children = {picker,deviceName} });
            input.Failed = message => Root.DispatcherQueue.TryEnqueue(() =>
            {
                if (Embedded?.Host != null) StopInput(message);
            });
            StopInput();
        }

        void StopInput(string? message = null)
        {
            external?.Stop();
            SelectedButton(systemAudio!,false);
            SelectedButton(microphone!,false);
            stopInput!.Visibility = activeMic!.Visibility = Visibility.Collapsed;
            capturingMicrophone = false;
            deviceName!.Text = message ?? "Choose a source to start listening on this PC.";
            WakeOverlay();
        }

        void InputMenu(bool mic)
        {
            var menu = new MenuFlyout();
            void Listen(VisualInput.Device? device)
            {
                try
                {
                    external!.Start(mic,device);
                    capturingMicrophone = mic;
                    SelectedButton(systemAudio!,!mic);
                    SelectedButton(microphone!,mic);
                    stopInput!.Visibility = Visibility.Visible;
                    activeMic!.Visibility = mic ? Visibility.Visible : Visibility.Collapsed;
                    deviceName!.Text = device?.Name ?? (mic ? "Default microphone" : "Default playback device");
                }
                catch (Exception ex)
                {
                    StopInput(mic ? "Microphone unavailable. Check Windows microphone privacy settings. "+ex.Message :
                        "Playback device unavailable. "+ex.Message);
                }
            }
            Option(menu.Items,mic ? "Use default microphone" : "Use default playback device",() => Listen(null));
            try
            {
                var devices = VisualInput.Devices(mic);
                if (devices.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
                foreach (var device in devices) Option(menu.Items,device.Name,() => Listen(device));
            }
            catch (Exception ex) { deviceName!.Text = ex.Message; }
            Present(menu,mic ? microphone! : systemAudio!);
        }
    }
}
