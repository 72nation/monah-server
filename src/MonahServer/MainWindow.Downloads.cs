using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using MonahServer.Controls;
using MonahServer.Core;
using MonahServer.Services;

namespace MonahServer;

/// <summary>Title bar downloads indicator (live progress and percentage, list in a flyout) and the full-window
/// update screen (blurred backdrop, 72Nation logo, live stage and progress, restarts by itself).</summary>
public sealed partial class MainWindow
{
    readonly ProgressBar _dlBar = new() { Width = 64, Maximum = 1, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _dlPct = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    readonly FontIcon _dlIcon = new() { Glyph = "", FontSize = 14 };
    readonly StackPanel _dlList = new() { Spacing = 12 };
    readonly Grid _updOverlay = new() { Visibility = Visibility.Collapsed };
    readonly TextBlock _updStage = new() { FontSize = 14, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _updVersion = new() { FontSize = 13, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    readonly TextBlock _updPct = new() { FontSize = 30, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
    readonly TextBlock _updBytes = new() { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center };
    readonly ProgressBar _updBar = new() { Maximum = 1, Height = 6, HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly Button _updClose = new() { HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
    DispatcherTimer? _dlTimer;
    Button? _dlButton;

    /// <summary>Downloads button for the title bar: icon, mini progress bar and percentage while something downloads.</summary>
    Button BuildDownloadsButton()
    {
        _dlIcon.Foreground = Ui.B("IcoGreen");
        _dlPct.Foreground = Ui.B("IcoGreen");
        _dlBar.Foreground = Ui.B("IcoGreen");
        var content = Ui.Row(6, _dlIcon, _dlBar, _dlPct);
        content.VerticalAlignment = VerticalAlignment.Center;
        var b = new Button
        {
            Content = content, Padding = new Thickness(8), CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
        };
        ToolTipService.SetToolTip(b, Loc.T("tb.downloads"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, Loc.T("tb.downloads"));
        var header = Ui.Row(8, Ui.Icon("", 16, "IcoGreen"), Ui.Text(Loc.T("tb.downloads"), 15, "AppText", true));
        var open = Ui.Btn(Loc.T("tb.openHub"), "", () => { b.Flyout?.Hide(); Navigate("hub"); });
        var flyout = new Flyout
        {
            Content = new StackPanel
            {
                Width = 380, Spacing = 12,
                Children = { header, new ScrollViewer { Content = _dlList, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, open },
            },
        };
        flyout.Opening += (_, _) => RefreshDownloads();
        b.Flyout = flyout;
        _dlButton = b;

        HuggingFace.ListChanged += () => DispatcherQueue.TryEnqueue(RefreshDownloads);
        HuggingFace.Progress += _ => DispatcherQueue.TryEnqueue(RefreshDownloadsSummary);
        UpdateService.Changed += () => DispatcherQueue.TryEnqueue(() => { RefreshDownloadsSummary(); RefreshUpdateOverlay(); });
        _dlTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _dlTimer.Tick += (_, _) => { RefreshDownloadsSummary(); if (flyout.IsOpen) RefreshDownloads(); };
        _dlTimer.Start();
        RefreshDownloadsSummary();
        return b;
    }

    static List<HfDownload> Active()
    {
        lock (HuggingFace.Downloads) return HuggingFace.Downloads.Where(d => d.State is "queued" or "downloading" or "configuring").ToList();
    }

    void RefreshDownloadsSummary()
    {
        var active = Active();
        var app = UpdateService.Components.FirstOrDefault(c => c.Id is "app" or "llama" or "ffmpeg" && c.State == "installing");
        long done = active.Sum(d => d.Done), total = active.Sum(d => d.Total);
        double frac = total > 0 ? (double)done / total : 0;
        if (app != null && active.Count == 0) frac = app.Progress;
        bool busy = active.Count > 0 || app != null;
        _dlBar.Visibility = _dlPct.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        _dlBar.Value = frac;
        _dlPct.Text = $"{frac * 100:0}%";
        _dlIcon.Foreground = Ui.B(busy ? "IcoGreen" : "IcoTeal");
        if (_dlButton != null)
        {
            var tip = !busy ? Loc.T("tb.noDownloads")
                : Loc.F("tb.downloading", active.Count + (app != null ? 1 : 0), $"{frac * 100:0}% · {Fmt.Bytes(done)} / {Fmt.Bytes(total)}");
            ToolTipService.SetToolTip(_dlButton, Loc.T("tb.downloads") + "\n" + tip);
        }
    }

    string _dlSig = "";
    readonly Dictionary<string, (ProgressBar Bar, TextBlock Line)> _dlRows = new();

    static string LineOf(HfDownload d) => d.State switch
    {
        "downloading" => $"{d.Fraction * 100:0}% · {Fmt.Bytes(d.Done)} / {Fmt.Bytes(d.Total)} · {Fmt.Rate(d.Speed)}" + (d.Eta is TimeSpan e ? " · " + Fmt.Duration(e) : ""),
        "failed" => d.Error ?? "",
        "done" => d.CreatedPreset != null ? Loc.F("hub.addedAs", d.CreatedPreset) : Fmt.Bytes(d.Total),
        _ => $"{d.Fraction * 100:0}%",
    };

    void RefreshDownloads()
    {
        List<HfDownload> all;
        lock (HuggingFace.Downloads) all = HuggingFace.Downloads.Take(20).ToList();
        var installing = UpdateService.Components.Where(c => c.State == "installing").ToList();
        var sig = string.Join("|", all.Select(d => d.Id + d.State)) + "#" + string.Join("|", installing.Select(c => c.Id));
        if (sig == _dlSig)
        {
            // same rows: only the numbers move
            foreach (var d in all)
                if (_dlRows.TryGetValue(d.Id, out var r)) { r.Bar.Value = d.Fraction; r.Line.Text = LineOf(d); }
            foreach (var c in installing)
                if (_dlRows.TryGetValue("upd:" + c.Id, out var r)) { r.Bar.Value = c.Progress; r.Line.Text = $"{c.Progress * 100:0}% · {c.Message}"; }
            return;
        }
        _dlSig = sig;
        _dlRows.Clear();
        _dlList.Children.Clear();
        foreach (var c in installing)
        {
            var ub = new ProgressBar { Maximum = 1, Value = c.Progress };
            var ul = Ui.Muted($"{c.Progress * 100:0}% · {c.Message}", 12);
            _dlRows["upd:" + c.Id] = (ub, ul);
            _dlList.Children.Add(Ui.Col(6, Ui.Row(8, Ui.Icon("\uE895", 14, "IcoBlue"), Ui.Text(c.Name + " " + c.Latest, 13, "AppText", true)), ub, ul));
        }
        if (all.Count == 0 && _dlList.Children.Count == 0) { _dlList.Children.Add(Ui.Muted(Loc.T("tb.noDownloads"))); return; }
        foreach (var d in all)
        {
            var title = Ui.Text(d.Title, 13, "AppText", true, false);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            var head = new Grid { ColumnSpacing = 8 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.Children.Add(title);
            var chip = Ui.StatusChip(d.State);
            chip.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(chip, 1);
            head.Children.Add(chip);
            var bar = new ProgressBar { Maximum = 1, Value = d.Fraction, ShowError = d.State == "failed" };
            var lineText = Ui.Muted(LineOf(d), 12);
            _dlRows[d.Id] = (bar, lineText);
            var row = Ui.Col(6, head, bar, lineText);
            if (d.State is "queued" or "downloading")
            {
                var cancel = Ui.Btn(Loc.T("common.cancel"), "", () => d.Cts.Cancel());
                cancel.HorizontalAlignment = HorizontalAlignment.Right;
                row.Children.Add(cancel);
            }
            _dlList.Children.Add(row);
        }
    }

    // ------------------------------------------------------------------ update screen

    /// <summary>Builds the full-window update screen: an in-app acrylic (blur) layer with a centred card.</summary>
    UIElement BuildUpdateOverlay()
    {
        var bg = (Ui.B("AppBackground") as SolidColorBrush)?.Color ?? Microsoft.UI.Colors.Black;
        _updOverlay.Background = new AcrylicBrush { TintColor = bg, TintOpacity = 0.55, TintLuminosityOpacity = 0.6, FallbackColor = Windows.UI.Color.FromArgb(0xE6, bg.R, bg.G, bg.B) };
        var logo = new Image
        {
            Source = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "brand", "crest-192.png"))),
            Width = 96, Height = 96, HorizontalAlignment = HorizontalAlignment.Center,
        };
        var title = Ui.Text(Loc.T("upd.overlay.title"), 20, "AppText", true);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.TextAlignment = TextAlignment.Center;
        _updVersion.Foreground = Ui.B("AppTextMuted");
        _updStage.Foreground = Ui.B("AppText");
        _updPct.Foreground = Ui.B("AppAccent");
        _updBytes.Foreground = Ui.B("AppTextMuted");
        _updBar.Foreground = Ui.B("AppAccent");
        _updClose.Content = Loc.T("upd.overlay.close");
        _updClose.Click += (_, _) => UpdateService.Dismiss();
        var ring = new ProgressRing { IsActive = true, Width = 22, Height = 22, HorizontalAlignment = HorizontalAlignment.Center };
        var card = new Border
        {
            Background = Ui.B("AppSurface"), BorderBrush = Ui.B("AppBorder"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16), Padding = new Thickness(36, 32, 36, 28),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Width = 440, MaxWidth = 440,
            Child = new StackPanel
            {
                Spacing = 12, HorizontalAlignment = HorizontalAlignment.Stretch,
                Children = { logo, title, _updVersion, _updPct, _updBar, _updBytes, Ui.Row(8, ring, _updStage), _updClose },
            },
        };
        ((StackPanel)((StackPanel)card.Child).Children[6]).HorizontalAlignment = HorizontalAlignment.Center;
        _updOverlay.Children.Add(card);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_updOverlay, Loc.T("upd.overlay.title"));
        RefreshUpdateOverlay();
        return _updOverlay;
    }

    void RefreshUpdateOverlay()
    {
        var stage = UpdateService.Stage;
        var app = UpdateService.Components.First(c => c.Id == "app");
        bool show = stage.Length > 0;
        _updOverlay.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        _updVersion.Text = Loc.F("upd.overlay.to", app.Latest);
        _updStage.Text = stage == "failed" ? Loc.F("upd.overlay.failed", app.Message ?? "") : Loc.T("upd.overlay." + stage);
        _updBar.Value = app.Progress;
        _updBar.ShowError = stage == "failed";
        _updBar.IsIndeterminate = stage is "verifying" or "installing" or "restarting";
        _updPct.Text = $"{app.Progress * 100:0}%";
        var (done, total, speed) = UpdateService.Transfer;
        _updBytes.Text = total > 0 ? $"{Fmt.Bytes(done)} / {Fmt.Bytes(total)}" + (speed > 0 && stage == "downloading" ? " · " + Fmt.Rate(speed) : "") : "";
        _updClose.Visibility = stage == "failed" ? Visibility.Visible : Visibility.Collapsed;
    }
}
