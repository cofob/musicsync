using System.Text.Json;
using MusicSync;

// Several projectors at once.
static class ProjectorGroupTest
{
    static void Check(bool ok,string what) { if (!ok) throw new Exception("Several projectors: "+what); }

    static async Task Wait(Func<bool> done,string what)
    {
        for (int i = 0; i < 400 && !done(); i++) await Task.Delay(10);
        Check(done(),what);
    }

    public static async Task Run(string root)
    {
        // The projector of an older version stays paired and keeps its history.
        string folder = Path.Combine(root,"group"), first = Projector.NewIdentity(), second = Projector.NewIdentity();
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder,"projector.json"),JsonSerializer.Serialize(new { Receiver = first,Host = "::ffff:192.168.1.5",Name = "Projector" }));
        var prefs = ProjectorPreferences.Read(folder);
        Check(prefs.Receivers is [{ Key: "Projector", Host: "192.168.1.5", Enabled: true, Sound: true }] && prefs.Receivers[0].Id == first,"old settings");
        prefs.Remember(second,"192.168.1.6","Projector");
        prefs.Remember(first,"192.168.1.7","Projector");
        prefs.Save(folder);
        prefs = ProjectorPreferences.Read(folder);
        Check(prefs.Receivers.Count == 2 && prefs.Receivers[0].Host == "192.168.1.7" && prefs.Host == "192.168.1.7" && prefs.Receiver == first &&
            prefs.Receivers[1].Key == "Projector "+second[..8],"two projectors of one model");
        prefs.Receivers.Clear();
        prefs.Save(folder);
        Check(ProjectorPreferences.Read(folder).Receivers.Count == 0,"forgotten projector stays forgotten");

        Check(Projector.FrameMs(0,30) == 1000/30d && Math.Abs(Projector.FrameMs(16561,30)-33.122) < .001 && Math.Abs(Projector.FrameMs(16561,60)-16.561) < .001 &&
            Projector.FrameMs(13333,30) == 1000/30d && Projector.FrameMs(-5,30) == 1000/30d && Math.Abs(Projector.FrameMs(20000,25)-40) < .001,"pictures in step with the panel");

        // A script knows for which projector it runs, also twice at once.
        if (OperatingSystem.IsWindows())
        {
            string script = Path.Combine(folder,"hook.cmd");
            File.WriteAllText(script,"@echo %MUSICSYNC_RECEIVER_HOST%/%MUSICSYNC_RECEIVER_NAME%/%MUSICSYNC_RECEIVER_ID%/%MUSICSYNC_RECEIVER_HOSTS%");
            var hooks = new ProjectorHooks();
            var results = await Task.WhenAll(new[] { "10.0.0.1","10.0.0.2" }.Select(h =>
                hooks.Run(script,ProjectorHooks.Start,h,"Name",30,"id"+h[^1],["10.0.0.1","10.0.0.2"])));
            Check(results[0].Contains("10.0.0.1/Name/id1/10.0.0.1,10.0.0.2") && results[1].Contains("10.0.0.2/Name/id2/"),"scripts: "+string.Join(" | ",results));
        }

        using var left = new FakeProjector();
        using var right = new FakeProjector();
        string desktop = Projector.NewIdentity();
        await using var a = new Projector(desktop);
        await using var b = new Projector(desktop);
        a.State = b.State = new(true,"","spectrum",Audio:true);
        a.Start("127.0.0.1",left.Id,left.Port);
        b.Start("127.0.0.1",right.Id,right.Port);
        await Wait(() => a.Connected && b.Connected,"connection");

        var input = Enumerable.Range(0,44100*8).Select(i => i%97/120f).ToArray();
        var mixer = new Mixer(new Deck(input,1)) { Displays = [a,b],OutputMilliseconds = () => 0 };
        var local = new float[1764];
        int read = 0;
        async Task Play(int blocks)
        {
            for (int i = 0; i < blocks; i++)
            {
                Check(mixer.Read(local,0,1764) == 1764 && local.AsSpan().SequenceEqual(input.AsSpan(read,1764)),"local sound");
                read += 1764;
                await Task.Delay(12);
            }
        }
        await Play(20);
        await Wait(() => { lock (left.Sound) lock (right.Sound) return left.Sound.Count >= 30 && right.Sound.Count == left.Sound.Count; },"sound on both");
        Check(left.Sound.Zip(right.Sound).All(p => p.First.At == p.Second.At && p.First.Sound.AsSpan().SequenceEqual(p.Second.Sound)),"same sound at the same time");

        // One of them reconnects. The other one hears nothing of it.
        int gone = right.Sound.Count;
        right.Drop();
        await Wait(() => !b.Connected,"disconnected");
        await Play(20);
        await Wait(() => b.Connected,"reconnected");
        await Play(20);
        await Task.Delay(100);
        lock (left.Sound) Check(left.Sound.Zip(left.Sound.Skip(1),(x,y) => y.Stamp-x.Stamp).All(d => d == 960),"a gap on the other projector");
        lock (right.Sound) lock (left.Sound)
        {
            var again = right.Sound[^1];
            Check(right.Sound.Count > gone && left.Sound.Any(s => s.At == again.At && s.Sound.AsSpan().SequenceEqual(again.Sound)),"sound after the reconnection");
        }

        // A font of this PC goes to the receiver as a picture, once for each text.
        int drawn = 0;
        Projector.DrawTitle = state => { drawn++; return System.Text.Encoding.UTF8.GetBytes(state.Caption+"/"+state.Font!.Family); };
        var lettered = new ProjectorState(true,"Line","spectrum",Font:new("Arial",150,TitleLook.Bold));
        a.State = lettered;
        await Wait(() => left.State!.Str("title").Length == 32,"title picture");
        Check(System.Text.Encoding.UTF8.GetString(left.Titles[left.State!.Str("title")]) == "Line/Arial","title content");
        a.State = lettered with { Palette = 3 };
        await Wait(() => left.State!.Num("palette") == 3,"state");
        Check(drawn == 1 && left.State!.Str("title").Length == 32,"title drawn once");
        a.State = lettered with { Font = TitleFont.Standard };
        await Wait(() => left.State!.Str("title") == "" && left.State!.Str("caption") == "Line","the receiver's own font");
        Check(drawn == 1,"picture for the default font");
        Projector.DrawTitle = _ => throw new ArgumentException("Font");
        a.State = lettered with { Caption = "Other" };
        await Wait(() => left.State!.Str("caption") == "Other","text without its font");
        Check(left.State!.Str("title") == "" && a.Connected,"font that cannot be drawn");
        Projector.DrawTitle = null;

        // One video for both. The one that joins late starts at a key frame.
        a.State = b.State = new(true,"","spectrum",VideoWidth:640);
        await Task.Delay(50);
        var group = new VideoGroup([a]);
        byte[] Frame(byte n) => [0,0,0,1,n];
        long at = Projector.Clock+400;
        Check(!group.Send(640,Frame(1),at,false),"video without a key frame");
        Check(group.Send(640,Frame(2),at,true),"key frame");
        group.Receivers = [a,b];
        group.Send(640,Frame(3),at+33,false);
        group.Send(640,Frame(4),at+66,true);
        group.Send(640,Frame(5),at+99,false);
        await Wait(() => { lock (left.Video) lock (right.Video) return left.Video.Count == 4 && right.Video.Count == 2; },"video on both");
        Check(left.Video.Skip(2).Zip(right.Video).All(p => p.First.At == p.Second.At && p.First.Data.AsSpan().SequenceEqual(p.Second.Data)) && right.Video[0].Data[4] == 4,"same picture");
        Console.WriteLine("Passed several projectors: settings, scripts, common sound, reconnection and common video.");
    }
}
