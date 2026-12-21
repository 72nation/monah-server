using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MonahServer.Core;

namespace MonahServer.Services;

public sealed record RouterModel(string Id, string Status, string[] Inputs, long? Context, long? Params, long? SizeBytes, string? Quant);

public sealed record SlotInfo(int Id, bool Processing, long NCtx, long Decoded, long Prompt);

/// <summary>Talks to the loopback llama-server router with the internal key.</summary>
public sealed class RouterClient
{
    readonly ServerManager _server;
    readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(10) };

    public RouterClient(ServerManager server) => _server = server;

    HttpRequestMessage Req(HttpMethod m, string path, string? json = null)
    {
        var r = new HttpRequestMessage(m, _server.InternalBase + path);
        if (_server.InternalKey.Length > 0) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _server.InternalKey);
        if (json != null) r.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return r;
    }

    public async Task<List<RouterModel>> GetModelsAsync(bool reload = false)
    {
        var list = new List<RouterModel>();
        if (_server.State != ServerState.Running) return list;
        try
        {
            if (reload) await _server.RefreshPlacementAsync();
            using var resp = await _http.SendAsync(Req(HttpMethod.Get, reload ? "/models?reload=1" : "/models"));
            if (!resp.IsSuccessStatusCode) return list;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (!doc.RootElement.TryGetProperty("data", out var data)) return list;
            foreach (var m in data.EnumerateArray())
            {
                string id = m.GetProperty("id").GetString() ?? "";
                string status = "unknown";
                if (m.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.Object && st.TryGetProperty("value", out var v)) status = v.GetString() ?? "unknown";
                var inputs = new List<string>();
                if (m.TryGetProperty("architecture", out var a) && a.TryGetProperty("input_modalities", out var im))
                    foreach (var x in im.EnumerateArray()) inputs.Add(x.GetString() ?? "");
                long? ctx = null, prm = null, size = null;
                string? quant = null;
                if (m.TryGetProperty("meta", out var meta) && meta.ValueKind == JsonValueKind.Object)
                {
                    if (meta.TryGetProperty("n_ctx", out var nc) && nc.TryGetInt64(out var n)) ctx = n;
                    if (meta.TryGetProperty("n_params", out var np) && np.TryGetInt64(out var p)) prm = p;
                    if (meta.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var s)) size = s;
                    if (meta.TryGetProperty("ftype", out var ft)) quant = ft.GetString();
                }
                list.Add(new RouterModel(id, status, inputs.ToArray(), ctx, prm, size, quant));
            }
        }
        catch (Exception ex) { AppLog.Debug("router", "models: " + ex.Message); }
        return list;
    }

    public async Task<(bool ok, string message)> LoadAsync(string id)
    {
        if (await _server.RefreshPlacementAsync(id))
        {
            try
            {
                using var reload = await _http.SendAsync(Req(HttpMethod.Get, "/models?reload=1"));
                if (!reload.IsSuccessStatusCode) AppLog.Warn("placement", $"Router reload returned {(int)reload.StatusCode}");
            }
            catch (Exception ex) { AppLog.Warn("placement", $"Router reload failed ({ex.GetType().Name})"); }
        }
        return await Post("/models/load", id);
    }
    public async Task<(bool ok, string message)> UnloadAsync(string id) => await Post("/models/unload", id);

    async Task<(bool, string)> Post(string path, string id)
    {
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromMinutes(10) };
            using var resp = await http.SendAsync(Req(HttpMethod.Post, path, JsonSerializer.Serialize(new { model = id })));
            var body = await resp.Content.ReadAsStringAsync();
            return (resp.IsSuccessStatusCode, resp.IsSuccessStatusCode ? "" : body);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public async Task<JsonNode?> PropsAsync(string model)
    {
        try
        {
            using var resp = await _http.SendAsync(Req(HttpMethod.Get, "/props?model=" + Uri.EscapeDataString(model)));
            return resp.IsSuccessStatusCode ? JsonNode.Parse(await resp.Content.ReadAsStringAsync()) : null;
        }
        catch { return null; }
    }

    public async Task<List<SlotInfo>> SlotsAsync(string model)
    {
        var list = new List<SlotInfo>();
        try
        {
            using var resp = await _http.SendAsync(Req(HttpMethod.Get, "/slots?model=" + Uri.EscapeDataString(model)));
            if (!resp.IsSuccessStatusCode) return list;
            if (JsonNode.Parse(await resp.Content.ReadAsStringAsync()) is JsonArray arr)
                foreach (var s in arr)
                {
                    if (s == null) continue;
                    long L(JsonNode? n) { try { return n?.GetValue<long>() ?? 0; } catch { return 0; } }
                    bool processing = false;
                    try { processing = s["is_processing"]?.GetValue<bool>() ?? false; } catch { }
                    list.Add(new SlotInfo((int)L(s["id"]), processing, L(s["n_ctx"]), L(s["next_token"]?[0]?["n_decoded"] ?? s["n_decoded"]), L(s["n_prompt_tokens"] ?? s["n_past"])));
                }
        }
        catch { }
        return list;
    }

    /// <summary>Checks the public URL with a given key and without one.</summary>
    public static async Task<string> TestPublicAsync(string publicUrl, string? key)
    {
        if (string.IsNullOrWhiteSpace(publicUrl)) return Loc.T("dash.noPublicUrl");
        var url = publicUrl.TrimEnd('/') + "/models";
        using var http = Net.Client(TimeSpan.FromSeconds(10));
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var anon = await http.GetAsync(url);
            if (string.IsNullOrEmpty(key)) return Loc.F("dash.testNoKey", (int)anon.StatusCode, sw.ElapsedMilliseconds);
            var r = new HttpRequestMessage(HttpMethod.Get, url);
            r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var resp = await http.SendAsync(r);
            sw.Stop();
            return Loc.F("dash.testResult", (int)resp.StatusCode, (int)anon.StatusCode, sw.ElapsedMilliseconds);
        }
        catch (Exception ex) { return Loc.T("dash.testUnreachable") + " " + ex.Message; }
    }
}
