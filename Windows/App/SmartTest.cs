using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MusicSync;

sealed partial class MainWindow
{
    async Task PressDialog(string name)
    {
        if (!Smoke.Enabled) throw new InvalidOperationException();
        for (int tries=0;tries<50;tries++)
        {
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(playerHost.XamlRoot))
            {
                if (popup.Child is not { } child) continue;
                foreach (var button in TestControls<Button>(child))
                    if (button.IsEnabled && button.Content as string == name && button.ActualWidth > 0)
                    {
                        ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
                        await Task.Delay(150);
                        return;
                    }
            }
            await Task.Delay(50);
        }
        throw new Exception("Unavailable dialog button · "+name);
    }

    async Task CheckSmartUI()
    {
        if (!Smoke.Enabled || demo == null) throw new InvalidOperationException();
        await Browse(SmartPage);
        var original = SmartList.Create("Night train");
        var editor = new RuleEditor(this,original,true);
        var creating = editor.Open();
        async Task Preview(int count)
        {
            await Task.Delay(55);
            for (int i=0;i<60 && (!editor.Ready || editor.Matches.Length != count);i++) await Task.Delay(55);
            if (!editor.Ready || editor.Matches.Length != count)
                throw new Exception("Rule editor preview · "+editor.Matches.Length+" of "+count);
        }
        await Preview(24);
        var title = TestControls<TextBox>(editor.Body).First(item => AutomationProperties.GetName(item) == "Rule text");
        title.Text = "Mira";
        await Preview(8);
        await ClickForTest(editor.Body,"Add nested rules");
        var values = TestControls<TextBox>(editor.Body).Where(item => AutomationProperties.GetName(item) == "Rule text").ToArray();
        var fields = TestControls<ComboBox>(editor.Body).Where(item => AutomationProperties.GetName(item) == "Field").ToArray();
        fields[1].SelectedIndex = 2;
        await Task.Delay(80);
        values = TestControls<TextBox>(editor.Body).Where(item => AutomationProperties.GetName(item) == "Rule text").ToArray();
        values[1].Text = "Blue Hour";
        await Preview(4);
        await CaptureForTest(editor.Dialog,"RuleEditor");
        await PressDialog("Create");
        var rule = await creating ?? throw new Exception("Cancel instead of create");
        rule.Save(library!);
        await SavedRule(rule);
        await LibraryScreenshot("SmartDetail");
        if (view.Count != 4 || smartLinks.Children.Count != 1 || !inDetail || list.Header == null)
            throw new Exception("Playlist detail and sidebar");
        editor = new RuleEditor(this,rule,false);
        var editing = editor.Open();
        await Preview(4);
        TestControls<TextBox>(editor.Body).First(item => AutomationProperties.GetName(item) == "Rule text").Text = "zzz";
        await Preview(0);
        await PressDialog("Cancel");
        if (await editing != null || rule.Conditions!.Rules[0].Text != "Mira") throw new Exception("Draft changed the original");
        await DuplicateSmart(rule);
        if (smartLists.Length != 2 || smartLists[0].Key == smartLists[1].Key) throw new Exception("Duplicate playlist");
        await Browse(SmartPage);
        await LibraryScreenshot("SmartGrid");
        if (tiles.Items.Count != 2) throw new Exception("Smart playlist grid");
        foreach (var item in smartLists)
        {
            var deleting = DeleteSmart(item);
            await PressDialog("Delete");
            await deleting;
        }
        if (SmartList.Read(library!).Count != 0 || smartLinks.Children.Count != 0) throw new Exception("Delete smart playlists");
        Smoke.Log("Live smart playlist editor, nested groups, cancellation, cover, sidebar, duplication and delete");
    }
}
