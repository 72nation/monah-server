using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MonahServer.Controls;
using MonahServer.Core;
using MonahServer.Gateway;
using MonahServer.Services;

namespace MonahServer.Pages;

/// <summary>
/// Every option in config\monah.json, grouped in sections. Changes are saved immediately;
/// options that need a restart raise a banner with an "Apply and restart" button.
/// </summary>
public sealed class SettingsPage : UserControl
{
    readonly AppConfig _c = ConfigStore.Current;
    readonly StackPanel _section = new() { Spacing = 16 };
    readonly InfoBar _restart = new() { Severity = InfoBarSeverity.Warning, IsClosable = true };
    readonly SelectorBar _bar = new();
    static string _last = "general";

    static readonly (string id, string glyph)[] Sections =
    {
        ("general", ""), ("appearance", ""), ("personalization", ""), ("network", ""), ("server", ""), ("hardware", ""),
        ("defaults", ""), ("notifications", ""), ("huggingface", ""), ("data", ""), ("about", ""),
    };

    /// <summary>Colour of each section's tab and group titles (Ico* brushes).</summary>
    static readonly Dictionary<string, string> SectionColors = new()
    {
        ["general"] = "IcoBlue", ["appearance"] = "IcoPink", ["personalization"] = "IcoViolet", ["network"] = "IcoCyan",
        ["server"] = "IcoGreen", ["hardware"] = "IcoLime", ["defaults"] = "IcoIndigo", ["notifications"] = "IcoAmber",
        ["huggingface"] = "IcoOrange", ["data"] = "IcoTeal", ["about"] = "IcoSlate",
    };

    public SettingsPage()
    {
        var (root, body, actions) = Ui.Page(Loc.T("nav.settings"), Loc.T("settings.subtitle"));
        actions.Children.Add(Ui.Btn(Loc.T("settings.openConfig"), "", () => App.OpenUrl(Paths.ConfigFile)));
        actions.Children.Add(Ui.Btn(Loc.T("settings.dataFolder"), "", () => App.OpenUrl(Paths.DataDir)));
        Content = root;
        _restart.Title = Loc.T("settings.restartTitle");
        _restart.Message = Loc.T("settings.restartBody");
        _restart.ActionButton = Ui.Btn(Loc.T("settings.applyRestart"), "", async () => { _restart.IsOpen = false; await App.Current.RestartAllAsync(); Notifier.Show(Loc.T("settings.restarted"), "", ToastKind.Success); }, true);
        foreach (var (id, glyph) in Sections)
        {
            var color = SectionColors.GetValueOrDefault(id, "AppAccent");
            _bar.Items.Add(new SelectorBarItem { Text = Loc.T("settings.s." + id), Tag = id, Foreground = Ui.B(color), Icon = new FontIcon { Glyph = glyph, Foreground = Ui.B(color) } });
        }
        _bar.SelectionChanged += (_, _) => { if (_bar.SelectedItem?.Tag is string id) { _last = id; Show(id); } };
        var barScroll = new ScrollViewer { Content = _bar, HorizontalScrollMode = ScrollMode.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollMode = ScrollMode.Disabled };
        body.Children.Add(barScroll);
        body.Children.Add(_restart);
        body.Children.Add(_section);
        _bar.SelectedItem = _bar.Items.FirstOrDefault(i => (string)i.Tag == _last) ?? _bar.Items[0];
    }

    void Save(bool restart = false)
    {
        ConfigStore.Save();
        if (restart) _restart.IsOpen = true;
    }

    // ---------------- small builders bound to config values

    FrameworkElement Bool(bool v, Action<bool> set, bool restart = false) => Ui.Toggle(v, x => { set(x); Save(restart); });

    FrameworkElement Int(int v, double min, double max, Action<int> set, bool restart = false, double step = 1)
    {
        var n = Ui.Number(v, min, max, step);
        n.MinWidth = 160;
        n.ValueChanged += (_, e) => { if (!double.IsNaN(e.NewValue)) { set((int)e.NewValue); Save(restart); } };
        return n;
    }

    FrameworkElement Dbl(double v, double min, double max, double step, Action<double> set)
    {
        var n = Ui.Number(v, min, max, step);
        n.MinWidth = 160;
        n.ValueChanged += (_, e) => { if (!double.IsNaN(e.NewValue)) { set(e.NewValue); Save(); } };
        return n;
    }

    FrameworkElement Str(string v, Action<string> set, bool restart = false, string? placeholder = null, double minWidth = 260)
    {
        var t = new TextBox { Text = v, MinWidth = minWidth, PlaceholderText = placeholder ?? "" };
        t.LostFocus += (_, _) => { if (t.Text != v) { v = t.Text; set(t.Text.Trim()); Save(restart); } };
        return t;
    }

    FrameworkElement Path(string v, bool folder, Action<string> set, bool restart = false, params string[] exts)
    {
        var (row, box) = Ui.PathBox(v, folder, exts);
        row.MinWidth = 320;
        box.TextChanged += (_, _) => { set(box.Text.Trim()); Save(restart); };
        return row;
    }

    FrameworkElement Choice(IEnumerable<(string, string)> items, string v, Action<string> set, bool restart = false)
    {
        var c = Ui.Combo(items, v);
        c.MinWidth = 200;
        c.SelectionChanged += (_, _) => { set(Ui.ComboValue(c)); Save(restart); };
        return c;
    }

    Border Group(string title, params UIElement[] rows)
    {
        var label = Ui.Label(title);
        label.Foreground = Ui.B(SectionColors.GetValueOrDefault(_last, "AppAccent"));
        var col = Ui.Col(2, label);
        for (int i = 0; i < rows.Length; i++)
        {
            if (i > 0) col.Children.Add(Ui.Divider());
            col.Children.Add(rows[i]);
        }
        return Ui.Card(col);
    }

    Grid R(string key, FrameworkElement control, string? glyph = null) => Ui.SettingRow(Loc.T("set." + key), Loc.T("set." + key + ".desc", ""), control, glyph);

    void Show(string id)
    {
        _section.Children.Clear();
        var grid = Ui.Cards(520, 2);
        grid.EqualRowHeights = true;    // cards side by side get the same height
        switch (id)
        {
            case "general": General(grid); break;
            case "appearance": Appearance(grid); break;
            case "personalization": Personalization(grid); break;
            case "network": Network(grid); break;
            case "server": Server(grid); break;
            case "hardware": Hardware(grid); break;
            case "defaults": Defaults(grid); break;
            case "notifications": Notifications(grid); break;
            case "huggingface": Hub(grid); break;
            case "data": Data(grid); break;
            default: About(grid); break;
        }
        _section.Children.Add(grid);
    }

    void General(AdaptiveGrid g)
    {
        var g0 = _c.General;
        g.Children.Add(Group(Loc.T("settings.s.general"),
            R("autostart", Bool(Autostart.IsEnabled, v => { Autostart.Set(v); g0.StartWithWindows = v; }), ""),
            R("startMin", Bool(g0.StartMinimizedToTray, v => g0.StartMinimizedToTray = v), ""),
            R("startServer", Bool(g0.StartServerOnLaunch, v => g0.StartServerOnLaunch = v), ""),
            R("autoRestart", Bool(g0.AutoRestartServer, v => g0.AutoRestartServer = v), "")));
        g.Children.Add(Group(Loc.T("settings.window"),
            R("closeToTray", Bool(g0.CloseToTray, v => g0.CloseToTray = v), ""),
            R("confirmExit", Bool(g0.ConfirmExit, v => g0.ConfirmExit = v), ""),
            R("adminName", Str(g0.AdminName, v => g0.AdminName = v), "")));
    }

    void Appearance(AdaptiveGrid g)
    {
        var a = _c.Appearance;
        var themes = Ui.Cards(170, 8, 10);
        foreach (var t in ThemeService.Themes)
        {
            var bg = t.Id is "system" or "dark" ? Fmt.Hex("#1F2230") : t.Id == "light" ? Fmt.Hex("#F3F4F6") : Fmt.Hex(t.Background);
            var swatches = Ui.Row(4);
            foreach (var col in new[] { t.Accent, t.Accent2, t.Success, t.Warning, t.Danger })
                swatches.Children.Add(new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Fmt.Hex(col)) });
            var fg = t.Dark || t.Id == "system" ? Microsoft.UI.Colors.White : Fmt.Hex("#111827");
            var inner = Ui.Col(8, new TextBlock { Text = Loc.T("theme." + t.Id, t.Name), Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(fg), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }, swatches);
            var selected = a.Theme == t.Id;
            var card = new Border
            {
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(bg), CornerRadius = new CornerRadius(12), Padding = new Thickness(12),
                BorderThickness = new Thickness(selected ? 2 : 1), BorderBrush = selected ? Ui.B("AppAccent") : Ui.B("AppBorder"), Child = inner,
            };
            var b = new Button { Content = card, Padding = new Thickness(0), Background = null, BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, t.Name);
            var id = t.Id;
            b.Click += (_, _) => { a.Theme = id; Save(); App.Current.MainWindowRef?.ApplyAppearance(); Show("appearance"); };
            themes.Children.Add(b);
        }
        var themeCard = Ui.Card(Ui.Col(12, Ui.Label(Loc.T("settings.theme")), themes));
        AdaptiveGrid.SetFullRow(themeCard, true);
        g.Children.Add(themeCard);
        var accent = Ui.Combo(new[] { ("", Loc.T("settings.accentTheme")), ("#6366F1", "Indigo"), ("#3B82F6", "Blue"), ("#06B6D4", "Cyan"), ("#10B981", "Emerald"), ("#F59E0B", "Amber"), ("#EF4444", "Red"), ("#EC4899", "Pink"), ("#8B5CF6", "Violet") }, a.AccentOverride ?? "");
        accent.MinWidth = 200;
        accent.SelectionChanged += (_, _) => { var v = Ui.ComboValue(accent); a.AccentOverride = v.Length == 0 ? null : v; Save(); App.Current.MainWindowRef?.ApplyAppearance(); };
        g.Children.Add(Group(Loc.T("settings.look"),
            R("accent", accent, ""),
            R("mica", Bool(a.UseMica, v => { a.UseMica = v; App.Current.MainWindowRef?.ApplyAppearance(); }), "")));
        g.Children.Add(Group(Loc.T("settings.language"),
            R("language", Choice(Loc.Languages.Select(l => (l.Code, $"{l.NativeName} ({l.Name})")), Loc.Code, v => { a.Language = v; Loc.Load(v); }), "")));
    }

    void Personalization(AdaptiveGrid g)
    {
        var a = _c.Appearance;
        var win = App.Current.MainWindowRef;

        // Interface size: slider + presets, applied live to the whole window.
        var value = Ui.Text($"{Math.Round(a.UiScale * 100)}%", 20, "AppText", true);
        var slider = new Slider { Minimum = 60, Maximum = 150, StepFrequency = 5, TickFrequency = 10, TickPlacement = Microsoft.UI.Xaml.Controls.Primitives.TickPlacement.Outside, Value = Math.Round(a.UiScale * 100), MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Stretch };
        bool live = false;
        void SetScale(double pct)
        {
            a.UiScale = Math.Round(pct / 100.0, 2);
            value.Text = $"{Math.Round(pct)}%";
            ConfigStore.Save();
            win?.ApplyZoom();
        }
        slider.ValueChanged += (_, e) => { if (live) SetScale(e.NewValue); };
        live = true;
        var presets = new VariableWrap { Spacing = 8 };
        foreach (var (pct, key) in new[] { (80, "settings.sizeCompact"), (90, "settings.sizeDefault"), (100, "settings.sizeComfortable"), (115, "settings.sizeLarge") })
        {
            var p = pct;
            presets.Children.Add(Ui.Btn($"{Loc.T(key)} · {p}%", null, () => slider.Value = p, Math.Abs(a.UiScale * 100 - p) < 1));
        }
        var sizeCard = Ui.Card(Ui.Col(12,
            Ui.Label(Loc.T("settings.uiSize")),
            Ui.Muted(Loc.T("settings.uiSizeDesc"), 12),
            Ui.Row(14, value, Ui.Muted(Loc.T("settings.zoomKeys"), 12)),
            slider, presets));
        AdaptiveGrid.SetFullRow(sizeCard, true);
        g.Children.Add(sizeCard);

        g.Children.Add(Group(Loc.T("settings.layout"),
            R("maxWidth", Choice(new[] { ("0", Loc.T("settings.widthFull")), ("1200", "1200 px"), ("1400", "1400 px"), ("1600", "1600 px"), ("1920", "1920 px") },
                a.MaxContentWidth.ToString(), v => { a.MaxContentWidth = int.Parse(v); win?.Navigate("settings", force: true); }), ""),
            R("chartHeight", Int(a.ChartHeight, 80, 400, v => a.ChartHeight = v, false, 10), "")));

        var rows = new List<UIElement> { Ui.Muted(Loc.T("settings.dashSectionsDesc"), 12) };
        foreach (var id in DashboardPage.SectionIds)
        {
            var sid = id;
            rows.Add(Ui.SettingRow(Loc.T("settings.dash." + sid), null, Ui.Toggle(!a.DashboardHidden.Contains(sid), on =>
            {
                a.DashboardHidden.Remove(sid);
                if (!on) a.DashboardHidden.Add(sid);
                ConfigStore.Save();
            })));
        }
        g.Children.Add(Group(Loc.T("settings.dashSections"), rows.ToArray()));
    }

    void Network(AdaptiveGrid g)
    {
        var n = _c.Network;
        g.Children.Add(Group(Loc.T("settings.gateway"),
            R("host", Choice(new[] { ("0.0.0.0", Loc.T("set.hostAll")), ("127.0.0.1", Loc.T("set.hostLocal")) }, n.Host, v => n.Host = v, true), ""),
            R("port", Int(n.Port, 1, 65535, v => n.Port = v, true), ""),
            R("publicUrl", Str(n.PublicUrl, v => n.PublicUrl = v), ""),
            R("cors", Str(n.CorsOrigins, v => n.CorsOrigins = v, false, "*"), "")));
        var fwStatus = Ui.Muted(Autostart.FirewallRuleExists() ? Loc.T("set.fwOk") : Loc.T("set.fwMissing"), 12);
        g.Children.Add(Group(Loc.T("settings.security"),
            R("requireKey", Bool(n.RequireApiKey, async v =>
            {
                if (!v && !await Ui.ConfirmAsync(Loc.T("set.noKeyTitle"), Loc.T("set.noKeyBody"), Loc.T("set.noKeyYes"), true)) { Show("network"); return; }
                n.RequireApiKey = v;
                Save();
            }), ""),
            R("trustForwarded", Bool(n.TrustForwardedHeaders, v => n.TrustForwardedHeaders = v), ""),
            R("exposeWebUi", Bool(n.ExposeWebUi, v => n.ExposeWebUi = v), ""),
            R("lanOnly", Bool(n.LanOnlyFirewall, v => n.LanOnlyFirewall = v), ""),
            Ui.SettingRow(Loc.T("set.firewall"), Loc.T("set.firewall.desc"), Ui.Col(6, Ui.Btn(Loc.T("set.firewallApply"), "", () =>
            {
                var ok = Autostart.ApplyFirewallRule(n.Port, n.LanOnlyFirewall);
                fwStatus.Text = ok ? Loc.T("set.fwOk") : Loc.T("set.fwFailed");
            }), fwStatus), "")));
        g.Children.Add(Group(Loc.T("settings.limits"),
            R("maxBody", Int(n.MaxRequestBodyMB, 1, 4096, v => n.MaxRequestBodyMB = v, true), ""),
            R("timeout", Int(n.RequestTimeoutMinutes, 1, 1440, v => n.RequestTimeoutMinutes = v), "")));
        var aliases = new TextBox { Text = string.Join(Environment.NewLine, n.ReasoningEffortAliases.Select(kv => $"{kv.Key} = {kv.Value}")), AcceptsReturn = true, MinHeight = 90, MinWidth = 220, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas") };
        aliases.LostFocus += (_, _) =>
        {
            n.ReasoningEffortAliases = aliases.Text.Split('\n').Select(l => l.Split('=')).Where(p => p.Length == 2 && p[0].Trim().Length > 0).ToDictionary(p => p[0].Trim(), p => p[1].Trim());
            Save();
        };
        g.Children.Add(Group(Loc.T("settings.compat"), R("aliases", aliases, "")));
    }

    void Server(AdaptiveGrid g)
    {
        var s = _c.Server;
        g.Children.Add(Group(Loc.T("settings.s.server"),
            R("llamaPath", Path(s.LlamaServerPath, false, v => s.LlamaServerPath = v, true, ".exe"), ""),
            R("presetPath", Path(s.PresetPath, false, v => { s.PresetPath = v; App.Current.Presets.Path = v; App.Current.Presets.Load(); }, true, ".ini"), ""),
            R("internalPort", Int(s.InternalPort, 1, 65535, v => s.InternalPort = v, true), ""),
            R("extraArgs", Str(s.ExtraArgs, v => s.ExtraArgs = v, true, "--threads-http 8"), "")));
        g.Children.Add(Group(Loc.T("settings.router"),
            R("modelsMax", Int(s.ModelsMax, 1, 16, v => s.ModelsMax = v, true), ""),
            R("idle", Int(s.IdleUnloadSeconds / 60, 0, 10080, v => s.IdleUnloadSeconds = v * 60, true), ""),
            R("autoload", Bool(s.Autoload, v => s.Autoload = v, true), ""),
            R("margin", Int(s.ModelsMemoryMarginMiB, 0, 65536, v => s.ModelsMemoryMarginMiB = v, true, 256), ""),
            R("metrics", Bool(s.EnableMetrics, v => s.EnableMetrics = v, true), ""),
            R("verbosity", Int(s.LogVerbosity, 0, 4, v => s.LogVerbosity = v, true), ""),
            R("restartLimit", Int(s.RestartLimitPer10Min, 0, 50, v => s.RestartLimitPer10Min = v), "")));
        var cmd = new TextBox { Text = App.Current.Server.LastCommandLine, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 12 };
        var info = Ui.Card(Ui.Col(10, Ui.Label(Loc.T("settings.cmdline")), cmd, Ui.Muted(Loc.F("settings.pid", App.Current.Server.Pid?.ToString() ?? "—"), 12)));
        AdaptiveGrid.SetFullRow(info, true);
        g.Children.Add(info);
    }

    void Hardware(AdaptiveGrid g)
    {
        var h = _c.Hardware;
        var glob = App.Current.Presets.Globals;
        void SetGlobal(string key, string? v) { glob.Set(key, string.IsNullOrWhiteSpace(v) ? null : v); App.Current.Presets.Save(); _restart.IsOpen = true; }
        var gpus = App.Current.Monitor.Gpus;
        g.Children.Add(Group(Loc.T("settings.gpus"),
            gpus.Count == 0 ? Ui.Muted(Loc.T("dash.noGpu")) : Ui.Col(6, gpus.Select(x => (UIElement)Ui.Text($"CUDA{x.Index} · {x.Name} · {x.MemTotalMiB / 1024:0} GB", 13)).ToArray()),
            R("autoGpuPlacement", Bool(h.AutoGpuPlacement, v => h.AutoGpuPlacement = v, true), ""),
            R("devices", Str(glob.Get("device") ?? "", v => SetGlobal("device", v), false, "CUDA0,CUDA1"), ""),
            R("fitTarget", Str(glob.Get("fit-target") ?? h.FitTargetMiB, v => { h.FitTargetMiB = v; SetGlobal("fit-target", v); }, false, "1024,768"), ""),
            R("tensorSplit", Str(glob.Get("tensor-split") ?? "", v => SetGlobal("tensor-split", v), false, "24,10"), "")));
        g.Children.Add(Group(Loc.T("settings.cpu"),
            Ui.Text($"{App.Current.Monitor.CpuName} · {App.Current.Monitor.CpuThreads} {Loc.T("settings.threads")} · {App.Current.Monitor.RamTotalGB:0} GB RAM", 13),
            R("threads", Int(int.TryParse(glob.Get("threads"), out var th) ? th : -1, -1, 256, v => SetGlobal("threads", v < 0 ? null : v.ToString())), "")));
        g.Children.Add(Group(Loc.T("settings.alerts"),
            R("gpuTemp", Int(h.GpuTempWarnC, 50, 110, v => h.GpuTempWarnC = v), ""),
            R("vramWarn", Int(h.VramWarnPercent, 50, 100, v => h.VramWarnPercent = v), ""),
            R("sampleMs", Int(_c.Monitoring.SampleIntervalMs, 250, 10000, v => _c.Monitoring.SampleIntervalMs = v, true, 250), ""),
            R("history", Int(_c.Monitoring.HistoryMinutes, 1, 120, v => _c.Monitoring.HistoryMinutes = v, true), "")));
    }

    void Defaults(AdaptiveGrid g)
    {
        var d = _c.ModelDefaults;
        var kv = new[] { "f16", "bf16", "q8_0", "q5_1", "q5_0", "q4_1", "q4_0" }.Select(x => (x, x));
        g.Children.Add(Group(Loc.T("settings.defaultsCtx"),
            R("defCtx", Int(d.Context, 0, 4194304, v => d.Context = v, false, 4096), ""),
            R("defParallel", Int(d.Parallel, 1, 64, v => d.Parallel = v), ""),
            R("defK", Choice(kv, d.CacheTypeK, v => d.CacheTypeK = v), ""),
            R("defV", Choice(kv, d.CacheTypeV, v => d.CacheTypeV = v), "")));
        g.Children.Add(Group(Loc.T("settings.defaultsSampling"),
            R("defTemp", Dbl(d.Temperature, 0, 2, 0.05, v => d.Temperature = v), ""),
            R("defTopP", Dbl(d.TopP, 0, 1, 0.01, v => d.TopP = v), ""),
            R("defTopK", Int(d.TopK, 0, 1000, v => d.TopK = v), ""),
            R("defMinP", Dbl(d.MinP, 0, 1, 0.01, v => d.MinP = v), ""),
            R("defPresence", Dbl(d.PresencePenalty, -2, 2, 0.1, v => d.PresencePenalty = v), ""),
            R("defRepeat", Dbl(d.RepeatPenalty, 0, 2, 0.05, v => d.RepeatPenalty = v), ""),
            Ui.Btn(Loc.T("settings.qwenThinking"), "", () => { d.Temperature = 1.0; d.TopP = 0.95; d.TopK = 20; d.MinP = 0; d.PresencePenalty = 0; d.RepeatPenalty = 1.0; Save(); Show("defaults"); }),
            Ui.Btn(Loc.T("settings.qwenInstruct"), "", () => { d.Temperature = 0.7; d.TopP = 0.8; d.TopK = 20; d.MinP = 0; d.PresencePenalty = 1.5; d.RepeatPenalty = 1.0; Save(); Show("defaults"); })));
        g.Children.Add(Group(Loc.T("settings.defaultsMedia"),
            R("defFps", Dbl(d.VideoFps, 0.1, 30, 0.5, v => d.VideoFps = v), ""),
            R("defFfmpeg", Path(d.FfmpegDir, true, v => d.FfmpegDir = v), "")));
    }

    void Notifications(AdaptiveGrid g)
    {
        var n = _c.Notifications;
        g.Children.Add(Group(Loc.T("settings.s.notifications"),
            R("inApp", Bool(n.InApp, v => n.InApp = v), ""),
            R("windowsNotif", Bool(n.Windows, v => n.Windows = v), ""),
            R("sounds", Bool(n.Sounds, v => n.Sounds = v), ""),
            R("toastSec", Int(n.ToastSeconds, 2, 60, v => n.ToastSeconds = v), ""),
            new VariableWrap { Spacing = 8, Children =
            {
                Ui.Btn(Loc.T("settings.testToast"), "", () => Notifier.Show(Loc.T("settings.testToastTitle"), Loc.T("settings.testToastBody"), ToastKind.Success)),
                Ui.Btn(Loc.T("settings.testWindows"), "", () => Notifier.ShowWindows(Loc.T("settings.testToastTitle"), Loc.T("settings.testToastBody"))),
            } }));
        var rows = new List<UIElement>();
        var modes = new[] { ("both", Loc.T("notif.both")), ("app", Loc.T("notif.app")), ("windows", Loc.T("notif.windows")), ("off", Loc.T("common.off")) };
        foreach (var key in Notifier.EventKeys)
        {
            var k = key;
            rows.Add(Ui.SettingRow(Loc.T("notify." + k, k), Loc.T("notify." + k + ".desc", ""), Choice(modes, n.Events.TryGetValue(k, out var m) ? m : "app", v => n.Events[k] = v)));
        }
        g.Children.Add(Group(Loc.T("settings.events"), rows.ToArray()));
    }

    void Hub(AdaptiveGrid g)
    {
        var h = _c.HuggingFace;
        var token = new PasswordBox { PlaceholderText = h.Token.HasValue ? Loc.T("integ.keyStored") : "hf_…", MinWidth = 260 };
        var status = Ui.Muted("", 12);
        var save = Ui.Btn(Loc.T("common.save"), "", async () =>
        {
            if (token.Password.Length > 0) { h.Token.Value = token.Password.Trim(); token.Password = ""; Save(); }
            status.Text = Loc.T("dash.testing");
            var (ok, who) = await HuggingFace.WhoAmIAsync();
            status.Text = ok ? Loc.F("hub.signedIn", who) : Loc.F("hub.tokenBad", who);
        }, true);
        var clear = Ui.Btn(Loc.T("settings.clearToken"), "", () => { h.Token.Value = ""; Save(); status.Text = Loc.T("hub.noToken"); });
        g.Children.Add(Group(Loc.T("settings.s.huggingface"),
            R("hfToken", token, ""),
            new VariableWrap { Spacing = 8, Children = { save, clear } }, status,
            R("hfDir", Path(h.DownloadDir, true, v => h.DownloadDir = v), ""),
            R("hfQuant", Str(h.PreferredQuant, v => h.PreferredQuant = v, false, "Q4_K_M"), ""),
            R("hfResume", Bool(h.ResumeDownloads, v => h.ResumeDownloads = v), "")));
    }

    void Data(AdaptiveGrid g)
    {
        var d = _c.Data;
        var (rows, bytes) = (0L, 0L);
        try { (rows, bytes) = UsageDb.Stats(); } catch { }
        g.Children.Add(Group(Loc.T("settings.retention"),
            R("logDays", Int(d.LogRetentionDays, 1, 3650, v => d.LogRetentionDays = v), ""),
            R("usageDays", Int(d.UsageRetentionDays, 1, 3650, v => d.UsageRetentionDays = v), ""),
            Ui.Muted(Loc.F("settings.dbStats", Fmt.Num(rows), Fmt.Bytes(bytes)), 12),
            new VariableWrap { Spacing = 8, Children =
            {
                Ui.Btn(Loc.T("settings.pruneNow"), "", () => { var n = UsageDb.Prune(d.UsageRetentionDays); AppLog.PruneFiles(d.LogRetentionDays); Notifier.Show(Loc.F("settings.pruned", n), "", ToastKind.Success); Show("data"); }),
                Ui.Btn(Loc.T("settings.clearUsage"), "", async () =>
                {
                    if (!await Ui.ConfirmAsync(Loc.T("settings.clearUsageTitle"), Loc.T("settings.clearUsageBody"), Loc.T("common.delete"), true)) return;
                    UsageDb.Prune(-1);
                    Show("data");
                }),
            } }));

        var cfgBox = new CheckBox { Content = Loc.T("backup.config"), IsChecked = true };
        var usersBox = new CheckBox { Content = Loc.T("backup.users"), IsChecked = true };
        var modelsBox = new CheckBox { Content = Loc.T("backup.models"), IsChecked = true };
        var usageBox = new CheckBox { Content = Loc.T("backup.usage"), IsChecked = false };
        var logsBox = new CheckBox { Content = Loc.T("backup.logs"), IsChecked = false };
        g.Children.Add(Group(Loc.T("settings.backup"),
            Ui.Muted(Loc.T("settings.backupDesc"), 12),
            Ui.WrapPanel(14, new UIElement[] { cfgBox, usersBox, modelsBox, usageBox, logsBox }),
            new VariableWrap { Spacing = 8, Children =
            {
                Ui.Btn(Loc.T("settings.export"), "", async () =>
                {
                    var p = await Ui.SaveFileAsync($"monah-backup-{DateTime.Now:yyyyMMdd-HHmm}", "Monah backup", ".monahbackup");
                    if (p == null) return;
                    try { Backup.Create(p, new Backup.Options(cfgBox.IsChecked == true, usersBox.IsChecked == true, modelsBox.IsChecked == true, usageBox.IsChecked == true, logsBox.IsChecked == true)); Notifier.Show(Loc.T("settings.exported"), p, ToastKind.Success); }
                    catch (Exception ex) { Notifier.Show(Loc.T("settings.exportFailed"), ex.Message, ToastKind.Error); }
                }, true),
                Ui.Btn(Loc.T("settings.import"), "", async () =>
                {
                    var p = await Ui.PickFileAsync(".monahbackup", ".zip");
                    if (p == null || !await Ui.ConfirmAsync(Loc.T("settings.importTitle"), Loc.T("settings.importBody"), Loc.T("settings.import"), true)) return;
                    try
                    {
                        var what = Backup.Restore(p);
                        App.Current.Presets.Path = ConfigStore.Current.Server.PresetPath;
                        App.Current.Presets.Load();
                        Loc.Load(ConfigStore.Current.Appearance.Language);
                        App.Current.MainWindowRef?.ApplyAppearance();
                        await App.Current.RestartAllAsync();
                        Notifier.Show(Loc.T("settings.imported"), string.Join(", ", what), ToastKind.Success);
                    }
                    catch (Exception ex) { Notifier.Show(Loc.T("settings.importFailed"), ex.Message, ToastKind.Error); }
                }),
                Ui.Btn(Loc.T("settings.exportConfig"), "", async () =>
                {
                    var p = await Ui.SaveFileAsync("monah-config", "JSON", ".json");
                    if (p != null) { await File.WriteAllTextAsync(p, ConfigStore.Export()); Notifier.Show(Loc.T("settings.exported"), p, ToastKind.Success); }
                }),
            } }));
        g.Children.Add(Group(Loc.T("settings.reset"),
            Ui.Muted(Loc.T("settings.resetDesc"), 12),
            Ui.Btn(Loc.T("settings.resetBtn"), "", async () =>
            {
                if (!await Ui.ConfirmAsync(Loc.T("settings.resetTitle"), Loc.T("settings.resetBody"), Loc.T("settings.resetBtn"), true)) return;
                Backup.Create(System.IO.Path.Combine(Paths.BackupDir, $"before-reset-{DateTime.Now:yyyyMMdd-HHmmss}.monahbackup"), new Backup.Options());
                var keepPreset = _c.Server.PresetPath;
                ConfigStore.Import("{}");
                ConfigStore.Current.Server.PresetPath = keepPreset;
                ConfigStore.Save();
                Loc.Load(ConfigStore.Current.Appearance.Language);
                App.Current.MainWindowRef?.ApplyAppearance();
                _restart.IsOpen = true;
                Show("data");
            })));
    }

    void About(AdaptiveGrid g)
    {
        var card = Ui.Card(Ui.Col(10,
            Ui.Row(14, new Image { Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "monah-256.png"))), Width = 64, Height = 64 },
                Ui.Col(2, Ui.Big("Monah Server", 24), Ui.Muted(Loc.F("about.version", App.Version), 13))),
            Ui.Text(Loc.T("about.body"), 13),
            Ui.Muted($".NET {Environment.Version} · Windows App SDK · {System.Runtime.InteropServices.RuntimeInformation.OSDescription}", 12),
            Ui.Muted(Loc.F("about.data", Paths.DataDir), 12),
            new VariableWrap { Spacing = 8, Children =
            {
                Ui.Btn(Loc.T("about.docs"), "", () => App.OpenUrl(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "MonahServer", "docs"))),
                Ui.Btn(Loc.T("about.llama"), "", () => App.OpenUrl("https://github.com/ggml-org/llama.cpp")),
            } }));
        AdaptiveGrid.SetFullRow(card, true);
        g.Children.Add(card);
    }
}
