using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;
using Forms = System.Windows.Forms;

namespace MusicSync;

sealed partial class MainWindow
{
    sealed partial class SettingsWindow
    {
        readonly Dictionary<string,(Button Record,Button Clear,TextBlock Problem)> hotkeyRows = [];
        string? recording;

        static string FormatChord(KeyChord chord)
        {
            var keys = new List<string>();
            if ((chord.Modifiers & KeyChord.Control) != 0) keys.Add("Ctrl");
            if ((chord.Modifiers & KeyChord.Alt) != 0) keys.Add("Alt");
            if ((chord.Modifiers & KeyChord.Shift) != 0) keys.Add("Shift");
            keys.Add(chord.Key switch {
                37 => "←",38 => "↑",39 => "→",40 => "↓",32 => "Space",13 => "Enter",188 => ",",190 => ".",
                189 => "−",187 => "=",191 => "/",186 => ";",222 => "'",219 => "[",221 => "]",220 => "\\",
                >= 48 and <= 57 => ((char)chord.Key).ToString(),_ => ((Forms.Keys)chord.Key).ToString()
            });
            return string.Join(" + ",keys);
        }

        void SyncKeyRows()
        {
            foreach (var (name,row) in hotkeyRows)
            {
                bool listening = name == recording;
                bool assigned = Prefs.Bindings.TryGetValue(name,out var key);
                row.Record.Content = listening ? "Type shortcut…" : assigned ? FormatChord(key) : "Record shortcut";
                row.Record.IsEnabled = Prefs.GlobalKeys;
                row.Record.BorderBrush = listening ? Accent : Palette.Line;
                row.Record.BorderThickness = new(listening ? 2 : 1);
                row.Clear.IsEnabled = Prefs.GlobalKeys && assigned;
                row.Problem.Visibility = host.keys?.Taken.Contains(name) == true ? Visibility.Visible : Visibility.Collapsed;
                AutomationProperties.SetItemStatus(row.Record,row.Record.Content.ToString());
            }
        }

        void StartRecording(string name)
        {
            if (recording == name) { EndRecording(); return; }
            host.SuspendKeys();
            recording = name;
            SyncKeyRows();
            hotkeyRows[name].Record.Focus(FocusState.Programmatic);
        }

        void EndRecording()
        {
            if (recording == null) return;
            recording = null;
            host.SetKeys(Prefs.GlobalKeys);
            SyncKeyRows();
        }

        public void AssignKey(string name,KeyChord? chord)
        {
            try
            {
                var old = MusicSync.Shortcuts.Assign(Prefs.Bindings,name,chord);
                if (recording != null) EndRecording();
                else { host.SetKeys(Prefs.GlobalKeys); SyncKeyRows(); }
                host.SavePreferences();
                if (old != null) Message("Shortcut moved from "+MusicSync.Shortcuts.Titles[old]+".");
                else if (host.keys?.Taken.Contains(name) == true) Message("This shortcut is already in use.");
            }
            catch (Exception ex) { Error(ex); }
        }

        void RecordKey(object sender,KeyRoutedEventArgs e)
        {
            if (recording is not { } target) return;
            e.Handled = true;
            if (KeyChord.Modifier((int)e.Key)) return;
            static bool Held(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
            int flags = (Held(VirtualKey.Control) ? KeyChord.Control : 0)|(Held(VirtualKey.Menu) ? KeyChord.Alt : 0)|
                (Held(VirtualKey.Shift) ? KeyChord.Shift : 0);
            if (e.Key == VirtualKey.Escape && flags == 0) { EndRecording(); return; }
            if (e.Key is VirtualKey.Delete or VirtualKey.Back && flags == 0) { AssignKey(target,null); return; }
            if (Held(VirtualKey.LeftWindows) || Held(VirtualKey.RightWindows))
            { Message("Use Ctrl, Alt or a function key for a global shortcut."); return; }
            AssignKey(target,new KeyChord((int)e.Key,flags));
        }

        void GlobalShortcuts()
        {
            hotkeyRows.Clear();
            var toggle = ToggleRow("Global shortcuts",Prefs.GlobalKeys,on =>
            {
                EndRecording();
                host.SetKeys(on);
                SyncKeyRows();
            },"Use Ctrl or Alt with a key, or a function key. Esc cancels recording. Delete clears a shortcut.");
            var rows = new List<FrameworkElement> { toggle };
            foreach (var (name,title) in MusicSync.Shortcuts.Titles)
            {
                var capture = Button("",() => StartRecording(name));
                capture.Width = 164;
                capture.Padding = new(6,7,6,7);
                capture.LostFocus += (_,_) => { if (recording == name) EndRecording(); };
                AutomationProperties.SetName(capture,"Record "+title);
                var clear = IconButton(Glyph("\uE711",12),"Clear "+title,() => AssignKey(name,null));
                var warning = Paragraph("In use by another app");
                var row = Setting(title,Row(capture,clear));
                ((StackPanel)row.Children[0]).Children.Add(warning);
                rows.Add(row);
                hotkeyRows[name] = (capture,clear,warning);
            }
            var reset = Button("Restore defaults",() =>
            {
                EndRecording();
                Prefs.Bindings = MusicSync.Shortcuts.Defaults();
                host.SetKeys(Prefs.GlobalKeys);
                host.SavePreferences();
                SyncKeyRows();
            });
            rows.Add(Setting("Default shortcuts",reset));
            Section("In any app",rows.ToArray());
            SyncKeyRows();
        }
    }
}
