using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace MusicSync;

sealed partial class MainWindow
{
    WindowsShare? windowsShare;
    WindowsShare ShareSheet => windowsShare ??= new WindowsShare(this);

    static Uri ItemLink(string kind,string id) => new($"musicsync://{kind}/{Uri.EscapeDataString(id)}");
    void CopyItem(string kind,string id)
    {
        SettingsWindow.CopyText(ItemLink(kind,id).AbsoluteUri);
        status.Text = "MusicSync link copied";
    }

    void AppLinkItems(MenuFlyout menu,string kind,string id,string title)
    {
        if (id.Length == 0) return;
        AddMenu(menu,"Copy MusicSync link","\uE71B",() => Run(() =>
        {
            CopyItem(kind,id);
            return Task.CompletedTask;
        }));
        AddMenu(menu,"Share MusicSync link…","\uE72D",() => Run(() =>
        {
            ShareSheet.Show(WindowsShare.Link(title,ItemLink(kind,id)));
            return Task.CompletedTask;
        }));
    }

    Task CopySelectionLink()
    {
        var songs = SelectedSongs();
        RequireServerItems(songs);
        SettingsWindow.CopyText(string.Join(Environment.NewLine,songs.Select(s => ItemLink("song",s.Id).AbsoluteUri)));
        status.Text = songs.Length == 1 ? "MusicSync link copied" : "MusicSync links copied";
        return Task.CompletedTask;
    }

    Task Share() => ShareMusic(SelectedSongs());

    async Task ShareMusic(Song[] tracks)
    {
        RequireServerItems(tracks);
        if (tracks.Length == 0) throw new InvalidOperationException("Choose songs to share.");
        var title = tracks.Length == 1 ? string.Join(" — ",new[] { tracks[0].Title,tracks[0].Artist }.Where(s => s.Length > 0)) :
            tracks.Select(s => s.Album).Distinct().Count() == 1 && tracks[0].Album != "" ? tracks[0].Album : SongCount(tracks.Length);
        await PublicLink(tracks.Select(s => s.Id).ToArray(),title);
    }

    async Task PublicLink(string[] ids,string title)
    {
        var account = server!;
        if (account.PublicDemo) throw new InvalidOperationException("The public demo is read-only.");
        var description = new TextBox { Header = "Description",Text = title,MaxLength = 255 };
        int[] days = [1,7,30,90,0];
        var expiry = new ComboBox { Header = "Expires",ItemsSource = new[] { "Tomorrow","In a week","In 30 days","In 90 days","Server default" },
            SelectedIndex = 1,HorizontalAlignment = HorizontalAlignment.Stretch };
        var download = new CheckBox { Content = "Allow downloads if supported" };
        var note = Label(demo != null ? "This demo link works only on this PC until you close MusicSync." :
            "Anyone with the link can listen. Revoke a link in Settings → Sharing.",13,true);
        note.TextWrapping = TextWrapping.Wrap;
        var body = new StackPanel { Width = 374, Spacing = 12,Children = { note,description,expiry,download } };
        if (ids.Length > 1) body.Children.Insert(0,Label(SongCount(ids.Length)+" selected",15));
        var dialog = Dialog("Create public link",body,"Create link");
        dialog.CloseButtonText = "Cancel";
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || server != account) return;
        int n = days[expiry.SelectedIndex];
        var link = await ShareLink.Create(account,ids,description.Text,download.IsChecked == true,
            n > 0 ? DateTimeOffset.UtcNow.AddDays(n) : null);
        var url = new TextBox { IsReadOnly = true,Text = link.Url,TextWrapping = TextWrapping.Wrap,Width = 370 };
        var result = Dialog("Your link is ready",url,"Copy link");
        result.SecondaryButtonText = "Share…";
        switch (await result.ShowAsync())
        {
            case ContentDialogResult.Primary: SettingsWindow.CopyText(link.Url); status.Text = "Link copied"; break;
            case ContentDialogResult.Secondary: ShareSheet.Show(WindowsShare.Link(title,new Uri(link.Url))); break;
        }
    }
}
