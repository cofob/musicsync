using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NAudio.CoreAudioApi;

namespace MusicSync;

sealed partial class MainWindow
{
    void SetAutoPlay(bool enabled)
    {
        autoPlay = enabled;
        if (enabled) ExtendQueue();
        else playback.Remove(Enumerable.Range(position+1,queue.Count-position-1)
            .Where(i => playback.Origin(i) == QueueOrigin.AutoPlay).ToArray());
        QueueEdited();
        SavePreferences();
    }

    sealed partial class SettingsWindow
    {
        static readonly string[] formats = ["Original","AAC","MP3"];

        Grid AudioChoice(string name,string[] choices,int selection,Action<int> change,string? note = null,double width = 168)
            => Setting(name,Choice(name,choices,selection,i =>
            {
                try { change(i); host.SaveAudio(); }
                catch (Exception ex) { Error(ex); }
            },width),note);

        static Slider Range(string label,double from,double to,double initial,double step = 1)
        {
            var slider = new Slider { Minimum = from, Maximum = to, StepFrequency = step, Value = initial };
            slider.Resources["SliderTrackValueFill"] = Accent;
            slider.Resources["SliderThumbBackground"] = Accent;
            AutomationProperties.SetName(slider,label);
            return slider;
        }

        Grid Level(string name,double initial,int min,int max,string suffix,Action<double> changed)
        {
            var slider = Range(name,min,max,initial);
            slider.Width = 137;
            var text = Label(initial+" "+suffix,13,true);
            text.Width = 47;
            text.TextAlignment = TextAlignment.Right;
            slider.ValueChanged += (_,args) =>
            {
                text.Text = args.NewValue+" "+suffix;
                changed(args.NewValue);
                host.SaveAudio();
            };
            return Setting(name,Row(slider,text));
        }

        Grid Rate(int value,Action<int> change,string name = "Bit rate") =>
            Options(name,UserPreferences.Bitrates.Select(b => b+" kbps").ToArray(),Array.IndexOf(UserPreferences.Bitrates,value),
                i => change(UserPreferences.Bitrates[i]));

        void Playback()
        {
            var endpoints = new List<(string Id,string Name)>();
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render,DeviceState.Active))
                    using (device) endpoints.Add((device.ID,device.FriendlyName));
            }
            catch (Exception ex) { Message("Audio devices unavailable. "+ex.Message,InfoBarSeverity.Warning); }
            int current = endpoints.FindIndex(d => d.Id == host.endpoint);
            if (host.endpoint != null && current < 0)
            {
                current = endpoints.Count;
                endpoints.Add((host.endpoint,"Unavailable device"));
            }
            var output = AudioChoice("Mixer output",endpoints.Select(e => e.Name).Prepend("System default").ToArray(),
                current+1,i => host.endpoint = i == 0 ? null : endpoints[i-1].Id,width:195);
            var streams = ToggleRow("Mix online tracks",host.streamMixer,on =>
            {
                host.streamMixer = on;
                host.SaveAudio();
            },"Temporarily downloads the current and next tracks. Requires FFmpeg.");
            var seconds = Level("Crossfade length",host.crossfade,1,12,"s",v => host.crossfade = v);
            void UpdateMode()
            {
                Enable(output,host.mixMode != 0);
                Enable(streams,host.mixMode != 0);
                Enable(seconds,host.mixMode >= 2);
            }
            var mode = AudioChoice("Playback mode",["Windows player","Gapless","Crossfade","AutoMix"],host.mixMode,i =>
            {
                host.mixMode = i;
                UpdateMode();
            },"Gapless, Crossfade and AutoMix use the mixer. Output and transition changes apply on the next track.");
            UpdateMode();
            Section("Audio",mode,seconds,output,streams);
            var speed = AudioChoice("Playback speed",speeds.Select(v => v.ToString("0.##")+"×").ToArray(),
                Array.IndexOf(speeds,host.playbackSpeed),i => host.SetPlaybackSpeed(speeds[i]),
                "Changing speed in the mixer also changes pitch.");
            var autoplay = ToggleRow("AutoPlay",host.autoPlay,host.SetAutoPlay,"Continue with similar songs when the queue ends.");
            var minutes = new[] { 0,15,30,45,60 };
            var sleep = Choice("Sleep timer",["Off","15 minutes","30 minutes","45 minutes","60 minutes","End of song"],
                host.stopAfterSong ? 5 : host.sleepAt == null ? 0 : -1,i =>
                {
                    host.stopAfterSong = i == 5;
                    host.sleepAt = i is 0 or 5 ? null : DateTime.Now.AddMinutes(minutes[i]);
                    host.QueueEdited();
                });
            sleep.PlaceholderText = host.sleepAt?.ToString("t") ?? "Off";
            Section("Listening",speed,autoplay,Setting("Sleep timer",sleep));
            var preamp = Level("Preamp",host.normalizePreamp,-12,12,"dB",v => host.normalizePreamp = v);
            var clip = ToggleRow("Prevent clipping",host.preventClipping,on =>
            {
                host.preventClipping = on;
                host.SaveAudio();
            });
            Enable(preamp,host.normalize);
            Enable(clip,host.normalize);
            var gain = AudioChoice("Sound Check",["Off","Track","Album"],!host.normalize ? 0 : host.albumGain ? 2 : 1,i =>
            {
                host.normalize = i != 0;
                host.albumGain = i == 2;
                Enable(preamp,host.normalize);
                Enable(clip,host.normalize);
            },"Uses ReplayGain metadata for tracks played through the mixer.");
            Section("Volume",gain,preamp,clip);
            Equalizer();
            var bitrate = Rate(Prefs.StreamBitrate,v => Prefs.StreamBitrate = v);
            Enable(bitrate,Prefs.StreamFormat != 0);
            var quality = Options("Streaming quality",formats,Prefs.StreamFormat,i =>
            {
                Prefs.StreamFormat = i;
                Enable(bitrate,i != 0);
            },"Conversion requires server support.");
            var metered = Rate(Prefs.Bitrate,v => Prefs.Bitrate = v,"Metered bit rate");
            Enable(metered,Prefs.Metered is 1 or 2);
            var limited = Options("On metered networks",["Same as usual","AAC","MP3","Original"],Prefs.Metered,i =>
            {
                Prefs.Metered = i;
                Enable(metered,i is 1 or 2);
            },IsMetered() ? "Currently metered." : "Applies when Windows reports a metered network.");
            Section("Streaming",quality,bitrate,limited,metered);
            if (host.server != null)
            {
                var actions = new List<FrameworkElement> {
                    Setting("Resume server queue",Command("Resume",async () =>
                    {
                        if (host.queue.Count > 0 && !await Confirm("Resume server queue?","This will replace the queue on this computer.","Resume")) return;
                        var state = await host.server.LoadQueue();
                        if (state.Songs.Length == 0) { Message("No queue saved on this server."); return; }
                        host.AcceptQueue(state);
                        Message("Resumed server queue.",InfoBarSeverity.Success);
                    }))
                };
                if (!host.server.PublicDemo) actions.Add(Setting("Save queue to server",Command("Save queue",async () =>
                {
                    if (!await Confirm("Replace server queue?","The server queue will be replaced by the one on this PC.","Replace")) return;
                    await host.SaveServerQueue();
                    Message("Queue saved.",InfoBarSeverity.Success);
                })));
                if (!host.server.PublicDemo) actions.Insert(0,ToggleRow("Save the queue automatically",host.handoff.AutoSave,host.QueueAutoSave,
                    "Updates the server while playing and on pause, with up to 200 songs around the current track. Disabled during private sessions."));
                Section("Server queue",actions.ToArray());
            }
        }

        void Equalizer()
        {
            Swift.EqualizerPreset[] builtIn;
            try { builtIn = Swift.Run("equalizer",[]).Equalizer ?? []; }
            catch (Exception) { builtIn = []; }
            var panel = new StackPanel { Spacing = 16 };
            var presets = new ComboBox { Width = 172, CornerRadius = new(7), PlaceholderText = "Manual" };
            AutomationProperties.SetName(presets,"Equalizer preset");
            var toggled = ToggleControl("Equalizer",host.eqOn,on =>
            {
                host.eqOn = on;
                host.ApplyEqualizer();
                host.SaveAudio();
            });
            var sliders = new List<Slider>();
            var labels = new List<TextBlock>();
            var bank = new Grid { ColumnSpacing = 1 };
            bool changing = false;
            var bands = Mixer.Bands;
            for (int i=0;i<bands.Length;i++)
            {
                int index = i;
                string frequency = bands[i] >= 1000 ? bands[i]/1000+"k" : bands[i].ToString();
                var label = Label(frequency,12);
                label.HorizontalAlignment = HorizontalAlignment.Center;
                var gain = Label(host.levels[i].ToString("0.#"),11,true);
                gain.HorizontalAlignment = HorizontalAlignment.Center;
                labels.Add(gain);
                var slider = Range(frequency+" Hz",-12,12,host.levels[i],.1);
                slider.Orientation = Orientation.Vertical;
                slider.Height = 142;
                slider.Width = 30;
                slider.ValueChanged += (_,e) =>
                {
                    gain.Text = e.NewValue.ToString("0.#");
                    if (changing) return;
                    host.levels[index] = (float)e.NewValue;
                    toggled.IsOn = true;
                    presets.SelectedIndex = -1;
                    host.ApplyEqualizer();
                    host.SaveAudio();
                };
                sliders.Add(slider);
                var band = new StackPanel { Spacing = 3, Children = { gain,slider,label } };
                Grid.SetColumn(band,i);
                bank.ColumnDefinitions.Add(new ColumnDefinition());
                bank.Children.Add(band);
            }
            var all = new List<Swift.EqualizerPreset>();
            var delete = Button("Delete",() => {});
            void Populate()
            {
                changing = true;
                all = [..builtIn,..host.personalPresets];
                presets.ItemsSource = all.Select(p => p.Name).ToArray();
                presets.SelectedIndex = all.FindIndex(p => p.Bands.SequenceEqual(host.levels));
                delete.IsEnabled = presets.SelectedIndex >= builtIn.Length;
                changing = false;
            }
            Populate();
            presets.SelectionChanged += (_,_) =>
            {
                if (changing) return;
                int index = presets.SelectedIndex;
                delete.IsEnabled = index >= builtIn.Length;
                if (index < 0) return;
                changing = true;
                all[index].Bands.CopyTo(host.levels,0);
                for (int i=0;i<sliders.Count;i++)
                {
                    sliders[i].Value = host.levels[i];
                    labels[i].Text = host.levels[i].ToString("0.#");
                }
                toggled.IsOn = true;
                host.ApplyEqualizer();
                host.SaveAudio();
                changing = false;
            };
            var save = Command("Save preset",async () =>
            {
                var name = new TextBox { Header = "Preset name", MaxLength = 64 };
                if (await ShowDialog("Save equalizer preset",name,"Save") != ContentDialogResult.Primary) return;
                string value = name.Text.Trim();
                if (value == "" || all.Any(p => string.Equals(p.Name,value,StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("Enter a unique preset name.");
                host.personalPresets.Add(new(value,[..host.levels]));
                host.SaveAudio();
                Populate();
                presets.SelectedIndex = all.Count-1;
            });
            delete.Click += async (_,_) =>
            {
                if (presets.SelectedIndex < builtIn.Length) return;
                var preset = all[presets.SelectedIndex];
                if (!await Confirm("Delete preset?",preset.Name,"Delete")) return;
                host.personalPresets.Remove(preset);
                host.SaveAudio();
                Populate();
            };
            var options = Layout(false,(presets,false),(new Grid(),true),(save,false),(delete,false));
            options.ColumnSpacing = 6;
            panel.Children.Add(options);
            panel.Children.Add(bank);
            Section("Equalizer",
                Setting("Enable equalizer",toggled,"Applies live to mixer playback. Select a mixer mode above to hear it."),
                Inset(panel),Level("Equalizer preamp",host.eqPreamp,-12,12,"dB",value =>
                {
                    host.eqPreamp = value;
                    toggled.IsOn = true;
                    host.ApplyEqualizer();
                }));
        }
    }
}
