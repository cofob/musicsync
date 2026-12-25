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
        // The first one that is connected gives the state.
        readonly VideoGroup group;
        public Projector[] Receivers { get => group.Receivers; set => group.Receivers = value; }
        readonly Func<float[],long,long> audio;
        readonly System.Collections.Concurrent.ConcurrentQueue<long> deadlines = new();
        public readonly int Width;
        public readonly int Kilobits;
        readonly RenderPriority priority;
        /// Its frames go to the receiver. The one that it replaces stops with the first of them.
        public volatile bool Sending;
        public volatile Video? Replaces;
        public volatile string? Preset;
        /// The picture has built up, so that it can replace another one.
        public volatile bool Ready;
        const int Warmup = 24;
        public Video(Projector[] receivers,int width,int kilobits,RenderPriority priority,Func<float[],long,long> audio)
        {
            Kilobits = kilobits;
            this.priority = priority;
            group = new(receivers);
            this.audio = audio;
            Width = width;
            new Thread(Run) { IsBackground = true, Name = "MusicSync offscreen" }.Start();
        }
        public void Dispose() { stop.Cancel(); Replaces?.Dispose(); }
        void Send(byte[] frame,long at,bool key)
        {
            if (Sending && group.Send(Width,frame,at,key) && Replaces is { } old) { Replaces = null; old.Sending = false; old.Dispose(); }
        }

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
                int keys = priority == RenderPriority.Network ? 30 : 15;
                var info = new ProcessStartInfo(Device.FFmpeg) { UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true };
                info.Arguments = $"-nostdin -loglevel error -f rawvideo -pixel_format bgra -video_size {Width}x{height} " +
                    // FFmpeg's default is BT.601, but the receiver shows BT.709.
                    "-framerate 30 -i pipe:0 -an -vf scale=out_color_matrix=bt709:out_range=tv -pix_fmt yuv420p -c:v libx264 -threads 3 -preset veryfast -tune zerolatency " +
                    $"-profile:v baseline -crf {VideoRate.Quality(priority)} -maxrate {Kilobits}k -bufsize {Kilobits/2}k " +
                    $"-x264-params aud=1:repeat-headers=1:keyint={keys}:min-keyint={keys}:scenecut=0:" +
                    "colorprim=bt709:transfer=bt709:colormatrix=bt709:range=tv -flush_packets 1 -f h264 pipe:1";
                encoder = Process.Start(info) ?? throw new IOException("FFmpeg unavailable");
                SystemUsage.Encoders[encoder.Id] = 0;
                using var registration = cancel.Register(() => Kill(encoder));
                var reader = ReadFrames(encoder.StandardOutput.BaseStream,cancel);
                var pixels = new byte[Width*height*4];
                var samples = new float[4096];
                string? previous = null;
                (string,int,bool,TitleFont?) caption = ("",-1,false,null);
                double due = Projector.Moment;
                int drawn = 0;
                int lead = Receivers.Max(r => r.LeadMs), margin = lead;
                while (!cancel.IsCancellationRequested && Receivers.Any(r => r.CanStream))
                {
                    if (reader.IsCompleted) { reader.GetAwaiter().GetResult(); throw new IOException("Encoder stopped"); }
                    // Every picture has its own moment on an even grid, whatever Windows' timer (15.6 ms) does. The lead
                    // hides a late one, and the loop makes up for a short stall, so that no picture is missing.
                    double now = Projector.Moment;
                    if (due > now && cancel.WaitHandle.WaitOne((int)Math.Ceiling(due-now))) break;
                    if (now-due > 200) due = now;
                    double moment = due;
                    var receivers = Receivers;
                    var leader = receivers.FirstOrDefault(r => r.CanStream) ?? receivers[0];
                    due += leader.FrameMs(30);
                    var state = leader.State;
                    // Each change moves pictures to another refresh. The lead has room for a small one.
                    int wanted = receivers.Max(r => r.LeadMs);
                    if (wanted > lead+40 || wanted < lead-60) lead = wanted;
                    margin = Sending ? margin+Math.Clamp(lead-margin,-1,3) : (lead = wanted);
                    long at = receivers.All(r => r.VideoLead == 0) ? 0 : (long)Math.Round(moment+margin);
                    if (state.Playing)
                    {
                        long known = audio(samples,at);
                        if (known == 0 || Math.Abs(known-at) > 20) at = known;
                    }
                    else Array.Clear(samples);
                    var path = state.Mode == "milkdrop" ? Preset : null;
                    var classic = new Classic {
                        Mode = path != null ? 2 : state.Mode == "scope" ? 1 : 0,
                        Peaks = state.Peaks ? 1 : 0, Segmented = state.Segmented ? 1 : 0,
                        Limit = state.Limit ? 1 : 0, Palette = state.Palette, Falloff = (float)state.Falloff, Scale = 1
                    };
                    // The receiver shows the text itself above the spectrum and the oscilloscope.
                    if (path != null && caption != (state.Caption,state.Line,state.Wrap,state.Font))
                    {
                        caption = (state.Caption,state.Line,state.Wrap,state.Font);
                        UploadTitle(renderer,Width,height,new(state.Caption,state.CaptionSeconds),state.Wrap,state.Font);
                    }
                    int result = ms_render(renderer,Width,height,1,1,samples,path == previous ? null : path,
                        previous == null ? 0 : state.Blend,classic,pixels,0,state.Effect,moment/1000);
                    previous = path;
                    if (result < 0) throw NativeError(renderer);
                    if (result > 0) {
                        if (deadlines.Count > 60) throw new IOException("Encoder stalled");
                        deadlines.Enqueue(at);
                        encoder.StandardInput.BaseStream.Write(pixels);
                        if (++drawn == Warmup) Ready = true;
                    }
                }
            }
            catch (Exception ex)
            {
                if (!cancel.IsCancellationRequested) { Smoke.Trace("Video: "+ex.Message); foreach (var receiver in Receivers) receiver.VideoFailed(); }
            }
            finally
            {
                if (encoder != null) { SystemUsage.Encoders.TryRemove(encoder.Id,out _); Kill(encoder); encoder.Dispose(); }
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
            bool key = false;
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
                                Send(frame[..bytes],at,key);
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
    long ReadVideoStereo(float[] samples,long at)
    {
        if (at != 0 && Volatile.Read(ref mixer) is { } graph) return graph.ReadFuture(samples,at);
        ReadVisualStereo(samples);
        return 0; // Live loopback has no future samples.
    }

    int Scene(ProjectorLink link,string mode,PresetAsset? asset)
    {
        if (!link.Computes || link.Place == RenderPlace.Video && link.Display is { VideoShown: not 0 })
        {
            link.SceneSender?.Dispose();
            link.SceneSender = null;
            return 0;
        }
        link.SceneSender ??= new(link.Display,ReadVideoStereo);
        return mode == "milkdrop" && !link.SceneSender.Failed && !link.SceneSender.Blocks(asset) ? 1 : 0;
    }

    // The width of the video that replaces the own picture of these projectors now, or 0 while there is none or it is
    // not ready. They all get the same frames.
    int VideoWidth(Stream stream,ProjectorLink[] members,bool playing)
    {
        long now = Environment.TickCount64;
        if (playing) stream.Until = now + Math.Clamp(projection.Idle,0,600)*1000L;
        var priority = (RenderPriority)Math.Clamp(projection.Priority,0,3);
        var ready = members.Where(l => l.Place == RenderPlace.Video && l.Display.CanStream).ToArray();
        int wanted = 0;
        if (ready.Length > 0 && SamePicture)
        {
            if (now >= stream.NarrowUntil) stream.Narrowest = 1280;
            wanted = Math.Min(stream.Narrowest,!projection.Auto && projection.VideoWidth != 0 ? projection.VideoWidth : ProjectorAuto.VideoSize(quality,priority));
        }
        else if (ready.Length > 0) wanted = projection.Auto ? ready[0].Auto.Width : projection.VideoWidth;
        int width = wanted is 640 or 854 or 1280 && (playing || stream.Sender != null && now < stream.Until) ? wanted : 0;
        var receivers = ready.Select(l => l.Display).ToArray();
        if (width == 0)
        {
            stream.Next?.Dispose();
            stream.Next = null;
            // The projector shows the video until its own picture is ready.
            if (stream.Hold == 0) stream.Hold = now+15000;
            if (!playing || !members.Any(l => l.Display is { CanStream: true, VideoShown: not 0 }) || now >= stream.Hold) stream.Stop();
        }
        else
        {
            stream.Hold = 0;
            int kilobits = stream.Rate.Kilobits(projection.Bitrate,width,priority);
            bool overlap = receivers.All(r => r.Overlaps);
            if (stream.Sender?.Width == width && stream.Sender.Kilobits == kilobits) { stream.Next?.Dispose(); stream.Next = null; }
            else
            {
                if (stream.Next?.Width != width || stream.Next.Kilobits != kilobits)
                {
                    stream.Next?.Dispose();
                    stream.Next = new(receivers,width,kilobits,priority,ReadVideoStereo);
                }
                stream.Next.Preset = members[0].Rotation.Preset;
                if (stream.Next.Ready || !overlap)
                {
                    if (overlap) stream.Next.Replaces = stream.Sender;
                    else stream.Sender?.Dispose();
                    stream.Next.Sending = true;
                    (stream.Sender,stream.Next) = (stream.Next,null);
                }
            }
        }
        foreach (var link in members) link.Display.Streaming = (stream.Sender ?? stream.Next) != null;
        foreach (var sender in new[] { stream.Sender,stream.Next })
            if (sender != null)
            {
                sender.Preset = members[0].Rotation.Preset;
                if (receivers.Length > 0) sender.Receivers = receivers;
            }
        return width == 0 ? 0 : stream.Sender?.Width ?? 0;
    }
}
