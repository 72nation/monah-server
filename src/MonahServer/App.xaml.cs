using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using MonahServer.Core;
using MonahServer.Gateway;
using MonahServer.Services;

namespace MonahServer;

public partial class App : Application
{
    public static new App Current => (App)Application.Current;

    public ServerManager Server { get; private set; } = null!;
    public RouterClient Router { get; private set; } = null!;
    public PresetStore Presets { get; private set; } = null!;
    public SystemMonitor Monitor { get; private set; } = null!;
    public DispatcherQueue UI { get; private set; } = null!;
    public List<RouterModel> LastModels { get; private set; } = new();
    public event Action? ModelsChanged;

    MainWindow? _window;
    public MainWindow? MainWindowRef => _window;
    TrayIcon? _tray;
    Mutex? _mutex;
    DispatcherQueueTimer? _poll;
    bool _shownTrayHint;
    Dictionary<string, string> _lastStatus = new();
    DateTime _lastFlush = DateTime.Now;

    public static string IconPath => Path.Combine(AppContext.BaseDirectory, "Assets", "monah.ico");
    public static string Version => typeof(App).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    public App()
    {
        InitializeComponent();
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        UnhandledException += (_, e) =>
        {
            AppLog.Error("app", "Unhandled: " + e.Exception);
            e.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, e) => { AppLog.Error("app", "Task: " + e.Exception.GetBaseException().Message); e.SetObserved(); };
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        try { await LaunchAsync(); }
        catch (Exception ex)
        {
            // Last resort: write the failure where it can be found even if logging is not up yet.
            try { Paths.Ensure(); File.AppendAllText(Path.Combine(Paths.LogDir, "crash.log"), $"{DateTime.Now:O} startup failed{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}"); } catch { }
            AppLog.Error("app", "Startup failed: " + ex);
            throw;
        }
    }

    async Task LaunchAsync()
    {
        // Started by an installer with RedirectionGuard on (it breaks llama-server and notifications):
        // start again through Explorer before taking the single-instance lock, and leave.
        if (RedirectionGuard.RelaunchWithoutGuard())
        {
            Exit();
            return;
        }
        _mutex = new Mutex(true, "MonahServer.SingleInstance", out bool first);
        if (!first)
        {
            TrayIcon.SignalExisting();
            Exit();
            return;
        }

        UI = DispatcherQueue.GetForCurrentThread();
        var cfg = ConfigStore.Load();
        Backup.MigrateV1();
        Loc.Load(cfg.Appearance.Language);
        AppLog.Info("app", $"Monah Server {Version} starting");
        if (RedirectionGuard.IsEnforced())
            AppLog.Warn("app", "Windows RedirectionGuard is on for this process; llama-server gets its own Hugging Face cache folder so it still starts.");
        AppLog.PruneFiles(cfg.Data.LogRetentionDays);
        UsersStore.Load();
        UsageDb.Init();
        try { var n = UsageDb.Prune(cfg.Data.UsageRetentionDays); if (n > 0) AppLog.Info("usage", $"Removed {n} usage rows older than {cfg.Data.UsageRetentionDays} days"); } catch { }

        Presets = new PresetStore(cfg.Server.PresetPath);
        Presets.Load();
        Server = new ServerManager();
        Router = new RouterClient(Server);
        Monitor = new SystemMonitor();
        GatewayHost.InternalKey = () => Server.InternalKey;
        Integrations.Register();
        HuggingFace.Configure = ModelFactory.ConfigureDownloadAsync;
        Notifier.Register();
        UpdateService.Start();
        _ = Task.Run(async () => { await Task.Delay(4000); HuggingFace.ResumePending(); });

        _window = new MainWindow();
        _tray = new TrayIcon(IconPath, "Monah Server", BuildTrayMenu, ShowWindow);
        Server.StateChanged += () => UI.TryEnqueue(() => { UpdateTray(); _ = RefreshModelsAsync(); });
        GatewayHost.StateChanged += () => UI.TryEnqueue(UpdateTray);
        Loc.Changed += () => UI.TryEnqueue(UpdateTray);

        _poll = UI.CreateTimer();
        _poll.Interval = TimeSpan.FromSeconds(3);
        _poll.Tick += async (_, _) => await RefreshModelsAsync();
        _poll.Start();

        await GatewayHost.StartAsync();
        if (cfg.General.StartServerOnLaunch) await Server.StartAsync();
        if (UsersStore.All.Count == 0) AppLog.Warn("users", "No API users yet: create one in API Users, or nobody can call the server.");

        bool tray = Environment.GetCommandLineArgs().Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase));
        if (!tray || !cfg.General.StartMinimizedToTray) ShowWindow();
    }

    public void RaiseModelsChanged() => UI.TryEnqueue(() => ModelsChanged?.Invoke());

    /// <summary>Fetches the router's model list and notifies pages. Safe from any thread: the UI part runs on the
    /// UI thread (the resource manager calls this from request threads).</summary>
    public async Task RefreshModelsAsync()
    {
        var models = Server.State is ServerState.Running ? await Router.GetModelsAsync() : new();
        if (UI.HasThreadAccess) { ApplyModels(models); return; }
        var done = new TaskCompletionSource();
        if (!UI.TryEnqueue(() => { try { ApplyModels(models); } finally { done.TrySetResult(); } })) return;
        await done.Task;
    }

    void ApplyModels(List<RouterModel> models)
    {
        LastModels = models;
        var now = LastModels.ToDictionary(m => m.Id, m => m.Status);
        foreach (var (id, st) in now)
        {
            _lastStatus.TryGetValue(id, out var old);
            if (old != null && old != st)
            {
                if (st == "loaded") Notifier.Event("model.loaded", "Model loaded", Loc.F("notify.modelLoaded", id));
                else if (st == "unloaded" && old == "loaded") Notifier.Event("model.unloaded", "Model unloaded", Loc.F("notify.modelUnloaded", id));
            }
        }
        _lastStatus = now;
        UpdateTray();
        ModelsChanged?.Invoke();
        if ((DateTime.Now - _lastFlush).TotalMinutes >= 2) { _lastFlush = DateTime.Now; UsersStore.FlushTouches(); }
    }

    public string StatusText => Loc.T("state." + Server.State.ToString().ToLowerInvariant());

    void UpdateTray()
    {
        var loaded = LastModels.Where(m => m.Status == "loaded").Select(m => m.Id).ToList();
        var tip = $"Monah Server · {StatusText}\n:{ConfigStore.Current.Network.Port} · " + (loaded.Count > 0 ? string.Join(", ", loaded) : Loc.T("tray.noModel"));
        _tray?.SetTooltip(tip);
    }

    public void ShowWindow() => _window?.ShowAndActivate();

    public void OnWindowHidden()
    {
        if (_shownTrayHint) return;
        _shownTrayHint = true;
        _tray?.ShowBalloon(Loc.T("tray.stillRunning"), Loc.T("tray.stillRunningBody"));
    }

    List<TrayMenuItem> BuildTrayMenu()
    {
        bool running = Server.State is ServerState.Running or ServerState.Starting;
        var modelItems = new List<TrayMenuItem>();
        Presets.Load();
        foreach (var p in Presets.Models)
        {
            var st = LastModels.FirstOrDefault(m => m.Id == p.Name)?.Status ?? "unloaded";
            bool isLoaded = st is "loaded" or "loading";
            string name = p.Name;
            modelItems.Add(new TrayMenuItem
            {
                Text = $"{name}  —  {Loc.T("status." + st, st)}",
                Checked = isLoaded,
                Enabled = running,
                Children = new()
                {
                    new() { Text = Loc.T("models.load"), Enabled = running && !isLoaded, Click = () => _ = LoadModelAsync(name) },
                    new() { Text = Loc.T("models.unload"), Enabled = running && isLoaded, Click = () => _ = UnloadModelAsync(name) },
                },
            });
        }
        if (modelItems.Count == 0) modelItems.Add(new TrayMenuItem { Text = Loc.T("models.none"), Enabled = false });

        var pages = new List<TrayMenuItem>();
        foreach (var (tag, key) in MainWindow.PageList)
            pages.Add(new() { Text = Loc.T(key), Click = () => { ShowWindow(); _window?.Navigate(tag); } });

        return new()
        {
            new() { Text = Loc.T("tray.open"), Bold = true, Click = ShowWindow },
            new() { Text = $"{Loc.T("tray.server")}: {StatusText}", Enabled = false },
            new() { Text = $"{Loc.T("tray.gateway")}: {(GatewayHost.Running ? ":" + ConfigStore.Current.Network.Port : Loc.T("state.stopped"))}", Enabled = false },
            TrayMenuItem.Sep,
            new() { Text = Loc.T("server.start"), Enabled = !running, Click = () => _ = Server.StartAsync() },
            new() { Text = Loc.T("server.restart"), Enabled = running, Click = () => _ = Server.RestartAsync() },
            new() { Text = Loc.T("server.stop"), Enabled = running, Click = () => _ = Server.StopAsync() },
            TrayMenuItem.Sep,
            new() { Text = Loc.T("nav.models"), Children = modelItems },
            new() { Text = Loc.T("tray.go"), Children = pages },
            TrayMenuItem.Sep,
            new() { Text = Loc.T("tray.copyPublic"), Click = () => CopyText(ConfigStore.Current.Network.PublicUrl) },
            new() { Text = Loc.T("tray.copyLocal"), Click = () => CopyText($"http://127.0.0.1:{ConfigStore.Current.Network.Port}/v1") },
            new() { Text = Loc.T("tray.openData"), Click = () => OpenUrl(Paths.DataDir) },
            TrayMenuItem.Sep,
            new() { Text = Loc.T("settings.autostart"), Checked = Autostart.IsEnabled, Click = () => { Autostart.Set(!Autostart.IsEnabled); ConfigStore.Current.General.StartWithWindows = Autostart.IsEnabled; ConfigStore.Save(); } },
            new() { Text = Loc.T("tray.exit"), Click = () => _ = ExitAppAsync() },
        };
    }

    public async Task LoadModelAsync(string id)
    {
        var (ok, msg) = await ResourceManager.LoadAsync(id);
        if (!ok) Notifier.Event("model.failed", "Model failed", $"{id}: {Short(msg)}");
        await RefreshModelsAsync();
    }

    public async Task UnloadModelAsync(string id)
    {
        var (ok, msg) = await Router.UnloadAsync(id);
        if (!ok) Notifier.Show(Loc.T("models.unloadFailed"), Short(msg), ToastKind.Error);
        await RefreshModelsAsync();
    }

    static string Short(string s) => s.Length > 200 ? s[..200] : s;

    public async Task RestartAllAsync()
    {
        await GatewayHost.StartAsync();
        await Server.RestartAsync();
    }

    /// <summary>Opens a text or config file for editing, never running it (a .cmd or .ps1 opens in the editor).
    /// A missing file opens its folder.</summary>
    public static void OpenInEditor(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                var dir = Path.GetDirectoryName(path);
                if (dir != null && Directory.Exists(dir)) OpenUrl(dir);
                else Notifier.Show(Loc.T("agents.noConfigYet"), path, ToastKind.Info);
                return;
            }
            var ext = Path.GetExtension(path).ToLowerInvariant();
            bool runnable = ext is ".cmd" or ".bat" or ".ps1" or ".exe" or ".vbs" or ".js";
            if (!runnable)
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true, Verb = "edit" }); return; } catch { }
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); return; } catch { }
            }
            var code = Services.AgentConfigurator.Which("code");
            if (code != null && !code.EndsWith(".ps1")) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(code, $"\"{path}\"") { UseShellExecute = code.EndsWith(".cmd"), CreateNoWindow = true });
            else System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = false });
        }
        catch (Exception ex) { Notifier.Show(Loc.T("common.error"), ex.Message, ToastKind.Error); }
    }

    public static void OpenUrl(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    public static void CopyText(string text)
    {
        var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
        dp.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
    }

    /// <summary>Stops the gateway, the server and the services, then exits. Unless <paramref name="force"/> is set and
    /// General.ConfirmExit is on, the window opens and asks first (tray Exit uses this).</summary>
    public async Task ExitAppAsync(bool force = false)
    {
        if (!force && ConfigStore.Current.General.ConfirmExit && _window != null)
        {
            ShowWindow();
            if (!await Controls.Ui.ConfirmAsync(Loc.T("exit.title"), Loc.T("exit.body"), Loc.T("exit.yes"), true)) return;
        }
        _poll?.Stop();
        UpdateService.Stop();
        UsersStore.FlushTouches();
        await GatewayHost.StopAsync();
        await Server.StopAsync();
        Server.Dispose();
        Monitor.Dispose();
        Notifier.Unregister();
        _tray?.Dispose();
        _window?.CloseForReal();
        Exit();
    }
}
