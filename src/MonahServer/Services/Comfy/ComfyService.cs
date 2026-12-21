using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MonahServer.Core;

namespace MonahServer.Services.Comfy;

/// <summary>What was found about ComfyUI Desktop on this PC.</summary>
public sealed record ComfyInstall(string? ExePath, string? BasePath, string? LaunchArgs, int? Port, int? Pid, bool NvidiaDesktop = false);

/// <summary>A template from the ComfyUI install's template library.</summary>
public sealed record ComfyTemplate(string Name, string Title, string Category, string MediaType, string Description, string[] Tags, string[] Models, long Size, int InputImages, bool Api)
{
    /// <summary>Task the template performs: image, edit, 3d, video or audio.</summary>
    public string Task => MediaType switch
    {
        "3d" => "3d",
        "video" => "video",
        "audio" => "audio",
        _ => InputImages > 0 ? "edit" : "image",
    };
}

/// <summary>A required model file and whether ComfyUI already has it.</summary>
public sealed record ComfyModelState(ComfyModelRef Ref, bool Present);

/// <summary>Values a request puts into a workflow.</summary>
public sealed class ComfyRequest
{
    public string Prompt { get; set; } = "";
    public string Negative { get; set; } = "";
    public long? Seed { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public int? Steps { get; set; }
    public int N { get; set; } = 1;
    /// <summary>Input images (first = main image).</summary>
    public List<byte[]> Images { get; } = new();
    public byte[]? Mask { get; set; }
}

/// <summary>One file a job produced.</summary>
public sealed record ComfyOutput(byte[] Data, string FileName, string Kind, string Mime);

/// <summary>
/// ComfyUI Desktop integration: finds the installed app and the port it runs on, starts it when needed, reads its template
/// library, converts workflows to API format, fills in prompts, seeds, sizes and input images, runs jobs and collects the
/// files. Every job goes through <see cref="ResourceManager"/> so VRAM is shared with llama.cpp models.
/// </summary>
public static class ComfyService
{
    static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromMinutes(5) };
    static readonly SemaphoreSlim LaunchLock = new(1, 1);
    static JsonObject? _objectInfo;
    static DateTime _objectInfoAt;
    static List<ComfyTemplate>? _templates;
    static DateTime _templatesAt;

    static ImageGenConfig Cfg => ConfigStore.Current.Integrations.ImageGen;
    static string AppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>Raised when ComfyUI's state (running, queue) may have changed.</summary>
    public static event Action? Changed;

    /// <summary>The last job's progress text, for the UI.</summary>
    public static string? Activity { get; private set; }

    // ------------------------------------------------------------------ detection

    /// <summary>Finds ComfyUI Desktop: its executable, the ComfyUI folder, launch arguments and the port it currently runs on.</summary>
    public static ComfyInstall Detect()
    {
        string? exe = null;
        if (File.Exists(Cfg.DesktopExe)) exe = Cfg.DesktopExe;
        exe ??= new[]
        {
            Path.Combine(LocalAppData, "Programs", "Comfy Desktop", "Comfy Desktop.exe"),
            Path.Combine(LocalAppData, "Programs", "ComfyUI", "ComfyUI.exe"),
            Path.Combine(LocalAppData, "Programs", "@comfyorgcomfyui-electron", "ComfyUI.exe"),
        }.FirstOrDefault(File.Exists);

        string? basePath = null, args = null;
        bool nvidia = false;
        try
        {
            var inst = Path.Combine(AppData, "Comfy Desktop", "installations.json");
            if (File.Exists(inst) && JsonNode.Parse(File.ReadAllText(inst)) is JsonArray arr && arr.FirstOrDefault() is JsonObject first)
            {
                basePath = first["installPath"]?.ToString();
                args = first["launchArgs"]?.ToString();
                nvidia = first["variant"]?.ToString() == "win-nvidia" && Directory.Exists(basePath)
                    && arr.Count(x => !string.IsNullOrWhiteSpace(x?["installPath"]?.ToString())) == 1;
            }
            var legacy = Path.Combine(AppData, "ComfyUI", "config.json");
            if (basePath == null && File.Exists(legacy)) basePath = JsonNode.Parse(File.ReadAllText(legacy))?["basePath"]?.ToString();
        }
        catch (Exception ex) { AppLog.Debug("comfy", "installations.json: " + ex.Message); }

        int? port = null, pid = null;
        try
        {
            var locks = Path.Combine(AppData, "Comfy Desktop", "port-locks");
            if (Directory.Exists(locks))
                foreach (var f in Directory.GetFiles(locks, "port-*.json").OrderByDescending(File.GetLastWriteTimeUtc))
                {
                    var n = JsonNode.Parse(File.ReadAllText(f));
                    var p = (int?)n?["pid"].Num();
                    if (p == null || !Alive(p.Value)) continue;
                    var name = Path.GetFileNameWithoutExtension(f);
                    if (int.TryParse(name.Replace("port-", ""), out var pt)) { port = pt; pid = p; break; }
                }
        }
        catch (Exception ex) { AppLog.Debug("comfy", "port-locks: " + ex.Message); }
        return new ComfyInstall(exe, basePath, args, port, pid, nvidia);
    }

    static bool Alive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; } catch { return false; }
    }

    /// <summary>The address to use: the detected ComfyUI Desktop port, else the configured URL.</summary>
    public static string BaseUrl
    {
        get
        {
            if (Cfg.AutoDetect && Detect().Port is int port) return $"http://127.0.0.1:{port}";
            return Cfg.ComfyUrl.TrimEnd('/');
        }
    }

    /// <summary>True when ComfyUI answers /system_stats.</summary>
    public static async Task<bool> IsUpAsync(string? url = null)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var r = await Http.GetAsync((url ?? BaseUrl) + "/system_stats", cts.Token);
            return r.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    /// <summary>ComfyUI's /system_stats (version, devices), or null when it is not running.</summary>
    public static async Task<JsonNode?> StatsAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var r = await Http.GetAsync(BaseUrl + "/system_stats", cts.Token);
            return r.IsSuccessStatusCode ? JsonNode.Parse(await r.Content.ReadAsStringAsync(cts.Token)) : null;
        }
        catch { return null; }
    }

    /// <summary>Makes sure ComfyUI is reachable, starting ComfyUI Desktop if allowed. Returns its address.</summary>
    public static async Task<string> EnsureRunningAsync(CancellationToken ct, string? workflow = null)
    {
        var url = BaseUrl;
        if (await IsUpAsync(url)) return url;
        var inst = Detect();
        if (!Cfg.AutoLaunch || inst.ExePath == null)
            throw new InvalidOperationException(inst.ExePath == null
                ? "ComfyUI is not running and ComfyUI Desktop was not found. Start ComfyUI or set its address in Integrations."
                : "ComfyUI is not running. Start ComfyUI Desktop, or turn on automatic start in Integrations.");
        await LaunchLock.WaitAsync(ct);
        try
        {
            if (await IsUpAsync(BaseUrl)) return BaseUrl;
            AppLog.Info("comfy", $"Starting ComfyUI Desktop: {inst.ExePath}");
            Activity = Loc.T("comfy.starting");
            Changed?.Invoke();
            var start = new ProcessStartInfo(inst.ExePath) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(inst.ExePath)! };
            if (ConfigStore.Current.Hardware.AutoGpuPlacement && Cfg.AutoDetect && inst.NvidiaDesktop && inst.Pid == null
                && string.IsNullOrWhiteSpace(Cfg.DesktopExe) && Uri.TryCreate(url, UriKind.Absolute, out var endpoint)
                && endpoint.IsLoopback && ComfyGpu.CanSelect(inst.LaunchArgs)
                && await ComfyGpu.SelectAsync(workflow, ct) is string uuid)
            {
                start.UseShellExecute = false;
                start.Environment["CUDA_VISIBLE_DEVICES"] = uuid;
                AppLog.Info("comfy", "Selected a CUDA device for this Desktop session");
            }
            ct.ThrowIfCancellationRequested();
            Process.Start(start)?.Dispose();
            var until = DateTime.UtcNow.AddSeconds(Math.Max(20, Cfg.LaunchTimeoutSeconds));
            while (DateTime.UtcNow < until)
            {
                await Task.Delay(2000, ct);
                url = BaseUrl;
                if (await IsUpAsync(url))
                {
                    AppLog.Info("comfy", $"ComfyUI is up at {url}");
                    Notifier.Event("comfy.started", "ComfyUI started", url);
                    return url;
                }
            }
            throw new TimeoutException($"ComfyUI Desktop did not start within {Cfg.LaunchTimeoutSeconds} seconds.");
        }
        finally
        {
            Activity = null;
            LaunchLock.Release();
            Changed?.Invoke();
        }
    }

    // ------------------------------------------------------------------ catalog

    /// <summary>GET /object_info (all node definitions), cached for 10 minutes.</summary>
    public static async Task<JsonObject> ObjectInfoAsync(CancellationToken ct, bool refresh = false)
    {
        if (!refresh && _objectInfo != null && DateTime.UtcNow - _objectInfoAt < TimeSpan.FromMinutes(10)) return _objectInfo;
        var url = await EnsureRunningAsync(ct);
        using var r = await Http.GetAsync(url + "/object_info", ct);
        r.EnsureSuccessStatusCode();
        _objectInfo = JsonNode.Parse(await r.Content.ReadAsStringAsync(ct))!.AsObject();
        _objectInfoAt = DateTime.UtcNow;
        return _objectInfo;
    }

    /// <summary>The local template library (GET /templates/index.json), cached for 30 minutes. API (paid) templates are marked.</summary>
    public static async Task<List<ComfyTemplate>> TemplatesAsync(CancellationToken ct, bool refresh = false)
    {
        if (!refresh && _templates != null && DateTime.UtcNow - _templatesAt < TimeSpan.FromMinutes(30)) return _templates;
        var url = await EnsureRunningAsync(ct);
        using var r = await Http.GetAsync(url + "/templates/index.json", ct);
        r.EnsureSuccessStatusCode();
        var list = new List<ComfyTemplate>();
        foreach (var cat in JsonNode.Parse(await r.Content.ReadAsStringAsync(ct))?.AsArray() ?? new JsonArray())
            foreach (var t in cat?["templates"]?.AsArray() ?? new JsonArray())
            {
                if (t is not JsonObject o) continue;
                var tags = o["tags"]?.AsArray().Select(x => x?.ToString() ?? "").ToArray() ?? Array.Empty<string>();
                var inputs = o["io"]?["inputs"]?.AsArray().Count(i => i?["mediaType"]?.ToString() == "image") ?? 0;
                bool api = tags.Contains("API") || o["openSource"]?.GetValueKind() == JsonValueKind.False || (o["name"]?.ToString() ?? "").StartsWith("api_", StringComparison.Ordinal);
                var media = o["io"]?["outputs"]?.AsArray().FirstOrDefault()?["mediaType"]?.ToString() ?? o["mediaType"]?.ToString() ?? "image";
                list.Add(new ComfyTemplate(o["name"]?.ToString() ?? "", o["title"]?.ToString() ?? "", cat?["title"]?.ToString() ?? cat?["category"]?.ToString() ?? "",
                    media, o["description"]?.ToString() ?? "", tags, o["models"]?.AsArray().Select(x => x?.ToString() ?? "").ToArray() ?? Array.Empty<string>(),
                    (long)(o["size"].Num() ?? 0), inputs, api));
            }
        _templates = list.Where(t => t.Name.Length > 0).GroupBy(t => t.Name).Select(g => g.First()).ToList();
        _templatesAt = DateTime.UtcNow;
        return _templates;
    }

    /// <summary>The workflow JSON of a served model (template or file), as stored.</summary>
    public static async Task<JsonObject> LoadWorkflowAsync(ComfyWorkflowConfig w, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(w.File))
        {
            if (!File.Exists(w.File)) throw new FileNotFoundException($"Workflow file not found: {w.File}");
            return JsonNode.Parse(await File.ReadAllTextAsync(w.File, ct))!.AsObject();
        }
        var cache = Path.Combine(Paths.WorkflowsDir, "templates", w.Template + ".json");
        try
        {
            var url = await EnsureRunningAsync(ct);
            using var r = await Http.GetAsync($"{url}/templates/{Uri.EscapeDataString(w.Template)}.json", ct);
            if (r.IsSuccessStatusCode)
            {
                var text = await r.Content.ReadAsStringAsync(ct);
                Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
                await File.WriteAllTextAsync(cache, text, ct);
                return JsonNode.Parse(text)!.AsObject();
            }
        }
        catch when (File.Exists(cache)) { }
        if (File.Exists(cache)) return JsonNode.Parse(await File.ReadAllTextAsync(cache, ct))!.AsObject();
        throw new InvalidOperationException($"ComfyUI has no template named '{w.Template}'. Update ComfyUI or pick another template.");
    }

    /// <summary>The model files a workflow needs and whether each is installed (GET /models/{folder}).</summary>
    public static async Task<List<ComfyModelState>> ModelStatusAsync(JsonObject wf, CancellationToken ct)
    {
        var refs = ComfyGraph.RequiredModels(wf);
        var url = await EnsureRunningAsync(ct);
        var cache = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ComfyModelState>();
        foreach (var m in refs)
        {
            if (!cache.TryGetValue(m.Directory, out var have))
            {
                have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    using var r = await Http.GetAsync($"{url}/models/{Uri.EscapeDataString(m.Directory)}", ct);
                    if (r.IsSuccessStatusCode)
                        foreach (var x in JsonNode.Parse(await r.Content.ReadAsStringAsync(ct))?.AsArray() ?? new JsonArray())
                        {
                            var s = x?.ToString() ?? "";
                            have.Add(s);
                            have.Add(Path.GetFileName(s.Replace('\\', '/')));
                        }
                }
                catch { }
                cache[m.Directory] = have;
            }
            result.Add(new ComfyModelState(m, have.Contains(m.Name) || have.Contains(Path.GetFileName(m.Name))));
        }
        return result;
    }

    /// <summary>Downloads missing model files into ComfyUI's first folder for each model type (GET /internal/folder_paths).</summary>
    public static async Task<List<HfDownload>> DownloadMissingAsync(string title, List<ComfyModelState> states, CancellationToken ct)
    {
        var url = await EnsureRunningAsync(ct);
        using var r = await Http.GetAsync(url + "/internal/folder_paths", ct);
        r.EnsureSuccessStatusCode();
        var folders = JsonNode.Parse(await r.Content.ReadAsStringAsync(ct))!.AsObject();
        var list = new List<HfDownload>();
        foreach (var s in states.Where(x => !x.Present))
        {
            if (string.IsNullOrEmpty(s.Ref.Url)) continue;
            HfDownload? running;
            lock (HuggingFace.Downloads) running = HuggingFace.Downloads.FirstOrDefault(d => d.Kind == "comfy" && d.Repo == s.Ref.Url && d.State is "queued" or "downloading" or "configuring");
            if (running != null) { list.Add(running); continue; }
            var dir = folders[s.Ref.Directory]?.AsArray().FirstOrDefault()?.ToString()
                ?? throw new InvalidOperationException($"ComfyUI has no folder for '{s.Ref.Directory}'.");
            var size = await HuggingFace.RemoteSizeAsync(s.Ref.Url, ct);
            var file = new HfFile(s.Ref.Name, size);
            var dest = Path.Combine(dir, s.Ref.Name.Replace('/', Path.DirectorySeparatorChar));
            list.Add(HuggingFace.EnqueueFiles("comfy", $"{title} · {s.Ref.Name}", s.Ref.Url, new() { file }, dir, _ => s.Ref.Url, _ => dest, _ => Task.CompletedTask));
        }
        return list;
    }

    /// <summary>
    /// Makes sure every model file the workflow needs is installed. Missing files are downloaded into ComfyUI's model
    /// folders (when AutoDownloadModels is on; a download already running is joined, not repeated) and the request waits
    /// up to DownloadWaitMinutes. Downloads continue in the background if the request stops waiting.
    /// </summary>
    public static async Task EnsureModelsAsync(ComfyWorkflowConfig w, JsonObject wf, CancellationToken ct)
    {
        var states = await ModelStatusAsync(wf, ct);
        var missing = states.Where(m => !m.Present).ToList();
        if (missing.Count == 0) return;
        var names = string.Join(", ", missing.Select(m => m.Ref.Name));
        if (!Cfg.AutoDownloadModels || missing.Any(m => string.IsNullOrEmpty(m.Ref.Url)))
            throw new ComfyModelsMissingException($"Model '{w.Id}' needs files that are not installed in ComfyUI: {names}. Download them in Monah Server → Workflows.");
        var downloads = await DownloadMissingAsync(w.Title.Length > 0 ? w.Title : w.Id, states, CancellationToken.None);
        Notifier.Event("comfy.downloading", "Downloading workflow models", Loc.F("comfy.autoDownload", w.Id, names));
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
        wait.CancelAfter(TimeSpan.FromMinutes(Math.Max(1, Cfg.DownloadWaitMinutes)));
        try
        {
            while (downloads.Any(d => d.State is "queued" or "downloading" or "configuring"))
            {
                Activity = Loc.F("comfy.downloadingProgress", w.Id, (int)(downloads.Sum(d => d.Done) * 100.0 / Math.Max(1, downloads.Sum(d => d.Total))));
                Changed?.Invoke();
                await Task.Delay(1000, wait.Token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            var pct = (int)(downloads.Sum(d => d.Done) * 100.0 / Math.Max(1, downloads.Sum(d => d.Total)));
            throw new ResourceBusyException(Loc.F("comfy.stillDownloading", w.Id, pct));
        }
        finally { Activity = null; Changed?.Invoke(); }
        var failed = downloads.FirstOrDefault(d => d.State is "failed" or "cancelled");
        if (failed != null) throw new ComfyModelsMissingException($"Downloading models for '{w.Id}' failed: {failed.Error ?? failed.State}");
        _objectInfo = null; // loaders list files in their combo inputs: refresh
    }

    // ------------------------------------------------------------------ served models

    /// <summary>Enabled workflows, optionally only those for one task.</summary>
    public static IEnumerable<ComfyWorkflowConfig> Served(string? task = null) =>
        Cfg.Provider != "comfyui" ? Enumerable.Empty<ComfyWorkflowConfig>() :
        Cfg.Workflows.Where(w => w.Enabled && w.Id.Length > 0 && (task == null || w.Task == task));

    /// <summary>Finds the workflow for a model id, or the default for the task when the id is empty.</summary>
    public static ComfyWorkflowConfig? Resolve(string? model, string task)
    {
        if (!string.IsNullOrWhiteSpace(model))
        {
            var w = Served().FirstOrDefault(x => x.Id.Equals(model, StringComparison.OrdinalIgnoreCase));
            if (w != null) return w;
            if (!IsGenericName(model)) return null;
        }
        var def = task switch { "edit" => Cfg.DefaultEditModel, "3d" => Cfg.Default3dModel, _ => Cfg.DefaultImageModel };
        return Served(task).FirstOrDefault(x => x.Id.Equals(def, StringComparison.OrdinalIgnoreCase)) ?? Served(task).FirstOrDefault();
    }

    /// <summary>OpenAI model names clients send by habit (dall-e-3, gpt-image-1); they map to the default workflow.</summary>
    public static bool IsGenericName(string? model) => model is null or "" || model.StartsWith("dall-e", StringComparison.OrdinalIgnoreCase) || model.StartsWith("gpt-image", StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ running

    /// <summary>Runs a served workflow and returns the files it produced. VRAM is arranged by the resource manager first.</summary>
    public static async Task<List<ComfyOutput>> RunAsync(ComfyWorkflowConfig w, ComfyRequest req, CancellationToken ct)
    {
        var url = await EnsureRunningAsync(ct, w.Id);
        var wf = await LoadWorkflowAsync(w, ct);
        var info = await ObjectInfoAsync(ct);
        JsonObject api;
        try { api = ComfyGraph.ToApi(wf, info); }
        catch (InvalidOperationException) { info = await ObjectInfoAsync(ct, refresh: true); api = ComfyGraph.ToApi(wf, info); }
        finally { ComfyGraph.ResetCache(); }
        var slots = ComfyGraph.FindSlots(api);
        if (slots.Outputs.Count == 0) throw new InvalidOperationException("The workflow has no output node (SaveImage, SaveGLB, …).");

        await EnsureModelsAsync(w, wf, ct);

        void Set(List<(string node, string input)> where, JsonNode? value)
        {
            foreach (var (node, input) in where)
                if (api[node]?["inputs"] is JsonObject ins) ins[input] = value?.DeepClone();
        }
        if (slots.Prompt.Count > 0 && req.Prompt.Length > 0) Set(slots.Prompt, req.Prompt);
        if (slots.Negative.Count > 0 && req.Negative.Length > 0) Set(slots.Negative, req.Negative);
        if (req.Width is int width && slots.Width.Count > 0) { Set(slots.Width, width); Set(slots.Height, req.Height ?? width); }
        int? steps = req.Steps ?? (w.Steps > 0 ? w.Steps : null);
        if (steps is int st && slots.Steps.Count > 0) Set(slots.Steps, st);

        if (slots.Images.Count > 0)
        {
            if (req.Images.Count == 0) throw new ArgumentException($"Model '{w.Id}' needs an input image.");
            for (int i = 0; i < slots.Images.Count; i++)
            {
                var bytes = req.Images[Math.Min(i, req.Images.Count - 1)];
                var name = await UploadAsync(url, bytes, "image", ct);
                Set(new() { slots.Images[i] }, name);
            }
        }
        if (slots.Mask.Count > 0 && req.Mask != null) Set(slots.Mask, await UploadAsync(url, req.Mask, "image", ct));

        bool batched = req.N > 1 && slots.Batch.Count > 0;
        if (batched) Set(slots.Batch, req.N);
        int runs = batched ? 1 : Math.Max(1, req.N);
        long seed = req.Seed ?? Random.Shared.NextInt64(1, 1L << 50);

        var outputs = new List<ComfyOutput>();
        using var lease = await ResourceManager.AcquireComfyAsync(w.Id, ct);
        for (int i = 0; i < runs; i++)
        {
            Set(slots.Seed, seed + i);
            Activity = Loc.F("comfy.running", w.Title.Length > 0 ? w.Title : w.Id, i + 1, runs);
            Changed?.Invoke();
            try { outputs.AddRange(await QueueAndWaitAsync(url, api, slots, ct)); }
            finally { Activity = null; Changed?.Invoke(); }
        }
        return outputs;
    }

    static async Task<string> UploadAsync(string url, byte[] data, string type, CancellationToken ct)
    {
        var ext = Sniff(data) switch { "image/jpeg" => ".jpg", "image/webp" => ".webp", _ => ".png" };
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(data);
        content.Headers.ContentType = new MediaTypeHeaderValue(Sniff(data));
        form.Add(content, type, $"monah-{Guid.NewGuid():N}{ext}");
        form.Add(new StringContent("true"), "overwrite");
        form.Add(new StringContent("input"), "type");
        using var r = await Http.PostAsync(url + "/upload/image", form, ct);
        var body = await r.Content.ReadAsStringAsync(ct);
        if (!r.IsSuccessStatusCode) throw new InvalidOperationException("ComfyUI refused the uploaded image: " + body);
        var n = JsonNode.Parse(body);
        var name = n?["name"]?.ToString() ?? throw new InvalidOperationException("ComfyUI returned no file name for the upload.");
        var sub = n?["subfolder"]?.ToString();
        return string.IsNullOrEmpty(sub) ? name : $"{sub}/{name}";
    }

    static async Task<List<ComfyOutput>> QueueAndWaitAsync(string url, JsonObject api, ComfySlots slots, CancellationToken ct)
    {
        var clientId = Guid.NewGuid().ToString("N");
        using var post = await Http.PostAsync(url + "/prompt", new StringContent(new JsonObject { ["prompt"] = api.DeepClone(), ["client_id"] = clientId }.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        var postBody = await post.Content.ReadAsStringAsync(ct);
        if (!post.IsSuccessStatusCode) throw new InvalidOperationException("ComfyUI rejected the workflow: " + DescribeError(postBody));
        var id = JsonNode.Parse(postBody)?["prompt_id"]?.ToString() ?? throw new InvalidOperationException("ComfyUI returned no prompt id.");

        var deadline = DateTime.UtcNow.AddMinutes(Math.Max(1, Cfg.JobTimeoutMinutes));
        try
        {
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(800, ct);
                using var hr = await Http.GetAsync($"{url}/history/{id}", ct);
                var hist = JsonNode.Parse(await hr.Content.ReadAsStringAsync(ct))?[id];
                if (hist == null) continue;
                var status = hist["status"];
                if (status?["status_str"]?.ToString() == "error")
                {
                    var msg = status["messages"]?.AsArray().Select(m => m?[1]?["exception_message"]?.ToString()).FirstOrDefault(m => !string.IsNullOrEmpty(m));
                    throw new InvalidOperationException("ComfyUI failed: " + (msg ?? "see the ComfyUI log"));
                }
                if (status?["completed"]?.GetValueKind() != JsonValueKind.True && hist["outputs"] is not JsonObject { Count: > 0 }) continue;
                var list = new List<ComfyOutput>();
                var wanted = slots.Outputs.Select(o => o.node).ToHashSet();
                foreach (var (node, o) in hist["outputs"] as JsonObject ?? new JsonObject())
                {
                    if (wanted.Count > 0 && !wanted.Contains(node)) continue;
                    foreach (var (_, arr) in o as JsonObject ?? new JsonObject())
                        foreach (var f in arr as JsonArray ?? new JsonArray())
                        {
                            if (f is not JsonObject fo || fo["filename"] == null) continue;
                            if (fo["type"]?.ToString() == "temp" && list.Count > 0) continue;
                            var fn = fo["filename"]!.ToString();
                            var q = $"filename={Uri.EscapeDataString(fn)}&subfolder={Uri.EscapeDataString(fo["subfolder"]?.ToString() ?? "")}&type={Uri.EscapeDataString(fo["type"]?.ToString() ?? "output")}";
                            var bytes = await Http.GetByteArrayAsync($"{url}/view?{q}", ct);
                            var (kind, mime) = KindOf(fn);
                            list.Add(new ComfyOutput(bytes, fn, kind, mime));
                        }
                }
                if (list.Count > 0) return list;
                if (status?["completed"]?.GetValueKind() == JsonValueKind.True) throw new InvalidOperationException("ComfyUI finished but produced no files.");
            }
            throw new TimeoutException($"ComfyUI did not finish within {Cfg.JobTimeoutMinutes} minutes.");
        }
        catch (OperationCanceledException)
        {
            // the client went away: take the job off ComfyUI's queue
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await Http.PostAsync(url + "/queue", new StringContent(new JsonObject { ["delete"] = new JsonArray(id) }.ToJsonString(), Encoding.UTF8, "application/json"), cts.Token);
                await Http.PostAsync(url + "/interrupt", new StringContent(new JsonObject { ["prompt_id"] = id }.ToJsonString(), Encoding.UTF8, "application/json"), cts.Token);
            }
            catch { }
            throw;
        }
    }

    static string DescribeError(string body)
    {
        try
        {
            var n = JsonNode.Parse(body);
            var main = n?["error"]?["message"]?.ToString();
            var details = (n?["node_errors"] as JsonObject)?.Select(kv =>
                $"{kv.Value?["class_type"]}: {string.Join("; ", kv.Value?["errors"]?.AsArray().Select(e => $"{e?["message"]} {e?["details"]}".Trim()) ?? Array.Empty<string>())}");
            return string.Join(" | ", new[] { main }.Concat(details ?? Array.Empty<string>()).Where(x => !string.IsNullOrWhiteSpace(x)));
        }
        catch { return body.Length > 400 ? body[..400] : body; }
    }

    /// <summary>Asks ComfyUI to unload its models and free VRAM (POST /free).</summary>
    public static async Task FreeAsync()
    {
        try
        {
            if (!await IsUpAsync()) return;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await Http.PostAsync(BaseUrl + "/free", new StringContent("{\"unload_models\":true,\"free_memory\":true}", Encoding.UTF8, "application/json"), cts.Token);
        }
        catch (Exception ex) { AppLog.Debug("comfy", "free: " + ex.Message); }
    }

    /// <summary>Running and pending jobs in ComfyUI's queue.</summary>
    public static async Task<(int running, int pending)> QueueAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var r = await Http.GetAsync(BaseUrl + "/queue", cts.Token);
            var n = JsonNode.Parse(await r.Content.ReadAsStringAsync(cts.Token));
            return (n?["queue_running"]?.AsArray().Count ?? 0, n?["queue_pending"]?.AsArray().Count ?? 0);
        }
        catch { return (0, 0); }
    }

    /// <summary>Output kind and MIME type from a file name.</summary>
    public static (string kind, string mime) KindOf(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".png" => ("image", "image/png"),
        ".jpg" or ".jpeg" => ("image", "image/jpeg"),
        ".webp" => ("image", "image/webp"),
        ".gif" => ("image", "image/gif"),
        ".glb" => ("3d", "model/gltf-binary"),
        ".gltf" => ("3d", "model/gltf+json"),
        ".obj" => ("3d", "model/obj"),
        ".ply" => ("3d", "application/octet-stream"),
        ".stl" => ("3d", "model/stl"),
        ".mp4" => ("video", "video/mp4"),
        ".webm" => ("video", "video/webm"),
        ".wav" => ("audio", "audio/wav"),
        ".mp3" => ("audio", "audio/mpeg"),
        ".flac" => ("audio", "audio/flac"),
        ".opus" => ("audio", "audio/ogg"),
        _ => ("file", "application/octet-stream"),
    };

    /// <summary>Image MIME type from the first bytes.</summary>
    public static string Sniff(byte[] b) =>
        b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8 ? "image/jpeg" :
        b.Length > 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' ? "image/webp" :
        b.Length > 3 && b[0] == 'G' && b[1] == 'I' && b[2] == 'F' ? "image/gif" : "image/png";

    /// <summary>Text for the Test button: version, address, devices and how many served models are ready.</summary>
    public static async Task<string> DescribeAsync()
    {
        var inst = Detect();
        var stats = await StatsAsync();
        if (stats == null)
            return inst.ExePath != null ? Loc.F("comfy.foundNotRunning", inst.ExePath) : Loc.T("comfy.notFound");
        var ver = stats["system"]?["comfyui_version"]?.ToString() ?? "?";
        var devs = string.Join(", ", stats["devices"]?.AsArray().Select(d => d?["name"]?.ToString()?.Split(':').Last().Trim()) ?? Array.Empty<string?>());
        return Loc.F("comfy.connected", ver, BaseUrl, devs);
    }
}

/// <summary>Thrown when a workflow's model files are not installed.</summary>
public sealed class ComfyModelsMissingException(string message) : InvalidOperationException(message);
