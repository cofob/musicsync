using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;

namespace MusicSync;

sealed partial class MainWindow
{
    sealed partial class SettingsWindow
    {
        UserPreferences Prefs => host.prefs;

        void General()
        {
            var tooltip = ToggleRow("Show song in the tray tooltip",Prefs.TrayTitle,on =>
            {
                Prefs.TrayTitle = on;
                host.UpdateTray();
            });
            var notify = ToggleRow("Song notifications",Prefs.NotifyTrack,on => Prefs.NotifyTrack = on,
                "Only when MusicSync is in the background.");
            Enable(notify,Prefs.ShowTray);
            Enable(tooltip,Prefs.ShowTray);
            var tray = ToggleRow("Show MusicSync in the system tray",Prefs.ShowTray,on =>
            {
                if (!on && !host.AppWindow.IsVisible && host.mini == null) host.ShowMain();
                if (!on) host.trayPlayer?.Close();
                Prefs.ShowTray = on;
                host.tray.Visible = on && !Smoke.Enabled;
                Enable(notify,on);
                Enable(tooltip,on);
            },"Click for the player and queue. Right-click for window controls.");
            Section("Windows",tray,tooltip,notify);
            Section("MiniPlayer",
                ToggleRow("Keep above other windows",Prefs.PinMini,on =>
                {
                    Prefs.PinMini = on;
                    host.SetMiniPin(on);
                }),
                ToggleRow("Hide controls when idle",Prefs.AutoHideMini,on => Prefs.AutoHideMini = on,
                    "Move the pointer over the cover to show the controls again."));
            Section("MusicSync",Setting("Using MusicSync",Command("View guide",Guide),"Player controls, library and queue"),
                Setting("Server",Button("View account",() => Select(SettingsPage.Server)),
                    Demo.Public ? "Navidrome public demo · Read-only" : Demo.Enabled ? "Local demo" : host.server?.HostName ?? "Not connected"));
        }

        Task Guide() => ShowDialog("Using MusicSync",new ScrollViewer { MaxHeight = 390, Content = new StackPanel
        {
            Spacing = 16, Children = {
                Copy("Play music","Double-click a song, or use the Play button on an album. Select the track artwork in the bottom player to open Now Playing. Press Escape to return."),
                Copy("MiniPlayer","Select the arrow in a square for a compact player. Pin the window, move the pointer over the cover for controls, or press Escape to return."),
                Copy("Lyrics and visualization","Open Lyrics to follow a song. Select a timed line to jump to it. Select Visualizer in either player to open MilkDrop."),
                Copy("Queue and library","Right-click a song for more actions. Drag songs or albums to Up Next, Downloads, Playlists or iPod. Right-click a queue item to move it or press Delete to remove it."),
                Copy("Keyboard","Ctrl + F opens search. Alt + Left takes you back. Ctrl + , opens Settings.")
            }
        } },"","Done");

        void Appearance()
        {
            var names = new[] { "Rose","Blue","Purple","Teal","Green","Orange" };
            var palette = Row();
            palette.Spacing = 5;
            void Mark()
            {
                for (int i=0;i<palette.Children.Count;i++)
                {
                    var color = (Button)palette.Children[i];
                    color.Content = Prefs.Accent == i ? Glyph("\uE73E",14) : null;
                    AutomationProperties.SetItemStatus(color,Prefs.Accent == i ? "Selected" : "");
                }
            }
            for (int i=0;i<accents.Length;i++)
            {
                int index = i;
                var circle = IconButton(Glyph("\uE73E"),names[i],() =>
                {
                    host.SetAccent(index);
                    host.SavePreferences();
                    Mark();
                });
                circle.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(accents[i]);
                circle.Foreground = White;
                circle.Height = circle.Width = 26;
                palette.Children.Add(circle);
            }
            Mark();
            Section("Library",
                Options("Color mode",UserPreferences.Themes,Prefs.Theme,host.SetTheme,width:202),
                Setting("Accent color",palette),
                Options("Album covers",["Small","Medium","Large"],Prefs.CoverSize,i =>
                {
                    Prefs.CoverSize = i;
                    host.ApplyTileSize();
                }),
                Options("Song rows",["Comfortable","Compact"],Prefs.CompactRows ? 1 : 0,i =>
                {
                    Prefs.CompactRows = i == 1;
                    host.ApplyTemplates();
                }),
                Options("Open at launch",UserPreferences.Startup,Array.IndexOf(UserPreferences.Startup,Prefs.StartPage),
                    i => Prefs.StartPage = UserPreferences.Startup[i]));
            var background = Choice("Background",UserPreferences.Backgrounds,Prefs.PlayerBackground,
                host.ChangeBackground,208);
            update += () =>
            {
                if (background.SelectedIndex != Prefs.PlayerBackground) background.SelectedIndex = Prefs.PlayerBackground;
            };
            Section("Now Playing",Setting("Background",background,"Music video uses a matching server video when one is available."));
            var rows = new List<FrameworkElement>();
            foreach (var name in editableRows)
                rows.Add(ToggleRow(name,!host.hiddenRows.Contains(name),on =>
                {
                    if (on) host.hiddenRows.Remove(name);
                    else host.hiddenRows.Add(name);
                    host.ApplyRows();
                }));
            Section("Show in sidebar",rows.ToArray());
        }

        void Shortcuts()
        {
            static FrameworkElement Keys(string name,string chord)
            {
                var tokens = Row();
                tokens.Spacing = 4;
                foreach (var part in chord.Split('+'))
                {
                    var text = Label(part,13);
                    text.FontWeight = FontWeights.SemiBold;
                    tokens.Children.Add(new Border { Background = Palette.Control, CornerRadius = new(5),
                        Child = text, Padding = new(9,4,9,4) });
                }
                return Setting(name,tokens);
            }
            Section("Playback",
                ToggleRow("Use Windows media keys",Prefs.EnableShortcuts,on =>
                {
                    Prefs.EnableShortcuts = on;
                    if (host.transport != null) host.transport.IsEnabled = on && (host.position >= 0 || host.player.Source != null);
                }));
            GlobalShortcuts();
            Section("In MusicSync",Keys("Settings","Ctrl+,"),Keys("Search","Ctrl+F"),Keys("Back","Alt+←"),
                Keys("Full screen in Now Playing","F11"),Keys("Return to library","Esc"));
            Section("Visualizer",Keys("Open visualizer","Ctrl+T"),Keys("Standalone visualizer","Ctrl+Shift+T"),
                Keys("Keep controls visible","P"),Keys("Frame rate","I"),Keys("Random preset","R"),
                Keys("Browse presets","B"),Keys("Previous preset","←"),Keys("Next preset","→"),
                Keys("Full screen","F"),Keys("Close browser or exit full screen","Esc"));
        }
    }
}
