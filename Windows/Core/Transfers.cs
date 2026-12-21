namespace MusicSync;

public record TransferRow(Song Song,bool Automatic,string State,long Bytes,long? Total,string? Problem);

// One queue per account. A manual request for a song already in an automatic
// batch promotes the existing job. Only the affected transfer is interrupted.
public sealed partial class Transfers
{
    sealed class Job(Song song,OfflineOptions options,bool automatic)
    {
        public readonly Song Song = song;
        public readonly OfflineOptions Options = options;
        public bool Automatic = automatic;
        public CancellationTokenSource? Running;
        public string? Problem;
        public long Bytes;
        public long? Total;
        public readonly TaskCompletionSource<string?> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    readonly object gate = new();
    readonly Dictionary<string,Job> jobs = [];
    readonly Library library;
    readonly Server server;
    readonly string file;
    readonly OfflineIndex index;
    int running;
    long revision;
    string? waiting;
    public long Revision => Interlocked.Read(ref revision);
    public string? Waiting { get { lock (gate) return waiting; } }
    public bool HasWork { get { lock (gate) return jobs.Count > 0; } }

    public Transfers(Library library,Server server)
    {
        this.library = library;
        this.server = server;
        file = Path.Combine(library.Folder,"offline.json");
        index = OfflineIndex.Load(file);
    }

    void Changed() => Interlocked.Increment(ref revision);

    public TransferRow[] Snapshot()
    {
        lock (gate) return jobs.Values.OrderBy(j => j.Problem != null ? 3 : j.Running != null ? 0 : j.Automatic ? 2 : 1)
            .Select(j => new TransferRow(j.Song,j.Automatic,j.Problem != null ? "Failed" : j.Running != null ?
                "Downloading" : j.Automatic && waiting != null ? waiting : "Queued",j.Bytes,j.Total,j.Problem)).ToArray();
    }

    public void SetWait(string? reason)
    {
        lock (gate)
        {
            if (waiting == reason) return;
            waiting = reason;
            if (reason != null)
                foreach (var job in jobs.Values.Where(j => j.Automatic)) job.Running?.Cancel();
            Changed();
            Pump();
        }
    }

    public void Cancel(string? id = null)
    {
        lock (gate)
        {
            foreach (var key in id != null ? [id] : jobs.Keys.ToArray()) Stop(key);
            Pump();
        }
    }

    void Stop(string key)
    {
        if (!jobs.Remove(key,out var job)) return;
        job.Running?.Cancel();
        job.Done.TrySetResult("Cancelled");
        Changed();
    }

    public void Retry(OfflineOptions options,string? id = null)
    {
        lock (gate)
        {
            foreach (var job in jobs.Values.Where(j => j.Problem != null && (id == null || j.Song.Id == id)).ToArray())
                Enqueue(job.Song,options,job.Automatic);
            Pump();
        }
    }

    Task<string?> Enqueue(Song song,OfflineOptions options,bool automatic)
    {
        if (jobs.TryGetValue(song.Id,out var prior))
        {
            if (prior.Problem == null)
            {
                if (!automatic) prior.Automatic = false;
                return prior.Done.Task;
            }
            jobs.Remove(song.Id);
        }
        if (File.Exists(library.FileFor(song))) return Task.FromResult<string?>(null);
        var job = new Job(song,options,automatic);
        jobs.Add(song.Id,job);
        Changed();
        return job.Done.Task;
    }

    public async Task Fetch(IEnumerable<Song> selection,IProgress<string>? progress,OfflineOptions options)
    {
        var tracks = selection.DistinctBy(s => s.Id).ToArray();
        Task<string?>[] work;
        lock (gate)
        {
            foreach (var song in tracks)
            {
                index.Known[song.Id] = song;
                index.Managed.Remove(song.Id);
            }
            Save();
            work = tracks.Select(s => Enqueue(s,options,false)).ToArray();
            Pump();
        }
        int count = 0;
        var results = await Task.WhenAll(work.Select(async task =>
        {
            var issue = await task.ConfigureAwait(false);
            if (issue == null) progress?.Report($"Downloaded {Interlocked.Increment(ref count)} of {tracks.Length}");
            return issue;
        })).ConfigureAwait(false);
        if (results.FirstOrDefault(e => e != null && e != "Cancelled") is string problem) throw new IOException(problem);
        if (results.Contains("Cancelled")) throw new OperationCanceledException();
        progress?.Report("Downloads complete");
    }

    void Pump()
    {
        while (running < 3)
        {
            Job? next = null;
            foreach (var job in jobs.Values)
            {
                if (job.Running != null || job.Problem != null) continue;
                if (!job.Automatic) { next = job; break; }
                if (waiting == null) next ??= job;
            }
            if (next == null) break;
            running++;
            var source = next.Running = new CancellationTokenSource();
            _ = Task.Run(() => Download(next,source));
        }
    }

    async Task Download(Job job,CancellationTokenSource source)
    {
        var token = source.Token;
        string? error = null;
        bool saved = false;
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    await library.Download(server,job.Song,job.Options,token,progress:(received,total) =>
                    {
                        lock (gate) { job.Bytes = received; job.Total = total; }
                    }).ConfigureAwait(false);
                    saved = true;
                    break;
                }
                catch (HttpRequestException ex) when (attempt < 2 && (ex.StatusCode == null || (int)ex.StatusCode >= 500))
                { await Task.Delay(TimeSpan.FromSeconds(1 << attempt),token).ConfigureAwait(false); }
            }
            await library.CacheCover(server,job.Song,token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!saved) error = ex.Message; }
        lock (gate)
        {
            running--;
            job.Running = null;
            if (jobs.GetValueOrDefault(job.Song.Id) == job)
            {
                if (saved || !token.IsCancellationRequested)
                {
                    job.Problem = error;
                    if (error == null) jobs.Remove(job.Song.Id);
                    job.Done.TrySetResult(error);
                }
                else { job.Bytes = 0; job.Total = null; } // Suspended. Pump resumes when conditions allow.
            }
            source.Dispose();
            Changed();
            Pump();
        }
    }
}
