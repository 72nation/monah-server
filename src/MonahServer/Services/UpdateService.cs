using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using MonahServer.Core;
using MonahServer.Gateway;

namespace MonahServer.Services;

/// <summary>A component the update service manages, with its installed and newest versions.</summary>
public sealed class ComponentState
{
    /// <summary>app, llama, ffmpeg, driver, comfy, speech.</summary>
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Installed { get; set; } = "";
    public string Latest { get; set; } = "";
    /// <summary>Where it lives.</summary>
    public string Location { get; set; } = "";
    /// <summary>ok, update, missing, installing, error, manual, unknown.</summary>
    public string State { get; set; } = "unknown";
    public string? Message { get; set; }
    /// <summary>0..1 while installing.</summary>
    public double Progress { get; set; }
    /// <summary>True when this app can install or update it.</summary>
    public bool Managed { get; set; }
    public bool UpdateAvailable => State == "update";
}

/// <summary>
/// Keeps Monah Server and its components current:
/// <list type="bullet">
/// <item>App: GitHub releases of Updates.AppRepo; the installer runs silently and restarts the app.</item>
/// <item>llama.cpp: the newest ggml-org build for this GPU (CUDA 13.5, CUDA 12.4, Vulkan or CPU); the old build is kept
/// as a backup and restored if the new one does not start.</item>
/// <item>ffmpeg: the gyan.dev release build, for the copy Monah Server installed.</item>
/// <item>NVIDIA driver, ComfyUI Desktop and the speech runtime are reported (they update themselves or ship with the app).</item>
/// </list>
/// Updates install only while nothing is running (Updates.OnlyWhenIdle).
/// </summary>
public static class UpdateService
{
    static readonly HttpClient Http = CreateHttp();
    static Timer? _timer;
    static int _ticking;
    static DateTime _lastWatch = DateTime.MinValue;
    static string? _releasesEtag, _releasesBody;
    static readonly SemaphoreSlim Busy = new(1, 1);

    static HttpClient CreateHttp()
    {
        var h = Net.Client(TimeSpan.FromMinutes(30));
        h.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return h;
    }

    static UpdatesConfig Cfg => ConfigStore.Current.Updates;

    /// <summary>Component states from the last check.</summary>
    public static List<ComponentState> Components { get; } = new()
    {
        new() { Id = "app", Name = "Monah Server", Managed = true },
        new() { Id = "llama", Name = "llama.cpp", Managed = true },
        new() { Id = "ffmpeg", Name = "ffmpeg" },
        new() { Id = "driver", Name = "NVIDIA driver" },
        new() { Id = "comfy", Name = "ComfyUI Desktop" },
        new() { Id = "speech", Name = "Speech runtime (sherpa-onnx)" },
    };

    /// <summary>Raised when a check or an install changes a component's state.</summary>
    public static event Action? Changed;

    static ComponentState C(string id) => Components.First(c => c.Id == id);

    /// <summary>Starts the periodic check (first one 90 seconds after startup).</summary>
    public static void Start()
    {
        _timer?.Dispose();
        _timer = new Timer(async _ =>
        {
            if (!Cfg.AutoCheck || Interlocked.Exchange(ref _ticking, 1) == 1) return;
            try
            {
                if (Cfg.LastCheck is not DateTime last || DateTime.Now - last >= TimeSpan.FromHours(Math.Max(1, Cfg.CheckIntervalHours)) || Cfg.KnownLatest.Count == 0)
                {
                    _lastWatch = DateTime.Now;
                    await CheckAsync();
                    await AutoInstallAsync();
                }
                else if (Cfg.WatchMinutes > 0 && DateTime.Now - _lastWatch >= TimeSpan.FromMinutes(Cfg.WatchMinutes))
                {
                    _lastWatch = DateTime.Now;
                    await WatchAppAsync();
                }
            }
            catch (Exception ex) { AppLog.Warn("updates", ex.Message); }
            finally { Interlocked.Exchange(ref _ticking, 0); }
        }, null, TimeSpan.FromSeconds(90), TimeSpan.FromMinutes(1));
        _ = Task.Run(ScanLocalAsync);
        _ = Task.Run(ResumePendingAsync);
    }

    /// <summary>An app update that was cut off (app closed, PC restarted, network lost) continues by itself a few
    /// seconds after startup; the partial download is kept, so only the missing part is fetched.</summary>
    static async Task ResumePendingAsync()
    {
        var pending = Cfg.PendingApp;
        if (pending.Length == 0) { CleanUpdateDir(); return; }
        if (!Version.TryParse(pending, out var pv) || pv <= Version.Parse(App.Version))
        {
            // the update installed: this is the new version
            Cfg.PendingApp = "";
            ConfigStore.Save();
            CleanUpdateDir();
            Notifier.Show(Loc.F("upd.updatedTo", App.Version), "", ToastKind.Success);
            return;
        }
        await Task.Delay(TimeSpan.FromSeconds(8));
        AppLog.Info("updates", $"Resuming the interrupted update to {pending}");
        Notifier.Show(Loc.T("upd.resuming"), pending, ToastKind.Info);
        await Safe(() => CheckAppAsync(true));
        if (C("app").UpdateAvailable) await InstallAppAsync();
        else { Cfg.PendingApp = ""; ConfigStore.Save(); }
    }

    /// <summary>Fills in installed versions and states without the network, using the newest versions found by the
    /// last online check (Updates.KnownLatest). Runs at startup so the Updates card is right before the first check.</summary>
    public static async Task ScanLocalAsync()
    {
        await Task.WhenAll(Safe(() => CheckAppAsync(false)), Safe(() => CheckLlamaAsync(false)), Safe(() => CheckFfmpegAsync(false)), Safe(CheckDriverAsync), Safe(CheckOthersAsync));
        Changed?.Invoke();
    }

    static string Known(string id) => Cfg.KnownLatest.TryGetValue(id, out var v) ? v : "";

    /// <summary>Stops the periodic check.</summary>
    public static void Stop() { _timer?.Dispose(); _timer = null; }

    // ------------------------------------------------------------------ checking

    /// <summary>Quick check for a new Monah Server release (every Updates.WatchMinutes). A release found here installs
    /// right away when app updates install automatically; while the server is busy it is retried at the next watch.
    /// The release list is fetched with its ETag, so an unchanged list costs GitHub almost nothing.</summary>
    static async Task WatchAppAsync()
    {
        var c = C("app");
        var before = c.Latest;
        await CheckAppAsync(true);
        if (!c.UpdateAvailable) return;
        if (c.Latest != before)
        {
            Cfg.KnownLatest["app"] = c.Latest;
            ConfigStore.Save();
            AppLog.Info("updates", $"New release: Monah Server {c.Latest}");
            Changed?.Invoke();
        }
        if (!Cfg.AutoInstallApp || Skipped("app")) return;
        if (Cfg.OnlyWhenIdle && !Idle) { AppLog.Debug("updates", "Busy: the app update waits for the next watch"); return; }
        await InstallAppAsync();
    }

    /// <summary>The release list of Updates.AppRepo; reuses the last answer when GitHub replies 304 Not Modified.</summary>
    static async Task<string> ReleasesJsonAsync()
    {
        var url = $"https://api.github.com/repos/{Cfg.AppRepo}/releases?per_page=15";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (_releasesEtag != null && _releasesBody != null) req.Headers.TryAddWithoutValidation("If-None-Match", _releasesEtag);
        using var res = await Http.SendAsync(req);
        if (res.StatusCode == System.Net.HttpStatusCode.NotModified && _releasesBody != null) return _releasesBody;
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadAsStringAsync();
        _releasesEtag = res.Headers.ETag?.ToString();
        _releasesBody = body;
        return body;
    }

    /// <summary>Checks every component.</summary>
    public static async Task CheckAsync()
    {
        await Task.WhenAll(Safe(CheckAppAsync), Safe(CheckLlamaAsync), Safe(CheckFfmpegAsync), Safe(CheckDriverAsync), Safe(CheckOthersAsync));
        Cfg.LastCheck = DateTime.Now;
        foreach (var c in Components.Where(c => c.Latest.Length > 0)) Cfg.KnownLatest[c.Id] = c.Latest;
        ConfigStore.Save();
        var n = Components.Count(c => c.UpdateAvailable);
        AppLog.Info("updates", n == 0 ? "Everything is up to date" : $"{n} update(s) available: " + string.Join(", ", Components.Where(c => c.UpdateAvailable).Select(c => $"{c.Name} {c.Latest}")));
        Changed?.Invoke();
    }

    static async Task Safe(Func<Task> f)
    {
        try { await f(); }
        catch (Exception ex) { AppLog.Debug("updates", ex.Message); }
    }

    static string? _appAssetUrl, _appShaUrl;

    static async Task CheckAppAsync() => await CheckAppAsync(true);

    static async Task CheckAppAsync(bool online)
    {
        var c = C("app");
        c.Installed = App.Version;
        c.Location = AppContext.BaseDirectory;
        if (!online)
        {
            c.Latest = Known("app");
            c.State = c.Latest.Length == 0 ? "unknown" : Version.TryParse(c.Latest, out var lv) && lv > Version.Parse(c.Installed) ? "update" : "ok";
            return;
        }
        try
        {
            using var doc = JsonDocument.Parse(await ReleasesJsonAsync());
            foreach (var r in doc.RootElement.EnumerateArray())
            {
                if (r.GetProperty("draft").GetBoolean()) continue;
                if (r.GetProperty("prerelease").GetBoolean() && Cfg.Channel != "beta") continue;
                var tag = r.GetProperty("tag_name").GetString() ?? "";
                if (!Version.TryParse(tag.TrimStart('v', 'V').Split('-')[0], out var v)) continue;
                var assets = r.GetProperty("assets").EnumerateArray().Select(a => (name: a.GetProperty("name").GetString() ?? "", url: a.GetProperty("browser_download_url").GetString() ?? "")).ToList();
                // the regular installer, not the Microsoft Store build (MonahServer-x.y.z-Store-Setup.exe)
                var exe = assets.FirstOrDefault(a => a.name.EndsWith("-Setup.exe", StringComparison.OrdinalIgnoreCase) && !a.name.Contains("-Store-", StringComparison.OrdinalIgnoreCase));
                if (exe.url == null) continue;
                c.Latest = v.ToString(3);
                _appAssetUrl = exe.url;
                _appShaUrl = assets.FirstOrDefault(a => a.name.Equals(exe.name + ".sha256", StringComparison.OrdinalIgnoreCase)).url;
                break;
            }
            c.State = c.Latest.Length > 0 && Version.Parse(c.Latest) > Version.Parse(c.Installed) ? "update" : "ok";
            c.Message = c.Latest.Length == 0 ? Loc.T("upd.noReleases") : null;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            c.State = "ok";
            c.Message = Loc.T("upd.noReleases");
        }
    }

    // ---- llama.cpp

    static string LlamaDir => Path.GetDirectoryName(ConfigStore.Current.Server.LlamaServerPath) ?? Path.Combine(Paths.DataDir, "llama.cpp");

    /// <summary>The build number of the installed llama-server (from --version), or null.</summary>
    public static async Task<int?> LlamaBuildAsync()
    {
        var exe = ConfigStore.Current.Server.LlamaServerPath;
        if (!File.Exists(exe)) return null;
        var text = await RunAsync(exe, "--version");
        var m = Regex.Match(text, @"build (\d+)");
        return m.Success ? int.Parse(m.Groups[1].Value) : null;
    }

    /// <summary>The llama.cpp build variant for this PC: what is installed, else chosen from the GPU and driver.</summary>
    public static async Task<string> LlamaVariantAsync()
    {
        if (Cfg.LlamaVariant != "auto") return Cfg.LlamaVariant;
        var dir = LlamaDir;
        if (Directory.Exists(dir))
        {
            if (File.Exists(Path.Combine(dir, "cudart64_13.dll"))) return "cuda-13.5";
            if (File.Exists(Path.Combine(dir, "cudart64_12.dll"))) return "cuda-12.4";
            if (File.Exists(Path.Combine(dir, "ggml-vulkan.dll"))) return "vulkan";
            if (File.Exists(Path.Combine(dir, "ggml-cuda.dll"))) return "cuda-13.5";
        }
        var hw = await Hardware.DetectAsync();
        return hw.RecommendedLlamaVariant;
    }

    static (string tag, string zip, string? cudart, long size)? _llamaLatest;

    static async Task CheckLlamaAsync() => await CheckLlamaAsync(true);

    static async Task CheckLlamaAsync(bool online)
    {
        var c = C("llama");
        c.Location = LlamaDir;
        var build = await LlamaBuildAsync();
        c.Installed = build is int b ? "b" + b : "";
        if (!online)
        {
            c.Latest = Known("llama");
            var m = Regex.Match(c.Latest, @"^b(\d+)");
            c.State = build == null ? "missing" : m.Success && int.Parse(m.Groups[1].Value) > build ? "update" : c.Latest.Length > 0 ? "ok" : "unknown";
            c.Message = build == null ? Loc.T("upd.llamaMissing") : null;
            return;
        }
        var variant = await LlamaVariantAsync();
        using var doc = JsonDocument.Parse(await Http.GetStringAsync("https://api.github.com/repos/ggml-org/llama.cpp/releases?per_page=10"));
        foreach (var r in doc.RootElement.EnumerateArray())
        {
            var tag = r.GetProperty("tag_name").GetString() ?? "";
            if (!Regex.IsMatch(tag, @"^b\d+$")) continue;
            var assets = r.GetProperty("assets").EnumerateArray().Select(a => (name: a.GetProperty("name").GetString() ?? "", url: a.GetProperty("browser_download_url").GetString() ?? "", size: a.GetProperty("size").GetInt64())).ToList();
            var zip = assets.FirstOrDefault(a => a.name == $"llama-{tag}-bin-win-{variant}-x64.zip");
            if (zip.url == null) continue;
            var cudart = variant.StartsWith("cuda") ? assets.FirstOrDefault(a => a.name == $"cudart-llama-bin-win-{variant}-x64.zip").url : null;
            _llamaLatest = (tag, zip.url, cudart, zip.size);
            c.Latest = tag + " · " + variant;
            break;
        }
        int latest = _llamaLatest is { } l ? int.Parse(l.tag[1..]) : 0;
        c.State = build == null ? "missing" : latest > build ? "update" : "ok";
        c.Message = build == null ? Loc.T("upd.llamaMissing") : null;
    }

    // ---- ffmpeg

    static string ManagedFfmpegDir => Path.Combine(Paths.DataDir, "tools", "ffmpeg");

    static async Task CheckFfmpegAsync() => await CheckFfmpegAsync(true);

    static async Task CheckFfmpegAsync(bool online)
    {
        var c = C("ffmpeg");
        var exe = Speech.Audio.Ffmpeg;
        c.Location = exe != null ? Path.GetDirectoryName(exe)! : "";
        c.Managed = exe == null || exe.StartsWith(ManagedFfmpegDir, StringComparison.OrdinalIgnoreCase);
        c.Installed = exe != null ? Regex.Match(await RunAsync(exe, "-version"), @"ffmpeg version (\S+)").Groups[1].Value : "";
        if (online) { try { c.Latest = (await Http.GetStringAsync("https://www.gyan.dev/ffmpeg/builds/release-version")).Trim(); } catch { } }
        else c.Latest = Known("ffmpeg");
        bool newer = c.Latest.Length > 0 && c.Installed.Length > 0 && !c.Installed.StartsWith(c.Latest, StringComparison.Ordinal);
        c.State = exe == null ? "missing" : newer ? (c.Managed ? "update" : "manual") : "ok";
        c.Message = exe == null ? Loc.T("upd.ffmpegMissing") : newer && !c.Managed ? Loc.T("upd.ffmpegExternal") : null;
    }

    // ---- driver and others

    static async Task CheckDriverAsync()
    {
        var c = C("driver");
        var hw = await Hardware.DetectAsync();
        c.Installed = hw.NvidiaDriver ?? "";
        c.Location = string.Join(", ", hw.Gpus.Select(g => g.Name));
        c.State = hw.Gpus.Any(g => g.Vendor == "nvidia") ? (hw.NvidiaDriver == null ? "missing" : hw.DriverTooOldForCuda13 ? "manual" : "ok") : "ok";
        c.Message = hw.NvidiaDriver == null && hw.Gpus.Any(g => g.Vendor == "nvidia") ? Loc.T("upd.driverMissing") : hw.DriverTooOldForCuda13 ? Loc.T("upd.driverOld") : null;
    }

    static Task CheckOthersAsync()
    {
        var comfy = C("comfy");
        var inst = Comfy.ComfyService.Detect();
        comfy.Location = inst.ExePath ?? "";
        comfy.Installed = inst.ExePath != null ? FileVersionInfo.GetVersionInfo(inst.ExePath).ProductVersion ?? "" : "";
        comfy.State = inst.ExePath == null ? "missing" : "ok";
        comfy.Message = inst.ExePath == null ? Loc.T("upd.comfyMissing") : Loc.T("upd.comfySelf");
        var sp = C("speech");
        sp.Installed = typeof(SherpaOnnx.OfflineRecognizer).Assembly.GetName().Version?.ToString(3) ?? "";
        sp.Location = Speech.SpeechService.ModelsDir;
        sp.State = "ok";
        sp.Message = Loc.T("upd.speechBundled");
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------------ installing

    static bool Idle => GatewayHost.InFlight == 0 && ResourceManager.ComfyJob == null;

    /// <summary>Installs available updates that are set to install automatically (when idle).</summary>
    public static async Task AutoInstallAsync()
    {
        if (Cfg.OnlyWhenIdle && !Idle) { AppLog.Debug("updates", "Busy: updates wait for the next check"); return; }
        // A missing llama.cpp or ffmpeg is installed too: setups without bundled dependencies (the Microsoft Store
        // build, a manual copy) get them on first start.
        if (Cfg.AutoUpdateLlama && (C("llama").UpdateAvailable || C("llama").State == "missing") && !Skipped("llama")) await InstallLlamaAsync();
        if (Cfg.AutoUpdateFfmpeg && (C("ffmpeg").UpdateAvailable || C("ffmpeg").State == "missing") && !Skipped("ffmpeg")) await InstallFfmpegAsync();
        if (Cfg.AutoInstallApp && C("app").UpdateAvailable && !Skipped("app")) await InstallAppAsync();
    }

    static bool Skipped(string id) => Cfg.Skipped.Contains($"{id}:{C(id).Latest}");

    /// <summary>Skips the offered version of a component.</summary>
    public static void Skip(string id)
    {
        Cfg.Skipped.Add($"{id}:{C(id).Latest}");
        ConfigStore.Save();
        Changed?.Invoke();
    }

    /// <summary>Folder for update downloads. File names come from the URL, so a download cut off by a restart or a
    /// network drop continues from its .part file (HTTP Range) instead of starting over.</summary>
    static string UpdateDir => Path.Combine(Paths.DataDir, "data", "updates");

    /// <summary>Bytes downloaded and total of the running download (for the update screen).</summary>
    public static (long Done, long Total, double Speed) Transfer { get; private set; }

    static async Task<string> DownloadAsync(string url, ComponentState c, double from, double to, CancellationToken ct)
    {
        Directory.CreateDirectory(UpdateDir);
        var name = Path.GetFileName(new Uri(url).AbsolutePath);
        if (string.IsNullOrEmpty(name)) name = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(url)))[..16];
        var file = Path.Combine(UpdateDir, name);
        var part = file + ".part";
        for (int attempt = 0; ; attempt++)
        {
            long have = File.Exists(part) ? new FileInfo(part).Length : 0;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                if (have > 0) req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
                using var r = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                if ((int)r.StatusCode == 416) break;      // the .part is already complete
                r.EnsureSuccessStatusCode();
                if (have > 0 && r.StatusCode != System.Net.HttpStatusCode.PartialContent) have = 0;
                long total = (r.Content.Headers.ContentLength ?? 0) + have, done = have;
                if (have > 0) AppLog.Info("updates", $"Resuming {name} at {Fmt.Bytes(have)}");
                await using var src = await r.Content.ReadAsStreamAsync(ct);
                await using var dst = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20);
                var buf = new byte[1 << 20];
                int n;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                long lastBytes = done;
                var last = sw.Elapsed;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    done += n;
                    if ((sw.Elapsed - last).TotalMilliseconds > 250)
                    {
                        Transfer = (done, total, (done - lastBytes) / (sw.Elapsed - last).TotalSeconds);
                        lastBytes = done;
                        last = sw.Elapsed;
                        if (total > 0) c.Progress = from + (to - from) * done / total;
                        Changed?.Invoke();
                    }
                }
                Transfer = (done, total, 0);
                break;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException && !ct.IsCancellationRequested && attempt < 6)
            {
                AppLog.Warn("updates", $"{name}: {ex.Message}; retrying");
                await Task.Delay(3000 * (attempt + 1), ct);
            }
        }
        File.Move(part, file, true);
        return file;
    }

    /// <summary>Removes finished update downloads (kept only while an update is pending).</summary>
    static void CleanUpdateDir(string? keep = null)
    {
        try
        {
            if (!Directory.Exists(UpdateDir)) return;
            foreach (var f in Directory.GetFiles(UpdateDir))
                if (keep == null || !f.StartsWith(keep, StringComparison.OrdinalIgnoreCase)) File.Delete(f);
        }
        catch { }
    }

    /// <summary>Installs or updates llama.cpp: download, stop the server, swap folders (old one kept as backup), start, roll back on failure.</summary>
    public static async Task InstallLlamaAsync(CancellationToken ct = default)
    {
        if (!await Busy.WaitAsync(0, ct)) return;
        var c = C("llama");
        var tmpFiles = new List<string>();
        try
        {
            if (_llamaLatest == null) await CheckLlamaAsync();
            if (_llamaLatest is not { } l) throw new InvalidOperationException(Loc.T("upd.noBuild"));
            c.State = "installing"; c.Progress = 0; c.Message = Loc.F("upd.downloading", l.tag); Changed?.Invoke();
            var zip = await DownloadAsync(l.zip, c, 0, l.cudart != null ? 0.6 : 0.9, ct);
            tmpFiles.Add(zip);
            string? cudart = null;
            if (l.cudart != null)
            {
                var have = Directory.Exists(LlamaDir) && Directory.GetFiles(LlamaDir, "cudart64_*.dll").Length > 0;
                if (!have) { cudart = await DownloadAsync(l.cudart, c, 0.6, 0.9, ct); tmpFiles.Add(cudart); }
            }
            var staging = LlamaDir.TrimEnd('\\') + ".new";
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            ZipFile.ExtractToDirectory(zip, staging);
            if (cudart != null) ZipFile.ExtractToDirectory(cudart, staging, true);
            // keep runtime DLLs the new zip does not carry (cudart from the old folder)
            if (Directory.Exists(LlamaDir))
                foreach (var f in Directory.GetFiles(LlamaDir, "*.dll").Where(f => Regex.IsMatch(Path.GetFileName(f), "^(cudart|cublas|cublasLt)64_", RegexOptions.IgnoreCase)))
                {
                    var dest = Path.Combine(staging, Path.GetFileName(f));
                    if (!File.Exists(dest)) File.Copy(f, dest);
                }
            // flat layout: some zips put everything in a sub folder
            if (!File.Exists(Path.Combine(staging, "llama-server.exe")))
            {
                var inner = Directory.GetFiles(staging, "llama-server.exe", SearchOption.AllDirectories).FirstOrDefault() ?? throw new InvalidDataException("llama-server.exe not found in the download.");
                staging = Path.GetDirectoryName(inner)!;
            }

            c.Message = Loc.T("upd.swapping"); c.Progress = 0.95; Changed?.Invoke();
            var server = App.Current.Server;
            bool wasRunning = server.State is ServerState.Running or ServerState.Starting;
            await server.StopAsync();
            await Task.Delay(1500, ct);
            var backup = LlamaDir.TrimEnd('\\') + ".backup";
            if (Directory.Exists(backup)) Directory.Delete(backup, true);
            bool hadOld = Directory.Exists(LlamaDir);
            if (hadOld) Directory.Move(LlamaDir, backup);
            Directory.Move(staging, LlamaDir);
            var stagingRoot = LlamaDir.TrimEnd('\\') + ".new";
            if (Directory.Exists(stagingRoot)) Directory.Delete(stagingRoot, true);
            ConfigStore.Current.Server.LlamaServerPath = Path.Combine(LlamaDir, "llama-server.exe");
            ConfigStore.Save();

            if (wasRunning || !hadOld)
            {
                await server.StartAsync();
                var until = DateTime.UtcNow.AddSeconds(90);
                while (DateTime.UtcNow < until && server.State is ServerState.Starting) await Task.Delay(1000, ct);
                await Task.Delay(5000, ct);
                if (server.State != ServerState.Running && hadOld)
                {
                    AppLog.Error("updates", $"llama.cpp {l.tag} did not start ({server.LastError}); restoring the previous build");
                    await server.StopAsync();
                    await Task.Delay(1500, ct);
                    Directory.Move(LlamaDir, LlamaDir.TrimEnd('\\') + ".failed-" + l.tag);
                    Directory.Move(backup, LlamaDir);
                    await server.StartAsync();
                    throw new InvalidOperationException(Loc.F("upd.rolledBack", l.tag));
                }
            }
            c.State = "ok"; c.Installed = l.tag; c.Message = null; c.Progress = 1;
            AppLog.Info("updates", $"llama.cpp updated to {l.tag}");
            Notifier.Event("update.installed", "Update installed", Loc.F("upd.installed", "llama.cpp", l.tag));
        }
        catch (Exception ex)
        {
            c.State = "error"; c.Message = ex.Message;
            AppLog.Error("updates", "llama.cpp: " + ex.Message);
            Notifier.Event("update.failed", "Update failed", "llama.cpp: " + ex.Message);
        }
        finally
        {
            foreach (var f in tmpFiles) try { File.Delete(f); } catch { }
            Busy.Release();
            Changed?.Invoke();
        }
    }

    /// <summary>Installs or updates the managed ffmpeg (gyan.dev release essentials build) and points Model defaults at it.</summary>
    public static async Task InstallFfmpegAsync(CancellationToken ct = default)
    {
        if (!await Busy.WaitAsync(0, ct)) return;
        var c = C("ffmpeg");
        string? zip = null;
        try
        {
            c.State = "installing"; c.Progress = 0; c.Message = Loc.F("upd.downloading", "ffmpeg"); Changed?.Invoke();
            zip = await DownloadAsync("https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip", c, 0, 0.9, ct);
            var tmp = ManagedFfmpegDir + ".new";
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            ZipFile.ExtractToDirectory(zip, tmp);
            var bin = Directory.GetFiles(tmp, "ffmpeg.exe", SearchOption.AllDirectories).FirstOrDefault() ?? throw new InvalidDataException("ffmpeg.exe not found in the download.");
            Directory.CreateDirectory(ManagedFfmpegDir);
            foreach (var f in Directory.GetFiles(Path.GetDirectoryName(bin)!)) File.Copy(f, Path.Combine(ManagedFfmpegDir, Path.GetFileName(f)), true);
            Directory.Delete(tmp, true);
            ConfigStore.Current.ModelDefaults.FfmpegDir = ManagedFfmpegDir;
            ConfigStore.Save();
            await CheckFfmpegAsync();
            AppLog.Info("updates", $"ffmpeg {c.Installed} installed in {ManagedFfmpegDir}");
            Notifier.Event("update.installed", "Update installed", Loc.F("upd.installed", "ffmpeg", c.Installed));
        }
        catch (Exception ex) { c.State = "error"; c.Message = ex.Message; AppLog.Error("updates", "ffmpeg: " + ex.Message); }
        finally
        {
            if (zip != null) try { File.Delete(zip); } catch { }
            Busy.Release();
            Changed?.Invoke();
        }
    }

    /// <summary>Downloads the newest app installer, checks its SHA-256 (when published), runs it silently and exits; the installer starts the new version.</summary>
    public static async Task InstallAppAsync(CancellationToken ct = default)
    {
        if (_appAssetUrl == null) await CheckAppAsync();
        if (_appAssetUrl == null) return;
        if (!await Busy.WaitAsync(0, ct)) return;
        var c = C("app");
        try
        {
            c.State = "installing"; c.Progress = 0; c.Message = Loc.F("upd.downloading", c.Latest); Stage = "downloading"; Changed?.Invoke();
            Cfg.PendingApp = c.Latest;
            ConfigStore.Save();
            var setup = await DownloadAsync(_appAssetUrl, c, 0, 0.95, ct);
            Stage = "verifying"; Changed?.Invoke();
            if (_appShaUrl != null)
            {
                var want = (await Http.GetStringAsync(_appShaUrl, ct)).Trim().Split(' ', '\t')[0].ToLowerInvariant();
                await using var fs = File.OpenRead(setup);
                var have = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
                if (have != want) throw new InvalidDataException(Loc.T("upd.badHash"));
            }
            c.Progress = 1; Stage = "installing"; Changed?.Invoke();
            AppLog.Info("updates", $"Installing Monah Server {c.Latest}; the app restarts");
            Notifier.Event("update.installed", "Update installed", Loc.F("upd.restarting", c.Latest));
            Process.Start(new ProcessStartInfo(setup, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /MONAHUPDATE=1") { UseShellExecute = true });
            await Task.Delay(1500, ct);
            Stage = "restarting"; Changed?.Invoke();
            await Task.Delay(800, ct);
            App.Current.UI.TryEnqueue(async () => await App.Current.ExitAppAsync(force: true));
        }
        catch (Exception ex) { c.State = "error"; c.Message = ex.Message; Stage = "failed"; AppLog.Error("updates", "app: " + ex.Message); }
        finally { Busy.Release(); Changed?.Invoke(); }
    }

    /// <summary>Step of the running app update: "", downloading, verifying, installing, restarting or failed.</summary>
    public static string Stage { get; private set; } = "";

    /// <summary>Clears a failed stage (the update screen's Close button).</summary>
    public static void Dismiss() { Stage = ""; Changed?.Invoke(); }

    static async Task<string> RunAsync(string exe, string args)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEndAsync();
            var e = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } }
            return await o + "\n" + await e;
        }
        catch { return ""; }
    }
}
