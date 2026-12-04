using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace MonahServer.Controls;

/// <summary>
/// Responsive card layout. Columns = how many MinItemWidth fit in the available width (capped by MaxColumns);
/// every child stretches to its column width, so the cards always fill the space they are in.
/// A child can span several columns with AdaptiveGrid.Span (clamped to the current column count),
/// and rows take the height of their tallest child.
/// </summary>
public sealed class AdaptiveGrid : Panel
{
    public double MinItemWidth { get; set; } = 300;
    public int MaxColumns { get; set; } = 6;
    public double ColumnSpacing { get; set; } = 16;
    public double RowSpacing { get; set; } = 16;
    /// <summary>When true, a row's children share its height (cards line up).</summary>
    public bool EqualRowHeights { get; set; } = true;

    public static readonly DependencyProperty SpanProperty =
        DependencyProperty.RegisterAttached("Span", typeof(int), typeof(AdaptiveGrid), new PropertyMetadata(1, (d, _) => (VisualTreeHelperParent(d) as AdaptiveGrid)?.InvalidateMeasure()));
    public static int GetSpan(DependencyObject o) => (int)o.GetValue(SpanProperty);
    public static void SetSpan(DependencyObject o, int v) => o.SetValue(SpanProperty, v);

    /// <summary>Span the full row whatever the column count.</summary>
    public static readonly DependencyProperty FullRowProperty =
        DependencyProperty.RegisterAttached("FullRow", typeof(bool), typeof(AdaptiveGrid), new PropertyMetadata(false));
    public static bool GetFullRow(DependencyObject o) => (bool)o.GetValue(FullRowProperty);
    public static void SetFullRow(DependencyObject o, bool v) => o.SetValue(FullRowProperty, v);

    static DependencyObject? VisualTreeHelperParent(DependencyObject d) => d is FrameworkElement fe ? fe.Parent : null;

    public int Columns { get; private set; } = 1;

    int ColumnsFor(double width)
    {
        if (double.IsInfinity(width) || width <= 0) return 1;
        int c = (int)Math.Floor((width + ColumnSpacing) / (MinItemWidth + ColumnSpacing));
        return Math.Clamp(c, 1, Math.Max(1, MaxColumns));
    }

    /// <summary>When a row is not full (its next card wrapped, or it is the last row), the row's last card widens to fill it, so no gaps are left.</summary>
    public bool FillRows { get; set; }

    List<(List<(UIElement el, int col, int span)> items, double height)> Layout(double width, bool measure)
    {
        Columns = ColumnsFor(width);
        double colW = Columns == 1 ? width : (width - ColumnSpacing * (Columns - 1)) / Columns;
        if (double.IsInfinity(colW) || colW <= 0) colW = MinItemWidth;

        // 1) place children in rows
        var placed = new List<List<(UIElement el, int col, int span)>>();
        var cur = new List<(UIElement, int, int)>();
        int col = 0;
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            int span = GetFullRow(child) ? Columns : Math.Clamp(GetSpan(child), 1, Columns);
            if (col + span > Columns) { placed.Add(cur); cur = new(); col = 0; }
            cur.Add((child, col, span));
            col += span;
        }
        if (cur.Count > 0) placed.Add(cur);

        // 2) widen each row's last card into the unused columns, then measure
        var rows = new List<(List<(UIElement, int, int)>, double)>();
        foreach (var r in placed)
        {
            if (FillRows && r.Count > 0)
            {
                var (el, c, _) = r[^1];
                r[^1] = (el, c, Columns - c);
            }
            double h = 0;
            foreach (var (el, c, s) in r)
            {
                double w = colW * s + ColumnSpacing * (s - 1);
                if (measure) el.Measure(new Size(w, double.PositiveInfinity));
                h = Math.Max(h, el.DesiredSize.Height);
            }
            rows.Add((r, h));
        }
        return rows;
    }

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? MinItemWidth * 2 : available.Width;
        var rows = Layout(width, true);
        double h = rows.Sum(r => r.height) + RowSpacing * Math.Max(0, rows.Count - 1);
        return new Size(width, h);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var rows = Layout(final.Width, false);
        double colW = Columns == 1 ? final.Width : (final.Width - ColumnSpacing * (Columns - 1)) / Columns;
        double y = 0;
        foreach (var (items, height) in rows)
        {
            foreach (var (el, col, span) in items)
            {
                double x = col * (colW + ColumnSpacing);
                double w = colW * span + ColumnSpacing * (span - 1);
                if (FlowDirection == FlowDirection.RightToLeft) { /* the framework mirrors the panel for RTL */ }
                el.Arrange(new Rect(x, y, Math.Max(0, w), EqualRowHeights ? height : el.DesiredSize.Height));
            }
            y += height + RowSpacing;
        }
        return final;
    }
}
