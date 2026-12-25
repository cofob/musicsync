using System.Diagnostics;
using MusicSync;

// Playback starts while the file is still arriving, and the sound is the same as from the complete file.
static class DeckTest
{
    static void Check(bool value,string name) { if (!value) throw new Exception("Deck: "+name); }

    static void FFmpeg(params string[] args)
    {
        var info = new ProcessStartInfo(Device.FFmpeg) { UseShellExecute = false,CreateNoWindow = true };
        foreach (var arg in args.Prepend("-y").Prepend("error").Prepend("-v")) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        process.WaitForExit();
        Check(process.ExitCode == 0,string.Join(" ",args));
    }

    static float[] Rest(Mixer mixer)
    {
        var sound = new List<float>();
        var block = new float[4410];
        while (mixer.Read(block,0,block.Length) is int n and > 0) sound.AddRange(block.AsSpan(0,n));
        return [..sound];
    }

    // Sends the first part, waits for the caller, then sends the rest.
    static Deck Slow(string source,string temporary,double share,Task proceed,bool lose = false) =>
        Deck.Open(temporary,30,1,CancellationToken.None,async received =>
        {
            var bytes = await File.ReadAllBytesAsync(source);
            int first = (int)(bytes.Length*share);
            await using var file = File.Create(temporary);
            foreach (var part in new[] { bytes[..first],bytes[first..] })
            {
                await file.WriteAsync(part);
                await file.FlushAsync();
                foreach (var block in part.Chunk(20000)) await received(block);
                await proceed;
                if (lose) throw new IOException("Connection lost");
            }
        });

    public static async Task Run(string root)
    {
        string At(string name) => Path.Combine(root,"deck-"+name);
        FFmpeg("-f","lavfi","-i","aevalsrc=0.4*sin(2*PI*(200+20*t)*t)|0.3*sin(2*PI*330*t):s=44100:d=30",At("a.flac"));
        FFmpeg("-i",At("a.flac"),"-b:a","192k",At("a.mp3"));
        FFmpeg("-i",At("a.flac"),"-c:a","aac","-f","adts",At("a.aac"));
        FFmpeg("-i",At("a.flac"),"-c:a","aac",At("a.m4a"));
        FFmpeg("-i",At("a.flac"),"-c:a","libopus",At("a.opus"));
        foreach (var name in new[] { "a.flac","a.mp3","a.aac","a.m4a","a.opus" })
        {
            var whole = Rest(new Mixer(await Deck.Decode(At(name),1,CancellationToken.None)));
            Check(Math.Abs(whole.Length/2/(double)Deck.Hz-30) < .2,name+" length");
            var proceed = new TaskCompletionSource();
            var deck = Slow(At(name),At("part.tmp"),.5,proceed.Task);
            // The index of this M4A is at its end, so it plays only from the complete file.
            bool early = name != "a.m4a";
            if (early)
            {
                await deck.Buffered(5,new CancellationTokenSource(20000).Token);
                Check(!deck.Completed.IsCompleted && deck.Length == 30*Deck.Hz,name+" starts early");
            }
            proceed.SetResult();
            await deck.Completed;
            Check(Rest(new Mixer(deck)).AsSpan().SequenceEqual(whole),name+" has the same sound");
            Check(!File.Exists(At("part.tmp")),"temporary file");
        }

        // The mixer waits in silence for a late download, and no sound is lost.
        {
            var whole = Rest(new Mixer(await Deck.Decode(At("a.flac"),1,CancellationToken.None)));
            var proceed = new TaskCompletionSource();
            var deck = Slow(At("a.flac"),At("part.tmp"),.1,proceed.Task);
            await deck.Buffered(1,CancellationToken.None);
            var mixer = new Mixer(deck);
            var block = new float[4410];
            var heard = new List<float>();
            while (!mixer.Buffering)
            {
                Check(mixer.Read(block,0,block.Length) == block.Length,"a full block during the wait");
                heard.AddRange(block);
                await Task.Delay(1);
            }
            int played = (int)Math.Round(mixer.Position*Deck.Hz)*2;
            Check(played > Deck.Hz && played < whole.Length/2 && heard.Skip(played).All(x => x == 0),"silence");
            heard.RemoveRange(played,heard.Count-played);
            for (int i=0;i<5;i++) Check(mixer.Read(block,0,block.Length) == block.Length && block.All(x => x == 0),"still waiting");
            Check((int)Math.Round(mixer.Position*Deck.Hz)*2 == played,"the time stands still");
            proceed.SetResult();
            await deck.Completed;
            heard.AddRange(Rest(mixer));
            Check(!mixer.Buffering && heard.SequenceEqual(whole),"the same sound after the wait");
        }

        // A lost connection leaves the part that arrived and tells why it ends.
        {
            var deck = Slow(At("a.flac"),At("part.tmp"),.5,Task.Delay(300),lose:true);
            await deck.Buffered(1,CancellationToken.None);
            try { await deck.Completed; throw new Exception("Lost connection accepted"); }
            catch (IOException) { }
            Check(deck.Failure != null && deck.Duration is > 1 and < 29 && Rest(new Mixer(deck)).Length == deck.Length*2,"lost connection");
            try { await deck.Buffered(29,CancellationToken.None); throw new Exception("Missing sound accepted"); }
            catch (InvalidDataException) { }
        }
        using (var stop = new CancellationTokenSource())
        {
            var deck = Deck.Open(At("part.tmp"),30,1,stop.Token,async received =>
            {
                await received(File.ReadAllBytes(At("a.flac")).AsMemory(0,50000));
                await Task.Delay(-1,stop.Token);
            });
            stop.CancelAfter(300);
            try { await deck.Completed; throw new Exception("Cancelled deck completed"); }
            catch (OperationCanceledException) { }
        }
        Console.WriteLine("Passed playback during the download, late data, lost connections and files that need their end first.");
    }
}
