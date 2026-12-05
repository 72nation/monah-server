using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MonahServer.Controls;
using MonahServer.Core;
using MonahServer.Gateway;

namespace MonahServer.Pages;

/// <summary>Usage analytics for everyone, or for one API user (userId), with charts and CSV/JSON export.</summary>
public sealed class UsagePage : UserControl
{
    readonly string? _userId;
    readonly ApiUser? _user;
    readonly ComboBox _range = Ui.Combo(new[] { ("1h", Loc.T("range.1h")), ("24h", Loc.T("range.24h")), ("7d", Loc.T("range.7d")), ("30d", Loc.T("range.30d")), ("90d", Loc.T("range.90d")), ("365d", Loc.T("range.365d")) }, "7d");
    readonly Action<string, string> _tReq, _tTok, _tErr, _tLat, _tUsers;
    readonly BarChart _tokens = new() { Height = 220 };
    readonly BarChart _requests = new() { Height = 220 };
    readonly DonutChart _byModel = new(), _bySecond = new();
    readonly StackPanel _table = new() { Spacing = 4 };
    readonly StackPanel _recent = new() { Spacing = 4 };
    readonly TextBlock _secondTitle = Ui.Label("");

    public UsagePage(string? userId)
    {
        _userId = userId;
        _user = userId == null ? null : UsersStore.Get(userId);
        var title = _user == null ? Loc.T("nav.usage") : Loc.F("usage.userTitle", _user.Name);
        var (root, body, actions) = Ui.Page(title, _user == null ? Loc.T("usage.subtitle") : Loc.F("usage.userSub", Loc.T("kind." + _user.Kind), _user.IsAdmin ? Loc.T("role.admin") : Loc.T("role.user"), _user.KeyPreview));
        if (_user != null) actions.Children.Add(Ui.Btn(Loc.T("common.back"), "", () => App.Current.MainWindowRef?.Navigate("users", force: true)));
        _range.MinWidth = 160;
        actions.Children.Add(_range);
        actions.Children.Add(Ui.Btn(Loc.T("usage.exportCsv"), "", () => _ = ExportAsync("csv")));
        actions.Children.Add(Ui.Btn(Loc.T("usage.exportJson"), "", () => _ = ExportAsync("json")));
        actions.Children.Add(Ui.IconBtn("", Loc.T("common.refresh"), Load));
        Content = root;

        var tiles = Ui.Cards(180, 5, 12);
        Border c;
        (c, _tReq) = Ui.Stat(Loc.T("dash.requests"), ""); tiles.Children.Add(c);
        (c, _tTok) = Ui.Stat(Loc.T("dash.tokens"), "", "AppAccent2"); tiles.Children.Add(c);
        (c, _tLat) = Ui.Stat(Loc.T("usage.latency"), "", "AppSuccess"); tiles.Children.Add(c);
        (c, _tErr) = Ui.Stat(Loc.T("dash.errors"), "", "AppDanger"); tiles.Children.Add(c);
        (c, _tUsers) = Ui.Stat(_user == null ? Loc.T("usage.activeUsers") : Loc.T("users.lastUsed"), "", "AppInfo"); tiles.Children.Add(c);
        body.Children.Add(tiles);

        _tokens.SeriesNames = new[] { Loc.T("usage.prompt"), Loc.T("usage.completion") };
        _tokens.BrushKeys = new[] { "Chart1", "Chart2" };
        _requests.SeriesNames = new[] { Loc.T("usage.ok"), Loc.T("dash.errors") };
        _requests.BrushKeys = new[] { "Chart3", "Chart5" };
        var charts = Ui.Cards(420, 2);
        charts.Children.Add(Ui.Card(Ui.Col(12, Legend(Loc.T("usage.tokensOverTime"), (Loc.T("usage.prompt"), "Chart1"), (Loc.T("usage.completion"), "Chart2")), _tokens)));
        charts.Children.Add(Ui.Card(Ui.Col(12, Legend(Loc.T("usage.requestsOverTime"), (Loc.T("usage.ok"), "Chart3"), (Loc.T("dash.errors"), "Chart5")), _requests)));
        charts.Children.Add(Ui.Card(Ui.Col(12, Ui.Label(Loc.T("usage.byModel")), _byModel)));
        _secondTitle.Text = (_user == null ? Loc.T("usage.byUser") : Loc.T("usage.byEndpoint")).ToUpperInvariant();
        charts.Children.Add(Ui.Card(Ui.Col(12, _secondTitle, _bySecond)));
        body.Children.Add(charts);

        if (_user == null) body.Children.Add(Ui.Card(Ui.Col(10, Ui.Label(Loc.T("usage.perUser")), _table)));
        body.Children.Add(Ui.Card(Ui.Col(10, Ui.Label(Loc.T("usage.recent")),
            new ScrollViewer { Content = _recent, MaxHeight = 520, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 12, 0) })));

        _range.SelectionChanged += (_, _) => Load();
        Loaded += (_, _) => Load();
    }

    static Grid Legend(string title, params (string n, string b)[] items)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(Ui.Label(title));
        var leg = Ui.Row(12);
        foreach (var (n, b) in items) leg.Children.Add(Ui.Row(5, new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, Fill = Ui.B(b), VerticalAlignment = VerticalAlignment.Center }, Ui.Muted(n, 11)));
        Grid.SetColumn(leg, 1);
        g.Children.Add(leg);
        return g;
    }

    (DateTime from, DateTime to, int bucketMin, string fmt) Range()
    {
        var to = DateTime.Now.AddMinutes(1);
        return Ui.ComboValue(_range) switch
        {
            "1h" => (to.AddHours(-1), to, 2, "HH:mm"),
            "24h" => (to.AddHours(-24), to, 60, "HH:mm"),
            "30d" => (to.Date.AddDays(-29), to, 1440, "dd MMM"),
            "90d" => (to.Date.AddDays(-89), to, 1440 * 3, "dd MMM"),
            "365d" => (to.Date.AddDays(-364), to, 1440 * 7, "dd MMM yy"),
            _ => (to.Date.AddDays(-6), to, 360, "ddd HH:mm"),
        };
    }

    void Load()
    {
        var (from, to, bucket, fmt) = Range();
        try
        {
            var series = UsageDb.Series(from, to, bucket, _userId);
            var labels = series.Select(b => b.Start.ToString(fmt)).ToArray();
            _tokens.Format = Fmt.Num;
            _tokens.SetData(labels, series.Select(b => (double)b.PromptTokens).ToArray(), series.Select(b => (double)b.CompletionTokens).ToArray());
            _requests.SetData(labels, series.Select(b => (double)(b.Requests - b.Errors)).ToArray(), series.Select(b => (double)b.Errors).ToArray());

            long req = series.Sum(b => b.Requests), err = series.Sum(b => b.Errors), pt = series.Sum(b => b.PromptTokens), ct = series.Sum(b => b.CompletionTokens);
            double avg = req == 0 ? 0 : series.Sum(b => b.AvgMs * b.Requests) / req;
            _tReq(Fmt.Num(req), Loc.F("usage.perDay", Fmt.Num(req / Math.Max(1, (to - from).TotalDays))));
            _tTok(Fmt.Num(pt + ct), Loc.F("usage.split", Fmt.Num(pt), Fmt.Num(ct)));
            _tLat(Fmt.Ms(avg), Loc.T("usage.avgPerRequest"));
            _tErr(Fmt.Num(err), req == 0 ? "—" : (100.0 * err / req).ToString("0.0") + "%");

            var models = UsageDb.ByModel(from, to, _userId);
            _byModel.SetData(models.Select(m => (m.Key.Length == 0 ? Loc.T("usage.noModel") : m.Key, (double)m.Tokens)), Fmt.Num(pt + ct));

            var summaries = UsageDb.Summaries(from, to);
            if (_user == null)
            {
                _tUsers(summaries.Count.ToString(), Loc.F("usage.ofUsers", UsersStore.All.Count));
                _bySecond.SetData(summaries.Select(s => (s.UserName, (double)(s.PromptTokens + s.CompletionTokens))), summaries.Count.ToString());
                RenderTable(summaries);
            }
            else
            {
                _tUsers(Fmt.Ago(_user.LastUsedAt), _user.LastIp ?? "");
                var eps = UsageDb.ByEndpoint(from, to, _userId);
                _bySecond.SetData(eps.Select(e => (e.Key, (double)e.Requests)), Fmt.Num(req), Fmt.Num);
            }
            RenderRecent(UsageDb.Recent(from, to, _userId, 60));
        }
        catch (Exception ex) { Notifier.Show(Loc.T("usage.loadFailed"), ex.Message, ToastKind.Error); }
    }

    static Grid TableRow(bool header, params (string text, double star)[] cells)
    {
        var g = new Grid { ColumnSpacing = 10, Padding = new Thickness(6, 6, 6, 6) };
        for (int i = 0; i < cells.Length; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(cells[i].star, GridUnitType.Star) });
            var t = header ? Ui.Label(cells[i].text) : Ui.Text(cells[i].text, 13, "AppText", i == 0, false);
            Grid.SetColumn(t, i);
            g.Children.Add(t);
        }
        return g;
    }

    void RenderTable(List<UserSummary> rows)
    {
        _table.Children.Clear();
        if (rows.Count == 0) { _table.Children.Add(Ui.Muted(Loc.T("common.noData"))); return; }
        _table.Children.Add(TableRow(true, (Loc.T("users.name"), 2), (Loc.T("dash.requests"), 1), (Loc.T("usage.prompt"), 1), (Loc.T("usage.completion"), 1), (Loc.T("dash.errors"), 1), (Loc.T("usage.latency"), 1), (Loc.T("users.lastUsed"), 1.4)));
        foreach (var s in rows)
        {
            var r = TableRow(false, (s.UserName, 2), (Fmt.Num(s.Requests), 1), (Fmt.Num(s.PromptTokens), 1), (Fmt.Num(s.CompletionTokens), 1), (Fmt.Num(s.Errors), 1), (Fmt.Ms(s.AvgMs), 1), (Fmt.Ago(s.Last), 1.4));
            var btn = new Button { Content = r, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Background = null, BorderThickness = new Thickness(0), Padding = new Thickness(0) };
            var id = s.UserId;
            btn.Click += (_, _) => { if (UsersStore.Get(id) != null) App.Current.MainWindowRef?.Show(new UsagePage(id)); };
            _table.Children.Add(btn);
        }
    }

    void RenderRecent(List<UsageRecord> rows)
    {
        _recent.Children.Clear();
        if (rows.Count == 0) { _recent.Children.Add(Ui.Muted(Loc.T("common.noData"))); return; }
        _recent.Children.Add(TableRow(true, (Loc.T("usage.time"), 1.3), (Loc.T("users.name"), 1.2), (Loc.T("usage.model"), 1.3), (Loc.T("usage.endpoint"), 1.6), ("HTTP", 0.6), (Loc.T("dash.tokens"), 0.9), (Loc.T("usage.duration"), 0.9)));
        foreach (var r in rows)
        {
            var row = TableRow(false, (r.Time.ToString("g"), 1.3), (r.UserName, 1.2), (r.Model, 1.3), (r.Endpoint, 1.6), (r.Status.ToString(), 0.6), (Fmt.Num(r.PromptTokens + r.CompletionTokens), 0.9), (Fmt.Ms(r.DurationMs), 0.9));
            if (r.Status >= 400) { row.Background = Ui.B("AppDangerSoft"); ToolTipService.SetToolTip(row, r.Error ?? ""); }
            _recent.Children.Add(row);
        }
    }

    async Task ExportAsync(string kind)
    {
        var (from, to, _, _) = Range();
        var name = $"monah-usage-{(_user?.Name ?? "all")}-{DateTime.Now:yyyyMMdd}";
        var path = await Ui.SaveFileAsync(name, kind.ToUpperInvariant(), "." + kind);
        if (path == null) return;
        try
        {
            await File.WriteAllTextAsync(path, kind == "csv" ? UsageDb.ExportCsv(from, to, _userId) : UsageDb.ExportJson(from, to, _userId));
            Notifier.Show(Loc.T("usage.exported"), path, ToastKind.Success);
        }
        catch (Exception ex) { Notifier.Show(Loc.T("usage.exportFailed"), ex.Message, ToastKind.Error); }
    }
}
