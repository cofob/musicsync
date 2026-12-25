using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MusicSync;

// Stereo sound of one track. It can play while the rest is still being decoded:
// one worker appends, and the audio thread reads only what is already published.
public sealed class Deck
{
    public const int Hz = 44100;
    const int BlockFrames = 32768, Bytes = 2*sizeof(float), MaxBytes = 256*1024*1024;
    /// Passes every downloaded block on and returns when the whole file is on disk.
    public delegate Task Download(Func<ReadOnlyMemory<byte>,Task> received);

    readonly float[]?[] blocks;
    readonly float gain;
    readonly int expected;
    readonly TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly object gate = new(), analysis = new();
    readonly List<(int Frames,TaskCompletionSource Ready)> waiting = [];
    volatile int available;
    volatile bool complete;
    double[]? basic;
    volatile TrackAnalysis? track;

    public double Frame;
    public double Rate = 1;
    /// The length is an estimate until the last sample is decoded.
    public int Length => complete ? available : Math.Max(available,expected);
    public double Time => Frame / Hz;
    public double Duration => (double)Length / Hz;
    /// Ends with the last sample, or fails with the reason why the rest is missing.
    public Task Completed => finished.Task;
    public Exception? Failure { get; private set; }

    public Deck(float[] samples,float gain)
    {
        this.gain = gain;
        blocks = new float[samples.Length/(2*BlockFrames)+1][];
        Append(samples);
        Finish(null);
    }

    Deck(double seconds,float gain)
    {
        this.gain = gain;
        blocks = new float[MaxBytes/(BlockFrames*Bytes)][];
        expected = (int)(Math.Max(0,seconds)*Hz);
    }

    public bool Ended => complete && Frame >= available;
    /// True if the next frames can be read, or if no more will come.
    public bool Ready(int frames) => complete || available - Frame > frames;

    void Append(ReadOnlySpan<float> samples)
    {
        int frames = available;
        while (samples.Length > 1)
        {
            int index = frames/BlockFrames, offset = frames%BlockFrames;
            if (index >= blocks.Length) throw new IOException("Track exceeds the audio decoding limit.");
            int n = Math.Min(samples.Length/2,BlockFrames-offset);
            samples[..(2*n)].CopyTo((blocks[index] ??= new float[2*BlockFrames]).AsSpan(2*offset));
            samples = samples[(2*n)..];
            available = frames += n;
        }
        Notify();
    }

    void Notify()
    {
        lock (gate)
            for (int i=waiting.Count-1;i>=0;i--)
                if (complete || available >= waiting[i].Frames)
                {
                    waiting[i].Ready.TrySetResult();
                    waiting.RemoveAt(i);
                }
    }

    void Finish(Exception? error)
    {
        Failure = error;
        complete = true;
        Notify();
        if (error == null) finished.TrySetResult();
        else
        {
            finished.TrySetException(error);
            _ = finished.Task.Exception;
        }
    }

    /// Waits until the sound up to this time is decoded. It throws only if there is nothing to play there.
    public async Task Buffered(double seconds,CancellationToken token)
    {
        int frames = (int)Math.Min(seconds*Hz,int.MaxValue);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate) waiting.Add((frames,ready));
        Notify();
        await ready.Task.WaitAsync(token).ConfigureAwait(false);
        if (Failure != null && available < frames) throw new InvalidDataException(Failure.Message,Failure);
    }

    public static async Task<Deck> Decode(string file,float gain,CancellationToken token)
    {
        var deck = Open(file,0,gain,token);
        await deck.Completed.ConfigureAwait(false);
        return deck;
    }

    /// Starts to decode and returns at once. With a download, the file is a temporary one:
    /// its bytes go to the decoder as they arrive, and it is deleted at the end.
    public static Deck Open(string file,double seconds,float gain,CancellationToken token,Download? download = null)
    {
        if (seconds*Hz*Bytes > MaxBytes) throw new IOException("Track exceeds the audio decoding limit.");
        var deck = new Deck(seconds,gain);
        _ = Task.Run(async () =>
        {
            Exception? error = null;
            try { await (download == null ? deck.Fill(file,token) : deck.Fill(file,download,token)).ConfigureAwait(false); }
            catch (Exception ex) { error = ex; }
            if (download != null)
            {
                try { File.Delete(file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            deck.Finish(error);
        },CancellationToken.None);
        return deck;
    }

    // Continues after the sound that is already here. The complete file also tells the exact end:
    // the decoder cannot cut the padding of an MP3 while it does not know the size of the file.
    async Task Fill(string file,CancellationToken token)
    {
        long skip = (long)available*Bytes, total = 0;
        await Read(file,2,Hz,null,block =>
        {
            total += block.Length;
            int drop = (int)Math.Min(skip,block.Length);
            skip -= drop;
            Append(MemoryMarshal.Cast<byte,float>(block.Span[drop..]));
        },token).ConfigureAwait(false);
        if (total == 0) throw new InvalidDataException("Unable to decode audio.");
        available = (int)(total/Bytes);
    }

    async Task Fill(string file,Download download,CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var opened = new TaskCompletionSource<Stream>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool piped = true;
        var decoding = Task.Run(() => Read("pipe:0",2,Hz,opened,block => Append(MemoryMarshal.Cast<byte,float>(block.Span)),stop.Token),CancellationToken.None);
        _ = decoding.ContinueWith(t => { opened.TrySetException(t.Exception!); _ = opened.Task.Exception; },
            CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted,TaskScheduler.Default);
        try
        {
            await download(async block =>
            {
                var input = await opened.Task.ConfigureAwait(false);
                if (!piped) return;
                // Some files cannot be decoded in order. Go on with the download and read them from the disk.
                try { await input.WriteAsync(block,token).ConfigureAwait(false); }
                catch (IOException) when (!Full) { piped = false; }
            }).ConfigureAwait(false);
            try { await (await opened.Task.ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false); }
            catch (IOException) { piped = false; }
        }
        catch
        {
            stop.Cancel();
            try { await decoding.ConfigureAwait(false); } catch (Exception) { }
            throw;
        }
        try { await decoding.ConfigureAwait(false); }
        catch (Exception ex) when (ex is InvalidDataException or IOException && !token.IsCancellationRequested && !Full) { piped = false; }
        try { await Fill(file,token).ConfigureAwait(false); }
        catch (InvalidDataException) when (piped && available > 0) { }
    }

    bool Full => available >= blocks.Length*BlockFrames;

    internal static async Task<float[]> ReadAudio(string file,int channels,int rate,int maxBytes,CancellationToken token)
    {
        using var bytes = new MemoryStream();
        await Read(file,channels,rate,null,block =>
        {
            if (bytes.Length + block.Length > maxBytes) throw new IOException("Track exceeds the audio decoding limit.");
            bytes.Write(block.Span);
        },token).ConfigureAwait(false);
        if (bytes.Length < 8) throw new InvalidDataException("Unable to decode audio.");
        return MemoryMarshal.Cast<byte,float>(bytes.GetBuffer().AsSpan(0,(int)bytes.Length)).ToArray();
    }

    // Hands over whole frames only.
    static async Task Read(string file,int channels,int rate,TaskCompletionSource<Stream>? input,
        Action<ReadOnlyMemory<byte>> sound,CancellationToken token)
    {
        var info = new ProcessStartInfo(Device.FFmpeg) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = input != null };
        foreach (var arg in new[] { "-nostdin","-v","error","-protocol_whitelist","file,pipe","-i",file,
            "-map","0:a:0","-ac",channels.ToString(),"-ar",rate.ToString(),"-f","f32le","pipe:1" })
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        try
        {
            input?.TrySetResult(process.StandardInput.BaseStream);
            var buffer = new byte[65536];
            int frame = channels*sizeof(float), kept = 0;
            while (true)
            {
                int n = await process.StandardOutput.BaseStream.ReadAsync(buffer.AsMemory(kept),token).ConfigureAwait(false);
                if (n == 0) break;
                int whole = (kept+n)/frame*frame;
                sound(buffer.AsMemory(0,whole));
                kept += n-whole;
                buffer.AsSpan(whole,kept).CopyTo(buffer);
            }
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new InvalidDataException("Unable to decode audio.");
        }
        finally { if (!process.HasExited) process.Kill(); }
    }

    public double[] Analysis
    {
        get
        {
            if (track is { } known) return known.Mixing;
            if (!complete) return Analyze();
            lock (analysis) return basic ??= Analyze();
        }
    }

    // Reuse a decoded deck for automatic mixing and section changes.
    // Called exclusively on a background worker, never on the audio thread.
    public TrackAnalysis? AnalyzeTrack(TrackAnalysis? cached = null)
    {
        if (Duration > TrackAnalysis.MaxSeconds) return null;
        lock (analysis)
        {
            if (track != null) return track;
            if (cached != null) return track = cached;
            if (!complete) throw new InvalidOperationException("The track is still being decoded.");
            var mono = new float[available/4];
            for (int i=0; i<mono.Length; i++)
            {
                var block = blocks[i*4/BlockFrames]!;
                int start = i*4%BlockFrames*2;
                float sum = 0;
                for (int k=0;k<8;k++) sum += block[start+k];
                mono[i] = sum*.125f;
            }
            return track = TrackAnalysis.FromMono(mono);
        }
    }

    // Estimate beat phase from positive energy changes in 10 ms windows.
    double[] Analyze()
    {
        const int stride = Hz / 100;
        int length = available;
        var onset = new double[length / stride];
        double prev = 0, energy = 0, duration = length / (double)Hz;
        int start = -1, end = 0;
        for (int i = 0; i < onset.Length; i++)
        {
            double power = 0;
            for (int j = i*stride; j < (i+1)*stride; j++)
            {
                var block = blocks[j/BlockFrames]!;
                int offset = j%BlockFrames*2;
                power += block[offset]*block[offset];
                power += block[offset+1]*block[offset+1];
            }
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

    // The caller has checked Ready, so frame i is published.
    public float Sample(int channel)
    {
        int i = (int)Frame, length = available;
        if (i >= length) return 0;
        var a = blocks[i/BlockFrames]![i%BlockFrames*2+channel];
        if (i+1 >= length) return gain*a;
        var b = blocks[(i+1)/BlockFrames]![(i+1)%BlockFrames*2+channel];
        return gain * (a + (b-a)*(float)(Frame-i));
    }
}
