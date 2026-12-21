using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace MusicSync;

sealed partial class MainWindow
{
    sealed partial class SettingsWindow
    {
        static TextBlock Paragraph(string text,bool secondary = true,double size = 13)
        {
            var label = Label(text,size,secondary);
            label.TextWrapping = TextWrapping.Wrap;
            label.TextTrimming = TextTrimming.None;
            return label;
        }

        static StackPanel Copy(string label,string? note)
        {
            var heading = Paragraph(label,false,14);
            var copy = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2, Children = { heading } };
            if (!string.IsNullOrEmpty(note)) copy.Children.Add(Paragraph(note));
            return copy;
        }

        static Grid Setting(string name,FrameworkElement control,string? note = null)
        {
            var label = Copy(name,note);
            if (string.IsNullOrEmpty(AutomationProperties.GetName(control))) AutomationProperties.SetName(control,name);
            if (note != null) AutomationProperties.SetHelpText(control,note);
            var row = Layout(false,(label,true),(control,false));
            row.ColumnSpacing = 16;
            row.MinHeight = 50;
            row.Padding = new(16,9,16,9);
            control.VerticalAlignment = VerticalAlignment.Center;
            return row;
        }

        static void Enable(Grid row,bool enabled)
        {
            if (row.Children[1] is Control control) control.IsEnabled = enabled;
            else if (row.Children[1] is Panel group)
                foreach (var child in group.Children.OfType<Control>()) child.IsEnabled = enabled;
            row.Children[0].Opacity = enabled ? 1 : .74;
        }

        static Border Inset(UIElement body) => new() { Padding = new(16,14,16,14), Child = body };

        static Border Group(params FrameworkElement[] rows)
        {
            var stack = new StackPanel();
            foreach (var row in rows)
            {
                if (stack.Children.Count > 0) stack.Children.Add(new Border { Background = Palette.Rule, Height = 1, Margin = new(16,0,0,0) });
                stack.Children.Add(row);
            }
            return new Border { Background = Palette.Group, BorderBrush = Palette.Line, BorderThickness = new(1),
                CornerRadius = new(12), Child = stack };
        }

        void Section(string heading,params FrameworkElement[] rows)
        {
            var group = new StackPanel { Spacing = 8 };
            if (!string.IsNullOrWhiteSpace(heading))
            {
                var label = Label(heading,15);
                label.FontWeight = FontWeights.SemiBold;
                label.Margin = new(2,0,0,0);
                AutomationProperties.SetHeadingLevel(label,Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
                group.Children.Add(label);
            }
            group.Children.Add(Group(rows));
            content.Children.Add(group);
        }

        static ComboBox Choice(string name,string[] choices,int selection,Action<int> change,double width = 168)
        {
            var picker = new ComboBox { Width = width, ItemsSource = choices, SelectedIndex = selection,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, CornerRadius = new(7) };
            AutomationProperties.SetName(picker,name);
            picker.SelectionChanged += (_,_) =>
            {
                if (picker.SelectedIndex >= 0) change(picker.SelectedIndex);
            };
            return picker;
        }

        Grid Options(string name,string[] choices,int selection,Action<int> change,string? note = null,double width = 168)
        {
            return Setting(name,Choice(name,choices,selection,i =>
            {
                try { change(i); host.SavePreferences(); }
                catch (Exception ex) { Error(ex); }
            },width),note);
        }

        ToggleSwitch ToggleControl(string name,bool value,Action<bool> change)
        {
            var toggle = new ToggleSwitch { IsOn = value, MinWidth = 0, Width = 48, OnContent = "", OffContent = "",
                HorizontalAlignment = HorizontalAlignment.Right };
            toggle.Resources["ToggleSwitchFillOn"] = Accent;
            toggle.Resources["ToggleSwitchFillOnPointerOver"] = Accent;
            AutomationProperties.SetName(toggle,name);
            bool restoring = false;
            toggle.Toggled += (_,_) =>
            {
                if (restoring) return;
                try { change(toggle.IsOn); host.SavePreferences(); }
                catch (Exception ex)
                {
                    restoring = true;
                    toggle.IsOn = !toggle.IsOn;
                    restoring = false;
                    Error(ex);
                }
            };
            return toggle;
        }

        Grid ToggleRow(string name,bool value,Action<bool> change,string? note = null) =>
            Setting(name,ToggleControl(name,value,change),note);

        static Button Button(string name,Action action,bool primary = false)
        {
            var button = ActionButton(name,action);
            button.CornerRadius = new(8);
            button.Padding = new(14,7,14,7);
            button.VerticalAlignment = VerticalAlignment.Center;
            if (primary)
            {
                button.Background = AccentFill;
                button.BorderThickness = new(0);
                button.Foreground = White;
                button.FontWeight = FontWeights.SemiBold;
            }
            AutomationProperties.SetName(button,name);
            return button;
        }

        Button Command(string name,Func<Task> run,bool primary = false)
        {
            var button = Button(name,() => {},primary);
            button.Click += async (_,_) =>
            {
                if (working) { Message("Another settings action is still running."); return; }
                int version = revision;
                working = true;
                button.IsEnabled = false;
                try { await run(); }
                catch (Exception ex) { if (Active(version)) Error(ex); }
                finally
                {
                    working = false;
                    if (Active(version)) button.IsEnabled = true;
                }
            };
            return button;
        }

        async Task<ContentDialogResult> ShowDialog(string title,UIElement body,string primary,string close = "Cancel")
        {
            if (disposed || modal != null) return ContentDialogResult.None;
            modal = new ContentDialog { XamlRoot = root.XamlRoot, RequestedTheme = root.RequestedTheme,
                Title = title, Content = body, PrimaryButtonText = primary, CloseButtonText = close };
            try { return await modal.ShowAsync(); }
            finally { modal = null; }
        }

        async Task<bool> Confirm(string question,string note,string confirm) =>
            await ShowDialog(question,Paragraph(note,false,14),confirm) == ContentDialogResult.Primary;

        void OpenLibrary(string page)
        {
            host.ShowMain();
            host.HideNow();
            host.Navigate(page);
        }
    }
}
