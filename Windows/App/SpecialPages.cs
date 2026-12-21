using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MusicSync;

sealed partial class MainWindow
{
    readonly Grid specialPage = new() { Visibility = Visibility.Collapsed };
    Action<string>? specialFilter;
    Action? leavePage;

    void CloseSpecialPage()
    {
        ResetArtistLayout();
        leavePage?.Invoke();
        specialFilter = null;
        leavePage = null;
        specialPage.Children.Clear();
        specialPage.Visibility = Visibility.Collapsed;
    }

    void ShowSpecialPage(string name,FrameworkElement content,Action<string> filter,Action? leaving = null)
    {
        CloseSpecialPage();
        bindingPage = true;
        try
        {
            inDetail = false;
            page = heading.Text = name;
            if (editableRows.Contains(name)) prefs.LastPage = name;
            SelectPage(name);
            heading.Visibility = Visibility.Visible;
            backButton.Visibility = navigation.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            UseTable(false);
            statsButton.Visibility = sortBy.Visibility = statsPeriod.Visibility = newPlaylist.Visibility =
                favoritesPicker.Visibility = groups.Visibility = tools.Visibility = list.Visibility =
                tiles.Visibility = home.Visibility = empty.Visibility = Visibility.Collapsed;
            list.Header = list.Footer = list.ItemsSource = tiles.ItemsSource = groups.ItemsSource = null;
            sections = [];
            view = [];
            search.Text = "";
            search.PlaceholderText = "Find in "+name;
            specialPage.Children.Add(content);
            specialPage.Visibility = Visibility.Visible;
            specialFilter = filter;
            leavePage = leaving;
        }
        finally { bindingPage = false; }
    }

    static ScrollViewer HorizontalStrip(FrameworkElement content) => new() {
        Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollMode = ScrollMode.Disabled, HorizontalContentAlignment = HorizontalAlignment.Stretch };

    static FrameworkElement EmptyPage(string icon,string title,string hint,Button? action = null)
    {
        var symbol = Glyph(icon,42);
        symbol.Foreground = Accent;
        var line = SectionLabel(title);
        line.TextAlignment = TextAlignment.Center;
        var text = Label(hint,14,true);
        text.TextWrapping = TextWrapping.Wrap;
        text.TextAlignment = TextAlignment.Center;
        var stack = new StackPanel { MaxWidth = 430, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Spacing = 10, Margin = new(12,12,12,90), Children = { symbol,line,text } };
        if (action != null)
        {
            action.HorizontalAlignment = HorizontalAlignment.Center;
            action.Margin = new(0,8,0,0);
            stack.Children.Add(action);
        }
        return stack;
    }
}
