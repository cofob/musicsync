using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;

namespace MusicSync;

sealed partial class MainWindow
{
    readonly ListView artistRows = new() { SelectionMode = ListViewSelectionMode.Single,
        SingleSelectionFollowsFocus = true, Padding = new(0,0,9,92) };
    readonly ComboBox artistIndex = new() { MinWidth = 65,Width = 74,PlaceholderText = "A–Z" };
    readonly TextBlock artistCount = Label("",13,true);
    Grid artistArea = null!;
    Grid artistRail = null!;
    Button artistMode = null!;
    bool artistSplit,choosingArtist,updatingArtists;
    string? lastArtist;

    Grid BuildArtistArea(FrameworkElement content)
    {
        artistRows.ItemTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <Grid Height="54" ColumnSpacing="10">
                <Grid.ColumnDefinitions><ColumnDefinition Width="40"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
                <Border Width="40" Height="40" CornerRadius="20" Background="{ThemeResource ControlFillColorSecondaryBrush}">
                  <Grid>
                    <FontIcon Glyph="&#xE716;" FontSize="15" Opacity=".45"/>
                    <Image Name="ArtistImage" Stretch="UniformToFill"/>
                  </Grid>
                </Border>
                <Border Grid.Column="1" BorderThickness="0,0,0,1" BorderBrush="{ThemeResource DividerStrokeColorDefaultBrush}">
                  <TextBlock Name="ArtistTitle" TextTrimming="CharacterEllipsis" VerticalAlignment="Center"/>
                </Border>
              </Grid>
            </DataTemplate>
            """);
        AutomationProperties.SetName(artistIndex,"Jump to artist initial");
        AutomationProperties.SetName(artistRows,"Artists");
        artistRows.ContainerContentChanging += (_,args) =>
        {
            if (args.InRecycleQueue || args.Item is not string key || !sections.TryGetValue(key,out var items) || items.Count == 0 ||
                args.ItemContainer.ContentTemplateRoot is not Grid row) return;
            var first = items[0];
            ((Image)row.FindName("ArtistImage")).Source = Cover(Portrait(first));
            ((TextBlock)row.FindName("ArtistTitle")).Text = key.Length > 0 ? key : "Unknown artist";
            Hint(row,key+" · "+SongCount(items.Count));
            var menu = CollectionMenu(() => Task.FromResult(items.ToArray()));
            FavoriteMenu(menu,first,false);
            row.ContextFlyout = menu;
        };
        artistRows.SelectionChanged += (_,_) =>
        {
            if (updatingArtists || !artistSplit || !artistRows.IsLoaded || artistRows.SelectedItem is not string key) return;
            SelectArtist(key);
        };
        artistIndex.SelectionChanged += (_,_) =>
        {
            if (updatingArtists || !artistSplit || artistIndex.SelectedItem is not string initial) return;
            var match = artistRows.Items.OfType<string>().FirstOrDefault(name => Initial(name) == initial);
            if (match != null) SelectArtist(match);
        };
        var summary = Layout(false,(artistCount,true),(artistIndex,false));
        summary.Margin = new(8,0,14,0);
        artistRail = Layout(true,(summary,false),(artistRows,true));
        artistRail.BorderBrush = Palette.Rule;
        artistRail.BorderThickness = new(0,0,1,0);
        artistRail.Visibility = Visibility.Collapsed;
        artistArea = Layout(false,(artistRail,false),(content,true));
        artistArea.ColumnSpacing = 0;
        artistArea.SizeChanged += (_,args) =>
        {
            double width = args.NewSize.Width;
            artistRail.Width = Math.Clamp(width*.25,188,280);
            if (page != "Artists" || bindingPage || width == 0) return;
            bool next = width >= 735 && !prefs.ArtistsAsGrid;
            if (next != artistSplit) DispatcherQueue.TryEnqueue(() =>
            {
                if (page == "Artists" && !bindingPage && next != artistSplit) SetArtistLayout();
            });
            else UpdateArtistMode();
        };
        return artistArea;
    }

    static string Initial(string name)
    {
        if (name.Length == 0 || !char.IsLetter(name,0)) return "#";
        return System.Globalization.StringInfo.GetNextTextElement(name).ToUpperInvariant();
    }

    Button BuildArtistMode()
    {
        artistMode = IconButton(Glyph("\uE80A"),"Show artists as a grid",() =>
        {
            prefs.ArtistsAsGrid = !prefs.ArtistsAsGrid;
            SavePreferences();
            SetArtistLayout();
        });
        artistMode.Visibility = Visibility.Collapsed;
        return artistMode;
    }

    void UpdateArtistMode()
    {
        artistMode.Visibility = page == "Artists" && artistArea.ActualWidth >= 735 ? Visibility.Visible : Visibility.Collapsed;
        artistMode.Content = Glyph(artistSplit ? "\uE80A" : "\uE8FD");
        Hint(artistMode,artistSplit ? "Show artists as a grid" : "Show artist list and details");
    }

    void ResetArtistLayout()
    {
        if (artistRail == null) return;
        artistSplit = false;
        artistRail.Visibility = artistMode.Visibility = Visibility.Collapsed;
        artistArea.ColumnSpacing = 0;
        artistRows.ItemsSource = null;
    }

    void SetArtistLayout()
    {
        if (groups.SelectedItem is string key && inDetail) lastArtist = key;
        artistSplit = artistArea.ActualWidth >= 735 && !prefs.ArtistsAsGrid;
        artistRail.Visibility = artistSplit ? Visibility.Visible : Visibility.Collapsed;
        artistArea.ColumnSpacing = artistSplit ? 22 : 0;
        heading.Text = "Artists";
        heading.Visibility = Visibility.Visible;
        list.Header = list.Footer = null;
        list.Visibility = artistSplit ? Visibility.Visible : Visibility.Collapsed;
        tiles.Visibility = artistSplit ? Visibility.Collapsed : Visibility.Visible;
        inDetail = false;
        empty.Visibility = Visibility.Collapsed;
        search.PlaceholderText = "Find an artist";
        UpdateArtistMode();
        Filter();
    }

    void FilterArtists(string query)
    {
        var words = LibrarySearch.Terms(query);
        var names = sections.Keys.Where(name => words.All(word => System.Globalization.CultureInfo.CurrentCulture.CompareInfo
            .IndexOf(name,word,System.Globalization.CompareOptions.IgnoreNonSpace|System.Globalization.CompareOptions.IgnoreCase) >= 0)).ToArray();
        updatingArtists = true;
        artistRows.ItemsSource = names;
        artistIndex.ItemsSource = names.Select(Initial).Distinct().ToArray();
        artistIndex.IsEnabled = names.Length > 1;
        artistCount.Text = names.Length == 1 ? "1 artist" : $"{names.Length:N0} artists";
        updatingArtists = false;
        empty.Visibility = names.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (names.Length == 0)
        {
            list.Header = list.Footer = list.ItemsSource = null;
            empty.Text = query.Length > 0 ? "No artists match “"+query+"”" : "No artists yet";
            status.Text = "0 artists";
            view = [];
            return;
        }
        var selected = lastArtist != null && names.Contains(lastArtist) ? lastArtist : names[0];
        SelectArtist(selected);
    }

    void SelectArtist(string key)
    {
        if (!artistSplit || choosingArtist || !sections.ContainsKey(key)) return;
        choosingArtist = updatingArtists = true;
        try
        {
            lastArtist = key;
            artistRows.SelectedItem = key;
            artistIndex.SelectedItem = Initial(key);
            artistRows.ScrollIntoView(key);
            if (!Equals(groups.SelectedItem,key) || !inDetail || list.Header == null) OpenGroup(key,false);
        }
        finally { choosingArtist = updatingArtists = false; }
    }
}
