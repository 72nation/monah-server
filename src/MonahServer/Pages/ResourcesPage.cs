using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MonahServer.Controls;
using MonahServer.Core;
using MonahServer.Services;
using MonahServer.Services.Comfy;
using MonahServer.Services.Speech;

namespace MonahServer.Pages;

/// <summary>
/// Smart memory management: live VRAM per GPU, every model and workload (llama.cpp, ComfyUI, speech) with its state,
/// in-flight and waiting requests and learned VRAM footprint, pinning, the policy settings and the decision log.
/// </summary>
public sealed class ResourcesPage : UserControl
{
    readonly StackPanel _gpus = new() { Spacing = 12 };
    readonly StackPanel _models = new() { Spacing = 8 };
    readonly StackPanel _log = new() { Spacing = 4 };
    readonly TextBlock _summary = Ui.Muted("", 13);
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly Action _changed;
    bool _dirty = true;
    string _gpuSig = "", _modelSig = "", _logSig = "";
    readonly List<(ProgressBar Bar, TextBlock Line)> _gpuRows = new();
    readonly Dictionary<string, TextBlock> _stats = new();

    static ResourcesConfig Cfg => ConfigStore.Current.Resources;

    public ResourcesPage()
    {
        var (root, body, actions) = Ui.Page(Loc.T("nav.resources"), Loc.T("res.subtitle"));
        actions.Children.Add(Ui.Btn(Loc.T("res.freeIdle"), "", async () =>
        {
            if (!await Ui.ConfirmAsync(Loc.T("res.freeIdle"), Loc.T("res.freeIdleBody"), Loc.T("res.freeIdle"))) return;
            await ResourceManager.FreeAllIdleAsync();
            _dirty = true;
        }));
        actions.Children.Add(Ui.Btn(Loc.T("res.resetFootprints"), "", ResourceManager.ResetFootprints));
        Content = root;

        var top = Ui.Cards(420, 2);
        top.EqualRowHeights = false;
        top.Children.Add(Ui.Card(Ui.Col(10, Ui.H2(Loc.T("res.vram")), _summary, _gpus)));
        top.Children.Add(PolicyCard());
        body.Children.Add(top);
        body.Children.Add(Ui.Card(Ui.Col(10, Ui.H2(Loc.T("res.workloads")), Ui.Muted(Loc.T("res.workloadsDesc"), 13), _models)));
        body.Children.Add(Ui.Card(Ui.Col(10, Ui.H2(Loc.T("res.log")), Ui.Muted(Loc.T("res.logDesc"), 13),
            new ScrollViewer { Content = _log, MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto })));

        _changed = () => _dirty = true;
        _timer.Tick += async (_, _) => await TickAsync();
        Loaded += async (_, _) => { ResourceManager.Changed += _changed; SpeechService.Changed += _changed; App.Current.ModelsChanged += _changed; _timer.Start(); await TickAsync(); };
        Unloaded += (_, _) => { ResourceManager.Changed -= _changed; SpeechService.Changed -= _changed; App.Current.ModelsChanged -= _changed; _timer.Stop(); };
    }

    Border PolicyCard()
    {
        var policy = Ui.Combo(new[] { ("auto", Loc.T("res.policy.auto")), ("exclusive", Loc.T("res.policy.exclusive")), ("manual", Loc.T("res.policy.manual")) }, Cfg.Policy);
        var desc = Ui.Muted("", 12);
        void Desc() => desc.Text = Loc.T("res.policy." + Ui.ComboValue(policy) + ".desc");
        policy.SelectionChanged += (_, _) => { Cfg.Policy = Ui.ComboValue(policy); ConfigStore.Save(); Desc(); };
        Desc();
        NumberBox Num(int v, int min, int max, Action<int> set, double step = 1)
        {
            var n = Ui.Number(v, min, max, step);
            n.ValueChanged += (_, _) => { if (!double.IsNaN(n.Value)) { set((int)n.Value); ConfigStore.Save(); } };
            return n;
        }
        ToggleSwitch Tog(bool v, Action<bool> set) => Ui.Toggle(v, b => { set(b); ConfigStore.Save(); });
        var maxModels = Num(ConfigStore.Current.Server.ModelsMax, 1, 32, v => ConfigStore.Current.Server.ModelsMax = v);
        var restartNote = Ui.Muted(Loc.T("res.modelsMaxNote"), 11);
        var g = Ui.Cards(200, 2, 12);
        g.EqualRowHeights = false;
        g.Children.Add(Ui.Field(Loc.T("res.reserve"), Num(Cfg.ReserveMiB, 0, 16384, v => Cfg.ReserveMiB = v, 128), Loc.T("res.reserveHelp")));
        g.Children.Add(Ui.Field(Loc.T("res.idle"), Num(Cfg.IdleSeconds, 0, 3600, v => Cfg.IdleSeconds = v), Loc.T("res.idleHelp")));
        g.Children.Add(Ui.Field(Loc.T("res.comfyMiB"), Num(Cfg.ComfyJobMiB, 512, 98304, v => Cfg.ComfyJobMiB = v, 512), Loc.T("res.comfyMiBHelp")));
        g.Children.Add(Ui.Field(Loc.T("res.queueTimeout"), Num(Cfg.QueueTimeoutSeconds, 10, 7200, v => Cfg.QueueTimeoutSeconds = v, 30), Loc.T("res.queueTimeoutHelp")));
        g.Children.Add(Ui.Field(Loc.T("res.comfyConcurrent"), Num(Cfg.ComfyConcurrent, 1, 8, v => Cfg.ComfyConcurrent = v), Loc.T("res.comfyConcurrentHelp")));
        g.Children.Add(Ui.Field(Loc.T("res.modelsMax"), maxModels, Loc.T("res.modelsMaxHelp")));
        return Ui.Card(Ui.Col(10, Ui.H2(Loc.T("res.policy")), Ui.Field(Loc.T("res.policyLabel"), policy), desc, g,
            Ui.SettingRow(Loc.T("res.restore"), Loc.T("res.restoreDesc"), Tog(Cfg.RestoreAfterJob, b => Cfg.RestoreAfterJob = b)),
            Ui.SettingRow(Loc.T("res.freeComfy"), Loc.T("res.freeComfyDesc"), Tog(Cfg.FreeComfyForModels, b => Cfg.FreeComfyForModels = b)),
            Ui.SettingRow(Loc.T("res.autoload"), Loc.T("res.autoloadDesc"), Tog(ConfigStore.Current.Server.Autoload, b => ConfigStore.Current.Server.Autoload = b)),
            restartNote));
    }

    async Task TickAsync()
    {
        var vram = await ResourceManager.VramAsync();
        // rows are built once per GPU set; every tick only moves the bars and rewrites the text
        var gpuSig = string.Join("|", vram.Select(g => g.Index + g.Name));
        if (gpuSig != _gpuSig || _gpuRows.Count != vram.Count)
        {
            _gpuSig = gpuSig;
            _gpus.Children.Clear();
            _gpuRows.Clear();
            foreach (var g in vram)
            {
                var bar = new ProgressBar { Maximum = 1, Height = 10, CornerRadius = new CornerRadius(5) };
                var line = Ui.Muted("", 12);
                _gpus.Children.Add(Ui.Col(4, Ui.Row(8, Ui.Text($"GPU {g.Index}", 13, "AppText", true), Ui.Muted(g.Name, 12)), bar, line));
                _gpuRows.Add((bar, line));
            }
            if (vram.Count == 0) _gpus.Children.Add(Ui.Muted(Loc.T("res.noGpu"), 13));
        }
        for (int i = 0; i < vram.Count; i++)
        {
            var g = vram[i];
            var frac = g.TotalMiB > 0 ? g.UsedMiB / g.TotalMiB : 0;
            var (bar, line) = _gpuRows[i];
            bar.Value = frac;
            bar.Foreground = Ui.B(frac < 0.8 ? "AppAccent" : frac < 0.95 ? "AppWarning" : "AppDanger");
            line.Text = Loc.F("res.gpuLine", Fmt.MiB(g.UsedMiB), Fmt.MiB(g.TotalMiB), Fmt.MiB(g.FreeMiB));
        }
        var job = ResourceManager.ComfyJob;
        _summary.Text = Loc.F("res.summary", Fmt.MiB(vram.Sum(g => g.FreeMiB)), Loc.T("res.policy." + Cfg.Policy)) +
                        (job != null ? " · " + Loc.F("res.jobNow", job) : "") + (ResourceManager.ComfyWaiting > 0 ? " · " + Loc.F("res.jobsWaiting", ResourceManager.ComfyWaiting) : "");
        if (!_dirty) return;
        _dirty = false;
        RenderModels();
        RenderLog();
    }

    void RenderModels()
    {
        var rows = new List<(string id, string kind, string state, ResourceUsage? u)>();
        foreach (var m in App.Current.LastModels) rows.Add((m.Id, "llm", m.Status, ResourceManager.All.FirstOrDefault(x => x.Kind == "llm" && x.Id == m.Id)));
        foreach (var w in ConfigStore.Current.Integrations.ImageGen.Workflows.Where(w => w.Enabled))
            rows.Add((w.Id, "comfy", ResourceManager.ComfyJob == w.Id ? "running" : "ready", ResourceManager.All.FirstOrDefault(x => x.Kind == "comfy" && x.Id == w.Id)));
        var loaded = SpeechService.LoadedIds;
        foreach (var s in SpeechService.Installed) rows.Add((s.Id, "speech", loaded.Contains(s.Id) ? "loaded" : "unloaded", ResourceManager.All.FirstOrDefault(x => x.Kind == "speech" && x.Id == s.Id)));
        string StatLine(ResourceUsage? u) => Loc.F("res.usageLine", u?.InFlight ?? 0, u?.Waiting ?? 0, u?.Served ?? 0, u == null || u.LastUsed == DateTime.MinValue ? "—" : Fmt.Ago(u.LastUsed));
        // cards are rebuilt only when what they show changes; the usage line is updated in place
        var sig = string.Join("|", rows.Select(r => $"{r.id}:{r.kind}:{r.state}:{r.u?.Measured}:{Math.Round(r.u?.FootprintMiB ?? 0)}:{Cfg.Pinned.Contains(r.id, StringComparer.OrdinalIgnoreCase)}"));
        if (sig == _modelSig)
        {
            foreach (var (id, kind, _, u) in rows)
                if (_stats.TryGetValue(kind + ":" + id, out var tb)) tb.Text = StatLine(u);
            return;
        }
        _modelSig = sig;
        _models.Children.Clear();
        _stats.Clear();
        if (rows.Count == 0) { _models.Children.Add(Ui.Muted(Loc.T("res.none"), 13)); return; }
        var grid = Ui.Cards(300, 4, 10);
        grid.EqualRowHeights = false;
        foreach (var (id, kind, state, u) in rows)
        {
            double fp = u?.FootprintMiB ?? 0;
            if (fp <= 0 && kind == "llm") fp = ResourceManager.EstimateLlmMiB(id);
            if (fp <= 0 && kind == "comfy") fp = Cfg.ComfyJobMiB;
            var chips = new VariableWrap { Spacing = 6, Children =
            {
                Ui.Chip(Loc.T("res.kind." + kind)),
                Ui.StatusChip(state),
            } };
            if (kind != "speech") chips.Children.Add(Ui.Chip((u?.Measured == true ? "" : "~") + Fmt.MiB(fp), "AppTextMuted", "AppSurfaceAlt"));
            else chips.Children.Add(Ui.Chip(Loc.T("res.cpu"), "AppTextMuted", "AppSurfaceAlt"));
            var stats = Ui.Muted(StatLine(u), 12);
            _stats[kind + ":" + id] = stats;
            var col = Ui.Col(6, Ui.Text(id, 14, "AppText", true), chips, stats);
            if (kind == "llm")
            {
                bool pinned = Cfg.Pinned.Contains(id, StringComparer.OrdinalIgnoreCase);
                var pin = new ToggleSwitch { IsOn = pinned, OnContent = Loc.T("res.pinned"), OffContent = Loc.T("res.pin") };
                pin.Toggled += (_, _) =>
                {
                    Cfg.Pinned.RemoveAll(p => p.Equals(id, StringComparison.OrdinalIgnoreCase));
                    if (pin.IsOn) Cfg.Pinned.Add(id);
                    ConfigStore.Save();
                };
                var act = new VariableWrap { Spacing = 6 };
                if (state is "loaded") act.Children.Add(Ui.Btn(Loc.T("models.unload"), "", () => _ = App.Current.UnloadModelAsync(id)));
                else if (state is "unloaded") act.Children.Add(Ui.Btn(Loc.T("models.load"), "", () => _ = App.Current.LoadModelAsync(id)));
                col.Children.Add(pin);
                col.Children.Add(act);
            }
            else if (kind == "speech" && state == "loaded") col.Children.Add(Ui.Btn(Loc.T("models.unload"), "", () => SpeechService.Unload(id)));
            grid.Children.Add(Ui.Card(col, 12, "AppSurfaceAlt"));
        }
        _models.Children.Add(grid);
    }

    void RenderLog()
    {
        var items = ResourceManager.Log;
        var sig = items.Count + ":" + (items.Count > 0 ? items[^1].Time.Ticks : 0);
        if (sig == _logSig) return;
        _logSig = sig;
        _log.Children.Clear();
        if (items.Count == 0) { _log.Children.Add(Ui.Muted(Loc.T("res.logEmpty"), 13)); return; }
        foreach (var e in items.AsEnumerable().Reverse().Take(80))
        {
            var brush = e.Kind switch { "warn" => "AppWarning", "unload" => "AppInfo", "loaded" or "restore" => "AppSuccess", _ => "AppTextMuted" };
            _log.Children.Add(Ui.Row(10, Ui.Text(e.Time.ToString("HH:mm:ss"), 12, "AppTextMuted", false, false), Ui.Text(e.Text, 12, brush)));
        }
    }
}
