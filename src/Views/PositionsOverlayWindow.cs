using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Clicky.Models;
using Clicky.Services;
using MouseButton = Clicky.Models.MouseButton;

namespace Clicky.Views;

/// <summary>
/// Full-desktop, click-through overlay that draws every sequence row at its real screen
/// position, numbered in execution order: rings for clicks, arrows for movement paths,
/// and thicker orange arrows for drags (held-button paths). The numbers match the "#"
/// column in the sequence list.
/// </summary>
public sealed class PositionsOverlayWindow : OverlayWindowBase
{
    private const int MaxDrawnPathPoints = 400;
    private const double BadgeSize = 22;

    private static readonly Brush DragBrush = Solid(0xFB, 0x8C, 0x00);
    private static readonly Brush MoveBrush = Solid(0x00, 0x97, 0xA7);
    private static readonly Brush LinkBrush = Solid(0x75, 0x75, 0x75);

    private readonly Canvas _canvas = new() { IsHitTestVisible = false };
    private IReadOnlyList<ActionRow> _rows = Array.Empty<ActionRow>();

    public PositionsOverlayWindow(Rect virtualDesktop) : base(virtualDesktop)
    {
        Title = "Clicky — positions overlay";
        _canvas.Width = virtualDesktop.Width;
        _canvas.Height = virtualDesktop.Height;
        _canvas.HorizontalAlignment = HorizontalAlignment.Left;
        _canvas.VerticalAlignment = VerticalAlignment.Top;
        Content = new Grid { ClipToBounds = true, Children = { _canvas } };
        ApplyScale();
    }

    public void Render(IReadOnlyList<ActionRow> rows)
    {
        _rows = rows;
        Draw();
    }

    protected override void OnScaleChanged()
    {
        ApplyScale();
        Draw();
    }

    // The canvas is laid out in physical pixels; undo WPF's DIP scaling so 1 canvas
    // unit == 1 screen pixel on whichever monitor the window currently reports.
    private void ApplyScale()
    {
        double scale = DpiScale;
        _canvas.RenderTransform = new ScaleTransform(1.0 / scale, 1.0 / scale);
    }

    private void Draw()
    {
        _canvas.Children.Clear();
        var origin = PhysicalBounds.TopLeft;

        Point? previousEnd = null;
        for (int i = 0; i < _rows.Count; i++)
        {
            int number = i + 1;
            if (!_rows[i].Enabled)
                continue;
            switch (_rows[i])
            {
                case ClickRow click:
                {
                    var p = ToCanvas(click.X, click.Y, origin);
                    if (previousEnd is { } from)
                        AddLink(from, p);
                    AddClickMarker(p, ButtonBrush(click.Button), number);
                    previousEnd = p;
                    break;
                }
                case MoveRow move when move.Points.Count > 0:
                {
                    var start = ToCanvas(move.Points[0].X, move.Points[0].Y, origin);
                    var end = ToCanvas(move.Points[^1].X, move.Points[^1].Y, origin);
                    if (previousEnd is { } from)
                        AddLink(from, start);
                    bool drag = move.StartClickButton is not null;
                    var brush = drag ? DragBrush : MoveBrush;
                    AddPath(move, origin, brush, drag ? 4 : 3);
                    AddBadge(start, brush, number, new Vector(-BadgeSize / 2 - 4, -BadgeSize / 2 - 4));
                    if (move.EndClickButton is { } endButton)
                        AddRing(end, ButtonBrush(endButton));
                    previousEnd = end;
                    break;
                }
            }
        }

        AddLegend();
    }

    private static Point ToCanvas(int x, int y, Point origin) => new(x - origin.X, y - origin.Y);

    private void AddLink(Point from, Point to)
    {
        if ((to - from).Length < 3)
            return;
        _canvas.Children.Add(new Line
        {
            X1 = from.X, Y1 = from.Y, X2 = to.X, Y2 = to.Y,
            Stroke = LinkBrush,
            StrokeThickness = 1.5,
            StrokeDashArray = new DoubleCollection { 4, 4 },
            Opacity = 0.7,
        });
    }

    private void AddClickMarker(Point p, Brush brush, int number)
    {
        AddRing(p, brush);
        AddBadge(p, brush, number, new Vector(BadgeSize / 2 + 6, -BadgeSize / 2 - 6));
    }

    private void AddRing(Point p, Brush brush)
    {
        const double d = 16;
        var ring = new Ellipse
        {
            Width = d, Height = d,
            Stroke = brush,
            StrokeThickness = 2.5,
            Fill = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
        };
        Canvas.SetLeft(ring, p.X - d / 2);
        Canvas.SetTop(ring, p.Y - d / 2);
        _canvas.Children.Add(ring);

        var dot = new Ellipse { Width = 3, Height = 3, Fill = brush };
        Canvas.SetLeft(dot, p.X - 1.5);
        Canvas.SetTop(dot, p.Y - 1.5);
        _canvas.Children.Add(dot);
    }

    private void AddBadge(Point anchor, Brush brush, int number, Vector offset)
    {
        string text = number.ToString();
        double width = text.Length <= 2 ? BadgeSize : BadgeSize + (text.Length - 2) * 7;
        var badge = new Border
        {
            Width = width,
            Height = BadgeSize,
            CornerRadius = new CornerRadius(BadgeSize / 2),
            Background = brush,
            BorderBrush = Brushes.White,
            BorderThickness = new Thickness(1.5),
            Child = new TextBlock
            {
                Text = text,
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                FontSize = text.Length <= 2 ? 12 : 11,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        Canvas.SetLeft(badge, anchor.X + offset.X - width / 2);
        Canvas.SetTop(badge, anchor.Y + offset.Y - BadgeSize / 2);
        _canvas.Children.Add(badge);
    }

    private void AddPath(MoveRow move, Point origin, Brush brush, double thickness)
    {
        var pts = new PointCollection();
        int step = Math.Max(1, move.Points.Count / MaxDrawnPathPoints);
        for (int i = 0; i < move.Points.Count; i += step)
            pts.Add(ToCanvas(move.Points[i].X, move.Points[i].Y, origin));
        var last = ToCanvas(move.Points[^1].X, move.Points[^1].Y, origin);
        if (pts[^1] != last)
            pts.Add(last);

        // White halo underneath keeps the path readable on dark and light backgrounds.
        foreach (var (stroke, width, opacity) in new[] { ((Brush)Brushes.White, thickness + 3, 0.6), (brush, thickness, 0.9) })
        {
            _canvas.Children.Add(new Polyline
            {
                Points = pts,
                Stroke = stroke,
                StrokeThickness = width,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Opacity = opacity,
            });
        }

        AddArrowHead(pts, brush);
    }

    private void AddArrowHead(PointCollection pts, Brush brush)
    {
        if (pts.Count < 2)
            return;
        var tip = pts[^1];
        // Use the last point at least a few pixels back so the heading is stable.
        Point tail = pts[^2];
        for (int i = pts.Count - 2; i >= 0; i--)
        {
            tail = pts[i];
            if ((tip - tail).Length >= 8)
                break;
        }
        var dir = tip - tail;
        if (dir.Length < 1)
            return;
        dir.Normalize();
        var normal = new Vector(-dir.Y, dir.X);
        const double length = 16, half = 7;
        var back = tip - dir * length;
        _canvas.Children.Add(new Polygon
        {
            Points = new PointCollection { tip, back + normal * half, back - normal * half },
            Fill = brush,
            Stroke = Brushes.White,
            StrokeThickness = 1.5,
            StrokeLineJoin = PenLineJoin.Round,
        });
    }

    private void AddLegend()
    {
        string hideKey = AppSettings.Shortcut(HotkeyId.ShowPositions);
        string text = _rows.Count == 0
            ? $"Positions overlay — no actions in the sequence yet  ·  {hideKey} to hide"
            : $"Positions overlay — {_rows.Count} action(s), numbered in run order  ·  {hideKey} to hide";
        var legend = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(215, 30, 30, 30)),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 6, 12, 6),
            Child = new TextBlock { Text = text, Foreground = Brushes.White, FontSize = 13 },
        };
        legend.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        // Primary monitor's physical size, expressed relative to this window's origin.
        double primaryW = GetSystemMetrics(0), primaryH = GetSystemMetrics(1);
        var origin = PhysicalBounds.TopLeft;
        double scale = DpiScale;
        Canvas.SetLeft(legend, -origin.X + (primaryW - legend.DesiredSize.Width * scale) / 2);
        Canvas.SetTop(legend, -origin.Y + primaryH - 70 * scale);
        legend.RenderTransform = new ScaleTransform(scale, scale);
        _canvas.Children.Add(legend);
    }

    private static Brush ButtonBrush(MouseButton button) => button switch
    {
        MouseButton.Left => Solid(0x1E, 0x88, 0xE5),
        MouseButton.Right => Solid(0xE5, 0x39, 0x35),
        MouseButton.Middle => Solid(0x43, 0xA0, 0x47),
        _ => Solid(0x8E, 0x24, 0xAA),
    };

    private static Brush Solid(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);
}
