using MusicSync;
using System.Net;

static class DownloadTest
{
    sealed class Audio : HttpMessageHandler
    {
        public int Count, Active, Peak;
        public bool Fail;
        public TaskCompletionSource Block = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken cancel)
        {
            Interlocked.Increment(ref Count);
            int next = Interlocked.Increment(ref Active);
            lock (this) Peak = Math.Max(next,Peak);
            try
            {
                await Block.Task.WaitAsync(cancel);
                return new(Fail ? HttpStatusCode.Forbidden : HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[197000]) };
            }
            finally { Interlocked.Decrement(ref Active); }
        }
    }

    static async Task Wait(Func<bool> done,string reason)
    {
        for (int i=0;i<200;i++) { if (done()) return; await Task.Delay(20); }
        throw new Exception(reason);
    }
    static void Check(bool success,string error) { if (!success) throw new Exception(error); }

    public static async Task Run(string root)
    {
        var stub = new Audio();
        var account = new Server("https://example.org","test","",new HttpClient(stub));
        var db = new Library(root,account);
        var queue = new Transfers(db,account);
        var tracks = Enumerable.Range(1,7).Select(i => new Song("dl"+i,"Song "+i,Favorite:true,Size:197000,Suffix:"mp3")).ToArray();
        var rules = new OfflineRules { Favorites = new(true), MostPlayed = new(true), MostPlayedCount = 1 };
        Check(rules.Wait(true,true,true,false) != null && rules.Wait(true,false,false,true) != null &&
            rules.Wait(true,false,true,false) == null && (rules with { PowerOnly = true }).Wait(true,false,false,false) != null,"Smart conditions");
        var choice = (rules with { BudgetGB = .001 }).Select(new() { ["favorites"] = ["a","b","a"],["mostPlayed"] = ["b"] },
            new() { ["a"] = 900000, ["b"] = 850000 },new() { ["b"] = 1 },null,0);
        Check(choice["favorites"].SequenceEqual(["b"]) && choice["mostPlayed"].SequenceEqual(["b"]),"Swift per-rule and global budgets");
        queue.Configure(rules);
        File.WriteAllText(db.OriginalFor(tracks[0]),"original");
        void RunPlan() => queue.Refresh(tracks,[],[],[],default,null,CancellationToken.None);
        queue.SetWait("Paused");
        RunPlan();
        Check(queue.Snapshot().Length == 6 && queue.Snapshot().All(j => j.State == "Paused") && stub.Count == 0,"Smart wait");
        var one = queue.Pin("album:first","First",[tracks[1],tracks[1]],default);
        var two = queue.Fetch([tracks[1]],null,default);
        await Wait(() => stub.Count == 1,"Manual priority");
        queue.SetWait(null);
        await Wait(() => stub.Active == 3,"Parallel limit");
        queue.SetWait("Paused");
        await Wait(() => stub.Active == 1,"Automatic transfers did not suspend");
        stub.Block.SetResult();
        await Task.WhenAll(one,two).WaitAsync(TimeSpan.FromSeconds(4));
        Check(stub.Count == 3 && queue.Snapshot().Length == 5 && db.Measure().Songs == 2,"Dedup and promotion");
        queue.SetWait(null);
        await Wait(() => !queue.HasWork,"Transfers did not resume");
        Check(stub.Peak == 3 && db.Measure().Songs == 7,"Concurrency");
        queue = new Transfers(db,account);
        Check(queue.Rows(tracks).Count(r => r.ByUser) == 2 && queue.Pinned("album:first"),"Persistent ownership");
        queue.Configure(new());
        RunPlan();
        Check(db.Measure().Songs == 2 && File.ReadAllText(db.OriginalFor(tracks[0])) == "original" &&
            File.Exists(db.FileFor(tracks[1])),"Only retire files created by rules");
        stub.Fail = true;
        try { await queue.Fetch([tracks[3]],null,default); throw new Exception("HTTP failure ignored"); }
        catch (IOException) { }
        Check(queue.Snapshot().Single().Problem != null,"Failed row");
        stub.Fail = false;
        queue.Retry(default);
        await Wait(() => !queue.HasWork,"Retry");
        stub.Block = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var batch = queue.Fetch([tracks[4],tracks[5]],null,default);
        await Wait(() => stub.Active == 2,"Two downloads");
        queue.Cancel(tracks[4].Id);
        stub.Block.SetResult();
        try { await batch; throw new Exception("Cancellation ignored"); }
        catch (OperationCanceledException) { }
        await Wait(() => stub.Active == 0,"Still transferring");
        Check(!File.Exists(db.FileFor(tracks[4])) && File.Exists(db.FileFor(tracks[5])) &&
            !Directory.EnumerateFiles(db.Folder,"*.part").Any(),"Per-track cancellation");
        Console.WriteLine("Passed smart budgets, retirement, manual promotion, deduplication, pause, resume, retry and cancellation.");
    }
}
