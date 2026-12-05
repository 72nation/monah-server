using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MonahServer.Controls;
using MonahServer.Core;
using MonahServer.Services;

namespace MonahServer;

/// <summary>Title bar updates indicator: shown while an update of Monah Server, llama.cpp or ffmpeg is available or
/// installing, with live progress and percentage; its flyout lists each update with Update and Skip.</summary>
public sealed partial class MainWindow
{
    readonly FontIcon _updIcon = new() { Glyph = "", FontSize = 14 };
    readonly Border _updDot = new() { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -2, -3, 0) };
    readonly ProgressBar _updMiniBar = new() { Width = 64, Maximum = 1, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _updMiniPct = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    readonly StackPanel _updList = new() { Spacing = 12 };
    readonly Dictionary<string, (ProgressBar Bar, TextBlock Line)> _updRows = new();
    string _updSig = "";
    Button? _updButton;

    static IEnumerable<ComponentState> Pending() =>
        UpdateService.Components.Where(c => c.Managed && (c.UpdateAvailable || c.State == "installing"));

    /// <summary>Updates button for the title bar.</summary>
    Button BuildUpdatesButton()
    {
        _updDot.Background = Ui.B("IcoPink");
        _updMiniBar.Foreground = Ui.B("IcoBlue");
        _updMiniPct.Foreground = Ui.B("IcoBlue");
        var icon = new Grid { Children = { _updIcon, _updDot }, VerticalAlignment = VerticalAlignment.Center };
        var content = Ui.Row(6, icon, _updMiniBar, _updMiniPct);
        content.VerticalAlignment = VerticalAlignment.Center;
        var b = new Button
        {
            Content = content, Padding = new Thickness(8), CornerRadius = new CornerRadius(8), Visibility = Visibility.Collapsed,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, Loc.T("tb.updates"));
        var header = Ui.Row(8, Ui.Icon("", 16, "IcoViolet"), Ui.Text(Loc.T("tb.updates"), 15, "AppText", true));
        var check = Ui.Btn(Loc.T("upd.checkNow"), "", async () => { try { await UpdateService.CheckAsync(); } catch { } });
        var open = Ui.Btn(Loc.T("tb.openUpdates"), "", () => { b.Flyout?.Hide(); Navigate("help"); });
        var flyout = new Flyout
        {
            Content = new StackPanel
            {
                Width = 380, Spacing = 12,
                Children = { header, new ScrollViewer { Content = _updList, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Ui.Row(6, check, open) },
            },
        };
        flyout.Opening += (_, _) => RefreshUpdatesList();
        b.Flyout = flyout;
        _updButton = b;
        UpdateService.Changed += () => DispatcherQueue.TryEnqueue(() => { RefreshUpdatesSummary(); if (flyout.IsOpen) RefreshUpdatesList(); });
        // downloads progress events are frequent: the shared 500 ms timer moves the numbers in place
        if (_dlTimer != null) _dlTimer.Tick += (_, _) => { RefreshUpdatesSummary(); if (flyout.IsOpen) RefreshUpdatesList(); };
        RefreshUpdatesSummary();
        return b;
    }

    void RefreshUpdatesSummary()
    {
        if (_updButton == null) return;
        var pending = Pending().ToList();
        var installing = pending.FirstOrDefault(c => c.State == "installing");
        _updButton.Visibility = pending.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (pending.Count == 0) return;
        bool busy = installing != null;
        _updMiniBar.Visibility = _updMiniPct.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        _updDot.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        _updIcon.Foreground = Ui.B(busy ? "IcoBlue" : "IcoViolet");
        if (busy)
        {
            _updMiniBar.IsIndeterminate = installing!.Progress <= 0;
            _updMiniBar.Value = installing.Progress;
            _updMiniPct.Text = $"{installing.Progress * 100:0}%";
        }
        var tip = busy ? Loc.F("tb.updInstalling", installing!.Name + " " + installing.Latest, $"{installing.Progress * 100:0}%")
                       : Loc.F("tb.updAvailable", pending.Count) + "\n" + string.Join("\n", pending.Select(c => $"{c.Name} {c.Latest}"));
        ToolTipService.SetToolTip(_updButton, Loc.T("tb.updates") + "\n" + tip);
    }

    static string UpdLine(ComponentState c) => c.State == "installing"
        ? $"{c.Progress * 100:0}% · {c.Message}"
        : Loc.F("upd.versions", c.Installed.Length > 0 ? c.Installed : "—", c.Latest);

    void RefreshUpdatesList()
    {
        var pending = Pending().ToList();
        var sig = string.Join("|", pending.Select(c => c.Id + c.State + c.Latest));
        if (sig == _updSig)
        {
            foreach (var c in pending)
                if (_updRows.TryGetValue(c.Id, out var r)) { r.Bar.IsIndeterminate = c.State == "installing" && c.Progress <= 0; r.Bar.Value = c.Progress; r.Line.Text = UpdLine(c); }
            return;
        }
        _updSig = sig;
        _updRows.Clear();
        _updList.Children.Clear();
        if (pending.Count == 0) { _updList.Children.Add(Ui.Muted(Loc.T("upd.state.ok"))); return; }
        foreach (var c in pending)
        {
            string id = c.Id;
            var head = Ui.Row(8, Ui.Icon(id == "app" ? "" : id == "llama" ? "" : "", 14, id == "app" ? "IcoViolet" : id == "llama" ? "IcoGreen" : "IcoOrange"),
                Ui.Text($"{c.Name} {c.Latest}", 13, "AppText", true));
            var bar = new ProgressBar { Maximum = 1, Value = c.Progress, Visibility = c.State == "installing" ? Visibility.Visible : Visibility.Collapsed };
            var line = Ui.Muted(UpdLine(c), 12);
            _updRows[id] = (bar, line);
            var col = Ui.Col(6, head, bar, line);
            if (c.UpdateAvailable)
            {
                var act = Ui.Row(6,
                    Ui.Btn(Loc.T("upd.update"), "", async () =>
                    {
                        if (id == "app" && !await Ui.ConfirmAsync(Loc.T("upd.appTitle"), Loc.F("upd.appBody", c.Latest), Loc.T("upd.update"))) return;
                        if (id == "llama" && App.Current.Server.State == ServerState.Running && !await Ui.ConfirmAsync(Loc.T("upd.llamaTitle"), Loc.T("upd.llamaBody"), Loc.T("upd.update"))) return;
                        _ = id switch { "app" => UpdateService.InstallAppAsync(), "llama" => UpdateService.InstallLlamaAsync(), "ffmpeg" => UpdateService.InstallFfmpegAsync(), _ => Task.CompletedTask };
                    }, true),
                    Ui.Btn(Loc.T("upd.skip"), "", () => UpdateService.Skip(id)));
                col.Children.Add(act);
            }
            _updList.Children.Add(col);
        }
    }
}
