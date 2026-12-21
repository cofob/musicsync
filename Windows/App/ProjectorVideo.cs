using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace MusicSync;

sealed partial class MilkDrop
{
    [DllImport(Library)] static extern nint ms_offscreen();

    internal sealed class Video : IDisposable
    {
        readonly CancellationTokenSource stop = new();
        readonly Projector receiver;
        readonly Func<float[],long,long> audio;
        readonly System.Collections.Concurrent.ConcurrentQueue<long> deadlines = new();
        public readonly int Width;
        public volatile string? Preset;
        public Video(Projector receiver,int width,Func<float[],long,long> audio)
        {
            this.receiver = receiver;
            this.audio = audio;
            Width = width;
            new Thread(Run) { IsBackground = true, Name = "MusicSync offscreen" }.Start();
        }
        public void Dispose() => stop.Cancel();

        void Run()
        {
            nint renderer = 0;
            Process? encoder = null;
            var cancel = stop.Token;
            try
            {
                renderer = ms_offscreen();
                if (renderer == 0 || ms_init(renderer,Path.Combine(AppContext.BaseDirectory,"Textures"),new StringBuilder(256),256)==0)
                    throw new InvalidOperationException("Offscreen renderer unavailable");
                int height = Width switch { 1280 => 720, 854 => 480, _ => 360 };
                int rate = Width switch { 1280 => 7000, 854 => 4000, _ => 2500 };
                var info = new ProcessStartInfo(Device.FFmpeg) { UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true };
                info.Arguments = $"-nostdin -loglevel error -f rawvideo -pixel_format bgra -video_size {Width}x{height} " +
                    "-framerate 30 -i pipe:0 -an -pix_fmt yuv420p -c:v libx264 -threads 3 -preset veryfast -tune zerolatency " +
                    $"-profile:v baseline -crf 18 -maxrate {rate}k -bufsize {rate/2}k " +
                    "-x264-params aud=1:repeat-headers=1:keyint=15:min-keyint=15:scenecut=0 -flush_packets 1 -f h264 pipe:1";
                encoder = Process.Start(info) ?? throw new IOException("FFmpeg unavailable");
                using var registration = cancel.Register(() => Kill(encoder));
                var reader = ReadFrames(encoder.StandardOutput.BaseStream,cancel);
                var pixels = new byte[Width*height*4];
                var samples = new float[4096];
                string? previous = null;
                long start = Stopwatch.GetTimestamp();
                double due = 0;
                int margin = receiver.LeadMs;
                while (!cancel.IsCancellationRequested && receiver.CanStream)
                {
                    if (reader.IsCompleted) { reader.GetAwaiter().GetResult(); throw new IOException("Encoder stopped"); }
                    double now = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    if (due > now && cancel.WaitHandle.WaitOne((int)(due-now))) break;
                    due = Math.Max(due,now)+1000d/30;
                    var state = receiver.State;
                    margin += Math.Clamp(receiver.LeadMs-margin,-1,3);
                    long at = receiver.VideoLead == 0 ? 0 : Projector.Clock+margin;
                    if (state.Playing) at = audio(samples,at);
                    else Array.Clear(samples);
                    var path = state.Mode == "milkdrop" ? Preset : null;
                    var classic = new Classic {
                        Mode = path != null ? 2 : state.Mode == "scope" ? 1 : 0,
                        Peaks = state.Peaks ? 1 : 0, Segmented = state.Segmented ? 1 : 0,
                        Limit = state.Limit ? 1 : 0, Palette = state.Palette, Falloff = (float)state.Falloff, Scale = 1
                    };
                    int result = ms_render(renderer,Width,height,1,1,samples,path == previous ? null : path,
                        previous == null ? 0 : state.Blend,classic,pixels,0);
                    previous = path;
                    if (result < 0) throw NativeError(renderer);
                    if (result > 0) {
                        if (deadlines.Count > 60) throw new IOException("Encoder stalled");
                        deadlines.Enqueue(at);
                        encoder.StandardInput.BaseStream.Write(pixels);
                    }
                }
            }
            catch (Exception ex)
            {
                if (!cancel.IsCancellationRequested) { Smoke.Trace("Video: "+ex.Message); receiver.VideoFailed(); }
            }
            finally
            {
                if (encoder != null) { Kill(encoder); encoder.Dispose(); }
                if (renderer != 0) ms_close(renderer);
            }
        }

        static void Kill(Process process)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) {}
        }

        // FFmpeg emits Annex B access-unit delimiters. A full queue invalidates
        // dependent P frames, so resume with the next IDR and repeated headers.
        async Task ReadFrames(Stream output,CancellationToken cancel)
        {
            byte[] chunk = new byte[65536], frame = new byte[1048584];
            int length = 0, zeros = 0;
            bool needKey = true, key = false;
            while (!cancel.IsCancellationRequested)
            {
                int count = await output.ReadAsync(chunk,cancel).ConfigureAwait(false);
                if (count == 0) break;
                for (int i=0;i<count;i++)
                {
                    byte value = chunk[i];
                    if (zeros == -1)
                    {
                        int type = value & 31;
                        if (type == 9)
                        {
                            int prefix = length >= 4 && frame[length-4] == 0 ? 4 : 3;
                            int bytes = length-prefix;
                            if (bytes > 0) {
                                if (!deadlines.TryDequeue(out var at)) throw new IOException("Unmatched video frame");
                                if (key || !needKey) needKey = !receiver.VideoFrame(Width,frame[..bytes],at);
                            }
                            length = 0;
                            frame[length++]=0; frame[length++]=0; frame[length++]=0; frame[length++]=1;
                            key = false;
                        }
                        if (type == 5) key = true;
                        zeros = 0;
                    }
                    if (length == frame.Length) throw new InvalidDataException("Oversized AVC frame");
                    frame[length++] = value;
                    zeros = value == 0 ? zeros+1 : value == 1 && zeros >= 2 ? -1 : 0;
                }
            }
        }
    }
}

sealed partial class MainWindow
{
    MilkDrop.Video? videoSender;
    long videoUntil;

    long ReadVideoStereo(float[] samples,long at)
    {
        if (at != 0 && Volatile.Read(ref mixer) is { } graph) return graph.ReadFuture(samples,at);
        ReadVisualStereo(samples);
        return 0; // Live loopback has no future samples.
    }

    int VideoWidth(bool playing)
    {
        if (playing) videoUntil = Environment.TickCount64 + Math.Clamp(projection.Idle,0,600)*1000L;
        int width = display?.CanStream == true && projection.VideoWidth is 640 or 854 or 1280 &&
            (playing || videoSender != null && Environment.TickCount64 < videoUntil) ? projection.VideoWidth : 0;
        if (videoSender?.Width != width)
        {
            videoSender?.Dispose();
            videoSender = width == 0 ? null : new MilkDrop.Video(display!,width,ReadVideoStereo);
        }
        if (videoSender != null) videoSender.Preset = preset;
        return width;
    }
}
