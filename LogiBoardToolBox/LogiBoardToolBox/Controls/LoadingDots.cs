using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;

namespace LogiBoardToolBox.Controls;

/// <summary>Three dots pulsing in turn: a wordless "loading" indicator.</summary>
public sealed partial class LoadingDots : StackPanel
{
    private readonly Storyboard pulse = new() { RepeatBehavior = RepeatBehavior.Forever };

    public LoadingDots()
    {
        Orientation = Orientation.Horizontal; Spacing = 10; HorizontalAlignment = HorizontalAlignment.Center; VerticalAlignment = VerticalAlignment.Center;
        for (var i = 0; i < 3; i++)
        {
            var dot = new Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 150, 150, 150)), Opacity = 0.25 };
            Children.Add(dot);
            var fade = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(i * 180), Duration = TimeSpan.FromMilliseconds(1100) };
            fade.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 0.25 });
            fade.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(300), Value = 1 });
            fade.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(600), Value = 0.25 });
            fade.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(1100), Value = 0.25 });
            Storyboard.SetTarget(fade, dot); Storyboard.SetTargetProperty(fade, "Opacity");
            pulse.Children.Add(fade);
        }
        Loaded += (_, _) => pulse.Begin();
        Unloaded += (_, _) => pulse.Stop();
    }
}
