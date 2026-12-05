using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using MonahServer.Controls;
using MonahServer.Core;
using MonahServer.Services;

namespace MonahServer.Pages;

/// <summary>
/// Help and about: credits (Andre Ross, 72Nation LLC) with links and support email, updates of the app and its
/// components with their settings, this PC's hardware, documentation, keyboard shortcuts and third-party licenses.
/// </summary>
public sealed class HelpPage : UserControl
{
    readonly StackPanel _components = new() { Spacing = 10 };
    readonly TextBlock _lastCheck = Ui.Muted("", 12);
    readonly Image _lockup = new() { Height = 64, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
    readonly Action _onUpdates;
    readonly Action _onTheme;

    static UpdatesConfig Cfg => ConfigStore.Current.Updates;

    public HelpPage()
    {
        var (root, body, actions) = Ui.Page(Loc.T("nav.help"), Loc.T("help.subtitle"));
        actions.Children.Add(Ui.Btn(Loc.T("help.emailSupport"), "", EmailSupport, true));
        Content = root;

        body.Children.Add(BrandCard());
        var grid = Ui.Cards(460, 2);
        grid.EqualRowHeights = false;
        grid.Children.Add(UpdatesCard());
        grid.Children.Add(UpdateSettingsCard());
        body.Children.Add(grid);
        var g2 = Ui.Cards(360, 3);
        g2.EqualRowHeights = false;
        g2.Children.Add(SystemCard());
        g2.Children.Add(DocsCard());
        g2.Children.Add(ShortcutsCard());
        body.Children.Add(g2);
        body.Children.Add(LicensesCard());

        _onUpdates = () => DispatcherQueue.TryEnqueue(RenderComponents);
        _onTheme = () => DispatcherQueue.TryEnqueue(SetLockup);
        Loaded += (_, _) => { UpdateService.Changed += _onUpdates; ThemeService.Changed += _onTheme; };
        Unloaded += (_, _) => { UpdateService.Changed -= _onUpdates; ThemeService.Changed -= _onTheme; };
        RenderComponents();
        SetLockup();
    }

    static string Asset(string name) => Path.Combine(AppContext.BaseDirectory, "Assets", "brand", name);

    void SetLockup()
    {
        var t = ThemeService.Current;
        bool dark = t.Id == "system" ? ThemeService.SystemIsDark() : t.Dark;
        _lockup.Source = new BitmapImage(new Uri(Asset(dark ? "lockup-on-dark.png" : "lockup-ink.png")));
    }

    Border BrandCard()
    {
        var crest = new Image { Source = new BitmapImage(new Uri(Asset("crest-192.png"))), Width = 112, Height = 112, VerticalAlignment = VerticalAlignment.Top };
        var info = Ui.Col(8,
            _lockup,
            Ui.Text($"{Branding.Product} {App.Version}", 20, "AppText", true),
            Ui.Text(Loc.F("help.developedBy", Branding.Developer, Branding.Company), 14),
            Ui.Muted(Branding.Tagline, 13),
            new VariableWrap
            {
                Spacing = 8,
                Children =
                {
                    Ui.Btn(Loc.T("help.website"), "", () => App.OpenUrl(Branding.Website), true),
                    Ui.Btn("GitHub", "", () => App.OpenUrl(Branding.GitHub)),
                    Ui.Btn("Hugging Face", "", () => App.OpenUrl(Branding.HuggingFace)),
                    Ui.Btn(Branding.SupportEmail, "", EmailSupport),
                },
            },
            Ui.Muted($"© {DateTime.Now.Year} {Branding.Company}. {Loc.T("help.rights")}", 12));
        var g = new Grid { ColumnSpacing = 24 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(crest);
        Grid.SetColumn(info, 1);
        g.Children.Add(info);
        // narrow windows: crest above the text
        g.SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 520;
            Grid.SetColumn(info, narrow ? 0 : 1);
            Grid.SetRow(info, narrow ? 1 : 0);
            if (narrow && g.RowDefinitions.Count == 0) { g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); g.RowSpacing = 12; }
            g.ColumnDefinitions[0].Width = narrow ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            g.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        };
        return Ui.Card(g, 24);
    }

    static async void EmailSupport()
    {
        // the body carries versions and hardware only: never keys, tokens, URLs with secrets or file contents
        var hw = await Hardware.DetectAsync();
        var lines = new[]
        {
            "Hello,", "", "<describe the problem here>", "", "---",
            $"{Branding.Product} {App.Version}",
            $"Windows {Environment.OSVersion.Version}",
            $"llama.cpp: {UpdateService.Components.First(c => c.Id == "llama").Installed}",
            $"GPU: {string.Join("; ", hw.Gpus.Select(g => g.Name))}",
            $"NVIDIA driver: {hw.NvidiaDriver ?? "-"}",
            $"CPU: {hw.CpuName} ({hw.Threads} threads), RAM {hw.RamGB:0} GB",
        };
        var url = $"mailto:{Branding.SupportEmail}?subject={Uri.EscapeDataString($"{Branding.Product} {App.Version} support")}&body={Uri.EscapeDataString(string.Join("\r\n", lines))}";
        App.OpenUrl(url);
    }

    // ------------------------------------------------------------------ updates

    Border UpdatesCard()
    {
        var check = Ui.Btn(Loc.T("upd.checkNow"), "", async () =>
        {
            _lastCheck.Text = Loc.T("upd.checking");
            await UpdateService.CheckAsync();
            RenderComponents();
        }, true);
        var installAll = Ui.Btn(Loc.T("upd.installAll"), "", async () => await UpdateService.AutoInstallAsync());
        return Ui.Card(Ui.Col(10, Ui.H2(Loc.T("upd.title")), Ui.Muted(Loc.T("upd.desc"), 13), new VariableWrap { Spacing = 8, Children = { check, installAll } }, _lastCheck, _components));
    }

    string _compSig = "";
    readonly Dictionary<string, ProgressBar> _compBars = new();

    void RenderComponents()
    {
        _lastCheck.Text = Cfg.LastCheck is DateTime t ? Loc.F("upd.lastCheck", Fmt.Ago(t)) : Loc.T("upd.never");
        var sig = string.Join("|", UpdateService.Components.Select(c => $"{c.Id}:{c.State}:{c.Installed}:{c.Latest}:{c.Location}:{c.Message}:{c.Managed}"));
        if (sig == _compSig)
        {
            foreach (var c in UpdateService.Components)
                if (_compBars.TryGetValue(c.Id, out var pb)) { pb.Value = c.Progress; pb.IsIndeterminate = c.Progress <= 0; }
            return;
        }
        _compSig = sig;
        _compBars.Clear();
        _components.Children.Clear();
        foreach (var c in UpdateService.Components)
        {
            var (fg, bg, label) = c.State switch
            {
                "ok" => ("AppSuccess", "AppSuccessSoft", Loc.T("upd.state.ok")),
                "update" => ("AppAccent", "AppAccentSoft", Loc.T("upd.state.update")),
                "missing" => ("AppWarning", "AppWarningSoft", Loc.T("upd.state.missing")),
                "installing" => ("AppInfo", "AppAccentSoft", Loc.T("upd.state.installing")),
                "error" => ("AppDanger", "AppDangerSoft", Loc.T("upd.state.error")),
                "manual" => ("AppWarning", "AppWarningSoft", Loc.T("upd.state.manual")),
                _ => ("AppTextMuted", "AppSurfaceAlt", Loc.T("upd.state.unknown")),
            };
            var head = new VariableWrap { Spacing = 8, Children = { Ui.Text(c.Name, 14, "AppText", true), Ui.Chip(label, fg, bg) } };
            var ver = Ui.Muted(c.Installed.Length > 0 ? Loc.F("upd.versions", c.Installed, c.Latest.Length > 0 ? c.Latest : "—") : Loc.T("upd.notInstalled"), 12);
            var col = Ui.Col(4, head, ver);
            if (c.Location.Length > 0) col.Children.Add(Ui.Text(c.Location, 11, "AppTextMuted"));
            if (!string.IsNullOrEmpty(c.Message)) col.Children.Add(Ui.Muted(c.Message, 12));
            if (c.State == "installing")
            {
                var pb = new ProgressBar { Maximum = 1, Value = c.Progress, IsIndeterminate = c.Progress <= 0 };
                _compBars[c.Id] = pb;
                col.Children.Add(pb);
            }
            var act = new VariableWrap { Spacing = 6 };
            string id = c.Id;
            if (c.State is "update" or "missing" && c.Managed)
            {
                act.Children.Add(Ui.Btn(c.State == "missing" ? Loc.T("upd.install") : Loc.T("upd.update"), "", async () =>
                {
                    if (id == "app" && !await Ui.ConfirmAsync(Loc.T("upd.appTitle"), Loc.F("upd.appBody", c.Latest), Loc.T("upd.update"))) return;
                    if (id == "llama" && App.Current.Server.State == ServerState.Running && !await Ui.ConfirmAsync(Loc.T("upd.llamaTitle"), Loc.T("upd.llamaBody"), Loc.T("upd.update"))) return;
                    _ = id switch { "app" => UpdateService.InstallAppAsync(), "llama" => UpdateService.InstallLlamaAsync(), "ffmpeg" => UpdateService.InstallFfmpegAsync(), _ => Task.CompletedTask };
                }, true));
                if (c.State == "update") act.Children.Add(Ui.Btn(Loc.T("upd.skip"), "", () => UpdateService.Skip(id)));
            }
            if (id == "driver" && c.State is "missing" or "manual") act.Children.Add(Ui.Btn(Loc.T("upd.getDriver"), "", () => App.OpenUrl("https://www.nvidia.com/en-us/drivers/")));
            if (id == "comfy" && c.State == "missing") act.Children.Add(Ui.Btn(Loc.T("upd.getComfy"), "", () => App.OpenUrl("https://www.comfy.org/download")));
            if (id == "ffmpeg" && !c.Managed && c.State is "manual") act.Children.Add(Ui.Btn(Loc.T("upd.ffmpegManaged"), "", () => _ = UpdateService.InstallFfmpegAsync()));
            if (act.Children.Count > 0) col.Children.Add(act);
            _components.Children.Add(Ui.Card(col, 12, "AppSurfaceAlt"));
        }
    }

    Border UpdateSettingsCard()
    {
        ToggleSwitch Tog(bool v, Action<bool> set) => Ui.Toggle(v, b => { set(b); ConfigStore.Save(); });
        var interval = Ui.Number(Cfg.CheckIntervalHours, 1, 720);
        interval.ValueChanged += (_, _) => { if (!double.IsNaN(interval.Value)) { Cfg.CheckIntervalHours = (int)interval.Value; ConfigStore.Save(); } };
        var watch = Ui.Number(Cfg.WatchMinutes, 0, 1440);
        watch.ValueChanged += (_, _) => { if (!double.IsNaN(watch.Value)) { Cfg.WatchMinutes = (int)watch.Value; ConfigStore.Save(); } };
        var channel = Ui.Combo(new[] { ("stable", Loc.T("upd.stable")), ("beta", Loc.T("upd.beta")) }, Cfg.Channel);
        channel.SelectionChanged += (_, _) => { Cfg.Channel = Ui.ComboValue(channel); ConfigStore.Save(); };
        var variant = Ui.Combo(new[] { ("auto", Loc.T("upd.variantAuto")), ("cuda-13.5", "CUDA 13.5 (NVIDIA, driver 580+)"), ("cuda-12.4", "CUDA 12.4 (NVIDIA, older drivers)"), ("vulkan", "Vulkan (AMD, Intel, NVIDIA)"), ("cpu", "CPU") }, Cfg.LlamaVariant);
        variant.SelectionChanged += (_, _) => { Cfg.LlamaVariant = Ui.ComboValue(variant); ConfigStore.Save(); };
        var repo = new TextBox { Text = Cfg.AppRepo, FlowDirection = FlowDirection.LeftToRight };
        repo.LostFocus += (_, _) => { if (repo.Text.Contains('/')) { Cfg.AppRepo = repo.Text.Trim(); ConfigStore.Save(); } };
        return Ui.Card(Ui.Col(10, Ui.H2(Loc.T("upd.settings")),
            Ui.SettingRow(Loc.T("upd.autoCheck"), Loc.T("upd.autoCheckDesc"), Tog(Cfg.AutoCheck, b => Cfg.AutoCheck = b)),
            Ui.Field(Loc.T("upd.interval"), interval),
            Ui.SettingRow(Loc.T("upd.autoApp"), Loc.T("upd.autoAppDesc"), Tog(Cfg.AutoInstallApp, b => Cfg.AutoInstallApp = b)),
            Ui.Field(Loc.T("upd.watch"), watch, Loc.T("upd.watchHelp")),
            Ui.Field(Loc.T("upd.channel"), channel),
            Ui.SettingRow(Loc.T("upd.autoLlama"), Loc.T("upd.autoLlamaDesc"), Tog(Cfg.AutoUpdateLlama, b => Cfg.AutoUpdateLlama = b)),
            Ui.Field(Loc.T("upd.variant"), variant, Loc.T("upd.variantHelp")),
            Ui.SettingRow(Loc.T("upd.autoFfmpeg"), Loc.T("upd.autoFfmpegDesc"), Tog(Cfg.AutoUpdateFfmpeg, b => Cfg.AutoUpdateFfmpeg = b)),
            Ui.SettingRow(Loc.T("upd.idle"), Loc.T("upd.idleDesc"), Tog(Cfg.OnlyWhenIdle, b => Cfg.OnlyWhenIdle = b)),
            Ui.Field(Loc.T("upd.repo"), repo, Loc.T("upd.repoHelp"))));
    }

    // ------------------------------------------------------------------ system, docs, shortcuts, licenses

    Border SystemCard()
    {
        var col = Ui.Col(6, Ui.H2(Loc.T("help.system")), Ui.Muted(Loc.T("dash.testing"), 12));
        _ = Task.Run(async () =>
        {
            var hw = await Hardware.DetectAsync();
            DispatcherQueue.TryEnqueue(() =>
            {
                col.Children.RemoveAt(1);
                foreach (var g in hw.Gpus) col.Children.Add(Ui.Text($"{g.Name}{(g.VramMiB > 0 ? " · " + Fmt.MiB(g.VramMiB) : "")}", 13));
                if (hw.NvidiaDriver != null) col.Children.Add(Ui.Muted(Loc.F("help.driver", hw.NvidiaDriver), 12));
                col.Children.Add(Ui.Text($"{hw.CpuName} · {hw.Threads} {Loc.T("help.threads")}{(hw.Avx2 ? " · AVX2" : "")}", 13));
                col.Children.Add(Ui.Text($"RAM {hw.RamGB:0} GB · Windows {Environment.OSVersion.Version}", 13));
                col.Children.Add(Ui.Muted(Loc.F("help.recommended", hw.RecommendedLlamaVariant), 12));
            });
        });
        return Ui.Card(col);
    }

    static Border DocsCard()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "docs");
        var col = Ui.Col(6, Ui.H2(Loc.T("help.docs")), Ui.Muted(Loc.T("help.docsDesc"), 12));
        foreach (var (file, key) in new[] { ("USER-GUIDE.md", "help.doc.guide"), ("PAGES.md", "help.doc.pages"), ("API.md", "help.doc.api"), ("CONFIG.md", "help.doc.config"), ("TROUBLESHOOTING.md", "help.doc.trouble"), ("SECURITY.md", "help.doc.security"), ("CHANGELOG.md", "help.doc.changelog") })
        {
            var path = Path.Combine(dir, file);
            if (!File.Exists(path)) continue;
            col.Children.Add(new HyperlinkButton { Content = Loc.T(key), Padding = new Thickness(0, 2, 0, 2), Command = null }.Also(h => h.Click += (_, _) => App.OpenUrl(path)));
        }
        col.Children.Add(new HyperlinkButton { Content = Loc.T("help.openData"), Padding = new Thickness(0, 2, 0, 2) }.Also(h => h.Click += (_, _) => App.OpenUrl(Paths.DataDir)));
        col.Children.Add(new HyperlinkButton { Content = Loc.T("help.openLogs"), Padding = new Thickness(0, 2, 0, 2) }.Also(h => h.Click += (_, _) => App.OpenUrl(Paths.LogDir)));
        return Ui.Card(col);
    }

    static Border ShortcutsCard()
    {
        var col = Ui.Col(6, Ui.H2(Loc.T("help.shortcuts")));
        foreach (var (k, key) in new[] { ("Ctrl +", "help.sc.zoomIn"), ("Ctrl −", "help.sc.zoomOut"), ("Ctrl 0", "help.sc.zoomReset"), ("Ctrl Enter", "help.sc.send") })
            col.Children.Add(Ui.Row(10, Ui.Chip(k, "AppText", "AppSurfaceAlt"), Ui.Text(Loc.T(key), 13)));
        return Ui.Card(col);
    }

    static Border LicensesCard()
    {
        var col = Ui.Col(6, Ui.H2(Loc.T("help.licenses")), Ui.Muted(Loc.T("help.licensesDesc"), 12));
        foreach (var (name, lic, url) in new[]
        {
            ("Monah Server (72Nation LLC)", "MIT", Branding.Repository),
            ("llama.cpp", "MIT", "https://github.com/ggml-org/llama.cpp"),
            ("sherpa-onnx", "Apache-2.0", "https://github.com/k2-fsa/sherpa-onnx"),
            ("ONNX Runtime", "MIT", "https://github.com/microsoft/onnxruntime"),
            ("Windows App SDK / WinUI 3", "MIT", "https://github.com/microsoft/WindowsAppSDK"),
            (".NET / ASP.NET Core", "MIT", "https://github.com/dotnet"),
            ("Microsoft.Data.Sqlite / SQLite", "MIT / Public domain", "https://www.sqlite.org"),
            ("ComfyUI (separate app)", "GPL-3.0", "https://github.com/comfyanonymous/ComfyUI"),
            ("FFmpeg (separate download)", "LGPL / GPL", "https://ffmpeg.org"),
        })
            col.Children.Add(new HyperlinkButton { Content = $"{name} · {lic}", Padding = new Thickness(0, 2, 0, 2) }.Also(h => h.Click += (_, _) => App.OpenUrl(url)));
        col.Children.Add(Ui.Muted(Loc.T("help.modelsLicense"), 12));
        return Ui.Card(col);
    }
}

/// <summary>Small fluent helper.</summary>
public static class ObjectExtensions
{
    /// <summary>Runs an action on the object and returns it.</summary>
    public static T Also<T>(this T o, Action<T> a) { a(o); return o; }
}
