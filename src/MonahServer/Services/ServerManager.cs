using System.Diagnostics;
using System.Text;
using MonahServer.Core;

namespace MonahServer.Services;

public enum ServerState { Stopped, Starting, Running, Stopping, Crashed }

/// <summary>
/// Starts and supervises llama-server in router mode on a loopback port.
/// Only the gateway talks to it, with a random internal key that changes on every start.
/// </summary>
public sealed class ServerManager : IDisposable
{
    readonly JobObject _job = new();
    Process? _proc;
    bool _stopping;
    readonly List<DateTime> _restarts = new();
    CancellationTokenSource? _restartCts;
    string? _lastErrorLine;

    /// <summary>
    /// Hugging Face cache folder for llama-server. The router scans its cache for models at startup; the user's own
    /// cache (~/.cache/huggingface, filled by Python tools) is made of symbolic links that fail under Windows
    /// RedirectionGuard and holds models this server does not use, so llama-server gets a folder of its own.
    /// </summary>
    public static string HfCacheDir => Path.Combine(Paths.DataDir, "data", "hf-cache");
    CancellationTokenSource? _healthCts;

    public ServerState State { get; private set; } = ServerState.Stopped;
    public DateTime? StartedAt { get; private set; }
    public string? LastError { get; private set; }
    public int? Pid => _proc is { HasExited: false } p ? p.Id : null;
    public string InternalKey { get; private set; } = "";
    public string InternalBase => $"http://127.0.0.1:{ConfigStore.Current.Server.InternalPort}";
    public string LastCommandLine { get; private set; } = "";

    public event Action? StateChanged;

    static string KeyFile => Path.Combine(Paths.ConfigDir, "internal.key");

    void SetState(ServerState s)
    {
        if (State == s) return;
        var old = State;
        State = s;
        AppLog.Info("server", $"State: {old} → {s}");
        StateChanged?.Invoke();
        if (s == ServerState.Running) Notifier.Event("server.started", "Server running", "The model server is up and accepting requests.");
        if (s == ServerState.Stopped && old != ServerState.Starting) Notifier.Event("server.stopped", "Server stopped", "The model server was stopped.");
        if (s == ServerState.Crashed) Notifier.Event("server.crashed", "Server crashed", LastError ?? "llama-server exited unexpectedly.");
    }

    readonly SemaphoreSlim _placementLock = new(1, 1);
    string? _runtimePreset;
    int _generation;

    // Refresh the router's copy even when no device fits or the probe fails, so edits still reach llama.cpp.
    internal async Task<bool> RefreshPlacementAsync(string? coldModel = null)
    {
        await _placementLock.WaitAsync();
        try
        {
            if (_runtimePreset is not string dest) return false;
            var cfg = ConfigStore.Current;
            string source = cfg.Server.PresetPath;
            try
            {
                return await Task.Run(() => GpuPlacement.WriteAsync(cfg.Server.LlamaServerPath, source, dest,
                    Math.Max(cfg.Resources.ReserveMiB, cfg.Server.ModelsMemoryMarginMiB),
                    msg => AppLog.Info("placement", msg), coldModel));
            }
            catch (Exception ex)
            {
                if (coldModel != null)
                {
                    AppLog.Warn("placement", $"Keeping current plan ({ex.GetType().Name})");
                    return false;
                }
                AppLog.Warn("placement", $"Using original presets ({ex.GetType().Name})");
                File.Copy(source, dest + ".tmp", true);
                File.Move(dest + ".tmp", dest, true);
                return true;
            }
        }
        finally { _placementLock.Release(); }
    }

    string BuildArgs()
    {
        var s = ConfigStore.Current.Server;
        var sb = new StringBuilder();
        sb.Append($"--models-preset \"{_runtimePreset ?? s.PresetPath}\" ");
        sb.Append($"--models-max {Math.Max(1, s.ModelsMax)} ");
        if (s.IdleUnloadSeconds > 0) sb.Append($"--sleep-idle-seconds {s.IdleUnloadSeconds} ");
        if (s.ModelsMemoryMarginMiB > 0) sb.Append($"--models-memory-margin {s.ModelsMemoryMarginMiB} ");
        if (!s.Autoload) sb.Append("--no-models-autoload ");
        if (s.EnableMetrics) sb.Append("--metrics ");
        sb.Append($"--host 127.0.0.1 --port {s.InternalPort} ");
        sb.Append($"--api-key-file \"{KeyFile}\" ");
        sb.Append("--log-colors off ");
        sb.Append($"--log-verbosity {Math.Clamp(s.LogVerbosity, 0, 4)} ");
        if (!string.IsNullOrWhiteSpace(s.ExtraArgs)) sb.Append(s.ExtraArgs.Trim());
        return sb.ToString().Trim();
    }

    public async Task StartAsync()
    {
        _restartCts?.Cancel();      // a start replaces any automatic restart still waiting
        if (State == ServerState.Starting || _proc is { HasExited: false }) return;
        _lastErrorLine = null;
        var s = ConfigStore.Current.Server;
        LastError = null;
        if (!File.Exists(s.LlamaServerPath)) { Fail($"llama-server was not found at {s.LlamaServerPath}"); return; }
        if (!File.Exists(s.PresetPath))
        {
            // First start: an empty model list, so the router runs and models added later load on demand.
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(s.PresetPath)!);
                new PresetStore(s.PresetPath).Save();
                AppLog.Info("server", $"Created an empty model list at {s.PresetPath}");
            }
            catch (Exception ex) { Fail($"The model list was not found at {s.PresetPath} and could not be created: {ex.Message}"); return; }
        }

        _stopping = false;
        int generation = Interlocked.Increment(ref _generation);
        SetState(ServerState.Starting);
        _runtimePreset = null;
        string runtime = Path.Combine(Paths.ConfigDir, "router.runtime.ini");
        if (ConfigStore.Current.Hardware.AutoGpuPlacement && string.IsNullOrWhiteSpace(s.ExtraArgs)
            && !string.Equals(s.PresetPath, runtime, StringComparison.OrdinalIgnoreCase))
        {
            _runtimePreset = runtime;
            try { await RefreshPlacementAsync(); }
            catch (Exception ex)
            {
                if (generation != _generation) return;
                _runtimePreset = null;
                AppLog.Warn("placement", $"Runtime copy unavailable ({ex.GetType().Name})");
            }
            if (generation != _generation) return;
        }
        try
        {
            InternalKey = Secrets.NewInternalKey();
            File.WriteAllText(KeyFile, InternalKey);
        }
        catch (Exception ex) { Fail(ex.Message); return; }
        var args = BuildArgs();
        LastCommandLine = $"\"{s.LlamaServerPath}\" {args}";
        AppLog.Info("server", "Starting: llama-server " + args);

        var psi = new ProcessStartInfo(s.LlamaServerPath, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(s.LlamaServerPath)!,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        try { Directory.CreateDirectory(HfCacheDir); } catch { }
        psi.Environment["HF_HUB_CACHE"] = HfCacheDir;
        try
        {
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            p.OutputDataReceived += (_, e) => { if (e.Data != null) OnLine(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) OnLine(e.Data); };
            p.Exited += OnExited;
            p.Start();
            _job.Assign(p.Handle);
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            _proc = p;
            StartedAt = DateTime.Now;
            _healthCts?.Cancel();
            _healthCts = new CancellationTokenSource();
            _ = WaitHealthyAsync(_healthCts.Token);
        }
        catch (Exception ex) { Fail("llama-server could not start: " + ex.Message); }
    }

    void Fail(string msg)
    {
        LastError = msg;
        AppLog.Error("server", msg);
        SetState(ServerState.Crashed);
    }

    /// <summary>Watches llama-server output for model events worth a notification.</summary>
    void OnLine(string line)
    {
        AppLog.Server(line);
        // llama.cpp error lines look like "0.00.190.401 E srv  ...": keep the last one to explain a crash
        if (System.Text.RegularExpressions.Regex.IsMatch(line, @"^\s*[\d.]+ E ")) _lastErrorLine = line.Trim();
        if (line.Contains("failed to load model", StringComparison.OrdinalIgnoreCase) || line.Contains("exited with status", StringComparison.OrdinalIgnoreCase) && !_stopping)
            Notifier.Event("model.failed", "Model failed", line.Length > 180 ? line[..180] : line);
    }

    async Task WaitHealthyAsync(CancellationToken ct)
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };
        for (int i = 0; i < 180 && !ct.IsCancellationRequested; i++)
        {
            try
            {
                var r = await http.GetAsync($"{InternalBase}/health", ct);
                if (r.IsSuccessStatusCode)
                {
                    if (State == ServerState.Starting) SetState(ServerState.Running);
                    return;
                }
            }
            catch { }
            try { await Task.Delay(1000, ct); } catch { return; }
        }
    }

    void OnExited(object? sender, EventArgs e)
    {
        int code = -1;
        try { code = _proc?.ExitCode ?? -1; } catch { }
        AppLog.Info("server", $"llama-server exited (code {code})");
        StartedAt = null;
        if (_stopping) { SetState(ServerState.Stopped); return; }
        LastError = _lastErrorLine is { } why
            ? $"llama-server exited (code {code}): {System.Text.RegularExpressions.Regex.Replace(why, @"^[\d.]+ E \w+\s+", "")}"
            : $"llama-server exited unexpectedly (code {code})";
        SetState(ServerState.Crashed);

        var cfg = ConfigStore.Current;
        if (!cfg.General.AutoRestartServer) return;
        _restarts.RemoveAll(t => t < DateTime.Now.AddMinutes(-10));
        if (_restarts.Count >= cfg.Server.RestartLimitPer10Min)
        {
            AppLog.Error("server", $"{_restarts.Count} crashes in 10 minutes; automatic restart is paused. Check the log.");
            return;
        }
        _restarts.Add(DateTime.Now);
        AppLog.Warn("server", "Restarting in 5 s…");
        var cts = _restartCts = new CancellationTokenSource();
        Task.Delay(5000, cts.Token).ContinueWith(t => { if (!t.IsCanceled && !_stopping) _ = StartAsync(); });
    }

    public async Task StopAsync()
    {
        Interlocked.Increment(ref _generation);
        _stopping = true;
        _healthCts?.Cancel();
        var p = _proc;
        if (p == null || p.HasExited) { SetState(ServerState.Stopped); return; }
        SetState(ServerState.Stopping);
        try { p.Kill(entireProcessTree: true); } catch { }
        await Task.Run(() => p.WaitForExit(15000));
        SetState(ServerState.Stopped);
    }

    public async Task RestartAsync()
    {
        await StopAsync();
        await Task.Delay(1200);
        await StartAsync();
    }

    public void Dispose()
    {
        Interlocked.Increment(ref _generation);
        _stopping = true;
        try { if (_proc is { HasExited: false }) _proc.Kill(true); } catch { }
        _job.Dispose();
    }
}
