namespace MusicSync;

sealed partial class MainWindow
{
    // Two receivers on this PC: the common picture, the other modes, a lost connection and the settings page.
    async Task ProjectorSmoke()
    {
        async Task Wait(Func<bool> done,string what,int seconds = 15)
        {
            long end = Environment.TickCount64+seconds*1000;
            while (!done() && Environment.TickCount64 < end) await Task.Delay(50);
            if (!done()) throw new Exception(what+" · "+status.Text+" · "+string.Join(" / ",projectors.Select(l => $"{l.Display.Status} {l.Place} {l.Display.State.VideoWidth} {l.Display.VideoShown} {l.Display.VideoReport} playing {Playing} mixer {mixer != null} mode {modeIndex} sender {l.Stream.Sender != null} next {l.Stream.Next?.Ready} encoders {SystemUsage.Encoders.Count}")));
            Smoke.Log(what);
        }
        try
        {
            using var left = new FakeProjector("127.0.0.1",8687);
            using var right = new FakeProjector("127.0.0.2",8687);
            int Frames(FakeProjector p) { lock (p.Video) return p.Video.Count; }
            void Clear() { lock (left.Video) left.Video.Clear(); lock (right.Video) right.Video.Clear(); }
            demo = new Demo();
            await Connect(await demo.Start());
            await Refresh();
            volume.Value = 0;
            projection.Remember(left.Id,"127.0.0.1","Projector");
            projection.Remember(right.Id,"127.0.0.2","Projector");
            foreach (var saved in projection.Receivers) EnableDisplay(saved.Host,saved);
            UpdateDisplay();
            await Wait(() => projectors.Count == 2 && projectors.All(l => l.Display.Connected),"Two connections");
            playback.Replace(songs.ToArray(),0,false);
            Play(0);

            await Wait(() => projectors.All(l => l.Display.VideoShown != 0) && Frames(right) > 60,"Same picture on both",30);
            lock (left.Video) lock (right.Video)
            {
                var one = left.Video.ToDictionary(f => f.At,f => f.Data);
                int equal = right.Video.Count(f => one.TryGetValue(f.At,out var data) && data.AsSpan().SequenceEqual(f.Data));
                Smoke.Log($"{equal} equal frames of {right.Video.Count}, {SystemUsage.Encoders.Count} encoder");
                if (equal < right.Video.Count-3) throw new Exception("Different pictures");
            }
            if (SystemUsage.Encoders.Count != 1) throw new Exception("More than one encoder for one picture");

            // Even times in step with the panel, although Windows wakes this thread up at uneven ones.
            await Task.Delay(3000);
            Clear();
            await Wait(() => Frames(left) > 240,"Video times",12);
            lock (left.Video)
            {
                var gaps = left.Video.Zip(left.Video.Skip(1),(a,b) => b.At-a.At).ToArray();
                Smoke.Log("Gaps "+string.Join(", ",gaps.GroupBy(x => x).OrderBy(x => x.Key).Select(x => $"{x.Key} ms: {x.Count()}"))+$", mean {gaps.Average():F2} ms");
                if (gaps.Count(x => x is < 32 or > 35) > 3 || Math.Abs(gaps.Average()-33.12) > .35) throw new Exception("Uneven video times");
            }

            // Only one of them is slow. The common video follows it.
            int bits = projectors[0].Stream.Sender!.Kilobits;
            right.Fps = 12;
            right.Late = 20;
            await Wait(() => projectors[0].Stream.Sender?.Kilobits < bits,"A slow projector lowers the common bitrate",30);
            right.Fps = 30;
            right.Late = 0;

            right.Drop();
            await Wait(() => !projectors[1].Display.Connected,"One projector lost");
            Clear();
            await Wait(() => Frames(left) > 20,"The other one continues");
            await Wait(() => projectors[1].Display.Connected && Frames(right) > 20,"The lost one gets the picture again");

            GroupProjectors(ProjectorGroup.Preset);
            await Wait(() => projectors.All(l => l.Place == RenderPlace.Projector && l.Display.VideoShown == 0),"Drawn separately",25);
            if (left.State!.Str("id") == "" || left.State!.Str("id") != right.State!.Str("id")) throw new Exception("Different presets in a group");
            await Wait(() => SystemUsage.Encoders.IsEmpty,"No encoder without a video");
            GroupProjectors(ProjectorGroup.Separate);
            await Wait(() => right.State!.Str("id") is { Length: > 0 } other && other != left.State!.Str("id"),"Separate presets");
            string kept = left.State!.Str("id"), before = right.State!.Str("id");
            chosen = projectors[1];
            foreach (var r in Rotations) r.Next = r == chosen.Rotation ? 0 : long.MaxValue;
            UpdateDisplay();
            await Wait(() => right.State!.Str("id") != before,"Next preset on one projector");
            if (left.State!.Str("id") != kept) throw new Exception("The other projector changed too");

            var song = queue[position];
            queue[position] = song with { Title = "Caramelldansen" };
            await Wait(() => Rotations.All(r => r.Preset?.Contains("Caramelldansen") == true) && left.State!.Str("id") == right.State!.Str("id"),"The song's own preset on both");
            queue[position] = song;
            await Wait(() => Rotations.All(r => r.Preset?.Contains("Caramelldansen") == false) && left.State!.Str("id") != right.State!.Str("id"),"Separate presets after the song");

            // Another font for the announcement, on projectors that draw the text themselves.
            foreach (var (name,font) in new[] { ("Default",TitleFont.Standard),("Custom",new TitleFont("Comic Sans MS",150,TitleLook.Bold)) })
                foreach (var mode in new[] { "milkdrop","spectrum" })
                    File.WriteAllBytes(Path.Combine(Smoke.Folder,$"Title-{name}-{mode}.png"),TitleImage.Png(new(true,"Mira Vale – Evening Lights",mode,Font:font)));
            prefs.AnnounceSongs = true;
            prefs.AnnouncementFont = new("Comic Sans MS",150,TitleLook.Bold);
            projectedTitleEnd = Environment.TickCount64+20000;
            await Wait(() => new[] { left,right }.All(p => p.State!.Str("caption").Length > 0 && p.Titles.ContainsKey(p.State!.Str("title"))),"Announcement with its own font");
            prefs.AnnouncementFont = TitleFont.Standard;
            await Wait(() => new[] { left,right }.All(p => p.State!.Str("title") == ""),"The default font again");
            prefs.LyricFont = new("Georgia",130,TitleLook.Italic);
            OpenPreferences(SettingsPage.Visualizer);
            await Task.Delay(1200);
            await CaptureForTest((Microsoft.UI.Xaml.FrameworkElement)preferences!.Body,"Fonts");

            foreach (var group in Enum.GetValues<ProjectorGroup>().Reverse())
            {
                GroupProjectors(group);
                OpenPreferences(SettingsPage.Projector);
                await Task.Delay(1500);
                await CaptureForTest((Microsoft.UI.Xaml.FrameworkElement)preferences!.Body,"Projectors-"+group);
            }
            await StopLink(projectors[0]);
            await Wait(() => projectors.Count == 1 && !SamePicture && projectors[0].Display.VideoShown == 0,"One projector left",25);
            await Task.Delay(500);
            await CaptureForTest((Microsoft.UI.Xaml.FrameworkElement)preferences!.Body,"Projectors-One");
            Smoke.Log("PASS");
        }
        catch (Exception e) { Smoke.Log(e.ToString()); }
        finally { await StopDisplay(); Close(); }
    }
}
