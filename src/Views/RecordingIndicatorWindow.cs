using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Clicky.Services;

namespace Clicky.Views;

/// <summary>
/// Red frame around the primary monitor plus a "REC" pill, shown while recording.
/// Click-through, so it never interferes with what is being recorded.
/// </summary>
public sealed class RecordingIndicatorWindow : OverlayWindowBase
{
    private static readonly Brush Red = Freeze(new SolidColorBrush(Color.FromRgb(0xE5, 0x39, 0x35)));

    private readonly TextBlock _modeText;

    public RecordingIndicatorWindow(Rect primaryMonitorBounds) : base(primaryMonitorBounds)
    {
        Title = "Clicky — recording indicator";

        var dot = new Ellipse { Width = 12, Height = 12, Fill = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
        dot.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, 0.25, TimeSpan.FromMilliseconds(700))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
        });

        _modeText = new TextBlock
        {
            Foreground = Brushes.White,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };

        var label = new StackPanel { Orientation = Orientation.Horizontal };
        label.Children.Add(dot);
        label.Children.Add(new TextBlock
        {
            Text = "REC",
            Foreground = Brushes.White,
            FontWeight = FontWeights.Bold,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        });
        label.Children.Add(_modeText);

        var pill = new Border
        {
            Background = Red,
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(14, 6, 16, 6),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 10, 0, 0),
            Child = label,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 8,
                ShadowDepth = 1,
                Opacity = 0.5,
            },
        };

        Content = new Grid
        {
            Children =
            {
                new Border { BorderBrush = Red, BorderThickness = new Thickness(3), IsHitTestVisible = false },
                pill,
            },
        };

        SetMode(movementOn: false);
    }

    public void SetMode(bool movementOn)
        => _modeText.Text = (movementOn ? "clicks + movement" : "clicks only") + $"  ·  {AppSettings.Shortcut(HotkeyId.RecordToggle)} to stop";

    private static Brush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }
}
