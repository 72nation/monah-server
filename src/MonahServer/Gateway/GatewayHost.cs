using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MonahServer.Core;

namespace MonahServer.Gateway;

/// <summary>A gateway route served by the app itself (image generation, speech, ...).</summary>
public delegate Task GatewayHandler(HttpContext ctx, ApiUser user, JsonNode? body);

/// <summary>Live per-request event for the dashboard.</summary>
public sealed record GatewayEvent(DateTime Time, string User, string Model, string Endpoint, int Status, long Tokens, long DurationMs);

/// <summary>
/// The public entry point (default 0.0.0.0:8504). Authenticates API users, enforces their limits,
/// maps reasoning-effort aliases, forwards to llama-server's loopback router and records usage.
/// </summary>
public static class GatewayHost
{
    static WebApplication? _app;
    static readonly HttpClient Upstream = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        AutomaticDecompression = DecompressionMethods.None,
        UseProxy = false,
    }) { Timeout = Timeout.InfiniteTimeSpan };

    static readonly ConcurrentDictionary<string, Queue<DateTime>> RateWindows = new();
    static readonly ConcurrentDictionary<string, int> InFlightByUser = new();
    static int _inFlight;

    /// <summary>Routes handled inside the app instead of llama-server (path → handler).</summary>
    public static readonly ConcurrentDictionary<string, GatewayHandler> Handlers = new(StringComparer.OrdinalIgnoreCase);

    public static Func<string> InternalKey { get; set; } = () => "";

    /// <summary>Models served outside llama-server (ComfyUI workflows, speech models), appended to GET /v1/models.</summary>
    public static Func<IEnumerable<JsonObject>>? ExtraModels { get; set; }

    /// <summary>Paths that run a model in llama-server; requests to them hold a <see cref="Services.ResourceManager"/> lease.</summary>
    static readonly string[] InferencePaths = { "/v1/chat/completions", "/v1/completions", "/v1/responses", "/v1/messages", "/v1/embeddings", "/v1/rerank", "/v1/reranking", "/completion", "/completions", "/chat/completions", "/embedding", "/embeddings", "/rerank", "/reranking", "/infill", "/tts", "/v1/messages/count_tokens" };
    public static bool Running => _app != null;
    public static int InFlight => _inFlight;
    public static string? LastError { get; private set; }
    public static event Action<GatewayEvent>? Request;
    public static event Action? StateChanged;

    static readonly string[] HopHeaders = { "Connection", "Keep-Alive", "Proxy-Authenticate", "Proxy-Authorization", "TE", "Trailer", "Transfer-Encoding", "Upgrade", "Host", "Authorization", "x-api-key", "api-key", "Content-Length" };
    static readonly string[] AdminPrefixes = { "/models/load", "/models/unload", "/models/sse", "/slots", "/metrics", "/props" };
    static readonly string[] ApiPrefixes = { "/v1/", "/models", "/props", "/health", "/tts", "/metrics", "/slots", "/tokenize", "/detokenize", "/apply-template", "/completion", "/infill", "/embedding", "/rerank", "/reranking" };

    public static async Task StartAsync()
    {
        await StopAsync();
        var cfg = ConfigStore.Current.Network;
        try
        {
            var b = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ApplicationName = "MonahServer.Gateway" });
            b.Logging.ClearProviders();
            b.WebHost.ConfigureKestrel(k =>
            {
                k.Limits.MaxRequestBodySize = (long)cfg.MaxRequestBodyMB * 1024 * 1024;
                k.Limits.KeepAliveTimeout = TimeSpan.FromMinutes(5);
                k.Limits.RequestHeadersTimeout = TimeSpan.FromMinutes(1);
                k.Limits.MinResponseDataRate = null;
                k.Limits.MinRequestBodyDataRate = null;
                if (cfg.Host is "0.0.0.0" or "*" or "") k.ListenAnyIP(cfg.Port);
                else k.Listen(IPAddress.Parse(cfg.Host), cfg.Port);
            });
            var app = b.Build();
            app.Run(Handle);
            await app.StartAsync();
            _app = app;
            LastError = null;
            AppLog.Info("gateway", $"Gateway listening on {cfg.Host}:{cfg.Port}");
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            AppLog.Error("gateway", $"Gateway could not start on port {cfg.Port}: {ex.Message}");
        }
        StateChanged?.Invoke();
    }

    public static async Task StopAsync()
    {
        var a = _app;
        _app = null;
        if (a != null)
        {
            try { using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3)); await a.StopAsync(cts.Token); await a.DisposeAsync(); } catch { }
            AppLog.Info("gateway", "Gateway stopped");
            StateChanged?.Invoke();
        }
    }

    static string? PresentedKey(HttpRequest r)
    {
        var auth = r.Headers.Authorization.ToString();
        if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return auth[7..].Trim();
        var x = r.Headers["x-api-key"].ToString();
        if (x.Length > 0) return x.Trim();
        x = r.Headers["api-key"].ToString();
        return x.Length > 0 ? x.Trim() : null;
    }

    static string ClientIp(HttpContext ctx)
    {
        if (ConfigStore.Current.Network.TrustForwardedHeaders)
        {
            var f = ctx.Request.Headers["X-Forwarded-For"].ToString();
            if (f.Length > 0) return f.Split(',')[0].Trim();
            var cf = ctx.Request.Headers["CF-Connecting-IP"].ToString();
            if (cf.Length > 0) return cf;
        }
        return ctx.Connection.RemoteIpAddress?.ToString() ?? "";
    }

    static Task Error(HttpContext ctx, int status, string message, string type = "invalid_request_error")
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json";
        return ctx.Response.WriteAsync(JsonSerializer.Serialize(new { error = new { message, type, code = status } }));
    }

    static void Cors(HttpContext ctx)
    {
        var origins = ConfigStore.Current.Network.CorsOrigins;
        if (string.IsNullOrWhiteSpace(origins)) return;
        var origin = ctx.Request.Headers.Origin.ToString();
        if (origins == "*") ctx.Response.Headers["Access-Control-Allow-Origin"] = "*";
        else if (origin.Length > 0 && origins.Split(',').Any(o => o.Trim().Equals(origin, StringComparison.OrdinalIgnoreCase)))
            ctx.Response.Headers["Access-Control-Allow-Origin"] = origin;
        ctx.Response.Headers["Access-Control-Allow-Headers"] = "Authorization, Content-Type, x-api-key, api-key, anthropic-version";
        ctx.Response.Headers["Access-Control-Allow-Methods"] = "GET, POST, PUT, DELETE, OPTIONS";
    }

    static async Task Handle(HttpContext ctx)
    {
        var cfg = ConfigStore.Current;
        var path = ctx.Request.Path.Value ?? "/";
        Cors(ctx);
        if (HttpMethods.IsOptions(ctx.Request.Method)) { ctx.Response.StatusCode = 204; return; }

        if (path.Equals("/health", StringComparison.OrdinalIgnoreCase) || path.Equals("/v1/health", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Response.ContentType = "application/json";
            bool up = App.Current?.Server?.State == Services.ServerState.Running;
            ctx.Response.StatusCode = up ? 200 : 503;
            await ctx.Response.WriteAsync(up ? "{\"status\":\"ok\"}" : "{\"status\":\"unavailable\"}");
            return;
        }

        // generated files (images, 3D models, audio) are served by their unguessable name, like OpenAI's signed links
        if (HttpMethods.IsGet(ctx.Request.Method) && await Services.GeneratedFiles.TryServeAsync(ctx)) return;

        bool isApi = ApiPrefixes.Any(p => path.StartsWith(p, StringComparison.OrdinalIgnoreCase)) || Handlers.ContainsKey(path);
        if (!isApi && !cfg.Network.ExposeWebUi) { await Error(ctx, 404, "Not found", "not_found"); return; }

        // ---- authentication
        ApiUser? user;
        var ip = ClientIp(ctx);
        if (cfg.Network.RequireApiKey)
        {
            user = UsersStore.Authenticate(PresentedKey(ctx.Request));
            if (user == null)
            {
                AppLog.Warn("gateway", $"401 {ctx.Request.Method} {path} from {ip}: missing or unknown API key");
                Notifier.Event("auth.failed", "Rejected request", $"Unknown API key from {ip}");
                await Error(ctx, 401, "Invalid or missing API key", "authentication_error");
                return;
            }
            if (!user.Enabled) { await Error(ctx, 403, "This API key is disabled", "permission_error"); return; }
            if (user.Expired) { await Error(ctx, 403, "This API key has expired", "permission_error"); return; }
        }
        else user = new ApiUser { Id = "anonymous", Name = "Anonymous", Role = UserRole.User };

        if (!user.IsAdmin && AdminPrefixes.Any(p => path.StartsWith(p, StringComparison.OrdinalIgnoreCase)) && !(path.StartsWith("/props") && HttpMethods.IsGet(ctx.Request.Method)))
        {
            await Error(ctx, 403, "This endpoint needs an admin key", "permission_error");
            return;
        }

        // ---- rate limit and concurrency
        if (user.RateLimitPerMinute > 0)
        {
            var q = RateWindows.GetOrAdd(user.Id, _ => new Queue<DateTime>());
            bool limited;
            int retry = 1;
            lock (q)
            {
                while (q.Count > 0 && q.Peek() < DateTime.UtcNow.AddMinutes(-1)) q.Dequeue();
                limited = q.Count >= user.RateLimitPerMinute;
                if (limited) retry = Math.Max(1, (int)Math.Ceiling((q.Peek().AddMinutes(1) - DateTime.UtcNow).TotalSeconds));
                else q.Enqueue(DateTime.UtcNow);
            }
            if (limited)
            {
                ctx.Response.Headers["Retry-After"] = retry.ToString(System.Globalization.CultureInfo.InvariantCulture);
                await Error(ctx, 429, $"Rate limit of {user.RateLimitPerMinute} requests per minute reached", "rate_limit_error");
                return;
            }
        }
        if (user.MonthlyTokenQuota > 0 && UsageDb.TokensThisMonth(user.Id) >= user.MonthlyTokenQuota)
        {
            Notifier.Event("quota.exceeded", "Token quota reached", $"{user.Name} used the monthly quota of {user.MonthlyTokenQuota:N0} tokens");
            await Error(ctx, 429, "Monthly token quota reached", "rate_limit_error");
            return;
        }
        int mine = InFlightByUser.AddOrUpdate(user.Id, 1, (_, v) => v + 1);
        if (user.MaxConcurrent > 0 && mine > user.MaxConcurrent)
        {
            InFlightByUser.AddOrUpdate(user.Id, 0, (_, v) => Math.Max(0, v - 1));
            await Error(ctx, 429, $"At most {user.MaxConcurrent} concurrent requests for this key", "rate_limit_error");
            return;
        }

        Interlocked.Increment(ref _inFlight);
        UsersStore.Touch(user, ip);
        var sw = Stopwatch.StartNew();
        string model = "";
        bool stream = false;
        int status = 0;
        string? err = null;
        var sniff = new UsageSniffer();
        try
        {
            // ---- body (JSON requests are parsed so we can check the model and map aliases)
            byte[]? bodyBytes = null;
            JsonNode? json = null;
            bool isJson = ctx.Request.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true;
            if (isJson && (HttpMethods.IsPost(ctx.Request.Method) || HttpMethods.IsPut(ctx.Request.Method)))
            {
                using var ms = new MemoryStream();
                await ctx.Request.Body.CopyToAsync(ms, ctx.RequestAborted);
                bodyBytes = ms.ToArray();
                try { json = JsonNode.Parse(bodyBytes); } catch { json = null; }
                if (json is JsonObject o)
                {
                    model = o["model"]?.GetValue<string>() ?? "";
                    stream = o["stream"]?.GetValueKind() == JsonValueKind.True;
                    bool changed = false;
                    if (o["reasoning_effort"] is JsonValue rv && rv.TryGetValue<string>(out var eff) &&
                        cfg.Network.ReasoningEffortAliases.TryGetValue(eff, out var mapped) && mapped != eff)
                    {
                        o["reasoning_effort"] = mapped;
                        changed = true;
                    }
                    if (stream && path.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase) && o["stream_options"] == null)
                    {
                        o["stream_options"] = new JsonObject { ["include_usage"] = true };
                        changed = true;
                    }
                    if (changed) bodyBytes = Encoding.UTF8.GetBytes(o.ToJsonString());
                }
            }
            else if (HttpMethods.IsGet(ctx.Request.Method)) model = ctx.Request.Query["model"].ToString();

            if (!user.CanUseModel(model))
            {
                status = 403;
                await Error(ctx, 403, $"This key may not use model '{model}'", "permission_error");
                return;
            }

            if (Handlers.TryGetValue(path, out var handler))
            {
                await handler(ctx, user, json);
                status = ctx.Response.StatusCode;
                return;
            }

            bool isModels = HttpMethods.IsGet(ctx.Request.Method) && (path.Equals("/v1/models", StringComparison.OrdinalIgnoreCase) || path.Equals("/models", StringComparison.OrdinalIgnoreCase));

            // ---- make sure the model is loaded and has room (smart VRAM management), and mark it busy while it runs
            IDisposable? lease = null;
            if (model.Length > 0 && HttpMethods.IsPost(ctx.Request.Method) && InferencePaths.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                try { lease = await Services.ResourceManager.AcquireLlmAsync(model, ctx.RequestAborted); }
                catch (Services.ResourceBusyException ex)
                {
                    status = 503;
                    err = ex.Message;
                    ctx.Response.Headers["Retry-After"] = "30";
                    await Error(ctx, 503, ex.Message, "server_busy");
                    return;
                }
                catch (InvalidOperationException ex)
                {
                    status = 503;
                    err = ex.Message;
                    await Error(ctx, 503, ex.Message, "server_error");
                    return;
                }
            }
            using var leaseScope = lease;

            // ---- forward to the router
            var target = $"http://127.0.0.1:{cfg.Server.InternalPort}{path}{ctx.Request.QueryString}";
            using var req = new HttpRequestMessage(new HttpMethod(ctx.Request.Method), target);
            if (bodyBytes != null) req.Content = new ByteArrayContent(bodyBytes);
            else if (ctx.Request.ContentLength > 0 || ctx.Request.Headers.TransferEncoding.Count > 0) req.Content = new StreamContent(ctx.Request.Body);
            foreach (var h in ctx.Request.Headers)
            {
                if (HopHeaders.Contains(h.Key, StringComparer.OrdinalIgnoreCase)) continue;
                if (h.Key.StartsWith("Content-", StringComparison.OrdinalIgnoreCase)) { req.Content?.Headers.TryAddWithoutValidation(h.Key, h.Value.ToArray()); continue; }
                req.Headers.TryAddWithoutValidation(h.Key, h.Value.ToArray());
            }
            var ik = InternalKey();
            if (ik.Length > 0) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + ik);

            using var resp = await Upstream.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ctx.RequestAborted);
            status = (int)resp.StatusCode;
            ctx.Response.StatusCode = status;
            foreach (var h in resp.Headers.Concat(resp.Content.Headers))
            {
                if (h.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) || h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
                if (h.Key.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase)) continue;
                ctx.Response.Headers[h.Key] = h.Value.ToArray();
            }

            await using var up = await resp.Content.ReadAsStreamAsync(ctx.RequestAborted);
            if (isModels)
            {
                var text = await new StreamReader(up).ReadToEndAsync();
                try
                {
                    var node = JsonNode.Parse(text)!;
                    if (node["data"] is JsonArray arr)
                    {
                        foreach (var x in arr.OfType<JsonObject>())
                            if (x["monah"] == null) x["monah"] = new JsonObject { ["kind"] = KindOfLlm(x), ["runtime"] = "llama.cpp" };
                        AppendExtras(arr);
                        foreach (var m in arr.ToList())
                            if (!user.CanUseModel(m?["id"]?.GetValue<string>())) arr.Remove(m);
                    }
                    text = node.ToJsonString();
                }
                catch { }
                ctx.Response.Headers.Remove("Content-Length");
                await ctx.Response.WriteAsync(text);
            }
            else
            {
                var buf = new byte[16 * 1024];
                int n;
                bool isStream = resp.Content.Headers.ContentType?.MediaType?.Contains("event-stream") == true;
                while ((n = await up.ReadAsync(buf, ctx.RequestAborted)) > 0)
                {
                    if (sniff.TtftMs < 0) sniff.TtftMs = sw.ElapsedMilliseconds;
                    await ctx.Response.Body.WriteAsync(buf.AsMemory(0, n), ctx.RequestAborted);
                    if (isStream) await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
                    sniff.Feed(buf, n, isStream);
                }
                sniff.Finish(isStream);
            }
            if (status >= 400) err = sniff.ErrorText;
        }
        catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested)
        {
            status = 499;
            err = "client closed the request";
        }
        catch (HttpRequestException) when (path.Equals("/v1/models", StringComparison.OrdinalIgnoreCase) && HttpMethods.IsGet(ctx.Request.Method) && !ctx.Response.HasStarted)
        {
            // llama-server is down: still list the image, 3D and speech models
            status = 200;
            var arr = new JsonArray();
            AppendExtras(arr);
            foreach (var m in arr.ToList()) if (!user.CanUseModel(m?["id"]?.GetValue<string>())) arr.Remove(m);
            ctx.Response.ContentType = "application/json";
            await ctx.Response.WriteAsync(new JsonObject { ["object"] = "list", ["data"] = arr }.ToJsonString());
        }
        catch (HttpRequestException ex)
        {
            status = 502;
            err = "llama-server is not reachable: " + ex.Message;
            if (!ctx.Response.HasStarted) await Error(ctx, 502, "The model server is not running or still starting", "server_error");
        }
        catch (Exception ex)
        {
            status = 500;
            err = ex.Message;
            AppLog.Error("gateway", $"{path}: {ex.Message}");
            if (!ctx.Response.HasStarted) await Error(ctx, 500, "Gateway error: " + ex.Message, "server_error");
        }
        finally
        {
            sw.Stop();
            if (ctx.Items.TryGetValue("monah.model", out var tracked) && tracked is string tm && tm.Length > 0) model = tm;
            Interlocked.Decrement(ref _inFlight);
            InFlightByUser.AddOrUpdate(user.Id, 0, (_, v) => Math.Max(0, v - 1));
            bool countable = !path.Equals("/v1/models", StringComparison.OrdinalIgnoreCase) && !path.StartsWith("/models", StringComparison.OrdinalIgnoreCase) && !path.StartsWith("/props");
            if (countable || status >= 400)
            {
                var rec = new UsageRecord(DateTime.Now, user.Id, user.Name, model, path, ctx.Request.Method, status,
                    sniff.Prompt, sniff.Completion, sw.ElapsedMilliseconds, Math.Max(0, sniff.TtftMs), stream, ip,
                    ctx.Request.Headers.UserAgent.ToString(), err);
                UsageDb.Add(rec);
                try { Request?.Invoke(new GatewayEvent(rec.Time, user.Name, model, path, status, sniff.Prompt + sniff.Completion, sw.ElapsedMilliseconds)); } catch { }
            }
            if (status >= 500) AppLog.Warn("gateway", $"{status} {ctx.Request.Method} {path} ({user.Name}): {err}");
            else AppLog.Debug("gateway", $"{status} {ctx.Request.Method} {path} {model} ({user.Name}, {sw.ElapsedMilliseconds} ms, {sniff.Prompt}+{sniff.Completion} tok)");
        }
    }

    static void AppendExtras(JsonArray arr)
    {
        if (ExtraModels == null) return;
        try
        {
            foreach (var x in ExtraModels())
                if (!arr.Any(m => m?["id"]?.ToString() == x["id"]?.ToString())) arr.Add(x);
        }
        catch (Exception ex) { AppLog.Debug("gateway", "extra models: " + ex.Message); }
    }

    /// <summary>chat, embedding or rerank, from the router's model entry and the preset.</summary>
    static string KindOfLlm(JsonObject m)
    {
        var id = m["id"]?.ToString() ?? "";
        var p = App.Current?.Presets?.Find(id);
        if (p?.Get("rerank") is "true" or "on" or "1" || p?.Get("reranking") is "true" or "on" or "1") return "rerank";
        if (p?.Get("embeddings") is "true" or "on" or "1" || p?.Get("embedding") is "true" or "on" or "1") return "embedding";
        var inputs = m["architecture"]?["input_modalities"]?.AsArray().Select(x => x?.ToString()).ToList();
        if (inputs?.Contains("audio") == true) return "omni";
        return inputs?.Contains("image") == true ? "vision" : "chat";
    }

    /// <summary>Reads token usage out of JSON or SSE responses (OpenAI, Anthropic and llama.cpp shapes).</summary>
    sealed class UsageSniffer
    {
        public long Prompt, Completion;
        public long TtftMs = -1;
        public string? ErrorText;
        readonly MemoryStream _all = new();
        readonly StringBuilder _line = new();
        const int MaxBuffer = 16 * 1024 * 1024;

        public void Feed(byte[] buf, int n, bool sse)
        {
            if (!sse)
            {
                if (_all.Length < MaxBuffer) _all.Write(buf, 0, n);
                return;
            }
            var s = Encoding.UTF8.GetString(buf, 0, n);
            foreach (var ch in s)
            {
                if (ch == '\n') { Line(_line.ToString()); _line.Clear(); }
                else if (_line.Length < 1_000_000) _line.Append(ch);
            }
        }

        public void Finish(bool sse)
        {
            if (sse) { if (_line.Length > 0) Line(_line.ToString()); return; }
            if (_all.Length == 0) return;
            try
            {
                var text = Encoding.UTF8.GetString(_all.ToArray());
                var node = JsonNode.Parse(text);
                Take(node);
                if (node?["error"] is JsonNode e) ErrorText = e["message"]?.ToString() ?? e.ToString();
            }
            catch { }
        }

        void Line(string line)
        {
            line = line.TrimEnd('\r');
            if (!line.StartsWith("data:")) return;
            var payload = line[5..].Trim();
            if (payload.Length == 0 || payload == "[DONE]" || !payload.Contains("usage") && !payload.Contains("timings") && !payload.Contains("error")) return;
            try
            {
                var node = JsonNode.Parse(payload);
                Take(node);
                if (node?["error"] is JsonNode e) ErrorText = e["message"]?.ToString() ?? e.ToString();
            }
            catch { }
        }

        void Take(JsonNode? n)
        {
            if (n == null) return;
            var u = n["usage"] ?? n["response"]?["usage"] ?? n["message"]?["usage"];
            if (u != null)
            {
                long p = Num(u["prompt_tokens"]) ?? Num(u["input_tokens"]) ?? 0;
                long c = Num(u["completion_tokens"]) ?? Num(u["output_tokens"]) ?? 0;
                if (p > 0) Prompt = p;
                if (c > 0) Completion = c;
            }
            else if (n["timings"] is JsonNode t)
            {
                long p = Num(t["prompt_n"]) ?? 0, c = Num(t["predicted_n"]) ?? 0;
                if (Prompt == 0 && p > 0) Prompt = p;
                if (Completion == 0 && c > 0) Completion = c;
            }
        }

        static long? Num(JsonNode? n)
        {
            try { return n == null ? null : n.GetValue<long>(); }
            catch { try { return (long?)n!.GetValue<double>(); } catch { return null; } }
        }
    }
}
