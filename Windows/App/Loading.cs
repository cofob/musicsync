using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace MusicSync;

sealed partial class MainWindow
{
    static Border Placeholder(double width,double height,double radius = 4) => new() {
        MaxWidth = width, Height = height, Width = width, CornerRadius = new(radius),
        HorizontalAlignment = HorizontalAlignment.Left,Background = Palette.Placeholder };

    static void Pulse(FrameworkElement element)
    {
        if (!new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) return;
        var animation = new DoubleAnimation { From = .55,To = 1,Duration = TimeSpan.FromSeconds(.85),
            AutoReverse = true,RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
        Storyboard.SetTarget(animation,element);
        Storyboard.SetTargetProperty(animation,"Opacity");
        var storyboard = new Storyboard { Children = { animation } };
        element.Loaded += (_,_) => storyboard.Begin();
        element.Unloaded += (_,_) => storyboard.Stop();
    }

    static FrameworkElement HomePlaceholder()
    {
        var stack = new StackPanel { Spacing = 28,IsHitTestVisible = false };
        foreach (var size in new[] { 290,180 })
        {
            var row = Row();
            row.Spacing = 20;
            for (int i=0;i<6;i++)
            {
                var card = new StackPanel { Spacing = 8,Children = { Placeholder(size,size,size > 200 ? 14 : 10) } };
                if (size <= 200)
                {
                    card.Children.Add(Placeholder(120,12));
                    card.Children.Add(Placeholder(80,12));
                }
                row.Children.Add(card);
            }
            var viewport = new ScrollViewer { Content = row,HorizontalScrollMode = ScrollMode.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
            stack.Children.Add(new StackPanel { Spacing = 14,Children = { Placeholder(200,20),viewport } });
        }
        Pulse(stack);
        return stack;
    }
}
