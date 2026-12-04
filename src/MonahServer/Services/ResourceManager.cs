using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using MonahServer.Core;
using MonahServer.Services.Comfy;

namespace MonahServer.Services;

/// <summary>One entry in the resource manager's decision log.</summary>
public sealed record ResourceEvent(DateTime Time, string Kind, string Text);

/// <summary>What the resource manager knows about one model or workload.</summary>
public sealed class ResourceUsage
{
    /// <summary>Model id (llama.cpp preset, ComfyUI workflow or speech model).</summary>
    public required string Id { get; init; }
    /// <summary>llm, comfy or speech.</summary>
    public required string Kind { get; init; }
    /// <summary>Requests running now.</summary>
    public int InFlight;
    /// <summary>Requests waiting for memory or their turn.</summary>
    public int Waiting;
    /// <summary>Last time a request used it.</summary>
    public DateTime LastUsed { get; set; } = DateTime.MinValue;
    /// <summary>Requests served since the app started.</summary>
    public long Served;
    /// <summary>VRAM (MiB) it needs: learned from real loads and jobs, else estimated.</summary>
    public double FootprintMiB { get; set; }
    /// <summary>True when <see cref="FootprintMiB"/> was measured, not estimated.</summary>
    public bool Measured { get; set; }
}

/// <summary>A GPU's memory, freshly measured.</summary>
public sealed record VramInfo(int Index, string Name, double UsedMiB, double TotalMiB)
{
    public double FreeMiB => Math.Max(0, TotalMiB - UsedMiB);
}

/// <summary>
/// Smart memory and model management, in the spirit of ComfyUI's model management but across processes:
/// llama.cpp models (through the router), ComfyUI jobs and speech models share the GPUs and the CPU.
/// <list type="bullet">
/// <item>Before a model loads or a ComfyUI job starts, it measures free VRAM (nvidia-smi) against the footprint the
/// workload needs (learned from earlier loads and job peaks, else estimated from file sizes).</item>
/// <item>If there is not enough room it frees ComfyUI's cache, then unloads idle, unpinned llama.cpp models, least
/// recently used first; models serving requests are never unloaded.</item>
/// <item>ComfyUI jobs run one at a time; models unloaded for a job are loaded again afterwards (optional).</item>
/// <item>Policies: auto, exclusive (one GPU workload at a time), manual (no automatic unloading).</item>
/// </list>
/// Every request that needs a model holds a lease while it runs, so the manager knows what is busy.
/// </summary>
public static class ResourceManager
{
    static readonly ConcurrentDictionary<string, ResourceUsage> Usage = new(StringComparer.OrdinalIgnoreCase);
    static readonly SemaphoreSlim Arrange = new(1, 1);
    static SemaphoreSlim _comfy = new(1, 1);
    static int _comfyLimit = 1;
    static readonly ConcurrentDictionary<string, SemaphoreSlim> SpeechGates = new(StringComparer.OrdinalIgnoreCase);
    static readonly List<ResourceEvent> _log = new();
    static readonly List<string> _restoreAfterJobs = new();
    static int _comfyWaiting;
    static Dictionary<string, double> _footprints = new(StringComparer.OrdinalIgnoreCase);
    static bool _loaded;

    static ResourcesConfig Cfg => ConfigStore.Current.Resources;
    static string FootprintFile => Path.Combine(Paths.DataDir, "data", "footprints.json");

    /// <summary>Raised when usage, the log or decisions change (UI refresh).</summary>
    public static event Action? Changed;

    /// <summary>Recent decisions, newest last.</summary>
    public static List<ResourceEvent> Log { get { lock (_log) return _log.ToList(); } }

    /// <summary>All known models and workloads.</summary>
    public static List<ResourceUsage> All => Usage.Values.OrderBy(u => u.Kind).ThenBy(u => u.Id).ToList();

    /// <summary>The ComfyUI job running now (workflow id), if any.</summary>
    public static string? ComfyJob { get; private set; }

    /// <summary>ComfyUI jobs waiting for their turn.</summary>
    public static int ComfyWaiting => _comfyWaiting;

    static void Note(string kind, string text)
    {
        lock (_log)
        {
            _log.Add(new ResourceEvent(DateTime.Now, kind, text));
            if (_log.Count > 300) _log.RemoveRange(0, _log.Count - 300);
        }
        AppLog.Info("resources", text);
        Changed?.Invoke();
    }

    /// <summary>Usage entry for a model, created on first use.</summary>
    public static ResourceUsage Get(string id, string kind)
    {
        EnsureLoaded();
        return Usage.GetOrAdd(kind + ":" + id, _ =>
        {
            var u = new ResourceUsage { Id = id, Kind = kind };
            if (_footprints.TryGetValue(kind + ":" + id, out var f)) { u.FootprintMiB = f; u.Measured = true; }
            return u;
        });
    }

    static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (File.Exists(FootprintFile))
                _footprints = JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(FootprintFile)) is { } d
                    ? new Dictionary<string, double>(d, StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) { AppLog.Warn("resources", "footprints.json: " + ex.Message); }
    }

    static void Learn(ResourceUsage u, double mib)
    {
        if (mib < 64) return;
        // smooth repeated measurements, but follow growth quickly (a bigger image or context)
        u.FootprintMiB = u.Measured ? Math.Max(mib, u.FootprintMiB * 0.7 + mib * 0.3) : mib;
        u.Measured = true;
        lock (_footprints)
        {
            _footprints[u.Kind + ":" + u.Id] = Math.Round(u.FootprintMiB);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FootprintFile)!);
                File.WriteAllText(FootprintFile, JsonSerializer.Serialize(_footprints, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }
    }

    /// <summary>Forgets learned footprints (they are measured again on the next loads).</summary>
    public static void ResetFootprints()
    {
        lock (_footprints) { _footprints.Clear(); try { File.Delete(FootprintFile); } catch { } }
        foreach (var u in Usage.Values) { u.Measured = false; u.FootprintMiB = 0; }
        Note("info", Loc.T("res.footprintsReset"));
    }

    // ------------------------------------------------------------------ measuring

    /// <summary>Current VRAM of every NVIDIA GPU (runs nvidia-smi once; falls back to the monitor's last sample).</summary>
    public static async Task<List<VramInfo>> VramAsync()
    {
        try
        {
            var psi = new ProcessStartInfo("nvidia-smi", "--query-gpu=index,name,memory.used,memory.total --format=csv,noheader,nounits")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using var p = Process.Start(psi)!;
            var text = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            var list = new List<VramInfo>();
            foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var c = line.Split(',').Select(x => x.Trim()).ToArray();
                if (c.Length >= 4 && int.TryParse(c[0], out var i) && double.TryParse(c[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var used) &&
                    double.TryParse(c[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var total))
                    list.Add(new VramInfo(i, c[1], used, total));
            }
            if (list.Count > 0) return list;
        }
        catch { }
        return App.Current?.Monitor?.Gpus.Select(g => new VramInfo(g.Index, g.Name, g.MemUsedMiB, g.MemTotalMiB)).ToList() ?? new();
    }

    /// <summary>Free VRAM across all GPUs minus the per-GPU reserve.</summary>
    public static async Task<double> FreeMiBAsync()
    {
        var v = await VramAsync();
        return v.Sum(g => Math.Max(0, g.FreeMiB - Cfg.ReserveMiB));
    }

    /// <summary>Estimated VRAM of a llama.cpp model before it has been measured: weights (all GGUF parts and the projector) plus 15% and 1 GiB for context.</summary>
    public static double EstimateLlmMiB(string id)
    {
        try
        {
            var p = App.Current.Presets.Find(id);
            if (p == null) return 4096;
            long bytes = 0;
            var model = p.ModelPath;
            if (File.Exists(model))
            {
                var stem = System.Text.RegularExpressions.Regex.Replace(Path.GetFileName(model), @"-\d{5}-of-\d{5}\.gguf$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                bytes += Directory.GetFiles(Path.GetDirectoryName(model)!, "*.gguf").Where(f => Path.GetFileName(f).StartsWith(stem, StringComparison.OrdinalIgnoreCase) && !f.Contains("mmproj", StringComparison.OrdinalIgnoreCase))
                    .Sum(f => new FileInfo(f).Length);
            }
            if (p.MmprojPath is { } mm && File.Exists(mm)) bytes += new FileInfo(mm).Length;
            return bytes / 1048576.0 * 1.15 + 1024;
        }
        catch { return 4096; }
    }

    static double NeedFor(ResourceUsage u) =>
        u.Measured && u.FootprintMiB > 0 ? u.FootprintMiB :
        u.Kind == "comfy" ? Cfg.ComfyJobMiB :
        u.Kind == "llm" ? EstimateLlmMiB(u.Id) : 0;

    // ------------------------------------------------------------------ router helpers

    static List<RouterModel> Models => App.Current?.LastModels ?? new();

    static bool IsLoaded(string id) => Models.FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Status is "loaded";

    static bool IsRouterModel(string id) => Models.Any(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    static bool Pinned(string id) => Cfg.Pinned.Any(p => p.Equals(id, StringComparison.OrdinalIgnoreCase));

    static async Task<bool> WaitStatusAsync(string id, string want, TimeSpan timeout, CancellationToken ct)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            await App.Current.RefreshModelsAsync();
            var st = Models.FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Status;
            if (st == want) return true;
            if (want == "loaded" && st is "unloaded" or "failed" && DateTime.UtcNow > until - timeout + TimeSpan.FromSeconds(5)) return false;
            await Task.Delay(1000, ct);
        }
        return false;
    }

    // ------------------------------------------------------------------ making room

    /// <summary>
    /// Frees VRAM until <paramref name="needMiB"/> fits: ComfyUI's cache first (when allowed), then idle unpinned llama.cpp
    /// models (least recently used first). In exclusive mode every other idle model is unloaded. Returns the models it unloaded.
    /// Call with <see cref="Arrange"/> held.
    /// </summary>
    static async Task<List<string>> MakeRoomAsync(double needMiB, string? exceptLlm, bool freeComfy, string reason, CancellationToken ct)
    {
        var unloaded = new List<string>();
        if (Cfg.Policy == "manual") return unloaded;
        bool exclusive = Cfg.Policy == "exclusive";
        double free = await FreeMiBAsync();
        if (free >= needMiB && !exclusive) return unloaded;

        if (freeComfy && ComfyJob == null && await ComfyService.IsUpAsync())
        {
            await ComfyService.FreeAsync();
            await Task.Delay(1200, ct);
            var after = await FreeMiBAsync();
            if (after > free + 256) Note("free", Loc.F("res.freedComfy", Fmt.MiB(after - free), reason));
            free = after;
            if (free >= needMiB && !exclusive) return unloaded;
        }

        var until = DateTime.UtcNow.AddSeconds(Math.Max(10, Cfg.QueueTimeoutSeconds));
        while (true)
        {
            var loaded = Models.Where(m => m.Status == "loaded" && !m.Id.Equals(exceptLlm, StringComparison.OrdinalIgnoreCase) && !Pinned(m.Id))
                .Select(m => Get(m.Id, "llm")).ToList();
            var idle = loaded.Where(u => u.InFlight == 0 && (exclusive || (DateTime.Now - u.LastUsed).TotalSeconds >= Cfg.IdleSeconds))
                .OrderBy(u => u.LastUsed).ToList();
            foreach (var u in idle)
            {
                if (free >= needMiB && !exclusive) break;
                var (ok, msg) = await App.Current.Router.UnloadAsync(u.Id);
                if (!ok) { AppLog.Warn("resources", $"Unload {u.Id}: {msg}"); continue; }
                await WaitStatusAsync(u.Id, "unloaded", TimeSpan.FromSeconds(30), ct);
                await Task.Delay(800, ct);
                var after = await FreeMiBAsync();
                if (!u.Measured && after - free > 256) Learn(u, after - free);
                Note("unload", Loc.F("res.unloaded", u.Id, Fmt.MiB(after - free), reason));
                Notifier.Event("model.evicted", "Model unloaded for memory", Loc.F("res.unloaded", u.Id, Fmt.MiB(after - free), reason));
                free = after;
                unloaded.Add(u.Id);
            }
            if (free >= needMiB && !exclusive) return unloaded;
            // still short: wait for busy (or recently used) models to become idle, unless only pinned ones are left
            var busy = Models.Where(m => m.Status == "loaded" && !m.Id.Equals(exceptLlm, StringComparison.OrdinalIgnoreCase) && !Pinned(m.Id)).ToList();
            if (busy.Count == 0 || exclusive && busy.All(m => Get(m.Id, "llm").InFlight == 0))
            {
                if (free < needMiB)
                    Note("warn", Loc.F("res.shortAnyway", Fmt.MiB(needMiB), Fmt.MiB(free), reason));
                return unloaded;
            }
            if (DateTime.UtcNow > until)
            {
                Note("warn", Loc.F("res.timeout", reason));
                throw new ResourceBusyException(Loc.F("res.timeout", reason));
            }
            await Task.Delay(1000, ct);
            free = await FreeMiBAsync();
        }
    }

    // ------------------------------------------------------------------ leases

    sealed class Lease(Action release) : IDisposable
    {
        int _done;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) release(); }
    }

    /// <summary>
    /// Holds a llama.cpp model for one request: loads it first (making room as needed) when it is not loaded.
    /// Unknown model names (not in the router) pass through untouched.
    /// </summary>
    public static async Task<IDisposable> AcquireLlmAsync(string model, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(model) || !IsRouterModel(model)) return new Lease(() => { });
        var u = Get(model, "llm");
        Interlocked.Increment(ref u.InFlight);
        u.LastUsed = DateTime.Now;
        try
        {
            if (!IsLoaded(model) && Cfg.Policy != "manual") await LoadCoreAsync(u, "request", ct);
        }
        catch
        {
            Interlocked.Decrement(ref u.InFlight);
            throw;
        }
        Changed?.Invoke();
        return new Lease(() =>
        {
            Interlocked.Decrement(ref u.InFlight);
            Interlocked.Increment(ref u.Served);
            u.LastUsed = DateTime.Now;
            Changed?.Invoke();
        });
    }

    /// <summary>Loads a llama.cpp model the managed way (used by the app's Load buttons and the tray).</summary>
    public static async Task<(bool ok, string message)> LoadAsync(string model, CancellationToken ct = default)
    {
        var u = Get(model, "llm");
        u.LastUsed = DateTime.Now;
        if (Cfg.Policy == "manual") return await App.Current.Router.LoadAsync(model);
        try { await LoadCoreAsync(u, "manual", ct); return (true, ""); }
        catch (Exception ex) { return (false, ex.Message); }
    }

    static async Task LoadCoreAsync(ResourceUsage u, string why, CancellationToken ct)
    {
        Interlocked.Increment(ref u.Waiting);
        Changed?.Invoke();
        bool held = false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(10, Cfg.QueueTimeoutSeconds)));
            try { await Arrange.WaitAsync(timeout.Token); held = true; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new ResourceBusyException(Loc.F("res.timeout", u.Id)); }
            if (IsLoaded(u.Id)) return;
            var need = NeedFor(u);
            await MakeRoomAsync(need, u.Id, Cfg.FreeComfyForModels, u.Id, ct);
            // A sleeping model (llama-server --sleep-idle-seconds) wakes on its next request, and /models/load does not
            // wake it: waiting here for "loaded" would hold that very request back until it times out.
            if (Models.FirstOrDefault(m => m.Id.Equals(u.Id, StringComparison.OrdinalIgnoreCase))?.Status is "sleeping")
            {
                Note("load", Loc.F("res.loading", u.Id, Fmt.MiB(need), u.Measured ? Loc.T("res.measured") : Loc.T("res.estimated")));
                return;
            }
            var before = await FreeMiBAsync();
            Note("load", Loc.F("res.loading", u.Id, Fmt.MiB(need), u.Measured ? Loc.T("res.measured") : Loc.T("res.estimated")));
            var (ok, msg) = await App.Current.Router.LoadAsync(u.Id);
            if (!ok && !msg.Contains("already", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"Could not load '{u.Id}': {msg}");
            if (!await WaitStatusAsync(u.Id, "loaded", TimeSpan.FromMinutes(10), ct))
                throw new InvalidOperationException($"'{u.Id}' did not finish loading. See Logs.");
            await Task.Delay(500, ct);
            var after = await FreeMiBAsync();
            Learn(u, before - after);
            Note("loaded", Loc.F("res.loaded", u.Id, Fmt.MiB(Math.Max(0, before - after))));
        }
        finally
        {
            Interlocked.Decrement(ref u.Waiting);
            if (held) Arrange.Release();
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Holds the GPU for one ComfyUI job: waits for its turn, makes room for the workflow's learned peak and, when the
    /// lease ends, measures the peak, frees ComfyUI's VRAM and loads again the models it unloaded (if configured).
    /// </summary>
    public static async Task<IDisposable> AcquireComfyAsync(string workflow, CancellationToken ct)
    {
        if (_comfyLimit != Math.Max(1, Cfg.ComfyConcurrent)) { _comfyLimit = Math.Max(1, Cfg.ComfyConcurrent); _comfy = new SemaphoreSlim(_comfyLimit, _comfyLimit); }
        var gate = _comfy;
        var u = Get(workflow, "comfy");
        bool gateHeld = false, arrangeHeld = false;

        // 1. wait for the turn (counters change exactly once, whatever happens)
        Interlocked.Increment(ref u.Waiting);
        Interlocked.Increment(ref _comfyWaiting);
        Changed?.Invoke();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(10, Cfg.QueueTimeoutSeconds)));
            await gate.WaitAsync(timeout.Token); gateHeld = true;
            await Arrange.WaitAsync(timeout.Token); arrangeHeld = true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            if (arrangeHeld) Arrange.Release();
            if (gateHeld) gate.Release();
            throw new ResourceBusyException(Loc.F("res.timeout", workflow));
        }
        catch
        {
            if (arrangeHeld) Arrange.Release();
            if (gateHeld) gate.Release();
            throw;
        }
        finally
        {
            Interlocked.Decrement(ref u.Waiting);
            Interlocked.Decrement(ref _comfyWaiting);
            Changed?.Invoke();
        }

        // 2. make room, then hand both locks to the lease
        double baseline;
        try
        {
            var unloaded = await MakeRoomAsync(NeedFor(u), null, false, workflow, ct);
            lock (_restoreAfterJobs) foreach (var m in unloaded) if (!_restoreAfterJobs.Contains(m)) _restoreAfterJobs.Add(m);
            baseline = (await VramAsync()).Sum(g => g.UsedMiB);
        }
        catch
        {
            Arrange.Release();
            gate.Release();
            throw;
        }
        ComfyJob = workflow;
        Interlocked.Increment(ref u.InFlight);
        u.LastUsed = DateTime.Now;
        Note("job", Loc.F("res.jobStart", workflow, Fmt.MiB(NeedFor(u))));

        // sample the job's peak VRAM while it runs
        var stop = new CancellationTokenSource();
        double peak = baseline;
        var sampler = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try { peak = Math.Max(peak, (await VramAsync()).Sum(g => g.UsedMiB)); await Task.Delay(1000, stop.Token); }
                catch { break; }
            }
        });

        return new Lease(() =>
        {
            stop.Cancel();
            try { sampler.Wait(2000); } catch { }
            Interlocked.Decrement(ref u.InFlight);
            Interlocked.Increment(ref u.Served);
            u.LastUsed = DateTime.Now;
            if (peak - baseline > 256) Learn(u, peak - baseline);
            ComfyJob = null;
            Note("job", Loc.F("res.jobDone", workflow, Fmt.MiB(Math.Max(0, peak - baseline))));
            _ = Task.Run(async () =>
            {
                try
                {
                    // when another job is waiting, keep the room and restore after the last one
                    if (Cfg.RestoreAfterJob && Volatile.Read(ref _comfyWaiting) == 0)
                    {
                        List<string> restore;
                        lock (_restoreAfterJobs) { restore = _restoreAfterJobs.ToList(); _restoreAfterJobs.Clear(); }
                        if (restore.Count > 0)
                        {
                            await ComfyService.FreeAsync();
                            await Task.Delay(1000);
                            foreach (var m in restore)
                            {
                                Note("restore", Loc.F("res.restoring", m));
                                var (ok, msg) = await App.Current.Router.LoadAsync(m);
                                if (ok) await WaitStatusAsync(m, "loaded", TimeSpan.FromMinutes(10), CancellationToken.None);
                                else AppLog.Warn("resources", $"Restore {m}: {msg}");
                            }
                        }
                    }
                }
                catch (Exception ex) { AppLog.Warn("resources", "restore: " + ex.Message); }
                finally
                {
                    Arrange.Release();
                    gate.Release();
                    Changed?.Invoke();
                }
            });
        });
    }

    /// <summary>Holds a speech model for one request: at most SpeechRuntime.MaxConcurrent at a time per model; the rest wait.</summary>
    public static async Task<IDisposable> AcquireSpeechAsync(string model, CancellationToken ct)
    {
        var u = Get(model, "speech");
        var gate = SpeechGates.GetOrAdd(model, _ => new SemaphoreSlim(Math.Max(1, ConfigStore.Current.Integrations.Speech.MaxConcurrent)));
        Interlocked.Increment(ref u.Waiting);
        Changed?.Invoke();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(10, Cfg.QueueTimeoutSeconds)));
            try { await gate.WaitAsync(timeout.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new ResourceBusyException(Loc.F("res.timeout", model)); }
        }
        finally { Interlocked.Decrement(ref u.Waiting); }
        Interlocked.Increment(ref u.InFlight);
        u.LastUsed = DateTime.Now;
        Changed?.Invoke();
        return new Lease(() =>
        {
            Interlocked.Decrement(ref u.InFlight);
            Interlocked.Increment(ref u.Served);
            u.LastUsed = DateTime.Now;
            gate.Release();
            Changed?.Invoke();
        });
    }

    /// <summary>Unloads every idle unpinned llama.cpp model and frees ComfyUI's VRAM now.</summary>
    public static async Task FreeAllIdleAsync()
    {
        await Arrange.WaitAsync();
        try
        {
            if (ComfyJob == null) await ComfyService.FreeAsync();
            foreach (var m in Models.Where(m => m.Status == "loaded" && !Pinned(m.Id)).ToList())
            {
                if (Get(m.Id, "llm").InFlight > 0) continue;
                var (ok, _) = await App.Current.Router.UnloadAsync(m.Id);
                if (ok) Note("unload", Loc.F("res.unloaded", m.Id, "", Loc.T("res.byYou")));
            }
            await App.Current.RefreshModelsAsync();
        }
        finally { Arrange.Release(); }
    }
}

/// <summary>Thrown when a request waited too long for memory or its turn (the gateway answers 503).</summary>
public sealed class ResourceBusyException(string message) : Exception(message);
