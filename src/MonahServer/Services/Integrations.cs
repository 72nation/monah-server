using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using MonahServer.Core;
using MonahServer.Gateway;
using MonahServer.Services.Comfy;
using MonahServer.Services.Speech;

namespace MonahServer.Services;

/// <summary>
/// OpenAI-compatible routes the gateway serves itself (not llama-server):
/// <list type="bullet">
/// <item>POST /v1/images/generations, /v1/images/edits: ComfyUI workflows (or a custom OpenAI-compatible endpoint).</item>
/// <item>POST /v1/3d/generations: image or prompt to a 3D model (GLB) through a ComfyUI workflow. Monah extension.</item>
/// <item>POST /v1/audio/transcriptions, /v1/audio/translations: built-in speech runtime, a whisper.cpp server or an OpenAI-compatible server.</item>
/// <item>POST /v1/audio/speech: built-in speech runtime or an OpenAI-compatible server. GET /v1/audio/voices lists voices (extension).</item>
/// </list>
/// Served models are added to GET /v1/models through <see cref="ExtraModels"/>.
/// </summary>
public static class Integrations
{
    static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromMinutes(30) };

    /// <summary>Registers the routes with the gateway.</summary>
    public static void Register()
    {
        GatewayHost.Handlers["/v1/images/generations"] = ImagesAsync;
        GatewayHost.Handlers["/v1/images/edits"] = EditsAsync;
        GatewayHost.Handlers["/v1/3d/generations"] = ThreeDAsync;
        GatewayHost.Handlers["/v1/audio/transcriptions"] = (ctx, u, b) => SttAsync(ctx, u, false);
        GatewayHost.Handlers["/v1/audio/translations"] = (ctx, u, b) => SttAsync(ctx, u, true);
        GatewayHost.Handlers["/v1/audio/speech"] = TtsAsync;
        GatewayHost.Handlers["/v1/audio/voices"] = VoicesAsync;
        GatewayHost.ExtraModels = ExtraModels;
    }

    /// <summary>ComfyUI workflows and installed speech models, as /v1/models entries.</summary>
    public static IEnumerable<JsonObject> ExtraModels()
    {
        long created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var w in ComfyService.Served())
            yield return new JsonObject
            {
                ["id"] = w.Id, ["object"] = "model", ["created"] = created, ["owned_by"] = "comfyui",
                ["monah"] = new JsonObject { ["kind"] = w.Task, ["title"] = w.Title, ["runtime"] = "comfyui", ["endpoint"] = EndpointOf(w.Task) },
            };
        var c = ConfigStore.Current.Integrations;
        foreach (var m in SpeechService.Installed)
        {
            bool on = m.Kind == "stt" ? c.Stt.Provider != "off" : c.Tts.Provider != "off";
            if (!on) continue;
            yield return new JsonObject
            {
                ["id"] = m.Id, ["object"] = "model", ["created"] = created, ["owned_by"] = "monah-speech",
                ["monah"] = new JsonObject { ["kind"] = m.Kind, ["title"] = m.Title, ["runtime"] = "sherpa-onnx", ["family"] = m.Family, ["endpoint"] = m.Kind == "stt" ? "/v1/audio/transcriptions" : "/v1/audio/speech" },
            };
        }
    }

    static string EndpointOf(string task) => task switch { "edit" => "/v1/images/edits", "3d" => "/v1/3d/generations", _ => "/v1/images/generations" };

    // ------------------------------------------------------------------ helpers

    static Task Fail(HttpContext ctx, int code, string msg, string type = "invalid_request_error", string? param = null)
    {
        ctx.Response.StatusCode = code;
        ctx.Response.ContentType = "application/json";
        var err = new JsonObject { ["message"] = msg, ["type"] = type, ["code"] = code };
        if (param != null) err["param"] = param;
        return ctx.Response.WriteAsync(new JsonObject { ["error"] = err }.ToJsonString());
    }

    static Task Json(HttpContext ctx, JsonNode body)
    {
        ctx.Response.ContentType = "application/json";
        return ctx.Response.WriteAsync(body.ToJsonString());
    }

    static void Track(HttpContext ctx, string model) => ctx.Items["monah.model"] = model;

    /// <summary>Maps exceptions to OpenAI-style errors.</summary>
    static async Task Guard(HttpContext ctx, Func<Task> body)
    {
        try { await body(); }
        catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested) { throw; }
        catch (ResourceBusyException ex) { ctx.Response.Headers["Retry-After"] = "30"; await Fail(ctx, 503, ex.Message, "server_busy"); }
        catch (ComfyModelsMissingException ex) { await Fail(ctx, 424, ex.Message, "model_not_ready"); }
        catch (ArgumentException ex) { await Fail(ctx, 400, ex.Message); }
        catch (HttpRequestException ex) { await Fail(ctx, 502, "The service is not reachable: " + ex.Message, "server_error"); }
        catch (TimeoutException ex) { await Fail(ctx, 504, ex.Message, "timeout"); }
        catch (Exception ex)
        {
            AppLog.Warn("integrations", $"{ctx.Request.Path}: {ex}");
            if (!ctx.Response.HasStarted) await Fail(ctx, 500, ex.Message, "server_error");
        }
    }

    static (int?, int?) ParseSize(string? s)
    {
        if (s != null && s.Split('x') is { Length: 2 } p && int.TryParse(p[0], out var w) && int.TryParse(p[1], out var h))
            return (Math.Clamp(w, 64, 4096) / 16 * 16, Math.Clamp(h, 64, 4096) / 16 * 16);
        return (null, null); // "auto" or missing: the workflow's own size
    }

    static int Int(JsonNode? n, int def)
    {
        if (n is not JsonValue v) return def;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<double>(out var d)) return (int)d;
        return v.TryGetValue<string>(out var s) && int.TryParse(s, out var p) ? p : def;
    }

    static long? Long(JsonNode? n) => n is JsonValue v ? v.TryGetValue<long>(out var l) ? l : v.TryGetValue<double>(out var d) ? (long)d : v.TryGetValue<string>(out var s) && long.TryParse(s, out var p) ? p : null : null;

    /// <summary>Image bytes from a data URL, raw base64, one of our /v1/generated links, or a public http(s) URL.</summary>
    static async Task<byte[]> FetchImageAsync(string src, CancellationToken ct)
    {
        src = src.Trim();
        if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var comma = src.IndexOf(',');
            if (comma < 0) throw new ArgumentException("Bad data URL.");
            return Convert.FromBase64String(src[(comma + 1)..]);
        }
        if (Uri.TryCreate(src, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https"))
        {
            if (u.AbsolutePath.StartsWith(GeneratedFiles.Prefix, StringComparison.OrdinalIgnoreCase))
            {
                var local = Path.Combine(GeneratedFiles.Dir, Path.GetFileName(u.AbsolutePath));
                if (File.Exists(local)) return await File.ReadAllBytesAsync(local, ct);
            }
            // no requests into this PC or the private network on a client's behalf
            foreach (var ip in await Dns.GetHostAddressesAsync(u.DnsSafeHost, ct))
                if (IsPrivate(ip)) throw new ArgumentException("Image URLs must be public. Send the image as base64 or a data URL instead.");
            using var r = await Http.GetAsync(u, ct);
            r.EnsureSuccessStatusCode();
            return await r.Content.ReadAsByteArrayAsync(ct);
        }
        try { return Convert.FromBase64String(src); }
        catch { throw new ArgumentException("image must be a data URL, base64 or an http(s) URL."); }
    }

    static bool IsPrivate(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return true;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6) return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal || ip.IsIPv4MappedToIPv6 && IsPrivate(ip.MapToIPv4());
        var b = ip.GetAddressBytes();
        return b[0] == 10 || b[0] == 127 || b[0] == 169 && b[1] == 254 || b[0] == 172 && b[1] >= 16 && b[1] <= 31 || b[0] == 192 && b[1] == 168 || b[0] == 100 && b[1] >= 64 && b[1] <= 127 || b[0] == 0;
    }

    static JsonArray OutputsJson(HttpContext ctx, List<ComfyOutput> outs, string format, string? prompt)
    {
        var arr = new JsonArray();
        foreach (var o in outs)
        {
            var item = new JsonObject();
            if (format == "url") item["url"] = GeneratedFiles.Save(ctx, o.Data, Path.GetExtension(o.FileName));
            else item["b64_json"] = Convert.ToBase64String(o.Data);
            if (prompt != null) item["revised_prompt"] = prompt;
            if (o.Kind != "image") { item["format"] = Path.GetExtension(o.FileName).TrimStart('.'); item["mime_type"] = o.Mime; }
            arr.Add(item);
        }
        return arr;
    }

    /// <summary>An image reference in any of the shapes clients send: "data:…", "https://…", {"image_url":"…"}, {"image_url":{"url":"…"}}, {"url":"…"}, {"b64_json":"…"}.</summary>
    static string? Src(JsonNode? n) => n switch
    {
        JsonValue v => v.ToString(),
        JsonObject o => (o["image_url"] is JsonObject u ? u["url"]?.ToString() : o["image_url"]?.ToString()) ?? o["url"]?.ToString() ?? o["b64_json"]?.ToString(),
        _ => null,
    };

    static string ResponseFormat(string? f) => f is "url" ? "url" : "b64_json";

    // ------------------------------------------------------------------ images

    static Task ImagesAsync(HttpContext ctx, ApiUser user, JsonNode? body) => Guard(ctx, async () =>
    {
        var cfg = ConfigStore.Current.Integrations.ImageGen;
        if (body is not JsonObject o) { await Fail(ctx, 400, "Send a JSON body with a prompt."); return; }
        if (cfg.Provider == "openai") { await ForwardJsonAsync(ctx, cfg, "/images/generations", o); return; }
        if (cfg.Provider != "comfyui") { await Fail(ctx, 501, "Image generation is turned off in Monah Server → Integrations.", "not_implemented"); return; }
        var prompt = o["prompt"]?.ToString() ?? "";
        if (prompt.Length == 0) { await Fail(ctx, 400, "prompt is required", param: "prompt"); return; }
        var model = o["model"]?.ToString();
        var w = ComfyService.Resolve(model, "image");
        if (w == null) { await Fail(ctx, 404, model is { Length: > 0 } ? $"The model '{model}' does not exist or is not an image model" : "No image model is set up. Add a ComfyUI workflow in Monah Server → Integrations.", "invalid_request_error", "model"); return; }
        if (!user.CanUseModel(w.Id)) { await Fail(ctx, 403, $"This key may not use model '{w.Id}'", "permission_error"); return; }
        Track(ctx, w.Id);
        var (width, height) = ParseSize(o["size"]?.ToString());
        var req = new ComfyRequest
        {
            Prompt = prompt, Negative = o["negative_prompt"]?.ToString() ?? "", Seed = Long(o["seed"]), Width = width, Height = height,
            Steps = o["steps"] != null ? Int(o["steps"], 0) : null, N = Math.Clamp(Int(o["n"], 1), 1, 10),
        };
        var outs = (await ComfyService.RunAsync(w, req, ctx.RequestAborted)).Where(x => x.Kind == "image").Take(req.N).ToList();
        await Json(ctx, new JsonObject
        {
            ["created"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["model"] = w.Id,
            ["data"] = OutputsJson(ctx, outs, ResponseFormat(o["response_format"]?.ToString()), prompt),
            ["output_format"] = Path.GetExtension(outs.FirstOrDefault()?.FileName ?? ".png").TrimStart('.'),
        });
    });

    static Task EditsAsync(HttpContext ctx, ApiUser user, JsonNode? body) => Guard(ctx, async () =>
    {
        var cfg = ConfigStore.Current.Integrations.ImageGen;
        if (cfg.Provider == "openai") { await ForwardRawAsync(ctx, cfg.CustomUrl, cfg.CustomKey, "/images/edits"); return; }
        if (cfg.Provider != "comfyui") { await Fail(ctx, 501, "Image generation is turned off in Monah Server → Integrations.", "not_implemented"); return; }
        var req = new ComfyRequest();
        string? model = null, format = null, size = null;
        if (ctx.Request.HasFormContentType)
        {
            var form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
            model = form["model"].ToString();
            req.Prompt = form["prompt"].ToString();
            req.Negative = form["negative_prompt"].ToString();
            req.N = Math.Clamp(int.TryParse(form["n"], out var n) ? n : 1, 1, 10);
            if (long.TryParse(form["seed"], out var seed)) req.Seed = seed;
            if (int.TryParse(form["steps"], out var steps)) req.Steps = steps;
            format = form["response_format"].ToString();
            size = form["size"].ToString();
            foreach (var f in form.Files)
            {
                using var ms = new MemoryStream();
                await f.CopyToAsync(ms, ctx.RequestAborted);
                if (f.Name.Equals("mask", StringComparison.OrdinalIgnoreCase)) req.Mask = ms.ToArray();
                else if (f.Name.StartsWith("image", StringComparison.OrdinalIgnoreCase)) req.Images.Add(ms.ToArray());
            }
        }
        else if (body is JsonObject o)
        {
            // JSON variant (as the newer OpenAI SDKs send): images: [{image_url}] or image: "data:…"
            model = o["model"]?.ToString();
            req.Prompt = o["prompt"]?.ToString() ?? "";
            req.Negative = o["negative_prompt"]?.ToString() ?? "";
            req.N = Math.Clamp(Int(o["n"], 1), 1, 10);
            req.Seed = Long(o["seed"]);
            if (o["steps"] != null) req.Steps = Int(o["steps"], 0);
            format = o["response_format"]?.ToString();
            size = o["size"]?.ToString();
            foreach (var im in o["images"] as JsonArray ?? new JsonArray())
                if (Src(im) is { Length: > 0 } s) req.Images.Add(await FetchImageAsync(s, ctx.RequestAborted));
            if (Src(o["image"]) is { Length: > 0 } single) req.Images.Add(await FetchImageAsync(single, ctx.RequestAborted));
            if (Src(o["mask"]) is { Length: > 0 } mk) req.Mask = await FetchImageAsync(mk, ctx.RequestAborted);
        }
        else { await Fail(ctx, 400, "Send multipart/form-data with image and prompt."); return; }
        if (req.Images.Count == 0) { await Fail(ctx, 400, "image is required", param: "image"); return; }
        if (req.Prompt.Length == 0) { await Fail(ctx, 400, "prompt is required", param: "prompt"); return; }
        var w = ComfyService.Resolve(model, "edit");
        if (w == null) { await Fail(ctx, 404, model is { Length: > 0 } ? $"The model '{model}' does not exist or is not an image-edit model" : "No image-edit model is set up. Add a ComfyUI edit workflow in Monah Server → Integrations.", "invalid_request_error", "model"); return; }
        if (!user.CanUseModel(w.Id)) { await Fail(ctx, 403, $"This key may not use model '{w.Id}'", "permission_error"); return; }
        Track(ctx, w.Id);
        (req.Width, req.Height) = ParseSize(size);
        var outs = (await ComfyService.RunAsync(w, req, ctx.RequestAborted)).Where(x => x.Kind == "image").Take(req.N).ToList();
        await Json(ctx, new JsonObject
        {
            ["created"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["model"] = w.Id,
            ["data"] = OutputsJson(ctx, outs, ResponseFormat(format), req.Prompt),
        });
    });

    // ------------------------------------------------------------------ 3D

    static Task ThreeDAsync(HttpContext ctx, ApiUser user, JsonNode? body) => Guard(ctx, async () =>
    {
        var cfg = ConfigStore.Current.Integrations.ImageGen;
        if (cfg.Provider != "comfyui") { await Fail(ctx, 501, "3D generation needs ComfyUI (Monah Server → Integrations).", "not_implemented"); return; }
        string? model, format, prompt, imageModel = null;
        var req = new ComfyRequest();
        if (ctx.Request.HasFormContentType)
        {
            var form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
            model = form["model"].ToString(); format = form["response_format"].ToString(); prompt = form["prompt"].ToString();
            imageModel = form["image_model"].ToString();
            if (long.TryParse(form["seed"], out var seed)) req.Seed = seed;
            if (int.TryParse(form["steps"], out var steps)) req.Steps = steps;
            foreach (var f in form.Files.Where(f => f.Name.StartsWith("image", StringComparison.OrdinalIgnoreCase)))
            {
                using var ms = new MemoryStream();
                await f.CopyToAsync(ms, ctx.RequestAborted);
                req.Images.Add(ms.ToArray());
            }
        }
        else if (body is JsonObject o)
        {
            model = o["model"]?.ToString(); format = o["response_format"]?.ToString(); prompt = o["prompt"]?.ToString();
            imageModel = o["image_model"]?.ToString();
            req.Seed = Long(o["seed"]);
            if (o["steps"] != null) req.Steps = Int(o["steps"], 0);
            if (Src(o["image"]) is { Length: > 0 } img) req.Images.Add(await FetchImageAsync(img, ctx.RequestAborted));
            foreach (var im in o["images"] as JsonArray ?? new JsonArray())
                if (Src(im) is { Length: > 0 } s) req.Images.Add(await FetchImageAsync(s, ctx.RequestAborted));
        }
        else { await Fail(ctx, 400, "Send JSON with image (data URL, base64 or URL) or prompt."); return; }

        var w = ComfyService.Resolve(model, "3d");
        if (w == null) { await Fail(ctx, 404, model is { Length: > 0 } ? $"The model '{model}' does not exist or is not a 3D model" : "No 3D model is set up. Add a ComfyUI 3D workflow in Monah Server → Integrations.", "invalid_request_error", "model"); return; }
        if (!user.CanUseModel(w.Id)) { await Fail(ctx, 403, $"This key may not use model '{w.Id}'", "permission_error"); return; }
        Track(ctx, w.Id);
        string? usedImageModel = null;
        if (req.Images.Count == 0)
        {
            // text to 3D: make the picture first with an image workflow
            if (string.IsNullOrWhiteSpace(prompt)) { await Fail(ctx, 400, "Send an image, or a prompt to make one first.", param: "image"); return; }
            var iw = ComfyService.Resolve(string.IsNullOrWhiteSpace(imageModel) ? w.ImageModel : imageModel, "image");
            if (iw == null) { await Fail(ctx, 400, "Text to 3D needs an image model too. Set one up in Monah Server → Integrations, or send an image.", param: "image_model"); return; }
            if (!user.CanUseModel(iw.Id)) { await Fail(ctx, 403, $"This key may not use model '{iw.Id}'", "permission_error"); return; }
            var pic = (await ComfyService.RunAsync(iw, new ComfyRequest { Prompt = prompt + ", single object, centered, plain white background, full view", Seed = req.Seed }, ctx.RequestAborted))
                .FirstOrDefault(x => x.Kind == "image") ?? throw new InvalidOperationException("The image model produced no picture.");
            req.Images.Add(pic.Data);
            usedImageModel = iw.Id;
        }
        req.Prompt = prompt ?? "";
        var outs = (await ComfyService.RunAsync(w, req, ctx.RequestAborted)).Where(x => x.Kind == "3d").ToList();
        if (outs.Count == 0) throw new InvalidOperationException("The workflow produced no 3D file.");
        var res = new JsonObject
        {
            ["created"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["model"] = w.Id,
            ["data"] = OutputsJson(ctx, outs, ResponseFormat(format), null),
        };
        if (usedImageModel != null) res["image_model"] = usedImageModel;
        await Json(ctx, res);
    });

    // ------------------------------------------------------------------ speech to text

    static Task SttAsync(HttpContext ctx, ApiUser user, bool translate) => Guard(ctx, async () =>
    {
        var cfg = ConfigStore.Current.Integrations.Stt;
        if (!ctx.Request.HasFormContentType) { await Fail(ctx, 400, "Send multipart/form-data with a file field."); return; }
        var form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
        var model = form["model"].ToString();
        var local = SpeechService.Installed.Any(m => m.Kind == "stt" && m.Id.Equals(model, StringComparison.OrdinalIgnoreCase));
        if (!local && cfg.Provider is "whisper" or "openai") { await ForwardSttAsync(ctx, cfg, form, translate); return; }
        if (!local && cfg.Provider != "local") { await Fail(ctx, 501, "Speech-to-text is turned off in Monah Server → Integrations.", "not_implemented"); return; }
        var m = SpeechService.Resolve(model, "stt");
        if (m == null) { await Fail(ctx, 404, model.Length > 0 && !SpeechService.IsGenericName(model) ? $"The model '{model}' does not exist" : "No speech-to-text model is installed. Download one in Monah Server → Integrations.", "invalid_request_error", "model"); return; }
        if (!user.CanUseModel(m.Id)) { await Fail(ctx, 403, $"This key may not use model '{m.Id}'", "permission_error"); return; }
        Track(ctx, m.Id);
        var file = form.Files.GetFile("file");
        if (file == null || file.Length == 0) { await Fail(ctx, 400, "file is required", param: "file"); return; }
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ctx.RequestAborted);
        var lang = form["language"].ToString();
        if (lang.Length == 0 && !translate && cfg.Language is { Length: > 0 } dl && dl != "auto") lang = dl;
        using var lease = await ResourceManager.AcquireSpeechAsync(m.Id, ctx.RequestAborted);
        var t = await SpeechService.TranscribeAsync(m, ms.ToArray(), translate ? "" : lang, translate, ctx.RequestAborted);
        var fmt = form["response_format"].ToString() is { Length: > 0 } f ? f : "json";
        switch (fmt)
        {
            case "text":
                ctx.Response.ContentType = "text/plain; charset=utf-8";
                await ctx.Response.WriteAsync(t.Text);
                break;
            case "srt":
                ctx.Response.ContentType = "text/plain; charset=utf-8";
                await ctx.Response.WriteAsync(SpeechService.Srt(t));
                break;
            case "vtt":
                ctx.Response.ContentType = "text/vtt; charset=utf-8";
                await ctx.Response.WriteAsync(SpeechService.Vtt(t));
                break;
            case "verbose_json":
                await Json(ctx, new JsonObject
                {
                    ["task"] = translate ? "translate" : "transcribe",
                    ["language"] = translate ? "english" : t.Language,
                    ["duration"] = Math.Round(t.Duration, 2),
                    ["text"] = t.Text,
                    ["segments"] = new JsonArray(t.Segments.Select(s => (JsonNode)new JsonObject
                    {
                        ["id"] = s.Id, ["seek"] = 0, ["start"] = Math.Round(s.Start, 2), ["end"] = Math.Round(s.End, 2), ["text"] = s.Text,
                        ["tokens"] = new JsonArray(), ["temperature"] = 0.0, ["avg_logprob"] = 0.0, ["compression_ratio"] = 0.0, ["no_speech_prob"] = 0.0,
                    }).ToArray()),
                    ["usage"] = new JsonObject { ["type"] = "duration", ["seconds"] = (int)Math.Ceiling(t.Duration) },
                });
                break;
            case "json":
                await Json(ctx, new JsonObject { ["text"] = t.Text, ["usage"] = new JsonObject { ["type"] = "duration", ["seconds"] = (int)Math.Ceiling(t.Duration) } });
                break;
            default:
                await Fail(ctx, 400, $"Unsupported response_format '{fmt}'. Use json, text, srt, verbose_json or vtt.", param: "response_format");
                break;
        }
    });

    static async Task ForwardSttAsync(HttpContext ctx, SpeechConfig cfg, IFormCollection form, bool translate)
    {
        var path = translate ? "/v1/audio/translations" : "/v1/audio/transcriptions";
        var target = cfg.Url.TrimEnd('/');
        if (cfg.Provider == "whisper") target += "/inference"; // whisper.cpp server
        else target += target.EndsWith("/v1") ? path[3..] : path;
        using var content = new MultipartFormDataContent();
        foreach (var (k, v) in form)
        {
            var val = v.ToString();
            if (k == "model" && val.Length == 0 && cfg.Model.Length > 0) val = cfg.Model;
            content.Add(new StringContent(val), k);
        }
        if (!form.ContainsKey("model") && cfg.Model.Length > 0) content.Add(new StringContent(cfg.Model), "model");
        if (cfg.Provider == "whisper" && translate) content.Add(new StringContent("true"), "translate");
        foreach (var f in form.Files)
        {
            var sc = new StreamContent(f.OpenReadStream());
            if (f.ContentType is { Length: > 0 } ct) sc.Headers.TryAddWithoutValidation("Content-Type", ct);
            content.Add(sc, f.Name, f.FileName);
        }
        using var req = new HttpRequestMessage(HttpMethod.Post, target) { Content = content };
        if (cfg.Key.HasValue) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.Key.Value);
        await CopyResponseAsync(ctx, req);
    }

    // ------------------------------------------------------------------ text to speech

    static Task TtsAsync(HttpContext ctx, ApiUser user, JsonNode? body) => Guard(ctx, async () =>
    {
        var cfg = ConfigStore.Current.Integrations.Tts;
        if (body is not JsonObject o) { await Fail(ctx, 400, "Send a JSON body with input and voice."); return; }
        var model = o["model"]?.ToString() ?? "";
        var local = SpeechService.Installed.Any(m => m.Kind == "tts" && m.Id.Equals(model, StringComparison.OrdinalIgnoreCase));
        if (!local && cfg.Provider == "openai")
        {
            if (o["model"] == null && cfg.Model.Length > 0) o["model"] = cfg.Model;
            if (o["voice"] == null && cfg.Voice.Length > 0) o["voice"] = cfg.Voice;
            var target = cfg.Url.TrimEnd('/');
            target += target.EndsWith("/v1") ? "/audio/speech" : "/v1/audio/speech";
            using var req = new HttpRequestMessage(HttpMethod.Post, target) { Content = new StringContent(o.ToJsonString(), Encoding.UTF8, "application/json") };
            if (cfg.Key.HasValue) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.Key.Value);
            await CopyResponseAsync(ctx, req);
            return;
        }
        if (!local && cfg.Provider != "local") { await Fail(ctx, 501, "Text-to-speech is turned off in Monah Server → Integrations.", "not_implemented"); return; }
        var input = o["input"]?.ToString() ?? "";
        if (input.Length == 0) { await Fail(ctx, 400, "input is required", param: "input"); return; }
        if (input.Length > 8192) { await Fail(ctx, 400, "input is longer than 8192 characters", param: "input"); return; }
        var m = SpeechService.Resolve(model, "tts");
        if (m == null) { await Fail(ctx, 404, model.Length > 0 && !SpeechService.IsGenericName(model) ? $"The model '{model}' does not exist" : "No text-to-speech model is installed. Download one in Monah Server → Integrations.", "invalid_request_error", "model"); return; }
        if (!user.CanUseModel(m.Id)) { await Fail(ctx, 403, $"This key may not use model '{m.Id}'", "permission_error"); return; }
        Track(ctx, m.Id);
        var voice = o["voice"] is JsonObject vo ? vo["id"]?.ToString() : o["voice"]?.ToString();
        if (string.IsNullOrWhiteSpace(voice)) voice = cfg.Voice;
        double speed = o["speed"] is JsonValue sv && sv.TryGetValue<double>(out var sp) ? sp : 1.0;
        var fmt = o["response_format"]?.ToString() is { Length: > 0 } f ? f : "mp3";
        using var lease = await ResourceManager.AcquireSpeechAsync(m.Id, ctx.RequestAborted);
        var (samples, rate) = await SpeechService.SynthesizeAsync(m, input, voice, speed, ctx.RequestAborted);
        var (data, mime) = await Audio.EncodeAsync(samples, rate, fmt, ctx.RequestAborted);
        ctx.Response.ContentType = mime;
        ctx.Response.Headers["X-Monah-Sample-Rate"] = (fmt == "pcm" ? 24000 : rate).ToString(System.Globalization.CultureInfo.InvariantCulture);
        await ctx.Response.Body.WriteAsync(data, ctx.RequestAborted);
    });

    static Task VoicesAsync(HttpContext ctx, ApiUser user, JsonNode? body) => Guard(ctx, async () =>
    {
        var model = ctx.Request.Query["model"].ToString();
        var list = new JsonArray();
        foreach (var m in SpeechService.Installed.Where(x => x.Kind == "tts" && (model.Length == 0 || x.Id.Equals(model, StringComparison.OrdinalIgnoreCase))))
        {
            if (!user.CanUseModel(m.Id)) continue;
            var voices = m.VoiceNames.Length > 0 ? m.VoiceNames.ToList() : new List<string> { "0" };
            list.Add(new JsonObject { ["model"] = m.Id, ["voices"] = new JsonArray(voices.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray()) });
        }
        await Json(ctx, new JsonObject { ["object"] = "list", ["data"] = list });
    });

    // ------------------------------------------------------------------ forwarding (custom endpoints)

    static async Task ForwardJsonAsync(HttpContext ctx, ImageGenConfig cfg, string path, JsonObject o)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, cfg.CustomUrl.TrimEnd('/') + path) { Content = new StringContent(o.ToJsonString(), Encoding.UTF8, "application/json") };
        if (cfg.CustomKey.HasValue) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.CustomKey.Value);
        await CopyResponseAsync(ctx, req);
    }

    static async Task ForwardRawAsync(HttpContext ctx, string baseUrl, Secret key, string path)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + path) { Content = new StreamContent(ctx.Request.Body) };
        if (ctx.Request.ContentType != null) req.Content.Headers.TryAddWithoutValidation("Content-Type", ctx.Request.ContentType);
        if (key.HasValue) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.Value);
        await CopyResponseAsync(ctx, req);
    }

    static async Task CopyResponseAsync(HttpContext ctx, HttpRequestMessage req)
    {
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ctx.RequestAborted);
        ctx.Response.StatusCode = (int)resp.StatusCode;
        if (resp.Content.Headers.ContentType != null) ctx.Response.ContentType = resp.Content.Headers.ContentType.ToString();
        await resp.Content.CopyToAsync(ctx.Response.Body, ctx.RequestAborted);
    }

    // ------------------------------------------------------------------ UI helpers

    /// <summary>Text for an Integrations "Test" button.</summary>
    public static async Task<string> TestAsync(string which)
    {
        var c = ConfigStore.Current.Integrations;
        try
        {
            switch (which)
            {
                case "image":
                    if (c.ImageGen.Provider == "comfyui") return await ComfyService.DescribeAsync();
                    if (c.ImageGen.Provider == "openai")
                    {
                        using var req = new HttpRequestMessage(HttpMethod.Get, c.ImageGen.CustomUrl.TrimEnd('/') + "/models");
                        if (c.ImageGen.CustomKey.HasValue) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", c.ImageGen.CustomKey.Value);
                        using var r = await Http.SendAsync(req);
                        return $"HTTP {(int)r.StatusCode}";
                    }
                    return Loc.T("integ.off");
                default:
                    var s = which == "stt" ? c.Stt : c.Tts;
                    if (s.Provider == "off") return Loc.T("integ.off");
                    if (s.Provider == "local")
                    {
                        var n = SpeechService.Installed.Count(m => m.Kind == which);
                        return n == 0 ? Loc.T("speech.noneInstalled") : Loc.F("speech.installedCount", n) + (Audio.Ffmpeg == null ? " " + Loc.T("speech.needFfmpeg") : "");
                    }
                    if (s.Url.Length == 0) return Loc.T("integ.off");
                    using (var r = await Http.GetAsync(s.Url))
                        return Loc.F("integ.reachable", (int)r.StatusCode);
            }
        }
        catch (Exception ex) { return Loc.T("integ.unreachable") + " " + ex.Message; }
    }
}
