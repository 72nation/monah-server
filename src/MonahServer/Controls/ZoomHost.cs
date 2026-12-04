using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace MonahServer.Controls;

/// <summary>
/// Scales its single child like browser zoom: the child is laid out in (available size ÷ Zoom) and drawn
/// with a ScaleTransform, so every page, card, font and control shrinks or grows together and the
/// responsive layouts still see the real space they have. Used for the "Interface size" setting.
/// </summary>
public sealed class ZoomHost : Panel
{
    double _zoom = 1;
    readonly ScaleTransform _scale = new();

    public double Zoom
    {
        get => _zoom;
        set
        {
            var z = Math.Clamp(value, 0.5, 2.0);
            if (Math.Abs(z - _zoom) < 0.001) return;
            _zoom = z;
            InvalidateMeasure();
            InvalidateArrange();
        }
    }

    public UIElement? Child
    {
        get => Children.Count > 0 ? Children[0] : null;
        set
        {
            Children.Clear();
            if (value != null) { value.RenderTransform = _scale; Children.Add(value); }
        }
    }

    protected override Size MeasureOverride(Size available)
    {
        var c = Child;
        if (c == null) return new Size(0, 0);
        c.Measure(new Size(Div(available.Width), Div(available.Height)));
        return new Size(Math.Min(available.Width, c.DesiredSize.Width * _zoom), Math.Min(available.Height, c.DesiredSize.Height * _zoom));
    }

    protected override Size ArrangeOverride(Size final)
    {
        _scale.ScaleX = _scale.ScaleY = _zoom;
        Child?.Arrange(new Rect(0, 0, final.Width / _zoom, final.Height / _zoom));
        return final;
    }

    double Div(double v) => double.IsInfinity(v) ? v : v / _zoom;
}
