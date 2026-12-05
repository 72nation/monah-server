using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using MonahServer.Core;

namespace MonahServer.Services;

public sealed record HfModel(string Id, long Downloads, long Likes, DateTime? Modified, string[] Tags, bool Gated, string? PipelineTag,
    string? Architecture = null, long? Params = null, long? ContextLength = null, string? ChatTemplate = null, string? BaseModel = null);
public sealed record HfFile(string Path, long Size)
{
    public bool IsGguf => Path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase);
    public bool IsMmproj => IsGguf && System.IO.Path.GetFileName(Path).Contains("mmproj", StringComparison.OrdinalIgnoreCase);
    public string Quant => HuggingFace.QuantOf(Path);
    public string Stem => Regex.Replace(Path, @"-\d{5}-of-\d{5}\.gguf$", "", RegexOptions.IgnoreCase);
}

/// <summary>A selectable download: one quant (all its shards) of a repo.</summary>
public sealed record HfVariant(string Repo, string Quant, string Stem, List<HfFile> Files)
{
    public long Size => Files.Sum(f => f.Size);
    public string Label => $"{Quant}  ·  {Fmt.Bytes(Size)}{(Files.Count > 1 ? $"  ·  {Files.Count} parts" : "")}";
}

public sealed class HfDownload
{
    public string Id { get; } = Guid.NewGuid().ToString("N")[..8];
    public required string Repo { get; init; }
    public required string Title { get; init; }
    public required List<HfFile> Files { get; init; }
    public HfFile? Mmproj { get; init; }
    public required string TargetDir { get; init; }
    public bool AutoConfigure { get; init; } = true;
    public string? PresetName { get; init; }
    public long Total => Files.Sum(f => f.Size) + (Mmproj?.Size ?? 0);
    public long Done { get; set; }
    public double Speed { get; set; }
    public string State { get; set; } = "queued";
    public string? Error { get; set; }
    public string? CreatedPreset { get; set; }
    public CancellationTokenSource Cts { get; } = new();
    /// <summary>What the download is for: "llm" (GGUF → models.ini), "comfy" (ComfyUI model folder) or "speech" (speech runtime).</summary>
    public string Kind { get; init; } = "llm";
    /// <summary>Full URL of a file; null = https://huggingface.co/{Repo}/resolve/main/{path}.</summary>
    public Func<HfFile, string>? UrlOf { get; init; }
    /// <summary>Destination of a file; null = TargetDir + file name.</summary>
    public Func<HfFile, string>? DestOf { get; init; }
    /// <summary>Runs after all files are in place (instead of the GGUF auto-configuration).</summary>
    public Func<HfDownload, Task>? OnDone { get; init; }
    /// <summary>True when the last failure was a network or disk error, so the download is resumed on the next start.</summary>
    public bool Retryable { get; set; }
    public double Fraction => Total > 0 ? (double)Done / Total : 0;
    public TimeSpan? Eta => Speed > 1 ? TimeSpan.FromSeconds((Total - Done) / Speed) : null;
}

/// <summary>Hugging Face Hub search and resumable GGUF downloads (token from the app config).</summary>
public static class HuggingFace
{
    static readonly HttpClient Http = Net.Client(TimeSpan.FromSeconds(30));
    public static readonly List<HfDownload> Downloads = new();
    public static event Action<HfDownload>? Progress;
    public static Func<HfDownload, Task<string?>>? Configure { get; set; }

    static HttpRequestMessage Req(string url)
    {
        var r = new HttpRequestMessage(HttpMethod.Get, url);
        var tok = ConfigStore.Current.HuggingFace.Token.Value;
        // the token goes only to huggingface.co, never to other hosts a workflow links to
        bool hf = Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Host == "huggingface.co" || u.Host.EndsWith(".huggingface.co", StringComparison.OrdinalIgnoreCase) || u.Host == "hf.co");
        if (tok.Length > 0 && hf) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tok);
        r.Headers.UserAgent.ParseAdd("MonahServer/2.0");
        return r;
    }

    public static string QuantOf(string path)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(path);
        var m = Regex.Match(name, @"(?i)(UD-)?(IQ\d_[A-Z0-9_]+|Q\d_K_[A-Z]+|Q\d_K|Q\d_\d|Q\d_[A-Z0-9]+|MXFP4(_MOE)?|BF16|F16|F32|TQ\d_\d)");
        return m.Success ? m.Value.ToUpperInvariant() : "GGUF";
    }

    public static async Task<(bool ok, string message)> WhoAmIAsync()
    {
        try
        {
            using var r = await Http.SendAsync(Req("https://huggingface.co/api/whoami-v2"));
            if (!r.IsSuccessStatusCode) return (false, $"HTTP {(int)r.StatusCode}");
            using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
            return (true, d.RootElement.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "ok");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    /// <summary>Model types the Hub page can search, with the Hugging Face pipeline tags each one covers.</summary>
    public static readonly (string Id, string[] Pipelines)[] SearchKinds =
    {
        ("all", Array.Empty<string>()),
        ("chat", new[] { "text-generation" }),
        ("vision", new[] { "image-text-to-text" }),
        ("omni", new[] { "any-to-any", "audio-text-to-text" }),
        ("embedding", new[] { "feature-extraction", "sentence-similarity" }),
        ("rerank", new[] { "text-ranking", "text-classification" }),
        ("stt", Array.Empty<string>()),
        ("tts", Array.Empty<string>()),
    };

    /// <summary>Pipeline tags llama-server can serve from a GGUF (an untagged GGUF repo is assumed to be a language model).</summary>
    static readonly HashSet<string> LlamaPipelines = new(StringComparer.OrdinalIgnoreCase)
    {
        "text-generation", "image-text-to-text", "any-to-any", "audio-text-to-text", "feature-extraction", "sentence-similarity",
        "text-ranking", "text-classification", "visual-question-answering", "video-text-to-text", "text2text-generation", "conversational",
    };

    /// <summary>Tags of GGUF repos made for other runtimes (diffusion, whisper.cpp, …) that llama-server cannot load.</summary>
    static readonly string[] ForeignTags = { "diffusers", "stable-diffusion", "flux", "comfyui", "whisper.cpp", "ggml-whisper", "text-to-image", "text-to-video", "image-to-video", "lora" };

    /// <summary>Searches GGUF models that this server stack can run (language, vision, omni, embedding and reranker models),
    /// optionally of one kind. Speech kinds (stt, tts) search sherpa-onnx models instead.</summary>
    public static async Task<List<HfModel>> SearchAsync(string query, string sort = "downloads", int limit = 40, string kind = "all")
    {
        if (kind is "stt" or "tts") return await Speech.SpeechCatalog.SearchAsync(query, kind);
        var pipes = SearchKinds.FirstOrDefault(k => k.Id == kind).Pipelines ?? Array.Empty<string>();
        if (pipes.Length > 1)
        {
            var parts = await Task.WhenAll(pipes.Select(p => SearchOnceAsync(query, sort, limit, p)));
            return parts.SelectMany(x => x).GroupBy(m => m.Id).Select(g => g.First())
                .OrderByDescending(m => sort == "likes" ? m.Likes : sort == "lastModified" ? (m.Modified?.Ticks ?? 0) : m.Downloads).Take(limit).ToList();
        }
        return await SearchOnceAsync(query, sort, limit, pipes.FirstOrDefault());
    }

    static async Task<List<HfModel>> SearchOnceAsync(string query, string sort, int limit, string? pipeline)
    {
        var url = $"https://huggingface.co/api/models?search={Uri.EscapeDataString(query)}&filter=gguf&sort={sort}&direction=-1&limit={limit * 2}&expand[]=gguf&expand[]=downloads&expand[]=likes&expand[]=lastModified&expand[]=tags&expand[]=gated&expand[]=pipeline_tag&expand[]=cardData"
                  + (pipeline != null ? "&pipeline_tag=" + pipeline : "");
        return (await ParseListAsync(url)).Take(limit).ToList();
    }

    static async Task<List<HfModel>> ParseListAsync(string url)
    {
        using var r = await Http.SendAsync(Req(url));
        r.EnsureSuccessStatusCode();
        using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        var list = new List<HfModel>();
        foreach (var m in d.RootElement.EnumerateArray())
        {
            DateTime? mod = m.TryGetProperty("lastModified", out var lm) && DateTime.TryParse(lm.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var t) ? t.ToLocalTime() : null;
            var tags = m.TryGetProperty("tags", out var tg) ? tg.EnumerateArray().Select(x => x.GetString() ?? "").ToArray() : Array.Empty<string>();
            bool gated = m.TryGetProperty("gated", out var g) && g.ValueKind != JsonValueKind.False;
            var pipe = m.TryGetProperty("pipeline_tag", out var pt) ? pt.GetString() : null;
            if (pipe != null && !LlamaPipelines.Contains(pipe)) continue;
            if (tags.Any(t => ForeignTags.Contains(t, StringComparer.OrdinalIgnoreCase))) continue;
            string? arch = null, tmpl = null, baseModel = null;
            long? parms = null, ctx = null;
            if (m.TryGetProperty("gguf", out var gg) && gg.ValueKind == JsonValueKind.Object)
            {
                arch = gg.TryGetProperty("architecture", out var ar) ? ar.GetString() : null;
                parms = gg.TryGetProperty("total", out var tt) && tt.TryGetInt64(out var tv) ? tv : null;
                ctx = gg.TryGetProperty("context_length", out var cl) && cl.TryGetInt64(out var cv) ? cv : null;
                tmpl = gg.TryGetProperty("chat_template", out var ct) && ct.ValueKind == JsonValueKind.String ? ct.GetString() : null;
            }
            if (m.TryGetProperty("cardData", out var cd) && cd.ValueKind == JsonValueKind.Object && cd.TryGetProperty("base_model", out var bm))
                baseModel = bm.ValueKind == JsonValueKind.String ? bm.GetString() : bm.ValueKind == JsonValueKind.Array && bm.GetArrayLength() > 0 ? bm[0].GetString() : null;
            list.Add(new HfModel(m.GetProperty("id").GetString() ?? "", L(m, "downloads"), L(m, "likes"), mod, tags, gated, pipe, arch, parms, ctx, tmpl, baseModel));
        }
        return list;
    }

    static long L(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.TryGetInt64(out var n) ? n : 0;

    /// <summary>One model's listing (same fields as a search result), for a repo opened directly.</summary>
    public static async Task<HfModel?> InfoAsync(string repo)
    {
        try
        {
            var url = $"https://huggingface.co/api/models?search={Uri.EscapeDataString(repo)}&filter=gguf&limit=5&expand[]=gguf&expand[]=downloads&expand[]=likes&expand[]=lastModified&expand[]=tags&expand[]=gated&expand[]=pipeline_tag&expand[]=cardData";
            return (await ParseListAsync(url)).FirstOrDefault(m => m.Id.Equals(repo, StringComparison.OrdinalIgnoreCase));
        }
        catch { return null; }
    }

    /// <summary>The model card (README.md) of a repo without its YAML front matter; empty when there is none.</summary>
    public static async Task<string> ModelCardAsync(string repo, CancellationToken ct = default)
    {
        using var r = await Http.SendAsync(Req($"https://huggingface.co/{repo}/raw/main/README.md"), ct);
        if (!r.IsSuccessStatusCode) return "";
        var text = (await r.Content.ReadAsStringAsync(ct)).Replace("\r\n", "\n");
        if (text.StartsWith("---"))
        {
            int end = text.IndexOf("\n---", 3, StringComparison.Ordinal);
            if (end > 0)
            {
                int nl = text.IndexOf('\n', end + 4);
                text = nl > 0 ? text[(nl + 1)..] : "";
            }
        }
        return text.Trim();
    }

    static readonly Dictionary<string, GgufInfo> HeaderCache = new();

    /// <summary>Reads the GGUF header of a remote file with ranged requests (a few MB, not the whole model), so
    /// layers, attention heads, experts and MTP layers are known before downloading.</summary>
    public static async Task<GgufInfo?> RemoteHeaderAsync(string repo, HfFile file, long totalBytes, CancellationToken ct = default)
    {
        var key = repo + "/" + file.Path;
        lock (HeaderCache) if (HeaderCache.TryGetValue(key, out var hit)) return hit;
        var url = $"https://huggingface.co/{repo}/resolve/main/{Uri.EscapeDataString(file.Path).Replace("%2F", "/")}";
        for (long len = 8L << 20; len <= 64L << 20; len *= 2)
        {
            var req = Req(url);
            req.Headers.Range = new RangeHeaderValue(0, Math.Min(len, file.Size) - 1);
            using var r = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!r.IsSuccessStatusCode) return null;
            var bytes = await r.Content.ReadAsByteArrayAsync(ct);
            try
            {
                using var ms = new MemoryStream(bytes);
                var info = GgufReader.Info(GgufReader.ReadMeta(ms), file.Path, totalBytes);
                lock (HeaderCache) HeaderCache[key] = info;
                return info;
            }
            catch (EndOfStreamException) { if (len >= file.Size) return null; }
            catch (InvalidDataException) { return null; }
        }
        return null;
    }

    public static async Task<List<HfFile>> FilesAsync(string repo)
    {
        var list = new List<HfFile>();
        async Task Walk(string sub)
        {
            var url = $"https://huggingface.co/api/models/{repo}/tree/main{(sub.Length > 0 ? "/" + Uri.EscapeDataString(sub).Replace("%2F", "/") : "")}";
            using var r = await Http.SendAsync(Req(url));
            r.EnsureSuccessStatusCode();
            using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
            foreach (var f in d.RootElement.EnumerateArray())
            {
                var type = f.GetProperty("type").GetString();
                var path = f.GetProperty("path").GetString() ?? "";
                if (type == "directory") { if (sub.Count(c => c == '/') < 2) await Walk(path); }
                else
                {
                    long size = f.TryGetProperty("lfs", out var lfs) && lfs.TryGetProperty("size", out var ls) ? ls.GetInt64() : L(f, "size");
                    list.Add(new HfFile(path, size));
                }
            }
        }
        await Walk("");
        return list;
    }

    /// <summary>Every file of a repo, at any depth (tree API with recursive=true, following pagination).</summary>
    public static async Task<List<HfFile>> FilesRecursiveAsync(string repo, CancellationToken ct = default)
    {
        var list = new List<HfFile>();
        string? url = $"https://huggingface.co/api/models/{repo}/tree/main?recursive=true&expand=false";
        while (url != null)
        {
            using var r = await Http.SendAsync(Req(url), ct);
            if (r.StatusCode == System.Net.HttpStatusCode.NotFound) throw new InvalidOperationException($"Hugging Face has no repo '{repo}'.");
            if (r.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
                throw new UnauthorizedAccessException($"'{repo}' is gated or private: accept its terms on huggingface.co and check the token in Settings.");
            r.EnsureSuccessStatusCode();
            using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            foreach (var f in d.RootElement.EnumerateArray())
            {
                if (f.GetProperty("type").GetString() != "file") continue;
                long size = f.TryGetProperty("lfs", out var lfs) && lfs.TryGetProperty("size", out var ls) ? ls.GetInt64() : L(f, "size");
                list.Add(new HfFile(f.GetProperty("path").GetString() ?? "", size));
            }
            url = null;
            if (r.Headers.TryGetValues("Link", out var links))
            {
                var m = Regex.Match(string.Join(",", links), @"<([^>]+)>;\s*rel=""next""");
                if (m.Success) url = m.Groups[1].Value;
            }
        }
        return list;
    }

    /// <summary>Groups a repo's model GGUFs by quant (shards together), smallest first. mmproj files are returned separately.</summary>
    public static (List<HfVariant> variants, List<HfFile> mmproj) Variants(string repo, List<HfFile> files)
    {
        // tiny GGUFs (imatrix data, vocab-only files, templates) are not models
        var ggufs = files.Where(f => f.IsGguf && !f.IsMmproj && f.Size >= 50L * 1024 * 1024).ToList();
        var variants = ggufs.GroupBy(f => f.Stem).Select(g => new HfVariant(repo, QuantOf(g.Key + ".gguf"), g.Key, g.OrderBy(f => f.Path).ToList()))
            .OrderBy(v => v.Size).ToList();
        return (variants, files.Where(f => f.IsMmproj).OrderBy(f => f.Size).ToList());
    }

    public static HfDownload Enqueue(string repo, HfVariant v, HfFile? mmproj, bool autoConfigure, string? presetName)
    {
        var dir = Path.Combine(ConfigStore.Current.HuggingFace.DownloadDir, repo.Replace('/', Path.DirectorySeparatorChar));
        var d = new HfDownload { Repo = repo, Title = $"{repo} · {v.Quant}", Files = v.Files, Mmproj = mmproj, TargetDir = dir, AutoConfigure = autoConfigure, PresetName = presetName };
        lock (Downloads) Downloads.Insert(0, d);
        Persist();
        _ = Task.Run(() => RunAsync(d));
        return d;
    }

    // ------------------------------------------------------------------ resume after a restart

    sealed record SavedDownload(string Repo, string Title, List<HfFile> Files, HfFile? Mmproj, string TargetDir, bool AutoConfigure, string? PresetName);

    static string StoreFile => Path.Combine(Paths.DataDir, "data", "downloads.json");

    /// <summary>Raised when a download is added, finishes or fails (the title bar indicator listens).</summary>
    public static event Action? ListChanged;

    /// <summary>Writes the unfinished model downloads to data\downloads.json so they can be resumed after a restart.</summary>
    static void Persist()
    {
        try
        {
            List<SavedDownload> open;
            lock (Downloads)
                open = Downloads.Where(d => d.Kind == "llm" && (d.State is "queued" or "downloading" || (d.State == "failed" && d.Retryable)))
                    .Select(d => new SavedDownload(d.Repo, d.Title, d.Files, d.Mmproj, d.TargetDir, d.AutoConfigure, d.PresetName)).ToList();
            Directory.CreateDirectory(Path.GetDirectoryName(StoreFile)!);
            File.WriteAllText(StoreFile, JsonSerializer.Serialize(open));
        }
        catch (Exception ex) { AppLog.Warn("hf", "Could not save the download list: " + ex.Message); }
        ListChanged?.Invoke();
    }

    /// <summary>Restarts the model downloads that did not finish in the last session (HuggingFace.ResumeDownloads).
    /// Partial files (.part) are continued with Range requests, so nothing already downloaded is fetched again.</summary>
    public static int ResumePending()
    {
        if (!ConfigStore.Current.HuggingFace.ResumeDownloads || !File.Exists(StoreFile)) return 0;
        List<SavedDownload>? saved;
        try { saved = JsonSerializer.Deserialize<List<SavedDownload>>(File.ReadAllText(StoreFile)); }
        catch (Exception ex) { AppLog.Warn("hf", "Could not read the download list: " + ex.Message); return 0; }
        int n = 0;
        foreach (var s in saved ?? new())
        {
            if (s.Files.Count == 0) continue;
            var d = new HfDownload { Repo = s.Repo, Title = s.Title, Files = s.Files, Mmproj = s.Mmproj, TargetDir = s.TargetDir, AutoConfigure = s.AutoConfigure, PresetName = s.PresetName };
            lock (Downloads) Downloads.Add(d);
            _ = Task.Run(() => RunAsync(d));
            n++;
        }
        if (n > 0)
        {
            AppLog.Info("hf", $"Resumed {n} download(s) from the last session");
            Notifier.Show(Loc.F("dl.resumed", n), string.Join(", ", saved!.Select(s => s.Title)), ToastKind.Info);
            ListChanged?.Invoke();
        }
        return n;
    }

    static async Task RunAsync(HfDownload d)
    {
        try
        {
            Directory.CreateDirectory(d.TargetDir);
            var drive = new DriveInfo(Path.GetPathRoot(d.TargetDir)!);
            long need = d.Total - ExistingBytes(d);
            if (drive.AvailableFreeSpace < need + 1L * 1024 * 1024 * 1024)
                throw new IOException($"Not enough space on {drive.Name}: {Fmt.Bytes(need)} needed, {Fmt.Bytes(drive.AvailableFreeSpace)} free");
            d.State = "downloading";
            d.Retryable = false;
            if (d.Kind == "llm") Persist(); else ListChanged?.Invoke();
            using var http = Net.Client(Timeout.InfiniteTimeSpan);
            long doneBefore = 0;
            var all = d.Files.Concat(d.Mmproj != null ? new[] { d.Mmproj } : Array.Empty<HfFile>()).ToList();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            long lastBytes = 0;
            var lastTick = sw.Elapsed;
            foreach (var f in all)
            {
                var dest = DestOf(d, f);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                if (File.Exists(dest) && (new FileInfo(dest).Length == f.Size || f.Size <= 0)) { doneBefore += f.Size; d.Done = doneBefore; continue; }
                var part = dest + ".part";
                long have = File.Exists(part) ? new FileInfo(part).Length : 0;
                var url = d.UrlOf?.Invoke(f) ?? $"https://huggingface.co/{d.Repo}/resolve/main/{Uri.EscapeDataString(f.Path).Replace("%2F", "/")}?download=true";
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        using var req = Req(url);
                        if (have > 0) req.Headers.Range = new RangeHeaderValue(have, null);
                        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, d.Cts.Token);
                        if ((int)resp.StatusCode == 416) break;
                        if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized || resp.StatusCode == System.Net.HttpStatusCode.Forbidden)
                            throw new UnauthorizedAccessException("Hugging Face refused the download. The repo may be gated: accept its terms on huggingface.co and check the token in Settings.");
                        resp.EnsureSuccessStatusCode();
                        if (have > 0 && resp.StatusCode != System.Net.HttpStatusCode.PartialContent) have = 0;
                        await using var src = await resp.Content.ReadAsStreamAsync(d.Cts.Token);
                        await using var dst = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20);
                        var buf = new byte[1 << 20];
                        int n;
                        // stall watchdog: a connection that delivers nothing for 45 s is dropped and resumed with a Range request
                        using var stall = CancellationTokenSource.CreateLinkedTokenSource(d.Cts.Token);
                        while (true)
                        {
                            stall.CancelAfter(TimeSpan.FromSeconds(45));
                            try { n = await src.ReadAsync(buf, stall.Token); }
                            catch (OperationCanceledException) when (!d.Cts.IsCancellationRequested) { throw new IOException("no data for 45 s (stalled connection)"); }
                            if (n <= 0) break;
                            await dst.WriteAsync(buf.AsMemory(0, n), d.Cts.Token);
                            have += n;
                            d.Done = doneBefore + have;
                            if ((sw.Elapsed - lastTick).TotalSeconds >= 1)
                            {
                                d.Speed = (d.Done - lastBytes) / (sw.Elapsed - lastTick).TotalSeconds;
                                lastBytes = d.Done;
                                lastTick = sw.Elapsed;
                                Progress?.Invoke(d);
                            }
                        }
                        break;
                    }
                    catch (Exception ex) when (ex is HttpRequestException or IOException && !d.Cts.IsCancellationRequested && attempt < 8)
                    {
                        AppLog.Warn("hf", $"{f.Path}: {ex.Message}; retrying");
                        await Task.Delay(3000 * (attempt + 1), d.Cts.Token);
                        have = File.Exists(part) ? new FileInfo(part).Length : 0;
                    }
                }
                File.Move(part, dest, true);
                doneBefore += f.Size;
                d.Done = doneBefore;
            }
            d.State = "configuring";
            Progress?.Invoke(d);
            if (d.OnDone != null) await d.OnDone(d);
            else if (d.AutoConfigure && Configure != null) d.CreatedPreset = await Configure(d);
            d.State = "done";
            AppLog.Info("hf", $"Downloaded {d.Title} to {d.TargetDir}");
            Notifier.Event("download.done", "Download finished", d.CreatedPreset != null ? $"{d.Title} was added as '{d.CreatedPreset}'." : d.Title);
        }
        catch (OperationCanceledException) { d.State = "cancelled"; }
        catch (Exception ex)
        {
            d.State = "failed";
            d.Error = ex.Message;
            d.Retryable = ex is HttpRequestException || (ex is IOException && !ex.Message.StartsWith("Not enough space"));
            AppLog.Error("hf", $"{d.Title}: {ex.Message}");
            Notifier.Event("download.failed", "Download failed", $"{d.Title}: {ex.Message}");
        }
        if (d.Kind == "llm") Persist(); else ListChanged?.Invoke();
        Progress?.Invoke(d);
    }

    static long ExistingBytes(HfDownload d)
    {
        long n = 0;
        foreach (var f in d.Files.Concat(d.Mmproj != null ? new[] { d.Mmproj } : Array.Empty<HfFile>()))
        {
            var dest = DestOf(d, f);
            if (File.Exists(dest)) n += new FileInfo(dest).Length;
            else if (File.Exists(dest + ".part")) n += new FileInfo(dest + ".part").Length;
        }
        return n;
    }

    static string DestOf(HfDownload d, HfFile f) => d.DestOf?.Invoke(f) ?? Path.Combine(d.TargetDir, Path.GetFileName(f.Path));

    /// <summary>Queues a download of arbitrary files (ComfyUI models, speech models) with the same progress, resume and retry handling.</summary>
    public static HfDownload EnqueueFiles(string kind, string title, string repo, List<HfFile> files, string targetDir,
        Func<HfFile, string>? urlOf, Func<HfFile, string>? destOf, Func<HfDownload, Task>? onDone)
    {
        var d = new HfDownload { Kind = kind, Repo = repo, Title = title, Files = files, TargetDir = targetDir, AutoConfigure = false, UrlOf = urlOf, DestOf = destOf, OnDone = onDone };
        lock (Downloads) Downloads.Insert(0, d);
        ListChanged?.Invoke();
        _ = Task.Run(() => RunAsync(d));
        return d;
    }

    /// <summary>Size of a file behind a URL (HEAD, following redirects); 0 if unknown.</summary>
    public static async Task<long> RemoteSizeAsync(string url, CancellationToken ct = default)
    {
        try
        {
            using var http = Net.Client(TimeSpan.FromSeconds(30));
            using var req = Req(url);
            req.Method = HttpMethod.Head;
            using var r = await http.SendAsync(req, ct);
            if (r.Headers.TryGetValues("x-linked-size", out var v) && long.TryParse(v.First(), out var linked)) return linked;
            return r.Content.Headers.ContentLength ?? 0;
        }
        catch { return 0; }
    }

    public static string ModelPathOf(HfDownload d) => Path.Combine(d.TargetDir, Path.GetFileName(d.Files.OrderBy(f => f.Path).First().Path));
    public static string? MmprojPathOf(HfDownload d) => d.Mmproj == null ? null : Path.Combine(d.TargetDir, Path.GetFileName(d.Mmproj.Path));
}
