using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace MusicSync;

sealed partial class MainWindow
{
    sealed partial class SettingsWindow
    {
        void SendProjectorPreset(string file)
        {
            if (host.display == null) { Message("Connect a projector first."); return; }
            if (!PresetCatalog.Allowed(file,Prefs)) { Message(PresetCatalog.Unavailable(file)); return; }
            host.ChoosePreset(file);
            if ((host.chosen is { } one ? [one.Rotation] : host.Rotations).Any(r => r.Preset != file)) Message("Could not load this preset.");
        }

        void ProjectorPresets()
        {
            var current = Paragraph("",false,14);
            var upcoming = Paragraph("");
            var query = new TextBox { PlaceholderText = "Search projector presets", CornerRadius = new(7) };
            AutomationProperties.SetName(query,"Search projector presets");
            var list = new ListView { Height = 162, CornerRadius = new(7), Background = Palette.Card };
            AutomationProperties.SetName(list,"Projector presets");
            string[] files = [], matches = [];
            void Filter()
            {
                var text = query.Text.Trim();
                matches = files.Where(f => Path.GetFileNameWithoutExtension(f).Contains(text,StringComparison.OrdinalIgnoreCase)).ToArray();
                list.ItemsSource = matches.Select(f => Path.GetFileNameWithoutExtension(f)).ToArray();
            }
            void SelectPreset()
            {
                int i = list.SelectedIndex;
                if (i >= 0 && i < matches.Length) SendProjectorPreset(matches[i]);
            }
            var apply = Button("Show on projector",SelectPreset,true);
            var favorite = Button("Favorite",() =>
            {
                if (host.preset != null) host.ToggleFavoritePreset(Path.GetFileNameWithoutExtension(host.preset));
            });
            void Step(int delta)
            {
                if (files.Length == 0) return;
                int index = Array.IndexOf(files,host.preset);
                if (index < 0 && delta < 0) index = 0;
                SendProjectorPreset(files[(index + delta + files.Length) % files.Length]);
            }
            var previous = Button("Previous",() => Step(-1));
            var next = Button("Next",() => Step(1));
            var random = Button("Random",() =>
            {
                var pool = files.Where(f => f != host.preset).ToArray();
                if (pool.Length > 0) SendProjectorPreset(pool[Random.Shared.Next(pool.Length)]);
            });
            void Refresh()
            {
                var eligible = host.presetFiles ??= MilkDrop.EligiblePresets(Prefs);
                if (files != eligible) { files = eligible; Filter(); }
                bool enabled = host.display != null;
                var name = host.preset == null ? "" : Path.GetFileNameWithoutExtension(host.preset);
                current.Text = !enabled ? "Connect a projector to choose a preset." :
                    host.modeIndex != 2 || name.Length == 0 ? "Choose a preset to start MilkDrop." : name;
                var receiver = (host.chosen ?? host.projectors.FirstOrDefault())?.Display;
                var queued = (host.chosen ?? host.projectors.FirstOrDefault())?.Rotation.QueuedFile;
                upcoming.Text = receiver?.CanPrepare == true && queued != null && receiver.Preload != null ?
                    $"Next · {Path.GetFileNameWithoutExtension(queued)}  ·  {receiver.Preparation}" : "";
                upcoming.Visibility = upcoming.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                previous.IsEnabled = next.IsEnabled = enabled && files.Length > 0;
                random.IsEnabled = enabled && files.Length > 1;
                favorite.IsEnabled = enabled && name.Length > 0;
                favorite.Content = Prefs.FavoritePresets.Contains(name) ? "Unfavorite" : "Favorite";
                apply.IsEnabled = enabled && list.SelectedIndex >= 0;
            }
            list.SelectionChanged += (_,_) => apply.IsEnabled = host.display != null && list.SelectedIndex >= 0;
            list.DoubleTapped += (_,_) => SelectPreset();
            query.TextChanged += (_,_) => Filter();
            update += Refresh;
            Refresh();
            if (!host.SamePreset && host.projectors.Count > 1)
            {
                var each = host.projectors.ToArray();
                Section("Preset control",Options("Choose presets for",["All projectors",..each.Select(host.ProjectorTitle)],host.chosen == null ? 0 : Array.IndexOf(each,host.chosen)+1,
                    i => { host.chosen = i == 0 || !host.projectors.Contains(each[i-1]) ? null : each[i-1]; Refresh(); },"Also for presets that you choose in the visualizer."));
            }
            Section("Projector presets",Inset(new StackPanel { Spacing = 10, Children = {
                current,upcoming,Layout(false,(previous,false),(next,false),(random,false),(favorite,false)),
                query,list,apply } }));
            var times = UserPreferences.PresetIntervals.Where(s => s > 0).ToArray();
            var blends = UserPreferences.VisualBlendTimes;
            var interval = Options("Interval",times.Select(s => s+" seconds").ToArray(),
                Array.IndexOf(times,Prefs.VisualSeconds == 0 ? 20 : Prefs.VisualSeconds),i => host.ChangeInterval(times[i]));
            Enable(interval,Prefs.VisualChange != 0);
            var blend = Options("Blend time",blends.Select(n => $"{n:0.#} seconds").ToArray(),
                Array.IndexOf(blends,Prefs.BlendSeconds),i => { Prefs.BlendSeconds = blends[i]; host.UpdateDisplay(); });
            Enable(blend,Prefs.BlendPresets);
            Section("MilkDrop settings",Inset(Paragraph("Rotation, favorites and blending are shared with the desktop visualizer.")),
                Options("Change preset",UserPreferences.VisualChanges,Prefs.VisualChange,i =>
                {
                    host.ChangePresetSchedule(i);
                    Enable(interval,i != 0);
                }),interval,
                Options("Next preset",["Random","Alphabetical"],Prefs.VisualShuffle ? 0 : 1,i => Prefs.VisualShuffle = i == 0),
                ToggleRow("Rotate favorites",Prefs.RotateFavorites,on => { Prefs.RotateFavorites = on; host.RefreshRotation(); }),
                ToggleRow("Blend between presets",Prefs.BlendPresets,on =>
                {
                    Prefs.BlendPresets = on;
                    Enable(blend,on);
                    host.UpdateDisplay();
                }),blend,
                ToggleRow("Limit brightness changes",Prefs.ReduceFlashing,on => { Prefs.ReduceFlashing = on; host.UpdateDisplay(); }),
                ToggleRow("Reduce flashing",Prefs.FilterFlashing,host.FilterPresets));
        }
    }
}
