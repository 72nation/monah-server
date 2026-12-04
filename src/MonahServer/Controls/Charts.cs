using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using MonahServer.Core;
using Windows.Foundation;
using Windows.UI;

namespace MonahServer.Controls;

static class Res
{
    public static SolidColorBrush Brush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var o) && o is SolidColorBrush b ? b : new SolidColorBrush(Colors.Gray);
}

/// <summary>
/// Live line/area chart. Shapes are created once; each update only rewrites their points,
/// so it refreshes every second without flicker or re-layout. Hover shows a crosshair and values.
/// </summary>
public sealed class LineChart : Grid
{
    sealed class Line
    {
        public required string Name;
        public required string BrushKey;
        public double[] Values = Array.Empty<double>();
        public readonly Polyline Stroke = new() { StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
        public readonly Polygon Area = new();
    }

    readonly Canvas _canvas = new() { Background = new SolidColorBrush(Colors.Transparent) };
    readonly List<Line> _lines = new();
    readonly List<Microsoft.UI.Xaml.Shapes.Line> _grid = new();
    readonly List<TextBlock> _gridLabels = new();
    readonly Microsoft.UI.Xaml.Shapes.Line _cross = new() { StrokeThickness = 1, Visibility = Visibility.Collapsed };
    readonly Border _tip = new() { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 6, 10, 6), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    readonly TextBlock _tipText = new() { FontSize = 12 };
    double? _hoverX;

    public double? FixedMax { get; set; }
    public double MinMax { get; set; } = 1;
    public bool ShowArea { get; set; } = true;
    public bool ShowGrid { get; set; } = true;
    public int GridLines { get; set; } = 3;
    public Func<double, string> Format { get; set; } = v => Fmt.Inv0(v);
    /// <summary>Seconds between points, for the hover label ("12 s ago").</summary>
    public double SampleSeconds { get; set; } = 1;
    public int Capacity { get; set; } = 120;

    public LineChart()
    {
        Children.Add(_canvas);
        _canvas.Children.Add(_cross);
        _canvas.Children.Add(_tip);
        _tip.Child = _tipText;
        SizeChanged += (_, _) => Redraw();
        _canvas.PointerMoved += (_, e) => { _hoverX = e.GetCurrentPoint(_canvas).Position.X; Redraw(); };
        _canvas.PointerExited += (_, _) => { _hoverX = null; Redraw(); };
        ThemeService.Changed += OnTheme;
        Unloaded += (_, _) => ThemeService.Changed -= OnTheme;
        OnTheme();
    }

    void OnTheme()
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            _cross.Stroke = Res.Brush("AppTextMuted");
            _tip.Background = Res.Brush("AppSurfaceAlt");
            _tip.BorderBrush = Res.Brush("AppBorder");
            _tip.BorderThickness = new Thickness(1);
            _tipText.Foreground = Res.Brush("AppText");
            foreach (var l in _lines) StyleLine(l);
            foreach (var g in _grid) g.Stroke = Res.Brush("ChartGrid");
            foreach (var t in _gridLabels) t.Foreground = Res.Brush("AppTextMuted");
        });
    }

    void StyleLine(Line l)
    {
        var b = Res.Brush(l.BrushKey);
        l.Stroke.Stroke = b;
        var c = b.Color;
        l.Area.Fill = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
            GradientStops = { new GradientStop { Color = Fmt.WithAlpha(c, 0x66), Offset = 0 }, new GradientStop { Color = Fmt.WithAlpha(c, 0x00), Offset = 1 } },
        };
    }

    public void AddSeries(string name, string brushKey)
    {
        var l = new Line { Name = name, BrushKey = brushKey };
        StyleLine(l);
        _canvas.Children.Insert(0, l.Stroke);
        if (ShowArea) _canvas.Children.Insert(0, l.Area);
        _lines.Add(l);
    }

    public void SetSeriesName(int i, string name) { if (i < _lines.Count) _lines[i].Name = name; }

    public void SetData(params double[][] series)
    {
        for (int i = 0; i < series.Length && i < _lines.Count; i++) _lines[i].Values = series[i];
        Redraw();
    }

    void EnsureGrid(int n)
    {
        while (_grid.Count < n)
        {
            var g = new Microsoft.UI.Xaml.Shapes.Line { Stroke = Res.Brush("ChartGrid"), StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 4 } };
            var t = new TextBlock { FontSize = 10, Foreground = Res.Brush("AppTextMuted"), Opacity = 0.8 };
            _grid.Add(g); _gridLabels.Add(t);
            _canvas.Children.Insert(0, g);
            _canvas.Children.Add(t);
        }
    }

    void Redraw()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 4 || h < 4) return;
        double max = FixedMax ?? Math.Max(MinMax, _lines.Count == 0 ? 1 : _lines.Max(l => l.Values.Length == 0 ? 0 : l.Values.Max()) * 1.15);
        double top = 6, bottom = h - 2, ch = bottom - top;
        int cap = Math.Max(2, Capacity);
        double step = w / (cap - 1);

        if (ShowGrid)
        {
            EnsureGrid(GridLines);
            for (int i = 0; i < GridLines; i++)
            {
                double frac = (i + 1.0) / (GridLines + 1);
                double y = bottom - frac * ch;
                var g = _grid[i];
                g.X1 = 0; g.X2 = w; g.Y1 = y; g.Y2 = y;
                var t = _gridLabels[i];
                t.Text = Format(max * frac);
                Canvas.SetLeft(t, 4);
                Canvas.SetTop(t, y - 14);
            }
        }

        foreach (var l in _lines)
        {
            var v = l.Values;
            var pts = new PointCollection();
            int n = v.Length;
            double x0 = w - (n - 1) * step;
            for (int i = 0; i < n; i++)
                pts.Add(new Point(x0 + i * step, bottom - Math.Clamp(v[i] / max, 0, 1) * ch));
            l.Stroke.Points = pts;
            if (ShowArea)
            {
                var a = new PointCollection();
                if (n > 0)
                {
                    a.Add(new Point(x0, bottom));
                    foreach (var p in pts) a.Add(p);
                    a.Add(new Point(x0 + (n - 1) * step, bottom));
                }
                l.Area.Points = a;
            }
        }

        if (_hoverX is double hx && _lines.Count > 0 && _lines[0].Values.Length > 0)
        {
            int n = _lines[0].Values.Length;
            double x0 = w - (n - 1) * step;
            int idx = (int)Math.Round((hx - x0) / step);
            if (idx >= 0 && idx < n)
            {
                double x = x0 + idx * step;
                _cross.X1 = x; _cross.X2 = x; _cross.Y1 = top; _cross.Y2 = bottom;
                _cross.Visibility = Visibility.Visible;
                var secs = (n - 1 - idx) * SampleSeconds;
                var lines = _lines.Where(l => idx < l.Values.Length).Select(l => $"{l.Name}: {Format(l.Values[idx])}");
                _tipText.Text = (secs < 1 ? Loc.T("chart.now", "now") : Loc.F("chart.ago", Fmt.Duration(TimeSpan.FromSeconds(secs)))) + "\n" + string.Join("\n", lines);
                _tip.Visibility = Visibility.Visible;
                _tip.Measure(new Size(400, 200));
                Canvas.SetLeft(_tip, Math.Clamp(x + 10 + _tip.DesiredSize.Width > w ? x - 10 - _tip.DesiredSize.Width : x + 10, 0, Math.Max(0, w - _tip.DesiredSize.Width)));
                Canvas.SetTop(_tip, top);
                return;
            }
        }
        _cross.Visibility = Visibility.Collapsed;
        _tip.Visibility = Visibility.Collapsed;
    }
}

/// <summary>Circular gauge (0..1) with value and caption in the middle. Updates in place.</summary>
public sealed class RingGauge : Grid
{
    readonly Microsoft.UI.Xaml.Shapes.Path _track = new() { StrokeThickness = 10, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    readonly Microsoft.UI.Xaml.Shapes.Path _arc = new() { StrokeThickness = 10, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    readonly TextBlock _value = new() { FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
    readonly TextBlock _caption = new() { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 90 };
    double _frac;
    string _brushKey = "AppAccent";
    public bool AutoColor { get; set; } = true;

    public RingGauge()
    {
        Width = 120; Height = 120;
        Children.Add(_track);
        Children.Add(_arc);
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        sp.Children.Add(_value);
        sp.Children.Add(_caption);
        Children.Add(sp);
        SizeChanged += (_, _) => Draw();
        ThemeService.Changed += Theme;
        Unloaded += (_, _) => ThemeService.Changed -= Theme;
        Theme();
    }

    void Theme() => DispatcherQueue?.TryEnqueue(() =>
    {
        _track.Stroke = Res.Brush("ChartGrid");
        _value.Foreground = Res.Brush("AppText");
        _caption.Foreground = Res.Brush("AppTextMuted");
        Draw();
    });

    public string BrushKey { get => _brushKey; set { _brushKey = value; Draw(); } }

    public void Set(double fraction, string value, string caption)
    {
        _frac = double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : 0;
        _value.Text = value;
        _caption.Text = caption;
        Draw();
    }

    Geometry ArcGeom(double from, double to, double r, Point c)
    {
        const double start = 135, sweep = 270;
        double a0 = (start + sweep * from) * Math.PI / 180, a1 = (start + sweep * to) * Math.PI / 180;
        var p0 = new Point(c.X + r * Math.Cos(a0), c.Y + r * Math.Sin(a0));
        var p1 = new Point(c.X + r * Math.Cos(a1), c.Y + r * Math.Sin(a1));
        var fig = new PathFigure { StartPoint = p0, IsClosed = false };
        fig.Segments.Add(new ArcSegment { Point = p1, Size = new Size(r, r), IsLargeArc = (to - from) * sweep > 180, SweepDirection = SweepDirection.Clockwise });
        var g = new PathGeometry();
        g.Figures.Add(fig);
        return g;
    }

    void Draw()
    {
        double s = Math.Min(ActualWidth, ActualHeight);
        if (s < 10) return;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        double r = s / 2 - 8;
        _track.Data = ArcGeom(0, 1, r, c);
        _arc.Data = _frac > 0.001 ? ArcGeom(0, Math.Max(_frac, 0.002), r, c) : null;
        var key = AutoColor ? (_frac < 0.75 ? _brushKey : _frac < 0.92 ? "AppWarning" : "AppDanger") : _brushKey;
        _arc.Stroke = Res.Brush(key);
    }
}

/// <summary>Thin horizontal meter with a smooth width change. Updates in place.</summary>
public sealed class Meter : Grid
{
    readonly Border _fill = new() { HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(3) };
    readonly Border _track = new() { CornerRadius = new CornerRadius(3) };
    double _frac;
    public string BrushKey { get; set; } = "AppAccent";
    public bool AutoColor { get; set; } = true;

    public Meter()
    {
        Height = 6;
        Children.Add(_track);
        Children.Add(_fill);
        SizeChanged += (_, _) => Draw();
        ThemeService.Changed += Theme;
        Unloaded += (_, _) => ThemeService.Changed -= Theme;
        Theme();
    }

    void Theme() => DispatcherQueue?.TryEnqueue(() => { _track.Background = Res.Brush("ChartGrid"); Draw(); });

    public void Set(double frac) { _frac = double.IsFinite(frac) ? Math.Clamp(frac, 0, 1) : 0; Draw(); }

    void Draw()
    {
        _fill.Width = Math.Max(0, ActualWidth * _frac);
        _fill.Background = Res.Brush(AutoColor ? (_frac < 0.75 ? BrushKey : _frac < 0.92 ? "AppWarning" : "AppDanger") : BrushKey);
    }
}

/// <summary>Stacked bar chart for time buckets (e.g. prompt + completion tokens per hour) with hover details.</summary>
public sealed class BarChart : Grid
{
    readonly Canvas _canvas = new() { Background = new SolidColorBrush(Colors.Transparent) };
    readonly List<Rectangle[]> _bars = new();
    readonly Border _tip = new() { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 6, 10, 6), Visibility = Visibility.Collapsed, IsHitTestVisible = false, BorderThickness = new Thickness(1) };
    readonly TextBlock _tipText = new() { FontSize = 12 };
    readonly List<TextBlock> _axis = new();
    double[][] _data = Array.Empty<double[]>();
    string[] _labels = Array.Empty<string>();
    public string[] SeriesNames { get; set; } = Array.Empty<string>();
    public string[] BrushKeys { get; set; } = { "Chart1", "Chart2", "Chart3" };
    public Func<double, string> Format { get; set; } = v => Fmt.Num(v);
    int _hover = -1;

    public BarChart()
    {
        Children.Add(_canvas);
        _tip.Child = _tipText;
        _canvas.Children.Add(_tip);
        SizeChanged += (_, _) => Draw();
        _canvas.PointerMoved += (_, e) =>
        {
            var x = e.GetCurrentPoint(_canvas).Position.X;
            int n = _labels.Length;
            _hover = n == 0 ? -1 : Math.Clamp((int)(x / Math.Max(1, ActualWidth) * n), 0, n - 1);
            Draw();
        };
        _canvas.PointerExited += (_, _) => { _hover = -1; Draw(); };
    }

    /// <summary>data[series][bucket]</summary>
    public void SetData(string[] labels, params double[][] data)
    {
        _labels = labels;
        _data = data;
        Draw();
    }

    void Draw()
    {
        double w = ActualWidth, h = ActualHeight - 16;
        int n = _labels.Length;
        if (w < 4 || h < 4) return;
        while (_bars.Count < n)
        {
            var arr = new Rectangle[Math.Max(1, _data.Length)];
            for (int s = 0; s < arr.Length; s++) { arr[s] = new Rectangle { RadiusX = 2, RadiusY = 2 }; _canvas.Children.Insert(0, arr[s]); }
            _bars.Add(arr);
        }
        double max = 1;
        for (int i = 0; i < n; i++) max = Math.Max(max, _data.Sum(s => i < s.Length ? s[i] : 0));
        max *= 1.1;
        double slot = w / Math.Max(1, n), bw = Math.Max(1, slot * 0.7);
        for (int i = 0; i < _bars.Count; i++)
        {
            double y = h;
            for (int s = 0; s < _bars[i].Length; s++)
            {
                var r = _bars[i][s];
                if (i >= n || s >= _data.Length) { r.Visibility = Visibility.Collapsed; continue; }
                r.Visibility = Visibility.Visible;
                double v = i < _data[s].Length ? _data[s][i] : 0;
                double bh = v / max * h;
                r.Width = bw; r.Height = Math.Max(0, bh);
                Canvas.SetLeft(r, i * slot + (slot - bw) / 2);
                Canvas.SetTop(r, y - bh);
                y -= bh;
                var b = Res.Brush(BrushKeys[s % BrushKeys.Length]);
                r.Fill = b;
                r.Opacity = _hover < 0 || _hover == i ? 1 : 0.45;
            }
        }
        // axis labels: first, middle, last
        while (_axis.Count < 3) { var t = new TextBlock { FontSize = 10 }; _axis.Add(t); _canvas.Children.Add(t); }
        int[] idx = n == 0 ? Array.Empty<int>() : new[] { 0, n / 2, n - 1 };
        for (int k = 0; k < 3; k++)
        {
            var t = _axis[k];
            t.Foreground = Res.Brush("AppTextMuted");
            if (k >= idx.Length) { t.Text = ""; continue; }
            t.Text = _labels[idx[k]];
            t.Measure(new Size(200, 20));
            Canvas.SetLeft(t, Math.Clamp(idx[k] * slot + slot / 2 - t.DesiredSize.Width / 2, 0, Math.Max(0, w - t.DesiredSize.Width)));
            Canvas.SetTop(t, h + 2);
        }
        if (_hover >= 0 && _hover < n)
        {
            _tip.Background = Res.Brush("AppSurfaceAlt");
            _tip.BorderBrush = Res.Brush("AppBorder");
            _tipText.Foreground = Res.Brush("AppText");
            var parts = new List<string> { _labels[_hover] };
            for (int s = 0; s < _data.Length; s++) parts.Add($"{(s < SeriesNames.Length ? SeriesNames[s] : "")}: {Format(_hover < _data[s].Length ? _data[s][_hover] : 0)}");
            _tipText.Text = string.Join("\n", parts);
            _tip.Visibility = Visibility.Visible;
            _tip.Measure(new Size(400, 200));
            double x = _hover * slot + slot;
            Canvas.SetLeft(_tip, x + _tip.DesiredSize.Width > w ? Math.Max(0, _hover * slot - _tip.DesiredSize.Width) : x);
            Canvas.SetTop(_tip, 0);
        }
        else _tip.Visibility = Visibility.Collapsed;
    }
}

/// <summary>Donut chart with a legend (share of tokens per model, endpoint, user...).</summary>
public sealed class DonutChart : Grid
{
    readonly Canvas _canvas = new() { Width = 140, Height = 140 };
    readonly StackPanel _legend = new() { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _center = new() { FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    static readonly string[] Keys = { "Chart1", "Chart2", "Chart3", "Chart4", "Chart5", "Chart6" };

    public DonutChart()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var g = new Grid();
        g.Children.Add(_canvas);
        g.Children.Add(_center);
        Children.Add(g);
        SetColumn(_legend, 1);
        _legend.Margin = new Thickness(20, 0, 0, 0);
        Children.Add(_legend);
    }

    public void SetData(IEnumerable<(string Label, double Value)> slices, string centerText, Func<double, string>? fmt = null)
    {
        fmt ??= Fmt.Num;
        var list = slices.Where(s => s.Value > 0).OrderByDescending(s => s.Value).ToList();
        if (list.Count > 6) list = list.Take(5).Append(("…", list.Skip(5).Sum(s => s.Value))).ToList();
        double total = list.Sum(s => s.Value);
        _canvas.Children.Clear();
        _legend.Children.Clear();
        _center.Text = centerText;
        _center.Foreground = Res.Brush("AppText");
        double r = 62, cx = 70, cy = 70, a = -90;
        if (total <= 0)
        {
            _canvas.Children.Add(new Ellipse { Width = 124, Height = 124, Stroke = Res.Brush("ChartGrid"), StrokeThickness = 16, Margin = new Thickness(8) });
            _legend.Children.Add(new TextBlock { Text = Loc.T("common.noData"), Foreground = Res.Brush("AppTextMuted") });
            return;
        }
        for (int i = 0; i < list.Count; i++)
        {
            double sweep = list[i].Value / total * 360;
            var brush = Res.Brush(Keys[i % Keys.Length]);
            if (sweep >= 359.9)
                _canvas.Children.Add(new Ellipse { Width = 2 * r, Height = 2 * r, Stroke = brush, StrokeThickness = 16, Margin = new Thickness(cx - r, cy - r, 0, 0) });
            else
            {
                double a0 = a * Math.PI / 180, a1 = (a + sweep) * Math.PI / 180;
                var fig = new PathFigure { StartPoint = new Point(cx + r * Math.Cos(a0), cy + r * Math.Sin(a0)) };
                fig.Segments.Add(new ArcSegment { Point = new Point(cx + r * Math.Cos(a1), cy + r * Math.Sin(a1)), Size = new Size(r, r), IsLargeArc = sweep > 180, SweepDirection = SweepDirection.Clockwise });
                var geo = new PathGeometry();
                geo.Figures.Add(fig);
                _canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = geo, Stroke = brush, StrokeThickness = 16 });
            }
            a += sweep;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new Ellipse { Width = 10, Height = 10, Fill = brush, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = list[i].Label.Length == 0 ? "—" : list[i].Label, Foreground = Res.Brush("AppText"), MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis });
            row.Children.Add(new TextBlock { Text = $"{fmt(list[i].Value)} · {list[i].Value / total:P0}", Foreground = Res.Brush("AppTextMuted") });
            _legend.Children.Add(row);
        }
    }
}
