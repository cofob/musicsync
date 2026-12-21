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
                if (host.mixer != null) host.mixer.ProjectorOnly = host.display != null && host.displayOutput == 2;
                host.UpdateDisplay();
            }
            if (host.display is {} display)
            {
                string address = new Uri(display.Address).Host;
                var state = Paragraph("",false);
                var metrics = Paragraph("");
                update += () =>
                {
                    state.Text = display.Connected ? "Connected · "+display.ReceiverName : "Waiting for a projector";
                    metrics.Text = display.Connected ? host.metrics : $"Listening on {address} · TCP 8687";
                };
                var pin = Paragraph(display.Pin,false,15);
                pin.IsTextSelectionEnabled = true;
                var stop = Command("Stop",async () =>
                {
                    prefs.ListenAt = "";
                    host.SaveProjection();
                    await host.StopDisplay();
                    if (Active(version)) Switch(Selected);
                });
                Section("Android receiver",
                    Inset(Layout(false,(new StackPanel { Spacing = 4, Children = { state,metrics } },true),(stop,false))),
                    Setting("Host",Label(address)),Setting("Certificate prefix",pin),
                    ToggleRow("Start automatically",prefs.ListenAt == address,on =>
                    {
                        prefs.ListenAt = on ? address : "";
                        host.SaveProjection();
                    },"Keep listening on this address when MusicSync opens."),
                    Setting("Forget paired device",Command("Forget…",async () =>
                    {
                        if (!await Confirm("Forget the projector?","The receiver will need a new code to reconnect.","Forget")) return;
                        display.Revoke();
                        prefs.Name = prefs.Host = "";
                        host.SaveProjection();
                        if (Active(version)) Switch(Selected);
                    })));
                Pairing("Pair a projector",() => host.display?.Pair(),
                    "Enter the host, certificate prefix and code in MusicSync on Android. A new pairing replaces the previous device.");
            }
            else
            {
                var addresses = LocalNetworks(false);
                var select = NetworkPicker(addresses);
                var start = Command("Enable",async () =>
                {
                    if (select.SelectedIndex < 0 || host.display != null) return;
                    await host.EnableDisplay(addresses[select.SelectedIndex]);
                    if (host.closed) { await host.StopDisplay(); return; }
                    host.UpdateDisplay();
                    if (!Active(version)) return;
                    Switch(Selected);
                    if (host.mixer == null && host.player.Source != null && host.position >= 0)
                        Message("The current song will switch to the projector when it connects.");
                },true);
                start.IsEnabled = addresses.Length > 0;
                Section("Android receiver",
                    Setting("Listen on",select,addresses.Length == 0 ? "Connect to a private IPv4 network to enable pairing." : "Encrypted connection on TCP port 8687."),
                    Setting("Allow one trusted projector",start,
                        "The device receives music samples even when sound plays only on this computer. FFmpeg buffers the current and next track."));
                if (prefs.ListenAt != "")
                    Section("Startup",ToggleRow("Start on "+prefs.ListenAt,true,on =>
                    {
                        if (!on) { prefs.ListenAt = ""; host.SaveProjection(); Switch(Selected); }
                    }));
            }
            var mode = Options("Visualizer",["Spectrum","Oscilloscope","MilkDrop"],Math.Clamp(prefs.Mode,0,2),
                i => { prefs.Mode = i; Apply(); });
            var profile = Options("Quality",["Automatic","426 px","640 px","854 px","1280 px","1920 px","Native display"],
                Math.Clamp(prefs.Quality,0,6),i => { prefs.Quality = i; host.slow.Clear(); Apply(); });
            var audio = Options("Play sound on",["This computer","Both","Projector"],Math.Clamp(prefs.Output,0,2),
                i => { prefs.Output = i; Apply(); },"Falls back to the computer if the receiver stops sending acknowledgments.");
            Section("Picture and sound",mode,profile,audio,
                ToggleRow("Skip slow presets automatically",prefs.AvoidSlow,on =>
                {
                    prefs.AvoidSlow = on;
                    host.slow.Clear();
                    Apply();
                }),
                Setting("Performance history",Command("Reset…",async () =>
                {
                    if (!await Confirm("Reset preset history?","The projector will try previously excluded presets again.","Reset")) return;
                    prefs.Exclusions.Clear();
                    host.slow.Clear();
                    host.SaveProjection();
                    Message("Performance history reset.");
                })));
            Section("Power",ToggleRow("Keep awake during playback",prefs.Awake,on => { prefs.Awake = on; Apply(); }),
                Setting("Allow sleep after pause",Number("Seconds after pausing",prefs.Idle,0,600,n => { prefs.Idle = n; Apply(); }),
                    "Seconds from pause to releasing the keep-awake request."));
            Scripts();
        }

        void Scripts()
        {
            var prefs = host.projection;
            var rows = new List<FrameworkElement> { Inset(Paragraph("Run a local application or PowerShell script when playback changes. Applies while the projector server is enabled, even if the device is asleep. Test runs the selected file.")) };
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
                        Message(await host.hooks.Run(file,action,prefs.Host,prefs.Name,prefs.Timeout));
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
