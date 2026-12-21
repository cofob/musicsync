using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace MusicSync;

sealed partial class MainWindow
{
    static async Task CaptureForTest(FrameworkElement element,string name)
    {
        if (!Smoke.Enabled || Environment.GetEnvironmentVariable("MUSICSYNC_SCREENSHOTS") != "1") return;
        var image = new RenderTargetBitmap();
        await image.RenderAsync(element);
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId,output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,(uint)image.PixelWidth,
            (uint)image.PixelHeight,96,96,(await image.GetPixelsAsync()).ToArray());
        await encoder.FlushAsync();
        output.Seek(0);
        using var reader = output.AsStreamForRead();
        await using var target = File.Create(Path.Combine(Smoke.Folder,name+".png"));
        await reader.CopyToAsync(target);
    }

    async Task CheckAdvancedUI()
    {
        if (!Smoke.Enabled || demo == null || library == null) throw new InvalidOperationException();
        OpenPreferences(SettingsPage.Advanced);
        var panel = preferences!;
        await Task.Delay(250);
        var choices = TestControls<ComboBox>(panel.Body).ToDictionary(b => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(b));
        prefs.UseLyricsService = true;
        choices["LRCLIB lyrics"].SelectedIndex = (int)ServiceRule.Deny;
        choices["Internet radio"].SelectedIndex = (int)ServiceRule.Deny;
        choices["MilkDrop preset packs"].SelectedIndex = (int)ServiceRule.Deny;
        choices["Artwork cache limit"].SelectedIndex = 0;
        await Task.Delay(120);
        if (prefs.UseLyricsService || prefs.LyricAccess != ServiceRule.Deny || prefs.RadioAccess != ServiceRule.Deny ||
            prefs.PresetAccess != ServiceRule.Deny || library.ArtworkLimit != 100_000_000L)
            throw new Exception("Service and cache preferences");
        var before = library.Measure();
        var previous = library;
        var reset = panel.ConfirmReset();
        bool shown = false;
        for (int i=0;i<45 && !shown;i++)
        {
            await Task.Delay(50);
            foreach (var popup in Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(panel.Body.XamlRoot))
            {
                if (popup.Child is not { } child) continue;
                var confirm = TestControls<Button>(child).FirstOrDefault(b => b.Content as string == "Reset" && b.IsEnabled && b.ActualHeight > 0);
                if (confirm == null) continue;
                ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(confirm)).Invoke();
                shown = true;
                break;
            }
        }
        if (!shown) throw new Exception("Missing reset confirmation");
        await reset;
        if (library != previous || library.Measure() != before || library.Load().Count != 24 || prefs.LyricAccess != ServiceRule.Ask ||
            prefs.CompactRows || prefs.CoverSize != 1 || UserPreferences.Read(PreferencePath).CoverCacheMB != 500)
            throw new Exception("Reset did not preserve the library or restore appearance");
        panel.Close();
        Smoke.Log("Service controls, cache limit and confirmed settings reset with library preserved");
    }

    async Task CheckSettings()
    {
        OpenPreferences();
        var panel = preferences ?? throw new Exception("Settings did not open.");
        await Task.Delay(350);
        foreach (var surface in new UIElement[] { libraryShell,panel.Content })
        {
            if (surface.KeyboardAcceleratorPlacementMode != Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden ||
                !surface.KeyboardAccelerators.Any(key => key.IsEnabled && key.Key == Windows.System.VirtualKey.F &&
                    key.Modifiers == Windows.System.VirtualKeyModifiers.Control))
                throw new Exception("Search shortcut missing or showing a window-wide tooltip");
        }
        Smoke.Log("Ctrl+F enabled without window-wide tooltips in library and settings");
        foreach (var item in SettingsIndex.Search("",true))
        {
            panel.Select(item.Page);
            await Task.Delay(155);
            if (panel.Selected != item.Page || panel.Body.ActualHeight <= 0 ||
                panel.Body is not StackPanel { Children.Count: > 0 } || panel.Offset > 1)
                throw new Exception("Settings layout failed · "+item.Title);
            await CaptureForTest((FrameworkElement)panel.Content,"Settings-"+item.Page);
            if (item.Page == SettingsPage.Appearance)
            {
                var choice = TestControls<ComboBox>(panel.Content).Single(control =>
                    Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(control) == "Color mode");
                foreach (int index in new[] {2,1,0})
                {
                    choice.SelectedIndex = index;
                    await Task.Delay(180);
                    if (prefs.Theme != index || playerHost.RequestedTheme != (ElementTheme)index ||
                        playerHost.ActualTheme != ((FrameworkElement)panel.Content).ActualTheme ||
                        Palette.Dark != (playerHost.ActualTheme == ElementTheme.Dark))
                        throw new Exception("Theme mismatch · "+index);
                    if (index == 0) continue;
                    string mode = UserPreferences.Themes[index];
                    await GrabWindow(panel,"Settings-"+mode);
                    await GrabWindow(this,"Library-Home-"+mode);
                }
                Smoke.Log("Windows, dark and light appearance through the Settings picker");
            }
            if (item.Page == SettingsPage.Visualizer)
            {
                panel.ScrollTo(630);
                await Task.Delay(250);
                await CaptureForTest((FrameworkElement)panel.Content,"Settings-Change");
            }
            if (item.Page == SettingsPage.Shortcuts)
            {
                var toggle = TestControls<ToggleSwitch>(panel.Content).Single(control =>
                    Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(control) == "Global shortcuts");
                toggle.IsOn = true;
                await Task.Delay(130);
                await ClickForTest(panel.Content,"Record Volume up");
                panel.AssignKey("louder",new(0x20,3));
                if (prefs.Bindings.ContainsKey("play") || prefs.Bindings["louder"].Key != 32 || !prefs.GlobalKeys)
                    throw new Exception("Move shortcut");
                panel.AssignKey("play",new(0x20,3));
                await ClickForTest(panel.Content,"Clear Next song");
                if (prefs.Bindings.ContainsKey("next")) throw new Exception("Clear shortcut");
                await ClickForTest(panel.Content,"Restore defaults");
                if (prefs.Bindings.Count != 3 || prefs.Bindings["next"].Key != 39) throw new Exception("Restore shortcuts");
                await CaptureForTest((FrameworkElement)panel.Content,"Settings-Bindings");
                toggle.IsOn = false;
                var chords = new Dictionary<string,KeyChord> { ["play"] = new(134,7) };
                using (var first = new Hotkeys(chords,_ => {}))
                using (var second = new Hotkeys(chords,_ => {}))
                    if (first.Taken.Count == 0 && !second.Taken.Contains("play")) throw new Exception("Hotkey conflict ignored");
                Smoke.Log("Global shortcut reassignment, clearing, defaults and Win32 conflict detection");
            }
            if (item.Page == SettingsPage.Playback)
            {
                panel.ScrollTo(815);
                await Task.Delay(175);
                await CaptureForTest((FrameworkElement)panel.Content,"Settings-Equalizer");
                if (panel.Offset < 10) throw new Exception("Playback settings do not scroll");
            }
        }
        panel.Query = "nowherewxyz";
        await Task.Delay(150);
        if (panel.HasResults) throw new Exception("Settings search must show an empty state.");
        panel.Query = "equalizer";
        for (int i=0; i<35 && panel.Offset < 10; i++) await Task.Delay(35);
        await Task.Delay(225);
        await CaptureForTest((FrameworkElement)panel.Content,"Settings-Search");
        if (!panel.HasResults || panel.Selected != SettingsPage.Playback || panel.Offset < 10)
            throw new Exception($"Settings search failed · {panel.HasResults} {panel.Selected} {panel.Offset}.");
        panel.AppWindow.ResizeClient(new(640,510));
        await Task.Delay(275);
        await CaptureForTest((FrameworkElement)panel.Content,"Settings-Compact");
        panel.Select(SettingsPage.Appearance);
        panel.Close();
        await Task.Delay(225);
        OpenPreferences();
        await Task.Delay(150);
        if (preferences is not { Selected: SettingsPage.Appearance } || preferences == panel)
            throw new Exception("Failed to reopen Settings");
        preferences.Close();
        if (!Smoke.Background) Activate();
        Smoke.Log("Settings · all pages, navigation, scroll reset, search, resize and reopen");
    }
}
