using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Text;
using Windows.UI;

namespace MusicSync;

sealed partial class MainWindow
{
    BitmapImage? Cover(Song song) => song is DeviceSong device ? DeviceCover(device) : Cover(song.Cover);
    BitmapImage? Cover(string cover)
    {
        if (cover == "") return null;
        if (images.TryGetValue(cover,out var image)) return image;
        if (images.Count >= 180) images.Clear();
        var bitmap = new BitmapImage { DecodePixelWidth = 480 };
        bitmap.UriSource = library!.CoverUri(server!,cover,480);
        images[cover] = bitmap;
        return bitmap;
    }

    bool multipleDiscs;
    DataTemplate songsTemplate = null!, albumTemplate = null!;

    void ApplyTemplates()
    {
        songsTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <Grid Padding="0,6" ColumnSpacing="14">
                <Grid.ColumnDefinitions>
                  <ColumnDefinition Width="44"/><ColumnDefinition Width="1.25*"/>
                  <ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/>
                </Grid.ColumnDefinitions>
                <Border Width="44" Height="44" Background="{ThemeResource ControlFillColorSecondaryBrush}" CornerRadius="5">
                  <Grid>
                    <FontIcon Glyph="&#xE8D6;" FontSize="16" Opacity=".45"/>
                    <Image Name="CoverImage" Stretch="UniformToFill"/>
                  </Grid>
                </Border>
                <StackPanel Grid.Column="1" VerticalAlignment="Center" Spacing="1">
                  <TextBlock Text="{Binding Title}" FontWeight="SemiBold" TextTrimming="CharacterEllipsis" />
                  <TextBlock Text="{Binding Artist}" Foreground="{ThemeResource TextFillColorSecondaryBrush}" FontSize="12" TextTrimming="CharacterEllipsis" />
                </StackPanel>
                <TextBlock Grid.Column="2" Text="{Binding Album}" Foreground="{ThemeResource TextFillColorSecondaryBrush}" FontSize="13" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
                <TextBlock Grid.Column="3" Text="{Binding Length}" Foreground="{ThemeResource TextFillColorSecondaryBrush}" FontSize="13" VerticalAlignment="Center" />
              </Grid>
            </DataTemplate>
            """.Replace("44",prefs.CompactRows ? "34" : "44").Replace("0,6",prefs.CompactRows ? "0,2" : "0,6"));
        albumTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <StackPanel>
              <TextBlock Name="DiscHeading" FontWeight="SemiBold" FontSize="16" Foreground="{ThemeResource TextFillColorSecondaryBrush}" Margin="8,14,0,6" Visibility="Collapsed"/>
              <Grid Padding="0,10" ColumnSpacing="16" BorderThickness="0,0,0,1" BorderBrush="{ThemeResource DividerStrokeColorDefaultBrush}">
                <Grid.ColumnDefinitions>
                  <ColumnDefinition Width="40"/><ColumnDefinition Width="*"/>
                  <ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/>
                </Grid.ColumnDefinitions>
                <TextBlock Name="Number" Foreground="{ThemeResource TextFillColorSecondaryBrush}" TextAlignment="Center"/>
                <TextBlock Grid.Column="1" Text="{Binding Title}" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/>
                <TextBlock Grid.Column="2" Text="{Binding Artist}" MaxWidth="180" Foreground="{ThemeResource TextFillColorSecondaryBrush}" TextTrimming="CharacterEllipsis"/>
                <TextBlock Grid.Column="3" Text="{Binding Length}" FontSize="13" Foreground="{ThemeResource TextFillColorSecondaryBrush}"/>
              </Grid>
              </StackPanel>
            </DataTemplate>
            """);
        if (tableHeader.Visibility == Visibility.Visible) RebuildTable();
        else list.ItemTemplate = inDetail && AlbumPage ? albumTemplate : songsTemplate;
        ApplyTileSize();
    }

    void SetupLists()
    {
        ApplyTemplates();
        list.ContainerContentChanging += (_,args) =>
        {
            if (args.InRecycleQueue || args.Item is not Song song) return;
            if (args.ItemContainer.ContentTemplateRoot is Grid { Name: "TrackRow" } row)
            {
                args.ItemContainer.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                BindTrack(row,song);
            }
            else if (args.ItemContainer.ContentTemplateRoot is FrameworkElement root && root.FindName("CoverImage") is Image img)
                img.Source = Cover(song);
            else if (args.ItemContainer.ContentTemplateRoot is StackPanel album && album.FindName("DiscHeading") is TextBlock heading)
            {
                int disc = Math.Max(1,song.Disc);
                int i = args.ItemIndex;
                bool first = i == 0 || i > 0 && i < view.Count && Math.Max(1,view[i-1].Disc) != disc;
                heading.Visibility = multipleDiscs && first ? Visibility.Visible : Visibility.Collapsed;
                heading.Text = "Disc "+disc;
                if (album.FindName("Number") is TextBlock number) number.Text = song.Track < 1 ? "—" : song.Track.ToString();
            }
        };
        list.RightTapped += (_,args) =>
        {
            var element = args.OriginalSource as DependencyObject;
            while (element != null && element is not ListViewItem) element = VisualTreeHelper.GetParent(element);
            if (element is ListViewItem { IsSelected:false } item) list.SelectedIndex = list.IndexFromContainer(item);
        };
        list.DoubleTapped += (_,e) =>
        {
            var node = e.OriginalSource as DependencyObject;
            while (node != null && node is not ListViewItem && node != list)
            {
                if (node is RatingControl or Microsoft.UI.Xaml.Controls.Primitives.ButtonBase) return;
                node = VisualTreeHelper.GetParent(node);
            }
            if (node is ListViewItem) PlaySelection();
        };
        tiles.ContainerContentChanging += (_,args) =>
        {
            if (args.InRecycleQueue || args.Item is not Tile tile ||
                args.ItemContainer.ContentTemplateRoot is not Grid root) return;
            root.Children.Clear();
            root.Children.Add(TileView(tile));
        };
        tiles.ItemClick += (_,e) =>
        {
            if (e.ClickedItem is Tile tile) Run(() => OpenCategory(tile.Key));
        };
    }

    static TextBlock SectionLabel(string title)
    {
        var text = Label(title,20);
        text.FontWeight = FontWeights.SemiBold;
        return text;
    }

    static string AlbumArtist(IEnumerable<Song> tracks)
    {
        var song = tracks.First();
        return song.AlbumArtist != "" ? song.AlbumArtist :
            tracks.Any(other => other.Artist != song.Artist) ? "Various Artists" : song.Artist;
    }

    static string AlbumId(Song song) => song.Album + " · " + (song.AlbumId == "" ? song.Artist : song.AlbumId);


}
