using NAudio.Dsp;
using NAudio.Wave;
using System.Runtime.InteropServices;

namespace MusicSync;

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
    // Sound that the decoder has not reached yet. Collect a little before going on, so that it does not stutter.
    const int Refill = Deck.Hz/2;
    bool starved, silent;
    /// Nothing to play yet: the track is still being loaded at this position.
    public bool Buffering { get { lock (gate) return silent; } }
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
                silent = false;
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
            if (written < count && starved)
            {
                // An empty read would end the track. The song time stands still in this silence.
                buffer.AsSpan(start+written,count-written).Clear();
                written = count;
                if (!silent) foreach (var feed in feeds) feed.Restart();
                silent = true;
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
        starved = false;
        while (written+1 < count)
        {
            if (current.Ended || next != null && current.Time >= at+fade*current.Rate)
            {
                if (next == null) break;
                current = next;
                next = null;
                advanced = true;
            }
            bool mixing = next != null && current.Time >= at && fade > 0;
            int margin = silent ? Refill : 1;
            if (!current.Ready(margin) || mixing && !next!.Ready(margin)) { starved = true; break; }
            silent = false;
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
