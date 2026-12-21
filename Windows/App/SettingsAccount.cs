using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using System.Diagnostics;
using Windows.ApplicationModel.DataTransfer;
using Windows.Security.Credentials;

namespace MusicSync;

sealed partial class MainWindow
{
    sealed partial class SettingsWindow
    {
        PasswordBox? secret;

        void ServerPage()
        {
            if (Demo.Public || Demo.Enabled)
            {
                string name = Demo.Public ? "Navidrome public demo" : "Local demo";
                Section("Current account",
                    Setting(name,Command("Test connection",async () =>
                    {
                        if (host.server is not {} demo) throw new InvalidOperationException("The demo is still connecting.");
                        await demo.Call("ping");
                        Message("Connected to "+demo.HostName,InfoBarSeverity.Success);
                    }),host.server?.HostName ?? "Connecting…"),
                    Inset(Paragraph(Demo.Public
                        ? "This shared library is read-only. Downloads and listening history stay on this PC."
                        : "The local demo runs on this PC and resets its server data when you leave.")));
                Section("Your library",Inset(new StackPanel { Spacing = 12, Children = {
                    Paragraph("Connect your own Navidrome or Subsonic account in a separate MusicSync profile. Your demo window will stay open.",false,14),
                    Command("Open personal settings",() =>
                    {
                        Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--server-settings")
                            { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory });
                        return Task.CompletedTask;
                    },true) } }));
                return;
            }

            var path = Path.Combine(Root,"account");
            var account = File.Exists(path) ? File.ReadAllLines(path) : [];
            var url = new TextBox { Header = "Server URL", PlaceholderText = "https://music.example.com",
                Text = account.ElementAtOrDefault(0) ?? "", IsSpellCheckEnabled = false, IsTextPredictionEnabled = false };
            var user = new TextBox { Header = "Username", Text = account.ElementAtOrDefault(1) ?? "",
                IsSpellCheckEnabled = false, IsTextPredictionEnabled = false };
            var password = secret = new PasswordBox { Header = "Password" };
            var result = Paragraph("");
            result.IsTextSelectionEnabled = true;
            result.Visibility = Visibility.Collapsed;
            bool SavedIdentity() => account.Length >= 2 && account[0] == url.Text.Trim() && account[1] == user.Text.Trim();
            void UpdatePrompt()
            {
                password.PlaceholderText = SavedIdentity() ? "Use saved Windows credential" : "Enter password";
                result.Visibility = Visibility.Collapsed;
            }
            url.TextChanged += (_,_) => UpdatePrompt();
            user.TextChanged += (_,_) => UpdatePrompt();
            UpdatePrompt();
            int version = revision;
            async Task Connect(bool save)
            {
                var endpoint = url.Text.Trim();
                if (endpoint != "" && !endpoint.Contains("://")) endpoint = "https://"+endpoint;
                var username = user.Text.Trim();
                if (!Uri.TryCreate(endpoint,UriKind.Absolute,out var uri) || uri.Scheme is not ("http" or "https") ||
                    uri.Host == "" || uri.UserInfo+uri.Query+uri.Fragment != "" || endpoint.Any(char.IsControl))
                    throw new ArgumentException("Enter a server address such as https://music.example.com.");
                if (username.Length == 0 || username.Any(char.IsControl)) throw new ArgumentException("Enter a username.");
                var value = password.Password;
                if (value.Length == 0 && SavedIdentity())
                {
                    try
                    {
                        var stored = new PasswordVault().Retrieve("MusicSync:"+account[0],account[1]);
                        stored.RetrievePassword();
                        value = stored.Password;
                    }
                    catch (Exception) { throw new InvalidOperationException("Enter the password again to update your Windows credential."); }
                }
                if (value.Length == 0) throw new ArgumentException("Enter a password.");
                if (uri.Scheme == "http" && !uri.IsLoopback &&
                    !await Confirm("Connect over HTTP?","An unencrypted connection can expose music and account data. Use HTTPS when possible.","Connect")) return;
                var server = new Server(endpoint,username,value) { RequestSeconds = Prefs.Timeout };
                notice.IsOpen = false;
                result.Text = "Testing connection…";
                result.Visibility = Visibility.Visible;
                url.IsEnabled = user.IsEnabled = password.IsEnabled = false;
                try
                {
                    var info = await server.Call("ping");
                    if (!Active(version)) return;
                    if (save)
                    {
                        result.Text = "Connected. Loading library…";
                        await host.ChangeAccount(server,endpoint,username,value);
                        if (!Active(version)) return;
                        account = [endpoint,username];
                        url.Text = endpoint;
                        user.Text = username;
                        password.Password = "";
                        UpdatePrompt();
                        result.Text = $"Connected · {host.songs.Count:N0} songs";
                        result.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        var details = new[] { "Connected",info.Str("type"),info.Str("serverVersion") }.Where(s => s != "");
                        result.Text = string.Join(" · ",details);
                    }
                }
                catch
                {
                    result.Visibility = Visibility.Collapsed;
                    throw;
                }
                finally { if (!disposed) url.IsEnabled = user.IsEnabled = password.IsEnabled = true; }
            }
            var test = Command("Test connection",() => Connect(false));
            var apply = Command("Save and connect",() => Connect(true),true);
            Section("Navidrome or Subsonic",Inset(new StackPanel { Spacing = 14, Children = {
                url,user,password,Paragraph("MusicSync uses HTTPS by default and stores your password in Windows Credential Manager."),
                Row(apply,test),result } }));
            if (host.server == null)
                Section("Explore first",Setting("Navidrome demo",Command("Open demo",() =>
                {
                    Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--public-demo")
                        { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory });
                    return Task.CompletedTask;
                }),"Browse a read-only public library without signing in."));
        }

        public static void CopyText(string text)
        {
            var data = new DataPackage();
            data.SetText(text);
            Clipboard.SetContent(data);
        }

        void Sharing()
        {
            if (!HasAccount()) return;
            var account = host.server!;
            int version = revision;
            var rows = new StackPanel { Spacing = 8 };
            async Task RefreshLinks()
            {
                rows.Children.Clear();
                rows.Children.Add(Paragraph("Loading shared links…"));
                var links = await ShareLink.Read(account);
                if (!Active(version) || account != host.server) return;
                rows.Children.Clear();
                if (links.Length == 0) rows.Children.Add(Paragraph("No shared links yet."));
                foreach (var link in links)
                {
                    var url = link.Url;
                    var name = link.Description;
                    var details = new List<string>();
                    if (link.Count > 0) details.Add(SongCount(link.Count));
                    if (link.Visits is int visits) details.Add(visits == 1 ? "1 visit" : $"{visits:N0} visits");
                    if (link.Expires is { } expires) details.Add((expires <= DateTimeOffset.Now ? "Expired " : "Expires ")+expires.ToString("d"));
                    var text = string.Join("   ·   ",details);
                    var copy = Command("Copy",() =>
                    {
                        CopyText(url);
                        Message("Link copied",InfoBarSeverity.Success);
                        return Task.CompletedTask;
                    });
                    var delete = Command("Delete",async () =>
                    {
                        if (await Confirm("Delete this link?","People who have the link will lose access.","Delete"))
                        {
                            await link.Revoke(account);
                            if (Active(version)) await RefreshLinks();
                        }
                    });
                    var row = Setting(name,Row(copy,delete),text);
                    ToolTipService.SetToolTip(row,url);
                    rows.Children.Add(Group(row));
                }
            }
            Section("Public links",Setting("Shared music",Command("Refresh",RefreshLinks),"Anyone with the link can listen until it expires or you revoke it."));
            content.Children.Add(rows);
            Load();
            async void Load()
            {
                try { await RefreshLinks(); }
                catch (Exception ex)
                {
                    if (!Active(version)) return;
                    rows.Children.Clear();
                    rows.Children.Add(Paragraph("Sharing may be disabled on this server."));
                    Error(ex);
                }
            }
        }

        bool HasAccount()
        {
            if (host.server != null && host.library != null) return true;
            Section("Connect a library",Setting("Server account",Button("Open Server",() => Select(SettingsPage.Server)),
                "Connect your music server to use these options."));
            return false;
        }
    }
}
