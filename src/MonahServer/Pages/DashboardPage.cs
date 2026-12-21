using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MonahServer.Controls;
using MonahServer.Core;
using MonahServer.Gateway;
using MonahServer.Services;

namespace MonahServer.Pages;

/// <summary>Live overview. Every widget is built once and updated in place each second.</summary>
public sealed class DashboardPage : UserControl
{
    readonly App _app = App.Current;
    readonly TextBlock _heroState = Ui.Big("", 24);
    readonly TextBlock _heroSub = Ui.Muted("", 13);
    readonly StackPanel _heroButtons = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    readonly AdaptiveGrid _heroFacts = new() { MinItemWidth = 120, MaxColumns = 4, ColumnSpacing = 10, RowSpacing = 10, FillRows = false };
    readonly Dictionary<string, TextBlock> _facts = new();
    readonly TextBlock _publicTest = Ui.Muted("", 12);
    readonly Action<string, string> _sReq, _sTok, _sActive, _sUsers, _sModels;
    readonly RingGauge _gCpu = new(), _gRam = new();
    readonly List<(RingGauge util, RingGauge mem)> _gpuGauges = new();
    readonly AdaptiveGrid _gauges = new() { MinItemWidth = 130, MaxColumns = 8, ColumnSpacing = 12, RowSpacing = 12, FillRows = false };
    readonly LineChart _cpuChart = new() { FixedMax = 100, Height = ChartH, Format = v => Fmt.Inv0(v) + "%" };
    readonly LineChart _gpuChart = new() { FixedMax = 100, Height = ChartH, Format = v => Fmt.Inv0(v) + "%" };
    readonly LineChart _vramChart = new() { FixedMax = 100, Height = ChartH, Format = v => Fmt.Inv0(v) + "%" };
    readonly LineChart _netChart = new() { Height = ChartH, MinMax = 1024, Format = v => Fmt.Rate(v) };
    readonly LineChart _trafficChart = new() { Height = ChartH, MinMax = 2, Format = v => Fmt.Num(v) };
    readonly LineChart _tokChart = new() { Height = ChartH, MinMax = 10, Format = v => Fmt.Num(v) + " tok/s" };
    readonly StackPanel _gpuDetails = new() { Spacing = 14 };
    readonly StackPanel _models = new() { Spacing = 10 };
    readonly StackPanel _recent = new() { Spacing = 6 };
    readonly StackPanel _disks = new() { Spacing = 10 };
    readonly List<GatewayEvent> _events = new();
    readonly Dictionary<int, (TextBlock head, TextBlock line, Meter vram, Meter util)> _gpuRows = new();
    int _gpuCount = -1;
    static double ChartH => Math.Clamp(ConfigStore.Current.Appearance.ChartHeight, 80, 400);

    /// <summary>Dashboard sections the user can hide in Settings → Personalization.</summary>
    public static readonly string[] SectionIds = { "hero", "endpoints", "stats", "gauges", "charts", "details" };
    static bool Shown(string id) => !ConfigStore.Current.Appearance.DashboardHidden.Contains(id);
    string _modelSig = "";

    public DashboardPage()
    {
        var (root, body, actions) = Ui.Page(Loc.T("nav.dashboard"), Loc.T("dash.subtitle"));
        actions.Children.Add(Ui.Btn(Loc.T("dash.openChat"), "", () => App.Current.MainWindowRef?.Navigate("playground")));
        actions.Children.Add(Ui.Btn(Loc.T("nav.logs"), "", () => App.Current.MainWindowRef?.Navigate("logs")));
        Content = root;

        // hero + endpoints
        var top = Ui.Cards(340, 3);
        top.FillRows = true; // the endpoints card widens when the status card takes a full row
        foreach (var (id, key) in new[] { ("model", "dash.factModel"), ("ctx", "dash.factContext"), ("gpu", "dash.factVram"), ("gateway", "dash.factGateway") })
        {
            var v = Ui.Text("—", 15, "AppText", true, wrap: false);
            _facts[id] = v;
            _heroFacts.Children.Add(new Border
            {
                Background = Ui.B("AppSurface"), Opacity = 0.92, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8, 12, 8),
                Child = Ui.Col(2, Ui.Muted(Loc.T(key), 11), v),
            });
        }
        var heroInner = Ui.Col(10, Ui.Label(Loc.T("dash.server")), _heroState, _heroSub, _heroButtons, _heroFacts);
        var hero = Ui.Card(heroInner, 18, "AppHeroGradientSoft");
        AdaptiveGrid.SetSpan(hero, 2);
        if (Shown("hero")) top.Children.Add(hero);
        if (Shown("endpoints")) top.Children.Add(EndpointCard());
        if (top.Children.Count > 0) body.Children.Add(top);

        // stat tiles
        var stats = Ui.Cards(170, 5, 12);
        Border c;
        (c, _sReq) = Ui.Stat(Loc.T("dash.requests"), ""); stats.Children.Add(c);
        (c, _sTok) = Ui.Stat(Loc.T("dash.tokensPerSec"), "", "AppAccent2"); stats.Children.Add(c);
        (c, _sActive) = Ui.Stat(Loc.T("dash.active"), "", "AppSuccess"); stats.Children.Add(c);
        (c, _sModels) = Ui.Stat(Loc.T("dash.loadedModels"), "", "AppWarning"); stats.Children.Add(c);
        (c, _sUsers) = Ui.Stat(Loc.T("nav.users"), "", "AppInfo"); stats.Children.Add(c);
        if (Shown("stats")) body.Children.Add(stats);

        // gauges
        _gauges.Children.Add(Gauge(_gCpu));
        _gauges.Children.Add(Gauge(_gRam));
        if (Shown("gauges")) body.Children.Add(Ui.Card(Ui.Col(12, Ui.Label(Loc.T("dash.liveHardware")), _gauges), 16));

        // charts
        var charts = Ui.Cards(340, 3, 14);
        _cpuChart.AddSeries("CPU", "Chart1"); _cpuChart.AddSeries("RAM", "Chart2");
        _netChart.AddSeries(Loc.T("dash.download"), "Chart3"); _netChart.AddSeries(Loc.T("dash.upload"), "Chart4");
        _trafficChart.AddSeries(Loc.T("dash.requests"), "Chart1"); _trafficChart.AddSeries(Loc.T("dash.errors"), "Chart5");
        _tokChart.AddSeries(Loc.T("dash.tokens"), "Chart2");
        charts.Children.Add(ChartCard(Loc.T("dash.cpuRam"), _cpuChart, ("CPU", "Chart1"), ("RAM", "Chart2")));
        charts.Children.Add(ChartCard(Loc.T("dash.gpuUtil"), _gpuChart));
        charts.Children.Add(ChartCard(Loc.T("dash.vram"), _vramChart));
        charts.Children.Add(ChartCard(Loc.T("dash.tokThroughput"), _tokChart, (Loc.T("dash.tokens"), "Chart2")));
        charts.Children.Add(ChartCard(Loc.T("dash.traffic"), _trafficChart, (Loc.T("dash.requests"), "Chart1"), (Loc.T("dash.errors"), "Chart5")));
        charts.Children.Add(ChartCard(Loc.T("dash.network"), _netChart, (Loc.T("dash.download"), "Chart3"), (Loc.T("dash.upload"), "Chart4")));
        if (Shown("charts")) body.Children.Add(charts);

        // details
        var details = Ui.Cards(340, 4, 14);
        details.Children.Add(Ui.Card(Ui.Col(12, Ui.Label(Loc.T("dash.gpus")), _gpuDetails)));
        details.Children.Add(Ui.Card(Ui.Col(12, Ui.Label(Loc.T("nav.models")), _models)));
        details.Children.Add(Ui.Card(Ui.Col(12, Ui.Label(Loc.T("dash.recent")), _recent)));
        var disksCard = Ui.Card(Ui.Col(12, Ui.Label(Loc.T("dash.disks")), _disks));
        details.Children.Add(disksCard);
        if (Shown("details")) body.Children.Add(details);

        foreach (var ch in new[] { _cpuChart, _gpuChart, _vramChart, _netChart, _trafficChart, _tokChart }) ch.Capacity = _app.Monitor.HistoryLength;

        Loaded += (_, _) =>
        {
            _app.Monitor.Sampled += OnSample;
            _app.Server.StateChanged += OnState;
            _app.ModelsChanged += RenderModels;
            GatewayHost.Request += OnRequest;
            OnState();
            RenderModels();
            Tick();
        };
        Unloaded += (_, _) =>
        {
            _app.Monitor.Sampled -= OnSample;
            _app.Server.StateChanged -= OnState;
            _app.ModelsChanged -= RenderModels;
            GatewayHost.Request -= OnRequest;
        };
    }

    static Grid Gauge(RingGauge g)
    {
        var holder = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        g.HorizontalAlignment = HorizontalAlignment.Center;
        holder.Children.Add(g);
        return holder;
    }

    Border ChartCard(string title, LineChart chart, params (string name, string brush)[] legend)
    {
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Ui.Label(title));
        var leg = Ui.Row(12);
        foreach (var (n, b) in legend) leg.Children.Add(Ui.Row(5, new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, Fill = Ui.B(b), VerticalAlignment = VerticalAlignment.Center }, Ui.Muted(n, 11)));
        Grid.SetColumn(leg, 1);
        head.Children.Add(leg);
        if (chart == _gpuChart || chart == _vramChart) chart.Tag = leg;
        return Ui.Card(Ui.Col(10, head, chart), 16);
    }

    Border EndpointCard()
    {
        var cfg = ConfigStore.Current.Network;
        var local = $"http://127.0.0.1:{cfg.Port}/v1";
        Grid Line(string label, string url)
        {
            var g = new Grid { ColumnSpacing = 6 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(Ui.Col(2, Ui.Muted(label, 12), Ui.Text(url, 13, "AppText", true, wrap: false)));
            var copy = Ui.IconBtn("", Loc.T("common.copy"), () => { App.CopyText(url); Notifier.Show(Loc.T("common.copied"), url, ToastKind.Success); });
            Grid.SetColumn(copy, 1);
            g.Children.Add(copy);
            return g;
        }
        var test = Ui.Btn(Loc.T("dash.testPublic"), "", async () =>
        {
            _publicTest.Text = Loc.T("dash.testing");
            var key = UsersStore.All.FirstOrDefault(u => u.Enabled && u.IsAdmin) == null ? null : (string?)null;
            _publicTest.Text = await RouterClient.TestPublicAsync(ConfigStore.Current.Network.PublicUrl, key);
        });
        return Ui.Card(Ui.Col(12, Ui.Label(Loc.T("dash.endpoints")), Line(Loc.T("dash.public"), cfg.PublicUrl), Line(Loc.T("dash.local"), local),
            Line(Loc.T("dash.lan"), $"http://{LanIp()}:{cfg.Port}/v1"), test, _publicTest), 18);
    }

    static string LanIp()
    {
        try
        {
            return System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address)
                .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && a.ToString().StartsWith("192.168."))?.ToString() ?? "localhost";
        }
        catch { return "localhost"; }
    }

    void OnState() => DispatcherQueue.TryEnqueue(() =>
    {
        var s = _app.Server.State;
        _heroState.Text = _app.StatusText;
        _heroState.Foreground = Ui.B(s switch { ServerState.Running => "AppSuccess", ServerState.Crashed => "AppDanger", ServerState.Stopped => "AppTextMuted", _ => "AppWarning" });
        _heroButtons.Children.Clear();
        bool running = s is ServerState.Running or ServerState.Starting;
        if (!running) _heroButtons.Children.Add(Ui.Btn(Loc.T("server.start"), "", () => _ = _app.Server.StartAsync(), true));
        else
        {
            _heroButtons.Children.Add(Ui.Btn(Loc.T("server.restart"), "", () => _ = _app.Server.RestartAsync()));
            _heroButtons.Children.Add(Ui.Btn(Loc.T("server.stop"), "", () => _ = _app.Server.StopAsync()));
        }
    });

    void OnRequest(GatewayEvent e) => DispatcherQueue.TryEnqueue(() =>
    {
        _events.Insert(0, e);
        if (_events.Count > 8) _events.RemoveAt(8);
        RenderRecent();
    });

    void RenderRecent()
    {
        _recent.Children.Clear();
        if (_events.Count == 0) { _recent.Children.Add(Ui.Muted(Loc.T("dash.noRecent"))); return; }
        foreach (var e in _events)
        {
            var g = new Grid { ColumnSpacing = 10 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(e.Status < 400 ? Ui.Chip(e.Status.ToString(), "AppSuccess", "AppSuccessSoft") : Ui.Chip(e.Status.ToString(), "AppDanger", "AppDangerSoft"));
            var mid = Ui.Col(0, Ui.Text($"{e.User} · {e.Model}", 13, "AppText", false, false), Ui.Muted($"{e.Endpoint} · {Fmt.Num(e.Tokens)} tok", 11));
            Grid.SetColumn(mid, 1);
            g.Children.Add(mid);
            var right = Ui.Col(0, Ui.Muted(Fmt.Ms(e.DurationMs), 12), Ui.Muted(e.Time.ToString("HH:mm:ss"), 11));
            Grid.SetColumn(right, 2);
            g.Children.Add(right);
            _recent.Children.Add(g);
        }
    }

    void RenderModels()
    {
        var presets = _app.Presets.Models.Select(p => p.Name).ToList();
        var sig = string.Join("|", presets.Select(n => n + ":" + (_app.LastModels.FirstOrDefault(m => m.Id == n)?.Status ?? "")));
        if (sig == _modelSig && _models.Children.Count > 0) return;
        _modelSig = sig;
        _models.Children.Clear();
        if (presets.Count == 0) { _models.Children.Add(Ui.Muted(Loc.T("models.none"))); return; }
        foreach (var p in _app.Presets.Models)
        {
            var st = _app.LastModels.FirstOrDefault(m => m.Id == p.Name)?.Status ?? (_app.Server.State == ServerState.Running ? "unloaded" : "stopped");
            var g = new Grid { ColumnSpacing = 10 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(Ui.Col(2, Ui.Text(p.Name, 14, "AppText", true, false), Ui.Muted($"{Fmt.Ctx(p.ContextTokens)} ctx · {p.KvType} · {Loc.F("models.slotsN", p.Parallel)}", 12)));
            var chip = Ui.StatusChip(st);
            Grid.SetColumn(chip, 1);
            g.Children.Add(chip);
            var name = p.Name;
            var btn = st is "loaded" or "loading"
                ? Ui.IconBtn("", Loc.T("models.unload"), () => _ = _app.UnloadModelAsync(name))
                : Ui.IconBtn("", Loc.T("models.load"), () => _ = _app.LoadModelAsync(name));
            btn.IsEnabled = _app.Server.State == ServerState.Running;
            Grid.SetColumn(btn, 2);
            g.Children.Add(btn);
            _models.Children.Add(g);
        }
    }

    void OnSample() => DispatcherQueue.TryEnqueue(Tick);

    void Tick()
    {
        var m = _app.Monitor;
        var cfg = ConfigStore.Current;

        // hero subtitle
        var loaded = _app.LastModels.Where(x => x.Status == "loaded").ToList();
        var up = _app.Server.StartedAt is DateTime t ? Fmt.Duration(DateTime.Now - t) : "—";
        _heroSub.Text = Loc.F("dash.heroSub", up, cfg.Network.Port, loaded.Count == 0 ? Loc.T("tray.noModel") : string.Join(", ", loaded.Select(x => $"{x.Id} ({Fmt.Ctx(x.Context ?? 0)})")))
            + (GatewayHost.Running ? "" : " · " + Loc.T("gateway.down") + (GatewayHost.LastError is { } ge ? ": " + ge : ""))
            + (_app.Server.State == ServerState.Crashed && _app.Server.LastError is { } se ? " · " + se : "");   // why it stopped

        var first = loaded.FirstOrDefault();
        _facts["model"].Text = first == null ? Loc.T("tray.noModel") : loaded.Count > 1 ? $"{first.Id} +{loaded.Count - 1}" : first.Id;
        _facts["ctx"].Text = first?.Context is long c ? Fmt.Ctx(c) : "—";
        var gl = m.Gpus;
        _facts["gpu"].Text = gl.Count == 0 ? "—" : $"{gl.Sum(x => x.MemUsedMiB) / 1024:0.0} / {gl.Sum(x => x.MemTotalMiB) / 1024:0} GB";
        _facts["gateway"].Text = GatewayHost.Running ? $":{cfg.Network.Port} · {GatewayHost.InFlight} {Loc.T("dash.factActive")}" : Loc.T("gateway.down");

        // tiles
        var req = m.Requests.ToArray();
        var tok = m.Tokens.ToArray();
        _sReq(Fmt.Num(req.Sum()), Loc.F("dash.sinceWindow", cfg.Monitoring.HistoryMinutes));
        var last10 = tok.Skip(Math.Max(0, tok.Length - 10)).ToArray();
        _sTok(Fmt.Num(last10.Length == 0 ? 0 : last10.Average()), Loc.F("dash.tokTotal", Fmt.Num(tok.Sum())));
        _sActive(GatewayHost.InFlight.ToString(), Loc.T("dash.inFlight"));
        _sModels($"{loaded.Count}/{_app.Presets.Models.Count}", loaded.Count > 0 ? string.Join(", ", loaded.Select(x => x.Id)) : Loc.T("tray.noModel"));
        _sUsers(UsersStore.All.Count(u => u.Enabled).ToString(), Loc.F("dash.usersTotal", UsersStore.All.Count));

        // gauges
        _gCpu.Set(m.CpuNow / 100, Fmt.Inv0(m.CpuNow) + "%", "CPU");
        _gRam.Set(m.RamTotalGB > 0 ? m.RamUsedGB / m.RamTotalGB : 0, $"{m.RamUsedGB:0.0}", Loc.F("dash.ramOf", $"{m.RamTotalGB:0}"));
        var gpus = m.Gpus;
        if (gpus.Count != _gpuCount) RebuildGpu(gpus);
        for (int i = 0; i < gpus.Count && i < _gpuGauges.Count; i++)
        {
            var g = gpus[i];
            _gpuGauges[i].util.Set(g.Util / 100, Fmt.Inv0(g.Util) + "%", $"GPU{g.Index} · {Fmt.Inv0(g.TempC)}°C");
            _gpuGauges[i].mem.Set(g.MemFrac, $"{g.MemUsedMiB / 1024:0.0}", Loc.F("dash.vramOf", g.Index, $"{g.MemTotalMiB / 1024:0}"));
            if (_gpuRows.TryGetValue(g.Index, out var row))
            {
                row.head.Text = $"GPU{g.Index} · {g.Name}";
                row.line.Text = Loc.F("dash.gpuLine", Fmt.Inv0(g.TempC), Fmt.Inv0(g.PowerW), Fmt.Inv0(g.PowerLimitW), Fmt.Inv0(g.FanPct), Fmt.Inv0(g.ClockMHz), $"{g.MemUsedMiB / 1024:0.0}", $"{g.MemTotalMiB / 1024:0.0}");
                row.vram.Set(g.MemFrac);
                row.util.Set(g.Util / 100);
            }
        }

        // charts
        _cpuChart.SetData(m.Cpu.ToArray(), m.Ram.ToArray());
        _gpuChart.SetData(gpus.Select(g => m.GpuUtil.TryGetValue(g.Index, out var s) ? s.ToArray() : Array.Empty<double>()).ToArray());
        _vramChart.SetData(gpus.Select(g => m.GpuMem.TryGetValue(g.Index, out var s) ? s.ToArray() : Array.Empty<double>()).ToArray());
        _netChart.SetData(m.NetRx.ToArray(), m.NetTx.ToArray());
        _trafficChart.SetData(req, m.Errors.ToArray());
        _tokChart.SetData(tok);

        // disks (every 5 s is enough)
        if (DateTime.Now.Second % 5 == 0 || _disks.Children.Count == 0) RenderDisks();
        if (_events.Count == 0 && _recent.Children.Count == 0) RenderRecent();
    }

    void RebuildGpu(IReadOnlyList<GpuInfo> gpus)
    {
        _gpuCount = gpus.Count;
        while (_gauges.Children.Count > 2) _gauges.Children.RemoveAt(2);
        _gpuGauges.Clear();
        _gpuDetails.Children.Clear();
        _gpuRows.Clear();
        string[] keys = { "Chart1", "Chart2", "Chart3", "Chart4" };
        foreach (var chart in new[] { _gpuChart, _vramChart })
        {
            if (chart.Tag is StackPanel leg) leg.Children.Clear();
        }
        int k = 0;
        foreach (var g in gpus)
        {
            var u = new RingGauge { BrushKey = "AppAccent2" };
            var mem = new RingGauge { BrushKey = "AppAccent" };
            _gauges.Children.Add(Gauge(u));
            _gauges.Children.Add(Gauge(mem));
            _gauges.MaxColumns = _gauges.Children.Count;
            _gpuGauges.Add((u, mem));
            var key = keys[k++ % keys.Length];
            _gpuChart.AddSeries($"GPU{g.Index}", key);
            _vramChart.AddSeries($"GPU{g.Index}", key);
            foreach (var chart in new[] { _gpuChart, _vramChart })
                if (chart.Tag is StackPanel leg)
                    leg.Children.Add(Ui.Row(5, new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, Fill = Ui.B(key), VerticalAlignment = VerticalAlignment.Center }, Ui.Muted($"GPU{g.Index}", 11)));
            var head = Ui.Text("", 14, "AppText", true, false);
            var line = Ui.Muted("", 12);
            var vram = new Meter { BrushKey = "AppAccent" };
            var util = new Meter { BrushKey = "AppAccent2" };
            _gpuDetails.Children.Add(Ui.Col(6, head, line, Ui.Muted(Loc.T("dash.vram"), 11), vram, Ui.Muted(Loc.T("dash.gpuUtil"), 11), util));
            _gpuRows[g.Index] = (head, line, vram, util);
        }
        if (gpus.Count == 0) _gpuDetails.Children.Add(Ui.Muted(Loc.T("dash.noGpu")));
    }

    void RenderDisks()
    {
        _disks.Children.Clear();
        foreach (var (name, free, total) in _app.Monitor.Disks)
        {
            var meter = new Meter { BrushKey = "AppAccent" };
            meter.Set(total > 0 ? 1 - free / total : 0);
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(Ui.Text(name, 13, "AppText", true));
            var r = Ui.Muted(Loc.F("dash.diskFree", $"{free:0}", $"{total:0}"), 12);
            Grid.SetColumn(r, 1);
            g.Children.Add(r);
            _disks.Children.Add(Ui.Col(6, g, meter));
        }
    }
}
