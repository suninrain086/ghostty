using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Ghostty.Features.Splits;

/// A 2 DIP progress line at the top of a pane, as the macOS host's
/// SurfaceProgressBar: a filled share for a known value, or a segment
/// bouncing left and right when the value is unknown. Accent color,
/// red on error, orange when paused.
internal sealed class ProgressStrip : Grid
{
    private readonly Rectangle _track;
    private readonly Rectangle _fill;
    private readonly DispatcherTimer _bounce = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private double _value = -1;
    private double _phase;

    public ProgressStrip()
    {
        Height = 2;
        VerticalAlignment = VerticalAlignment.Top;
        IsHitTestVisible = false;
        Visibility = Visibility.Collapsed;
        _track = new Rectangle { Opacity = 0.3 };
        _fill = new Rectangle { HorizontalAlignment = HorizontalAlignment.Left };
        Children.Add(_track);
        Children.Add(_fill);
        SizeChanged += (_, _) => Layout();
        _bounce.Tick += (_, _) =>
        {
            // 1.2 s each way, eased, as the macOS animation.
            _phase = (_phase + 16.0 / 2400.0) % 1.0;
            Layout();
        };
    }

    /// value 0-100, or -1 for indeterminate.
    public void Show(double value, Windows.UI.Color color)
    {
        _value = value;
        var brush = new SolidColorBrush(color);
        _fill.Fill = brush;
        _track.Fill = brush;
        _track.Visibility = value < 0 ? Visibility.Visible : Visibility.Collapsed;
        Visibility = Visibility.Visible;
        if (value < 0) _bounce.Start();
        else _bounce.Stop();
        Layout();
    }

    public void Hide()
    {
        _bounce.Stop();
        Visibility = Visibility.Collapsed;
    }

    private void Layout()
    {
        double w = ActualWidth;
        if (w <= 0) return;
        if (_value >= 0)
        {
            _fill.Width = w * Math.Clamp(_value, 0, 100) / 100;
            _fill.Margin = new Thickness(0);
            return;
        }
        // Ping-pong 0..1..0 with ease in/out.
        double t = _phase < 0.5 ? _phase * 2 : (1 - _phase) * 2;
        t = t * t * (3 - 2 * t);
        double seg = w * 0.25;
        _fill.Width = seg;
        _fill.Margin = new Thickness(t * (w - seg), 0, 0, 0);
    }
}
