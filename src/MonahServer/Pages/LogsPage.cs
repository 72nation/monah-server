using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using MonahServer.Controls;
using MonahServer.Core;

namespace MonahServer.Pages;

/// <summary>Live log viewer: level and source filters, search, follow, colored levels, export.</summary>
public sealed class LogsPage : UserControl
{
    readonly RichTextBlock _view = new() { FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 12, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap };
    readonly ScrollViewer _scroll = new() { HorizontalScrollMode = ScrollMode.Disabled };
    readonly TextBox _search = new() { PlaceholderText = Loc.T("logs.search") };
    readonly ComboBox _level = Ui.Combo(new[] { ("0", Loc.T("logs.all")), ("1", Loc.T("logs.infoUp")), ("2", Loc.T("logs.warnUp")), ("3", Loc.T("logs.errors")) }, "1");
    readonly ComboBox _source = Ui.Combo(new[] { ("", Loc.T("logs.allSources")), ("llama", "llama-server"), ("gateway", Loc.T("tray.gateway")), ("server", Loc.T("dash.server")), ("app", "app") }, "");
    readonly ToggleSwitch _follow = new() { IsOn = true, OnContent = Loc.T("logs.follow"), OffContent = Loc.T("logs.follow") };
    readonly TextBlock _count = Ui.Muted("", 12);
    readonly Queue<LogEntry> _pending = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    int _shown;

    public LogsPage()
    {
        var (root, body, actions) = Ui.Page(Loc.T("nav.logs"), Loc.T("logs.subtitle"));
        actions.Children.Add(Ui.Btn(Loc.T("common.copy"), "", () => { App.CopyText(string.Join("\n", Filtered(AppLog.Snapshot()).Select(Line))); Notifier.Show(Loc.T("common.copied"), "", ToastKind.Success); }));
        actions.Children.Add(Ui.Btn(Loc.T("logs.export"), "", () => _ = ExportAsync()));
        actions.Children.Add(Ui.Btn(Loc.T("logs.clear"), "", () => { AppLog.Clear(); Reload(); }));
        actions.Children.Add(Ui.Btn(Loc.T("logs.folder"), "", () => App.OpenUrl(Paths.LogDir)));
        Content = root;

        var filters = Ui.Cards(200, 4, 10);
        filters.Children.Add(_search);
        filters.Children.Add(_level);
        filters.Children.Add(_source);
        var followRow = Ui.Row(12, _follow, _count);
        followRow.VerticalAlignment = VerticalAlignment.Center;
        _count.VerticalAlignment = VerticalAlignment.Center;
        _follow.MinWidth = 0;
        _search.VerticalAlignment = VerticalAlignment.Center;
        filters.Children.Add(followRow);
        body.Children.Add(Ui.Card(filters, 12));
        _scroll.Content = _view;
        _view.FlowDirection = FlowDirection.LeftToRight;
        var card = Ui.Card(_scroll, 14);
        body.Children.Add(card);
        root.SizeChanged += (_, e) => _scroll.Height = Math.Max(300, e.NewSize.Height - 260);

        _search.TextChanged += (_, _) => Reload();
        _level.SelectionChanged += (_, _) => Reload();
        _source.SelectionChanged += (_, _) => Reload();
        _timer.Tick += (_, _) => Flush();
        Loaded += (_, _) => { AppLog.Written += OnWritten; _timer.Start(); Reload(); };
        Unloaded += (_, _) => { AppLog.Written -= OnWritten; _timer.Stop(); };
    }

    void OnWritten(LogEntry e) { lock (_pending) _pending.Enqueue(e); }

    IEnumerable<LogEntry> Filtered(IEnumerable<LogEntry> src)
    {
        int lvl = int.Parse(Ui.ComboValue(_level) is { Length: > 0 } v ? v : "0");
        var s = Ui.ComboValue(_source);
        var q = _search.Text.Trim();
        return src.Where(e => (int)e.Level >= lvl && (s.Length == 0 || e.Source == s) && (q.Length == 0 || e.Message.Contains(q, StringComparison.OrdinalIgnoreCase)));
    }

    static string Line(LogEntry e) => $"{e.Time:HH:mm:ss} {AppLog.LevelTag(e.Level)} [{e.Source}] {e.Message}";

    void Reload()
    {
        lock (_pending) _pending.Clear();
        _view.Blocks.Clear();
        _shown = 0;
        foreach (var e in Filtered(AppLog.Snapshot()).TakeLast(1500)) Append(e);
        _count.Text = Loc.F("logs.count", _shown);
        if (_follow.IsOn) _scroll.ChangeView(null, double.MaxValue, null, true);
    }

    void Flush()
    {
        List<LogEntry> items;
        lock (_pending) { items = _pending.ToList(); _pending.Clear(); }
        if (items.Count == 0) return;
        foreach (var e in Filtered(items)) Append(e);
        while (_view.Blocks.Count > 2000) _view.Blocks.RemoveAt(0);
        _count.Text = Loc.F("logs.count", _shown);
        if (_follow.IsOn) _scroll.ChangeView(null, double.MaxValue, null, true);
    }

    void Append(LogEntry e)
    {
        var p = new Paragraph { Margin = new Thickness(0, 0, 0, 2) };
        p.Inlines.Add(new Run { Text = e.Time.ToString("HH:mm:ss "), Foreground = Ui.B("AppTextMuted") });
        p.Inlines.Add(new Run
        {
            Text = AppLog.LevelTag(e.Level) + " ",
            Foreground = Ui.B(e.Level switch { LogLevel.Error => "AppDanger", LogLevel.Warning => "AppWarning", LogLevel.Debug => "AppTextMuted", _ => "AppSuccess" }),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        });
        p.Inlines.Add(new Run { Text = $"[{e.Source}] ", Foreground = Ui.B(e.Source == "llama" ? "AppAccent2" : "AppAccent") });
        p.Inlines.Add(new Run { Text = e.Message, Foreground = Ui.B(e.Level == LogLevel.Error ? "AppDanger" : "AppText") });
        _view.Blocks.Add(p);
        _shown++;
    }

    async Task ExportAsync()
    {
        var path = await Ui.SaveFileAsync($"monah-log-{DateTime.Now:yyyyMMdd-HHmm}", "Log", ".log");
        if (path == null) return;
        await File.WriteAllLinesAsync(path, Filtered(AppLog.Snapshot()).Select(Line));
        Notifier.Show(Loc.T("usage.exported"), path, ToastKind.Success);
    }
}
