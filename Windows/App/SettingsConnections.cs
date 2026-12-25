using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.Net;
using System.Net.NetworkInformation;
using Windows.Storage.Pickers;

namespace MusicSync;

sealed partial class MainWindow
{
    sealed partial class SettingsWindow
    {
        static IPAddress[] LocalNetworks(bool loopback)
        {
            var addresses = new List<IPAddress>();
            if (loopback) addresses.Add(IPAddress.Loopback);
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces().Where(i =>
                i.OperationalStatus == OperationalStatus.Up && i.NetworkInterfaceType != NetworkInterfaceType.Loopback))
                foreach (var entry in adapter.GetIPProperties().UnicastAddresses)
                    if (entry.Address.GetAddressBytes() is [10,_,_,_] or [192,168,_,_] or [172,>=16 and <=31,_,_])
                        addresses.Add(entry.Address);
            return addresses.Distinct().ToArray();
        }

        static ComboBox NetworkPicker(IPAddress[] addresses)
        {
            var picker = Choice("Listen on",addresses.Select(a => a.Equals(IPAddress.Loopback) ? "This PC only" : a.ToString()).ToArray(),
                addresses.Length > 0 ? 0 : -1,_ => {},182);
            picker.PlaceholderText = "No private network";
            return picker;
        }

        static NumberBox Number(string label,int value,int min,int max,Action<int> change)
        {
            var box = new NumberBox { Value = value,Minimum = min,Maximum = max, Width = 138,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, SmallChange = 1 };
            AutomationProperties.SetName(box,label);
            box.ValueChanged += (_,args) =>
            {
                var current = double.IsFinite(args.NewValue) ? (int)Math.Round(args.NewValue) : (int)args.OldValue;
                current = Math.Clamp(current,min,max);
                if (box.Value != current) { box.Value = current; return; }
                change(current);
            };
            return box;
        }

        void Pairing(string label,Func<string?> request,string guidance)
        {
            var code = Label("",24);
            code.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            code.CharacterSpacing = 160;
            code.IsTextSelectionEnabled = true;
            var hint = Paragraph("");
            var visible = new StackPanel { Spacing = 4, Visibility = Visibility.Collapsed, Children = { code,hint } };
            long expires = 0;
            update += () =>
            {
                if (visible.Visibility != Visibility.Visible) return;
                int left = (int)Math.Ceiling((expires-Environment.TickCount64)/1000d);
                if (left <= 0)
                {
                    code.Text = "";
                    hint.Text = "Code expired. Request a new one to pair.";
                    return;
                }
                hint.Text = $"One use · expires in {left/60}:{left%60:00}";
            };
            var show = Command(label,() =>
            {
                code.Text = request() ?? throw new InvalidOperationException("The listener stopped. Start it again first.");
                expires = Environment.TickCount64 + 300000;
                visible.Visibility = Visibility.Visible;
                update?.Invoke();
                return Task.CompletedTask;
            });
            var box = new StackPanel { Spacing = 12, Children = { Paragraph(guidance),show,visible } };
            Section("Pairing",Inset(box));
        }

        void RemotePage()
        {
            if (!HasAccount()) return;
            int version = revision;
            if (host.remote == null)
            {
                var addresses = LocalNetworks(true);
                var select = NetworkPicker(addresses);
                var port = Number("Port",Prefs.RemotePort,1024,65535,n => { Prefs.RemotePort = n; host.SavePreferences(); });
                Section("Browser control",
                    Setting("Listen on",select,"Select a private address for a browser on another device."),
                    Setting("HTTP port",port),
                    Setting("Allow remote control",Command("Start",async () =>
                    {
                        if (host.remote != null || select.SelectedIndex < 0) return;
                        Swift.Run("page",[]);
                        await host.StartRemote(addresses[select.SelectedIndex],Prefs.RemotePort);
                        if (host.closed) await host.DisconnectRemote();
                        else if (Active(version)) Switch(Selected);
                    },true),"HTTP is unencrypted. Use only a trusted network."));
                return;
            }
            var url = host.address!;
            var address = Paragraph(url,false,15);
            address.IsTextSelectionEnabled = true;
            var copy = Command("Copy address",() =>
            {
                CopyText(url);
                Message("Address copied.",InfoBarSeverity.Success);
                return Task.CompletedTask;
            });
            Section("Browser control",Setting("Running",Command("Stop",async () =>
            {
                await host.DisconnectRemote();
                if (Active(version)) Switch(Selected);
            }),"Stop to disconnect all paired browsers."),
                Inset(Layout(false,(address,true),(copy,false))));
            Pairing("Get pairing code",() => host.remote == null ? null : Swift.Run("pairing",[]).Code,
                "Open this address in a browser and enter the code. Requesting a new code replaces any unused one.");
        }

        void ProjectorPage()
        {
            if (!HasAccount()) return;
            int version = revision;
            var prefs = host.projection;
            void Apply()
            {
                (host.modeIndex,host.quality,host.displayOutput) = (prefs.Mode,prefs.Quality,prefs.Output);
                host.SaveProjection();
                host.ApplyProjectorSound();
                host.UpdateDisplay();
            }
            // Another projector or its first pairing changes the page.
            string Shape() => string.Join("|",host.projectors.Select(l => l.Address+l.Saved?.Id))+"#"+string.Join("|",prefs.Receivers.Select(p => p.Id));
            string shape = Shape();
            update += () => { if (Shape() != shape && Active(version)) Switch(Selected); };
            var rows = new List<FrameworkElement>();
            foreach (var link in host.projectors) rows.Add(Inset(LinkRow(link)));
            foreach (var saved in prefs.Receivers.Where(p => !host.projectors.Any(l => l.Saved == p)))
            {
                var controls = Row(Button("Connect",() => Start(saved.Host,saved),true),Command("Forget…",() => Forget(saved,null)));
                rows.Add(Inset(Layout(false,(new StackPanel { Children = { Label(host.ProjectorTitle(saved),14),Paragraph(saved.Host+" · Not connected") } },true),(controls,false))));
            }
            if (rows.Count > 0) Section(rows.Count > 1 ? "Android projectors" : "Android projector",rows.ToArray());

            void Start(string target,PairedProjector? saved = null)
            {
                if (target.Length == 0) return;
                if (saved != null) { saved.Enabled = true; host.SaveProjection(); }
                try { host.EnableDisplay(target,saved); }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException) { Message(e.Message); return; }
                host.UpdateDisplay();
                if (Active(version)) Switch(Selected);
            }
            async Task Forget(PairedProjector saved,ProjectorLink? link)
            {
                if (!await Confirm($"Forget {host.ProjectorTitle(saved)}?","To use another computer, also choose Forget computer on Android.","Forget")) return;
                if (link != null) await host.StopLink(link);
                prefs.Receivers.Remove(saved);
                host.SaveProjection();
                if (Active(version)) Switch(Selected);
            }
            FrameworkElement LinkRow(ProjectorLink link)
            {
                var display = link.Display;
                var state = Paragraph("",false);
                var metrics = Paragraph("");
                var code = Label("",24);
                code.IsTextSelectionEnabled = true;
                var confirm = Button("Codes match",display.Confirm,true);
                update += () =>
                {
                    state.Text = display.Connected ? "Connected · "+host.ProjectorTitle(link) : (host.projectors.Count > 1 ? host.ProjectorTitle(link)+" · " : "")+display.Status;
                    metrics.Text = display.Connected ? string.Join("\n",new[] { link.Metrics,display.Timing }.Where(s => s.Length > 0)) : "";
                    var pin = display.Code;
                    code.Text = pin.Length == 6 ? $"{pin[..3]} {pin[3..]}" : "";
                    code.Visibility = confirm.Visibility = pin.Length == 6 ? Visibility.Visible : Visibility.Collapsed;
                    confirm.IsEnabled = display.CanConfirm;
                };
                var buttons = Row(Command("Disconnect",async () =>
                {
                    if (link.Saved != null) link.Saved.Enabled = false;
                    host.SaveProjection();
                    await host.StopLink(link);
                    if (Active(version)) Switch(Selected);
                }));
                if (link.Saved is { } saved) buttons.Children.Add(Command("Forget…",() => Forget(saved,link)));
                var details = new StackPanel { Spacing = 6, Children = { state,code,metrics,confirm } };
                if (link.Saved is { } paired && prefs.Receivers.Count > 1)
                    details.Children.Add(Row(ToggleControl("Sound on "+host.ProjectorTitle(link),paired.Sound,on => { paired.Sound = on; Apply(); }),Paragraph("Can play sound")));
                return Layout(false,(details,true),(buttons,false));
            }

            var add = new StackPanel { Spacing = 8 };
            void Search()
            {
                add.Children.Clear();
                var browse = projectorBrowse = new Discovery();
                var address = new TextBox { PlaceholderText = "Projector IP or hostname", MaxLength = 255 };
                AutomationProperties.SetName(address,"Projector address");
                var list = new StackPanel { Spacing = 6 };
                string looking = "Looking for projectors on this network…";
                var hint = Paragraph(browse.Available ? looking : "Discovery unavailable. Enter the address shown on Android.");
                KeyValuePair<string,IPAddress>[] last = [];
                update += () =>
                {
                    var found = browse.Devices.Where(d => !host.projectors.Any(l => l.Address == d.Value.ToString() || l.Display.ReceiverHost == d.Value.ToString())).ToArray();
                    if (last.SequenceEqual(found)) return;
                    last = found;
                    list.Children.Clear();
                    hint.Text = found.Length == 0 ? looking : "Choose a projector";
                    foreach (var device in found)
                        list.Children.Add(Button(device.Key+"  ·  "+device.Value,() => Start(device.Value.ToString())));
                };
                var connect = Button("Connect",() => Start(address.Text.Trim()),true);
                connect.IsEnabled = false;
                address.TextChanged += (_,_) => connect.IsEnabled = address.Text.Trim().Length != 0;
                foreach (var part in new FrameworkElement[] { hint,list,
                    Paragraph("Open MusicSync on Android. Check both codes and select Allow on the projector. A paired projector receives music samples even when sound plays only on this computer."),
                    Layout(false,(address,true),(connect,false)) }) add.Children.Add(part);
            }
            if (rows.Count == 0) Search(); else add.Children.Add(Button("Add projector…",Search));
            Section(rows.Count == 0 ? "Android projector" : "Another projector",Inset(add));
            if (prefs.Receivers.Count > 1 || host.projectors.Count > 1)
                Section("Several projectors",Options("Picture",["Same picture","Same preset, drawn separately","Separate presets"],(int)prefs.Group,i =>
                {
                    host.GroupProjectors((ProjectorGroup)i);
                    if (Active(version)) Switch(Selected);
                },"Same picture: this PC draws once and streams the same video to all projectors. Same preset: the presets change together, and each projector uses the best rendering location for itself. Small random details can differ. Separate presets: each projector has its own rotation.",260));
            Section("Startup",ToggleRow("Connect at startup",prefs.AutoConnect,on =>
                {
                    prefs.AutoConnect = on;
                    host.SaveProjection();
                },"Reconnect to the paired projectors when MusicSync opens, except the ones that you disconnected."));
            var style = Choice("Visualizer",["Spectrum","Oscilloscope","MilkDrop"],Math.Clamp(prefs.Mode,0,2),
                i => { if (prefs.Mode != i) { prefs.Mode = i; Apply(); } });
            var mode = Setting("Visualizer",style);
            update += () => { if (style.SelectedIndex != prefs.Mode) style.SelectedIndex = prefs.Mode; };
            var profile = Options("Resolution",["Automatic","426 px","640 px","854 px","1280 px","1920 px","Native display"],
                Math.Clamp(prefs.Quality,0,6),i => { prefs.Quality = i; host.TryPresetsAgain(); Apply(); },
                "Automatic lowers the resolution when the projector is too slow or too hot.");
            var audio = Options("Play sound on",["This computer","Both","Projector"],Math.Clamp(prefs.Output,0,2),
                i => { prefs.Output = i; Apply(); },"Falls back to the computer if the receiver stops sending acknowledgments.");
            Section("Picture and sound",mode,audio,
                ToggleRow("Skip slow presets automatically",prefs.AvoidSlow,on =>
                {
                    prefs.AvoidSlow = on;
                    host.TryPresetsAgain();
                    Apply();
                }),
                Setting("Performance history",Command("Reset…",async () =>
                {
                    if (!await Confirm("Reset preset history?","The projector will try previously excluded presets again.","Reset")) return;
                    prefs.Exclusions.Clear();
                    prefs.Places.Clear();
                    host.models = [];
                    host.SaveModels();
                    host.TryPresetsAgain();
                    host.SaveProjection();
                    Message("Performance history reset.");
                })));
            int[] widths = [640,854,1280];
            int resolution = Math.Max(0,Array.IndexOf(widths,prefs.VideoWidth == 0 ? 1280 : prefs.VideoWidth));
            var dimensions = Options("Resolution",["640 × 360","854 × 480","1280 × 720"],resolution,i =>
            {
                resolution = i;
                if (prefs.VideoWidth != 0) { prefs.VideoWidth = widths[i]; Apply(); }
            });
            var priority = Options("Priority",["Balanced","Picture quality","Low network use","Low load on this PC"],
                Math.Clamp(prefs.Priority,0,3),i => { prefs.Priority = i; host.TryPresetsAgain(); Apply(); },
                "Picture quality keeps at least 854 px on the projector and streams 1280 × 720. Low network use prefers 640 × 360 video to computed frames that need more traffic. Low load on this PC streams 640 × 360 and only as the last step.");
            var render = Options("Render profile",["Performance","Original","Exact (slow)"],prefs.RenderProfile,i =>
                {
                    prefs.RenderProfile = i;
                    host.TryPresetsAgain();
                    Apply();
                },"For MilkDrop Original only, when the projector draws. Performance looks about the same as MilkDrop. Original has its full mesh and the order of its calculations. Exact gives every pixel of MilkDrop, but it is many times slower and loads presets for seconds. The last two do not use frames computed on this PC. This PC itself always draws every pixel of MilkDrop, also for video.");
            Enable(render,host.prefs.MilkDropCompat == 0);
            FrameworkElement bitrate = null!;
            bitrate = Options("Video bitrate",VideoRate.Choices.Select(k => k == 0 ? "Automatic" : $"{k/1000d:0.#} Mbit/s").ToArray(),
                Math.Max(0,Array.IndexOf(VideoRate.Choices,prefs.Bitrate)),i =>
            {
                prefs.Bitrate = VideoRate.Choices[i];
                foreach (var link in host.projectors) link.Stream.Rate.Reset();
                ShowResolution();
                Apply();
            },"The most that the video can use. Automatic follows the priority and the size, for example 1.2 Mbit/s for 640 × 360 with Low network use or 14 Mbit/s for 1280 × 720 with Picture quality. It goes down when the network is too slow.");
            // The video and the projector's own drawing have separate sizes. Show the one in use.
            void ShowResolution()
            {
                bool same = host.SamePicture;
                bool video = !prefs.Auto && prefs.VideoWidth != 0;
                dimensions.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
                profile.Visibility = video ? Visibility.Collapsed : Visibility.Visible;
                render.Visibility = video || same ? Visibility.Collapsed : Visibility.Visible;
                bitrate.Visibility = video || prefs.Auto || same ? Visibility.Visible : Visibility.Collapsed;
                priority.Visibility = prefs.Auto || (video || same) && prefs.Bitrate == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            ShowResolution();
            var report = Paragraph("");
            update += () =>
            {
                string Describe(ProjectorLink link)
                {
                    var receiver = link.Display;
                    string text = link.Place == RenderPlace.Video
                        ? receiver is { State.VideoWidth: 0, CanStream: true } ? "Preparing the video. The last picture stays on screen."
                            : receiver.VideoReport is { Length: >0 } info ? info : "Waiting for playback on a compatible projector."
                        : link.Place == RenderPlace.Projector ? "The projector computes and draws the preset."
                        : receiver.SceneReport is { Length: >0 } scene ? scene : "Waiting for playback on a compatible projector.";
                    if (link.Place == RenderPlace.Video && link.Stream.Sender is { } sender) text += $" · up to {sender.Kilobits/1000d:0.#} Mbit/s";
                    if (host.SamePicture) return text;
                    if (prefs.Auto && link.Auto.Reason.Length > 0) text += $"\nChosen automatically: {link.Auto.Reason}.";
                    if (prefs.Auto) text += $"\nLearned: {host.Model(link).Presets.Count} presets on this projector.";
                    return text;
                }
                string text = host.projectors.Count == 0 ? "No projector is connected."
                    : string.Join("\n",host.projectors.Select(l => (host.projectors.Count > 1 ? host.ProjectorTitle(l)+": " : "")+Describe(l)));
                if (host.SamePicture) text += "\nSame picture: this PC draws one video for all projectors.";
                else if (prefs.Auto && host.costs is { } costs) text += $"\n{costs.Count} presets measured on this PC{(costs.Running ? " (continues)" : "")}.";
                report.Text = text;
            };
            var location = Options("Render presets",["Automatic","On the projector","Compute on this PC","Stream video from this PC"],
                    prefs.Auto ? 0 : prefs.VideoWidth != 0 ? 3 : prefs.Compute ? 2 : 1,i =>
                {
                    prefs.Auto = i == 0;
                    prefs.Compute = i == 2;
                    prefs.VideoWidth = i == 3 ? widths[resolution] : 0;
                    host.TryPresetsAgain();
                    ShowResolution();
                    Apply();
                },"Automatic uses the projector while it is fast enough, then computes on this PC, then streams 30 FPS H.264 video. Compute on this PC: the PC analyzes the sound and runs the preset, and the projector draws the result.",240);
            // The same picture is always a video from this PC.
            if (host.SamePicture) location.Visibility = Visibility.Collapsed;
            Section("Rendering location",location,
                priority,new StackPanel { Children = { profile,dimensions } },render,bitrate,Inset(report));
            Load();
            ProjectorPresets();
            Section("Power",ToggleRow("Keep awake during playback",prefs.Awake,on => { prefs.Awake = on; Apply(); }),
                Setting("Allow sleep after pause",Number("Seconds after pausing",prefs.Idle,0,600,n => { prefs.Idle = n; Apply(); }),
                    "Seconds of silent animation after pausing. Zero clears the picture immediately."));
            Scripts();
        }

        // Network, processor and graphics use of both devices, in every rendering mode.
        void Load()
        {
            var text = Paragraph("");
            SystemUsage? meter = null;
            Task<UsageSample>? work = null;
            UsageSample? here = null;
            var counted = new Dictionary<Projector,(long Sent,long Received,long Time,string Text)>();
            string[] heat = ["","warm","hot","very hot","critical temperature","critical temperature","critical temperature"];
            update += () =>
            {
                // Counting takes some milliseconds, so that it stays off the UI thread and runs only for the open page.
                if (work is { IsCompleted: true }) { here = work.IsCompletedSuccessfully ? work.Result : null; work = null; }
                work ??= Task.Run(async () =>
                {
                    if (meter == null) { meter = new(); await Task.Delay(500); }
                    return meter.Sample();
                });
                var lines = new List<string>();
                foreach (var link in host.projectors)
                {
                    var display = link.Display;
                    string name = host.projectors.Count > 1 ? host.ProjectorTitle(link) : "Projector";
                    if (!display.Connected) { counted.Remove(display); lines.Add(name+": not connected"); continue; }
                    var now = display.Traffic;
                    long at = Environment.TickCount64;
                    if (!counted.TryGetValue(display,out var old)) counted[display] = (now.Sent,now.Received,at,"");
                    else if (at-old.Time >= 900)
                    {
                        double Rate(long n) => n*8/1000d/(at-old.Time);
                        counted[display] = (now.Sent,now.Received,at,$"{Rate(now.Sent-old.Sent):F1} Mbit/s to it, {Rate(now.Received-old.Received):F2} Mbit/s back");
                    }
                    string network = counted[display].Text;
                    lines.Add(name+": "+(display.Usage is not { } there ? "no data. Update MusicSync on the projector if this does not change." :
                        $"processor {there.Processor}% · graphics {(there.Graphics < 0 ? "not measured" : there.Graphics+"%")}"+
                        (there.Thermal > 0 ? " · "+heat[there.Thermal] : ""))+(network.Length > 0 ? " · network "+network : ""));
                }
                if (host.projectors.Count == 0) lines.Add("Projector: not connected");
                if (here is { } pc)
                    lines.Add($"This PC: processor {pc.App:F1}% MusicSync, {pc.Total:F0}% total"+
                        (pc.TotalGraphics < 0 ? "" : $" · graphics {pc.AppGraphics:F1}% MusicSync, {pc.TotalGraphics:F0}% total"));
                text.Text = string.Join("\n",lines);
            };
            Section("Load",Inset(text));
        }

        void Scripts()
        {
            var prefs = host.projection;
            var rows = new List<FrameworkElement> { Inset(Paragraph("Run a local application or PowerShell script when playback changes. Applies while the projector connection is enabled, even if the device is asleep. Test runs the selected file. With several projectors, a script runs once for each one and gets its address, name and identifier in MUSICSYNC_RECEIVER_HOST, _NAME and _ID. MUSICSYNC_RECEIVER_HOSTS lists all addresses.")) };
            // The projector that Test passes to the script.
            PairedProjector? target = host.chosen?.Saved ?? prefs.Receivers.FirstOrDefault();
            if (prefs.Receivers.Count > 1)
                rows.Add(Options("Test with",prefs.Receivers.Select(host.ProjectorTitle).ToArray(),Math.Max(0,prefs.Receivers.IndexOf(target!)),i => target = prefs.Receivers[i]));
            var refresh = new List<Action>();
            foreach (var (eventName,action) in new[] { ("Start",ProjectorHooks.Start),("Resume",ProjectorHooks.Resume),
                ("Pause",ProjectorHooks.Pause),("Stop",ProjectorHooks.Stop) })
            {
                var name = Label("",13,true);
                var choose = Command("Choose…",async () =>
                {
                    var picker = new FileOpenPicker();
                    picker.FileTypeFilter.Add(".exe");
                    picker.FileTypeFilter.Add(".ps1");
                    WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));
                    var file = await picker.PickSingleFileAsync();
                    if (file == null || disposed) return;
                    prefs.Paths[action] = file.Path;
                    if (action == ProjectorHooks.Start) prefs.Paths.TryAdd(ProjectorHooks.Resume,file.Path);
                    host.SaveProjection();
                    foreach (var apply in refresh) apply();
                });
                var test = Command("Test",async () =>
                {
                    if (!prefs.Paths.TryGetValue(action,out var file)) return;
                    if (await Confirm("Run "+Path.GetFileName(file)+"?",file,"Run"))
                        Message(await new ProjectorHooks().Run(file,action,target?.Host ?? "",target?.Name ?? "",prefs.Timeout,target?.Id ?? "",prefs.Receivers.Select(p => p.Host).ToArray()));
                });
                var clear = IconButton(Glyph("\uE711",12),"Clear "+eventName+" script",() =>
                {
                    prefs.Paths.Remove(action);
                    host.SaveProjection();
                    foreach (var apply in refresh) apply();
                });
                refresh.Add(() =>
                {
                    test.IsEnabled = clear.IsEnabled = prefs.Paths.TryGetValue(action,out var path);
                    name.Text = Path.GetFileName(path) ?? "No file selected";
                    ToolTipService.SetToolTip(name,path ?? "");
                });
                var controls = Row(choose,test,clear);
                var item = Layout(false,(new StackPanel { Children = { Label(eventName),name } },true),(controls,false));
                rows.Add(Inset(item));
            }
            foreach (var apply in refresh) apply();
            rows.Add(Setting("Script timeout",Number("Script timeout",prefs.Timeout,1,120,n =>
            {
                prefs.Timeout = n;
                host.SaveProjection();
            }),"Seconds"));
            Section("Playback scripts",rows.ToArray());
        }
    }
}
