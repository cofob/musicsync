using NAudio.Dsp;
using NAudio.Wave;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MusicSync;

public sealed class Deck(float[] samples, float gain)
{
    public const int Hz = 44100;
    public double Frame;
    public double Rate = 1;
    public int Length => samples.Length / 2;
    public double Time => Frame / Hz;
    public double Duration => (double)Length / Hz;
    readonly double[] fallback = Analyze(samples);
    readonly object analysisLock = new();
    volatile TrackAnalysis? track;
    public double[] Analysis => track?.Mixing ?? fallback;

    // Reuse a decoded deck for automatic mixing and section changes.
    // Called exclusively on a background worker, never on the audio thread.
    public TrackAnalysis? AnalyzeTrack(TrackAnalysis? cached = null)
    {
        if (Duration > TrackAnalysis.MaxSeconds) return null;
        lock (analysisLock)
        {
            if (track != null) return track;
            if (cached != null) return track = cached;
            var mono = new float[Length / 4];
            for (int i=0; i<mono.Length; i++)
            {
                float sum = 0;
                for (int k=0;k<8;k++) sum += samples[8*i+k];
                mono[i] = sum*.125f;
            }
            return track = TrackAnalysis.FromMono(mono);
        }
    }

    public static async Task<Deck> Decode(string file, float gain, CancellationToken token)
        => new(await ReadAudio(file,2,Hz,256*1024*1024,token).ConfigureAwait(false),gain);

    internal static async Task<float[]> ReadAudio(string file,int channels,int rate,int maxBytes,CancellationToken token)
    {
        var info = new ProcessStartInfo(Device.FFmpeg) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var arg in new[] { "-nostdin","-v","error","-protocol_whitelist","file,pipe","-i",file,
            "-map","0:a:0","-ac",channels.ToString(),"-ar",rate.ToString(),"-f","f32le","pipe:1" })
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        try
        {
            using var bytes = new MemoryStream();
            var buffer = new byte[65536];
            while (true)
            {
                int n = await process.StandardOutput.BaseStream.ReadAsync(buffer,token);
                if (n == 0) break;
                if (bytes.Length + n > maxBytes) throw new IOException("Track exceeds the audio decoding limit.");
                bytes.Write(buffer,0,n);
            }
            await process.WaitForExitAsync(token);
            if (process.ExitCode != 0 || bytes.Length < 8) throw new InvalidDataException("Unable to decode audio.");
            return MemoryMarshal.Cast<byte,float>(bytes.GetBuffer().AsSpan(0,(int)bytes.Length)).ToArray();
        }
        finally { if (!process.HasExited) process.Kill(); }
    }

    // Estimate beat phase from positive energy changes in 10 ms windows.
    static double[] Analyze(float[] audio)
    {
        const int stride = Hz * 2 / 100;
        var onset = new double[audio.Length / stride];
        double prev = 0, energy = 0, duration = audio.Length / (Hz * 2.0);
        int start = -1, end = 0;
        for (int i = 0; i < onset.Length; i++)
        {
            double power = 0;
            for (int j = i*stride; j < (i+1)*stride; j++) power += audio[j]*audio[j];
            if (power > .001) { if (start < 0) start = i; end = i+1; }
            onset[i] = Math.Max(0,Math.Sqrt(power)-prev);
            energy += onset[i]*onset[i];
            prev = Math.Sqrt(power);
        }
        double best = 0, bpm = 120, phase = 0;
        for (int lag = 33; lag <= 86 && energy > 0; lag++)
        {
            double sum = 0;
            for (int i = lag; i < onset.Length; i++) sum += onset[i]*onset[i-lag];
            if (sum <= best) continue;
            best = sum;
            bpm = 6000.0/lag;
            double[] bars = new double[lag*4];
            for (int i = 0; i < onset.Length; i++) bars[i%bars.Length] += onset[i];
            phase = Array.IndexOf(bars,bars.Max())*.01;
        }
        double first = Math.Max(0,start)*.01, last = end > 0 ? end*.01 : duration;
        return [duration, first,last,Math.Min(first+8,last),Math.Max(first,last-8),bpm,phase,best/Math.Max(energy,1e-10)];
    }

    public float Sample(int channel)
    {
        int i = (int)Frame;
        if (i >= Length) return 0;
        int offset = i*2+channel;
        var a = samples[offset];
        return gain * (i+1 == Length ? a : a + (samples[offset+2]-a)*(float)(Frame-i));
    }
}

public sealed class Mixer(Deck first) : ISampleProvider
{
    [DllImport("MusicSyncCore", EntryPoint="ms_transition_v1", CallingConvention=CallingConvention.Cdecl)]
    static extern int Plan(double[] input, double rate, [Out] double[] output);

    public static readonly int[] Bands = [31,62,125,250,500,1000,2000,4000,8000,16000];
    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Deck.Hz,2);
    public volatile float Volume = 1;
    float equalizerGain = 1;
    double speed = 1;
    public double Speed
    {
        get { lock (gate) return speed; }
        set { lock (gate) speed = double.IsFinite(value) ? Math.Clamp(value,.5,2) : 1; }
    }
    /// The projectors that get the sound, all for the same moment.
    public Projector[] Displays { get => displays; set => displays = value; }
    volatile Projector[] displays = [];
    public volatile bool ProjectorOnly;
    long submitted;
    // Each projector has its own packets, because one can reconnect while the others go on.
    sealed class Feed(Projector projector)
    {
        public readonly Projector Projector = projector;
        public readonly float[] Packet = new float[1764];
        public int Filled, Generation = -1;
        public long Stamp, Start;
        public void Restart() { Stamp += 48000; Filled = 0; }
    }
    Feed[] feeds = [];
    // The device clock advances independently of song time, seeks and tempo.
    public Func<double>? OutputMilliseconds { get; set; }
    readonly float[] ahead = new float[2*Deck.Hz];
    long pendingAt;
    int pending;
    int prefetch;
    public event Action? Advanced;
    readonly object gate = new();
    readonly float[] waveform = new float[4096];
    int head;
    Deck current = first;
    Deck? next;
    double at, fade, offset;
    BiQuadFilter[][] filters = [[],[]];

    public Deck Active { get { lock (gate) return current; } }
    public bool IsMixing { get { lock (gate) return next != null && current.Time >= at && fade > 0; } }
    public double Duration { get { lock (gate) return current.Duration; } }
    public double Position
    {
        get { lock (gate) return Math.Max(0,current.Time-pending*speed*current.Rate/(2*Deck.Hz)); }
        set
        {
            lock (gate)
            {
                current.Frame = Math.Clamp(value*Deck.Hz,0,current.Length);
                pending = prefetch = 0;
                foreach (var feed in feeds) feed.Restart();
                if (next != null) next.Frame = offset * Deck.Hz;
            }
        }
    }

    public void Equalize(float[] levels,double preamp = 0)
    {
        if (levels.Length != 0 && levels.Length != Bands.Length) throw new ArgumentException("Expected 10 bands.");
        BiQuadFilter[][] updated = levels.Length == 0 ? [[],[]] : Enumerable.Range(0,2).Select(_ => Bands.Select((hz,i) =>
            BiQuadFilter.PeakingEQ(Deck.Hz,hz,1.4f,Math.Clamp(levels[i],-12,12))).ToArray()).ToArray();
        lock (gate)
        {
            filters = updated;
            equalizerGain = (float)Math.Pow(10,Math.Clamp(preamp,-12,12)/20);
        }
    }

    public void ClearPrepared()
    {
        lock (gate) next = null;
    }

    public void Prepare(Deck incoming, double seconds, bool autoMix)
    {
        var plan = new double[4];
        if (autoMix && Plan([..current.Analysis, ..incoming.Analysis],current.Rate,plan) == 1)
        {
            incoming.Rate = plan[3];
            incoming.Frame = plan[1]*Deck.Hz;
        }
        else
        {
            plan[2] = Math.Min(seconds, Math.Min(current.Duration/current.Rate,incoming.Duration)/2);
            plan[0] = current.Duration - plan[2]*current.Rate;
        }
        lock (gate)
        {
            at = plan[0];
            offset = plan[1];
            fade = plan[2];
            next = incoming;
        }
    }

    public int Read(float[] buffer,int start,int count)
    {
        bool advanced = false;
        int written;
        lock (gate)
        {
            var projectors = displays;
            if (!projectors.SequenceEqual(feeds.Select(f => f.Projector)))
                feeds = projectors.Select(p => feeds.FirstOrDefault(f => f.Projector == p) ?? new Feed(p)).ToArray();
            // Read ahead for the slowest one. Every packet has its own time, so that all play together.
            int lead = -1;
            foreach (var p in projectors) if (p.Synchronized) lead = Math.Max(lead,p.LeadMs);
            double queued = 0;
            if (lead >= 0)
            {
                if (OutputMilliseconds != null)
                {
                    try {
                        double difference = submitted * 1000.0 / Deck.Hz - OutputMilliseconds();
                        if (double.IsFinite(difference) && difference is >= -10 and <= 250)
                            queued = Math.Max(0,difference);
                    }
                    catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
                }
                // Read ahead once, then retain that margin. Never discard local
                // samples when the network gets faster or the receiver leaves.
                int target = Math.Clamp((int)(lead + 20 - queued),0,660);
                prefetch = Math.Max(prefetch,2*(target*Deck.Hz/1000));
            }
            else prefetch = 0;
            long first = Projector.Clock + (long)Math.Round(queued);
            foreach (var feed in feeds)
            {
                int revision = feed.Projector.Generation;
                if (feed.Generation == revision) continue;
                feed.Generation = revision;
                feed.Restart();
                if (feed.Projector.Synchronized && pending > 0) Forward(feed,ahead.AsSpan(0,pending),first);
            }
            if (pending == 0 && prefetch == 0)
                written = Mix(buffer,start,count,first,ref advanced);
            else
            {
                int need = Math.Min(count+prefetch,ahead.Length);
                if (need > pending)
                    pending += Mix(ahead,pending,need-pending,first+pending*500L/Deck.Hz,ref advanced);
                written = Math.Min(pending,count);
                // NAudio can overlay float samples on a byte[] via WaveBuffer.
                // Work in samples even when the underlying array is byte-backed.
                ahead.AsSpan(0,written).CopyTo(buffer.AsSpan(start,written));
                pending -= written;
                Array.Copy(ahead,written,ahead,0,pending);
            }
            // The local visualizer must not see the projector's look-ahead.
            for (int i=0;i<written;i++) waveform[head++ & 4095] = buffer[start+i];
            pendingAt = first + written*500L/Deck.Hz;
            submitted += written/2;
            if (ProjectorOnly && projectors.Any(p => p.Audible)) buffer.AsSpan(start,written).Clear();
        }
        if (advanced) Advanced?.Invoke();
        return written;
    }

    int Mix(float[] buffer,int start,int count,long first,ref bool advanced)
    {
        int written = 0;
        while (written+1 < count)
        {
            if (current.Frame >= current.Length || next != null && current.Time >= at+fade*current.Rate)
            {
                if (next == null) break;
                current = next;
                next = null;
                advanced = true;
            }
            bool mixing = next != null && current.Time >= at && fade > 0;
            var angle = mixing ? (current.Time-at)/current.Rate/fade*Math.PI/2 : 0;
            for (int c = 0; c < 2; c++)
            {
                var x = current.Sample(c);
                if (mixing) x = (float)(x*Math.Cos(angle)+next!.Sample(c)*Math.Sin(angle));
                foreach (var filter in filters[c]) x = filter.Transform(x);
                buffer[start+written++] = Math.Clamp(x*Volume*equalizerGain,-1,1);
            }
            current.Frame += current.Rate*speed;
            if (mixing) next!.Frame += next.Rate*speed;
        }
        foreach (var feed in feeds) Forward(feed,buffer.AsSpan(start,written),first);
        return written;
    }

    static void Forward(Feed feed,ReadOnlySpan<float> data,long first)
    {
        if (!feed.Projector.Connected || !feed.Projector.State.Playing) return;
        int offset = 0;
        while (offset < data.Length)
        {
            if (feed.Filled == 0) feed.Start = first+offset*500L/Deck.Hz;
            int n = Math.Min(feed.Packet.Length-feed.Filled,data.Length-offset);
            data.Slice(offset,n).CopyTo(feed.Packet.AsSpan(feed.Filled));
            offset += n;
            feed.Filled += n;
            if (feed.Filled < feed.Packet.Length) break;
            feed.Projector.Push(feed.Packet,feed.Stamp,feed.Start);
            feed.Stamp += 960;
            feed.Filled = 0;
        }
    }

    // Snapshot audio that WASAPI will play at the requested instant, without consuming it.
    public long ReadFuture(float[] samples,long at)
    {
        if (samples.Length != waveform.Length) throw new ArgumentException("Expected 2048 stereo frames.");
        lock (gate)
        {
            int end = 2*(int)Math.Clamp((at-pendingAt)*Deck.Hz/1000,0,pending/2);
            int history = Math.Max(0,samples.Length-end);
            for (int i=0;i<history;i++) samples[i] = waveform[(head-history+i)&4095];
            ahead.AsSpan(Math.Max(0,end-samples.Length),samples.Length-history).CopyTo(samples.AsSpan(history));
            return pendingAt+end*500L/Deck.Hz;
        }
    }

    public void ReadStereo(float[] samples)
    {
        if (samples.Length != waveform.Length) throw new ArgumentException("Expected 2048 stereo frames.");
        lock (gate)
        {
            int first = head & 4095;
            waveform.AsSpan(first).CopyTo(samples);
            waveform.AsSpan(0,first).CopyTo(samples.AsSpan(waveform.Length-first));
        }
    }

    public float[] Visual(bool spectrum)
    {
        var samples = new float[4096];
        ReadStereo(samples);
        return Mono(samples,spectrum);
    }

    public static float[] Mono(float[] samples,bool spectrum)
    {
        var block = new float[2048];
        for (int i=0; i<block.Length; i++) block[i] = (samples[i*2]+samples[i*2+1])*.5f;
        return spectrum ? Spectrum(block) : block;
    }

    public static float[] Spectrum(float[] block)
    {
        if (block.Length != 2048) throw new ArgumentException("Expected 2048 audio samples.");
        var fft = new Complex[block.Length];
        for (int i = 0; i < block.Length; i++)
            fft[i].X = block[i]*(float)FastFourierTransform.HannWindow(i,block.Length);
        FastFourierTransform.FFT(true,11,fft);
        return fft.Take(1024).Select(bin => MathF.Sqrt(bin.X*bin.X+bin.Y*bin.Y)).ToArray();
    }
}
