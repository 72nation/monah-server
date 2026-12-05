using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using MonahServer.Core;
using Windows.Storage.Pickers;

namespace MonahServer.Controls;

/// <summary>Small UI kit so every page is built the same way: cards, headers, fields, chips, dialogs and pickers.</summary>
public static class Ui
{
    public static SolidColorBrush B(string key) => Res.Brush(key);

    public static Border Card(UIElement content, double padding = 18, string? bg = null) => new()
    {
        Background = bg == null ? B("AppSurface") : (Brush)Application.Current.Resources[bg],
        BorderBrush = B("AppBorder"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(14),
        Padding = new Thickness(padding),
        Child = content,
    };

    public static TextBlock Text(string text, double size = 14, string brush = "AppText", bool bold = false, bool wrap = true) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = B(brush),
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
        IsTextSelectionEnabled = false,
    };

    public static TextBlock Label(string text) => new()
    {
        Text = text.ToUpperInvariant(),
        FontSize = 11,
        CharacterSpacing = 60,
        FontWeight = FontWeights.SemiBold,
        Foreground = B("AppTextMuted"),
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    public static TextBlock Muted(string text, double size = 13) => Text(text, size, "AppTextMuted");
    public static TextBlock H2(string text) => Text(text, 18, "AppText", true);
    public static TextBlock Big(string text, double size = 28) => new() { Text = text, FontSize = size, FontWeight = FontWeights.SemiBold, Foreground = B("AppText"), TextTrimming = TextTrimming.CharacterEllipsis };

    /// <summary>Icon; without a brush it takes the glyph's own colour (see <see cref="GlyphColor"/>).</summary>
    public static FontIcon Icon(string glyph, double size = 16, string? brush = null) => new() { Glyph = glyph, FontSize = size, Foreground = B(brush ?? GlyphColor(glyph)) };

    /// <summary>Glyphs whose meaning sets the colour: delete and stop are red, add, play and save green, edit orange,
    /// copy and links blue, refresh cyan, folders amber, settings violet, keys amber, downloads green.</summary>
    static readonly Dictionary<string, string> SemanticGlyphs = new()
    {
        [""] = "IcoRed", [""] = "IcoRed", [""] = "IcoRed", [""] = "IcoRed", [""] = "IcoRed", [""] = "IcoRed", [""] = "IcoRed",
        [""] = "IcoGreen", [""] = "IcoGreen", [""] = "IcoGreen", [""] = "IcoGreen", [""] = "IcoGreen", [""] = "IcoGreen", [""] = "IcoGreen",
        [""] = "IcoOrange", [""] = "IcoOrange", [""] = "IcoOrange",
        [""] = "IcoBlue", [""] = "IcoBlue", [""] = "IcoBlue", [""] = "IcoBlue", [""] = "IcoBlue", [""] = "IcoBlue", [""] = "IcoBlue",
        [""] = "IcoCyan", [""] = "IcoCyan", [""] = "IcoCyan", [""] = "IcoCyan",
        [""] = "IcoAmber", [""] = "IcoAmber", [""] = "IcoAmber", [""] = "IcoAmber", [""] = "IcoAmber", [""] = "IcoAmber",
        [""] = "IcoViolet", [""] = "IcoViolet", [""] = "IcoViolet",
        [""] = "IcoPink", [""] = "IcoPink", [""] = "IcoGreen", [""] = "IcoGreen", [""] = "IcoCyan", [""] = "IcoCyan",
        [""] = "IcoBlue", [""] = "IcoBlue", [""] = "IcoAmber", [""] = "IcoRed", [""] = "IcoBlue", [""] = "IcoSlate",
    };

    static readonly string[] GlyphPalette = { "IcoBlue", "IcoViolet", "IcoPink", "IcoOrange", "IcoGreen", "IcoCyan", "IcoAmber", "IcoIndigo", "IcoTeal", "IcoRed", "IcoLime" };

    /// <summary>The colour brush of an icon glyph: the same glyph always gets the same colour across the app, so icons
    /// are recognisable at a glance.</summary>
    public static string GlyphColor(string glyph)
    {
        if (SemanticGlyphs.TryGetValue(glyph, out var fixedColor)) return fixedColor;
        int h = 17;
        foreach (var ch in glyph) h = h * 31 + ch;
        return GlyphPalette[(int)((uint)h % (uint)GlyphPalette.Length)];
    }

    public static StackPanel Row(double spacing, params UIElement[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing };
        foreach (var i in items) p.Children.Add(i);
        return p;
    }

    public static StackPanel Col(double spacing, params UIElement[] items)
    {
        var p = new StackPanel { Spacing = spacing };
        foreach (var i in items) p.Children.Add(i);
        return p;
    }

    public static Grid WrapPanel(double spacing, IEnumerable<UIElement> items)
    {
        var g = new Grid();
        var panel = new VariableWrap { Spacing = spacing };
        foreach (var i in items) panel.Children.Add(i);
        g.Children.Add(panel);
        return g;
    }

    public static Border Chip(string text, string fg = "AppAccent", string bg = "AppAccentSoft", string? glyph = null)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        if (glyph != null) sp.Children.Add(new FontIcon { Glyph = glyph, FontSize = 11, Foreground = B(fg) });
        sp.Children.Add(new TextBlock { Text = text, FontSize = 12, Foreground = B(fg), FontWeight = FontWeights.SemiBold });
        return new Border { Background = B(bg), CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 3, 9, 3), Child = sp, VerticalAlignment = VerticalAlignment.Center };
    }

    public static Border StatusChip(string status) => status switch
    {
        "loaded" or "running" or "ok" or "enabled" or "done" => Chip(Loc.T("status." + status, status), "AppSuccess", "AppSuccessSoft", ""),
        "loading" or "starting" or "downloading" or "configuring" or "queued" => Chip(Loc.T("status." + status, status), "AppWarning", "AppWarningSoft", ""),
        "failed" or "error" or "crashed" or "disabled" or "expired" or "cancelled" => Chip(Loc.T("status." + status, status), "AppDanger", "AppDangerSoft", ""),
        _ => Chip(Loc.T("status." + status, status), "AppTextMuted", "AppSurfaceAlt"),
    };

    public static Button Btn(string text, string? glyph, Action click, bool accent = false, string? tip = null)
    {
        var content = glyph == null ? (object)text : Row(8, accent ? new FontIcon { Glyph = glyph, FontSize = 14 } : Icon(glyph, 14), new TextBlock { Text = text });
        var b = new Button { Content = content, MinHeight = 34, CornerRadius = new CornerRadius(8) };
        if (accent) b.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        b.Click += (_, _) => click();
        if (tip != null) ToolTipService.SetToolTip(b, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, text);
        return b;
    }

    public static Button IconBtn(string glyph, string tip, Action click, string? brush = null)
    {
        var b = new Button { Content = Icon(glyph, 14, brush), Padding = new Thickness(8), VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0) };
        b.Click += (_, _) => click();
        ToolTipService.SetToolTip(b, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, tip);
        return b;
    }

    /// <summary>Label + control + optional help, stretching to the column width.</summary>
    public static StackPanel Field(string label, FrameworkElement control, string? help = null)
    {
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
        var sp = new StackPanel { Spacing = 6 };
        sp.Children.Add(Text(label, 13, "AppText", true));
        sp.Children.Add(control);
        if (!string.IsNullOrWhiteSpace(help)) sp.Children.Add(Muted(help, 12));
        return sp;
    }

    public static ToggleSwitch Toggle(bool on, Action<bool> changed)
    {
        var t = new ToggleSwitch { IsOn = on, OnContent = Loc.T("common.on"), OffContent = Loc.T("common.off"), MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Right };
        t.Toggled += (_, _) => changed(t.IsOn);
        return t;
    }

    /// <summary>A setting row: title and description on the start side, the control on the end side; stacks on narrow widths.</summary>
    /// <summary>Width of number boxes, lists and text boxes in setting rows.</summary>
    public const double InputWidth = 240;

    public static Grid SettingRow(string title, string? desc, FrameworkElement control, string? glyph = null)
    {
        // no column spacing: an icon-less row must start exactly at the card's left edge like the card label
        var g = new Grid { Padding = new Thickness(0, 8, 0, 8) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (glyph != null) { var ic = Icon(glyph, 18); ic.VerticalAlignment = VerticalAlignment.Center; ic.Margin = new Thickness(0, 0, 14, 0); g.Children.Add(ic); }
        var t = Col(2, Text(title, 14, "AppText", true));
        if (!string.IsNullOrEmpty(desc)) t.Children.Add(Muted(desc, 12));
        t.VerticalAlignment = VerticalAlignment.Center;     // a title without description lines up with the control
        Grid.SetColumn(t, 1);
        g.Children.Add(t);
        control.VerticalAlignment = VerticalAlignment.Center;
        if (control is ToggleSwitch ts) ts.MinWidth = 0;   // the 154 px default leaves a gap at the right edge
        // inputs share one width, so the right edge of every settings card reads as a single column
        bool input = control is NumberBox or ComboBox or TextBox or PasswordBox or AutoSuggestBox;
        if (input && double.IsNaN(control.Width)) control.Width = InputWidth;
        Grid.SetColumn(control, 2);
        control.Margin = new Thickness(14, 0, 0, 0);
        g.Children.Add(control);
        g.SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 460;
            Grid.SetColumn(control, narrow ? 1 : 2);
            Grid.SetRow(control, narrow ? 1 : 0);
            if (narrow && g.RowDefinitions.Count == 0) { g.RowDefinitions.Add(new RowDefinition()); g.RowDefinitions.Add(new RowDefinition()); }
            control.HorizontalAlignment = narrow ? (input ? HorizontalAlignment.Stretch : HorizontalAlignment.Left) : HorizontalAlignment.Right;
            if (input) control.Width = narrow ? double.NaN : InputWidth;
            control.Margin = narrow ? new Thickness(0, 8, 0, 0) : new Thickness(14, 0, 0, 0);
        };
        return g;
    }

    public static Border Divider() => new() { Height = 1, Background = B("AppBorder"), Margin = new Thickness(0, 4, 0, 4) };

    /// <summary>Standard page: header (title, subtitle, actions that wrap below on narrow widths) over scrolling content.</summary>
    public static (ScrollViewer root, StackPanel body, Panel actions) Page(string title, string subtitle)
    {
        var body = new StackPanel { Spacing = 18 };
        var actions = new VariableWrap { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var header = new Grid { ColumnSpacing = 16, RowSpacing = 10 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var titles = Col(4, Big(title, 28), Muted(subtitle, 14));
        header.Children.Add(titles);
        var actionsScroll = actions;
        Grid.SetColumn(actionsScroll, 1);
        header.Children.Add(actionsScroll);
        header.SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 720;
            Grid.SetColumn(actionsScroll, narrow ? 0 : 1);
            Grid.SetRow(actionsScroll, narrow ? 1 : 0);
            actionsScroll.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        };
        body.Children.Add(header);
        var sv = new ScrollViewer { Content = body, HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        sv.SizeChanged += (_, e) =>
        {
            double w = e.NewSize.Width;
            double pad = w < 600 ? 14 : w < 1000 ? 24 : 36;
            body.Padding = new Thickness(pad, w < 600 ? 12 : 20, pad, 32);
            var max = ConfigStore.Current.Appearance.MaxContentWidth;
            body.MaxWidth = max <= 0 ? double.PositiveInfinity : max;
        };
        return (sv, body, actions);
    }

    public static AdaptiveGrid Cards(double minItem = 300, int maxCols = 6, double spacing = 16) => new() { MinItemWidth = minItem, MaxColumns = maxCols, ColumnSpacing = spacing, RowSpacing = spacing };

    /// <summary>Stat tile: label, big value, sub text. Returns setters so callers update in place.</summary>
    public static (Border card, Action<string, string> set) Stat(string label, string glyph, string? brush = null)
    {
        var value = Big("—", 26);
        var sub = Muted("", 12);
        var head = Row(8, Icon(glyph, 14, brush), Label(label));
        var card = Card(Col(6, head, value, sub), 16);
        return (card, (v, s) => { value.Text = v; sub.Text = s; });
    }

    // ---------------- dialogs

    static XamlRoot? Root => App.Current.MainWindowRef?.Content?.XamlRoot;

    public static ContentDialog Dialog(string title, object content, string primary, string? secondary = null, string close = "")
    {
        var d = new ContentDialog
        {
            Title = title,
            Content = content,
            PrimaryButtonText = primary,
            SecondaryButtonText = secondary ?? "",
            CloseButtonText = close.Length > 0 ? close : Loc.T("common.cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Root,
            FlowDirection = Loc.Flow,
            RequestedTheme = (App.Current.MainWindowRef?.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default,
        };
        d.Resources["ContentDialogMaxWidth"] = 900.0;
        return d;
    }

    public static async Task<bool> ConfirmAsync(string title, string message, string yes, bool danger = false)
    {
        var d = Dialog(title, new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, yes);
        if (danger) d.PrimaryButtonStyle = DangerButtonStyle();
        return await d.ShowAsync() == ContentDialogResult.Primary;
    }

    public static async Task InfoAsync(string title, string message)
    {
        var d = Dialog(title, new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }, Loc.T("common.ok"), close: " ");
        d.CloseButtonText = "";
        await d.ShowAsync();
    }

    static Style DangerButtonStyle()
    {
        var s = new Style(typeof(Button)) { BasedOn = (Style)Application.Current.Resources["AccentButtonStyle"] };
        s.Setters.Add(new Setter(Control.BackgroundProperty, B("AppDanger")));
        s.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(Microsoft.UI.Colors.White)));
        return s;
    }

    /// <summary>Shows a newly created key once, with copy. The key is never shown again.</summary>
    public static async Task ShowKeyOnceAsync(string title, string key, string note)
    {
        var box = new TextBox { Text = key, IsReadOnly = true, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 15 };
        var copy = Btn(Loc.T("common.copy"), "", () => { App.CopyText(key); Notifier.Show(Loc.T("common.copied"), "", ToastKind.Success); }, true);
        var warn = new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning, Title = Loc.T("users.keyOnceTitle"), Message = note };
        var g = new Grid { ColumnSpacing = 8 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(box);
        Microsoft.UI.Xaml.Controls.Grid.SetColumn(copy, 1);
        g.Children.Add(copy);
        var d = Dialog(title, Col(14, warn, g), Loc.T("users.keySaved"), close: " ");
        d.CloseButtonText = "";
        await d.ShowAsync();
    }

    // ---------------- pickers

    static IntPtr Hwnd => App.Current.MainWindowRef == null ? IntPtr.Zero : WinRT.Interop.WindowNative.GetWindowHandle(App.Current.MainWindowRef);

    public static async Task<string?> PickFileAsync(params string[] exts)
    {
        var p = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
        foreach (var e in exts.Length == 0 ? new[] { "*" } : exts) p.FileTypeFilter.Add(e);
        WinRT.Interop.InitializeWithWindow.Initialize(p, Hwnd);
        return (await p.PickSingleFileAsync())?.Path;
    }

    public static async Task<string?> PickFolderAsync()
    {
        var p = new FolderPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
        p.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(p, Hwnd);
        return (await p.PickSingleFolderAsync())?.Path;
    }

    public static async Task<string?> SaveFileAsync(string suggestedName, string typeLabel, string ext)
    {
        var p = new FileSavePicker { SuggestedStartLocation = PickerLocationId.Desktop, SuggestedFileName = suggestedName };
        p.FileTypeChoices.Add(typeLabel, new List<string> { ext });
        WinRT.Interop.InitializeWithWindow.Initialize(p, Hwnd);
        return (await p.PickSaveFileAsync())?.Path;
    }

    /// <summary>TextBox with a Browse button.</summary>
    public static (Grid row, TextBox box) PathBox(string value, bool folder, params string[] exts)
    {
        var box = new TextBox { Text = value, HorizontalAlignment = HorizontalAlignment.Stretch };
        var browse = Btn(Loc.T("common.browse"), "", async () =>
        {
            var p = folder ? await PickFolderAsync() : await PickFileAsync(exts);
            if (p != null) box.Text = p;
        });
        var g = new Grid { ColumnSpacing = 8 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(box);
        Microsoft.UI.Xaml.Controls.Grid.SetColumn(browse, 1);
        g.Children.Add(browse);
        return (g, box);
    }

    public static NumberBox Number(double value, double min, double max, double step = 1, string? format = null)
    {
        var n = new NumberBox { Value = value, Minimum = min, Maximum = max, SmallChange = step, LargeChange = step * 10, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        return n;
    }

    public static ComboBox Combo(IEnumerable<(string value, string label)> items, string selected)
    {
        var c = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var (v, l) in items) c.Items.Add(new ComboBoxItem { Content = l, Tag = v });
        c.SelectedItem = c.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == selected) ?? (c.Items.Count > 0 ? c.Items[0] : null);
        return c;
    }

    public static string ComboValue(ComboBox c) => (c.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
}

/// <summary>Simple wrap panel: places children left-to-right and wraps to new lines.</summary>
public sealed class VariableWrap : Panel
{
    public double Spacing { get; set; } = 8;

    protected override Windows.Foundation.Size MeasureOverride(Windows.Foundation.Size available)
    {
        double x = 0, y = 0, rowH = 0, maxW = 0;
        double w = double.IsInfinity(available.Width) ? double.MaxValue : available.Width;
        foreach (var c in Children)
        {
            c.Measure(new Windows.Foundation.Size(w, double.PositiveInfinity));
            var s = c.DesiredSize;
            if (x > 0 && x + s.Width > w) { y += rowH + Spacing; x = 0; rowH = 0; }
            x += s.Width + Spacing;
            rowH = Math.Max(rowH, s.Height);
            maxW = Math.Max(maxW, x);
        }
        return new Windows.Foundation.Size(double.IsInfinity(available.Width) ? maxW : available.Width, y + rowH);
    }

    protected override Windows.Foundation.Size ArrangeOverride(Windows.Foundation.Size final)
    {
        double x = 0, y = 0, rowH = 0;
        foreach (var c in Children)
        {
            var s = c.DesiredSize;
            if (x > 0 && x + s.Width > final.Width) { y += rowH + Spacing; x = 0; rowH = 0; }
            c.Arrange(new Windows.Foundation.Rect(x, y, s.Width, s.Height));
            x += s.Width + Spacing;
            rowH = Math.Max(rowH, s.Height);
        }
        return final;
    }
}
