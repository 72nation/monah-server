using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using MonahServer.Core;
using MonahServer.Gateway;

namespace MonahServer.Services;

public sealed record AgentModel(string Id, long Context, string[] Inputs);

public sealed record AgentTarget(string Id, string Name, string Description, string Glyph, bool Automatic)
{
    /// <summary>True when the agent is installed (see FoundAt).</summary>
    public bool Detect() => FoundAt() != null;
    public Func<string> ConfigPath { get; init; } = () => "";
    /// <summary>Other files of the agent worth opening (e.g. Claude Code's settings.json next to the launcher).</summary>
    public Func<string[]> OtherFiles { get; init; } = () => Array.Empty<string>();
    /// <summary>Where the agent was found (an executable on PATH or its config folder), for display.</summary>
    public Func<string?> FoundAt { get; init; } = () => null;
}

/// <summary>
/// Writes Monah Server into coding agents' configs. Each agent gets its own API user (kind "agent"),
/// so its usage shows separately. Files are backed up to agents\backups before every change.
/// </summary>
public static class AgentConfigurator
{
    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static string OpencodePath => new[] { ".config/opencode/opencode.jsonc", ".config/opencode/opencode.json" }.Select(p => Path.Combine(Home, p)).FirstOrDefault(File.Exists) ?? Path.Combine(Home, ".config/opencode/opencode.json");
    static string CodexPath => Path.Combine(Home, ".codex", "config.toml");
    static string PiPath => Path.Combine(Home, ".pi", "agent", "models.json");
    static string ClaudeLauncher => Path.Combine(Paths.AgentsDir, "claude-monah.cmd");
    static string ContinuePath => Path.Combine(Home, ".continue", "config.yaml");
    static string ClaudeSettings => Path.Combine(Home, ".claude", "settings.json");
    static string LocalPrograms => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");

    /// <summary>Finds an executable on PATH (with PATHEXT) or in the usual per-user install folders (npm, ~/.local/bin, bun, scoop).</summary>
    public static string? Which(params string[] names)
    {
        var dirs = (Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Process) + ";" +
                    Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) + ";" +
                    Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine))
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        dirs.AddRange(new[] { Path.Combine(Home, ".local", "bin"), Path.Combine(appData, "npm"), Path.Combine(Home, ".bun", "bin"), Path.Combine(Home, "scoop", "shims") });
        var exts = new[] { ".exe", ".cmd", ".ps1", ".bat" };
        foreach (var d in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (var n in names)
                foreach (var e in exts)
                {
                    try
                    {
                        var f = Path.Combine(Environment.ExpandEnvironmentVariables(d), n + e);
                        if (File.Exists(f)) return f;
                    }
                    catch { }
                }
        return null;
    }

    static string? Dir(string path) => Directory.Exists(path) ? path : null;

    public static readonly AgentTarget[] Targets =
    {
        new("opencode", "opencode", "Adds a provider with every model, its context, image input and reasoning-effort variants.", "", true)
            { FoundAt = () => Which("opencode") ?? Dir(Path.Combine(Home, ".config", "opencode")), ConfigPath = () => OpencodePath },
        new("codex", "Codex CLI", "Adds a model provider (Responses API) and a 'monah' profile: codex --profile monah.", "", true)
            { FoundAt = () => Which("codex") ?? Dir(Path.Combine(Home, ".codex")), ConfigPath = () => CodexPath },
        new("pi", "pi", "Adds a provider to models.json with thinking levels mapped to the model's efforts.", "", true)
            { FoundAt = () => Which("pi") ?? Dir(Path.Combine(Home, ".pi", "agent")), ConfigPath = () => PiPath },
        new("claude", "Claude Code", "Creates a 'claude-monah' command that runs Claude Code against Monah Server (Anthropic Messages API). Your normal 'claude' is unchanged.", "", true)
            { FoundAt = () => Which("claude") ?? Dir(Path.Combine(Home, ".claude")), ConfigPath = () => ClaudeLauncher, OtherFiles = () => new[] { ClaudeSettings } },
        new("continue", "Continue", "Adds the models to Continue's config.yaml.", "", true)
            { FoundAt = () => Dir(Path.Combine(Home, ".continue")) ?? Which("cn"), ConfigPath = () => ContinuePath },
        new("cursor", "Cursor", "Cursor calls models from its cloud, so it needs the public URL. Settings → Models → OpenAI API key → Override base URL.", "", false)
            { FoundAt = () => Which("cursor") ?? Dir(Path.Combine(LocalPrograms, "cursor")) ?? Dir(Path.Combine(Home, ".cursor")) },
        new("antigravity", "Antigravity", "Add a custom OpenAI-compatible model with the base URL, key and model id below.", "", false)
            { FoundAt = () => Which("antigravity") ?? Dir(Path.Combine(LocalPrograms, "Antigravity")) ?? Dir(Path.Combine(Home, ".antigravity")) },
        new("generic", "Any OpenAI client", "Environment variables and a curl test for scripts and other tools.", "", false) { FoundAt = () => "" },
    };

    public static string BaseUrl(bool publicUrl)
    {
        var c = ConfigStore.Current;
        return publicUrl ? c.Network.PublicUrl.TrimEnd('/') : $"http://127.0.0.1:{c.Network.Port}/v1";
    }

    /// <summary>Creates (or re-keys) the agent's API user and returns its new key.</summary>
    public static string KeyFor(string agentId, string agentName)
    {
        var u = UsersStore.All.FirstOrDefault(x => x.Kind == "agent" && x.Name.Equals(agentName, StringComparison.OrdinalIgnoreCase));
        if (u != null) return UsersStore.Rotate(u);
        return UsersStore.Create(new ApiUser { Name = agentName, Kind = "agent", Description = Loc.F("agents.userDesc", agentName), Color = "#22D3EE" });
    }

    static void Backup(string path)
    {
        if (!File.Exists(path)) return;
        var dir = Path.Combine(Paths.AgentsDir, "backups");
        Directory.CreateDirectory(dir);
        File.Copy(path, Path.Combine(dir, $"{Path.GetFileName(path)}.{DateTime.Now:yyyyMMdd-HHmmss}.bak"), true);
    }

    public static async Task<string> ConfigureAsync(AgentTarget t, List<AgentModel> models, bool publicUrl)
    {
        if (models.Count == 0) throw new InvalidOperationException(Loc.T("agents.noModels"));
        var url = BaseUrl(publicUrl);
        var key = KeyFor(t.Id, t.Name);
        string result = t.Id switch
        {
            "opencode" => Opencode(url, key, models),
            "codex" => Codex(url, key, models),
            "pi" => Pi(url, key, models),
            "claude" => Claude(url, key, models),
            "continue" => Continue(url, key, models),
            _ => throw new NotSupportedException(),
        };
        ConfigStore.Current.Agents.LastConfigured[t.Id] = DateTime.Now;
        ConfigStore.Save();
        AppLog.Info("agents", $"Configured {t.Name}: {result}");
        Notifier.Event("agent.configured", "Agent configured", $"{t.Name}: {result}");
        await Task.CompletedTask;
        return result;
    }

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    static string[] Efforts(string model) => new[] { "off", "low", "high", "xhigh" };

    static string Opencode(string url, string key, List<AgentModel> models)
    {
        var path = OpencodePath;
        Backup(path);
        JsonObject root = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path), documentOptions: Lenient)?.AsObject() ?? new() : new() { ["$schema"] = "https://opencode.ai/config.json" };
        var prov = root["provider"] as JsonObject ?? new JsonObject();
        root["provider"] = prov;
        var ms = new JsonObject();
        foreach (var m in models)
        {
            var variants = new JsonObject();
            foreach (var e in Efforts(m.Id)) variants[e] = new JsonObject { ["reasoningEffort"] = e };
            ms[m.Id] = new JsonObject
            {
                ["name"] = m.Id,
                ["tool_call"] = true,
                ["reasoning"] = true,
                ["attachment"] = m.Inputs.Contains("image"),
                ["interleaved"] = "reasoning_content",
                ["modalities"] = new JsonObject { ["input"] = new JsonArray(m.Inputs.Where(i => i is "text" or "image" or "video" or "audio" or "pdf").Select(i => (JsonNode)JsonValue.Create(i)!).ToArray()), ["output"] = new JsonArray("text") },
                ["limit"] = new JsonObject { ["context"] = m.Context, ["output"] = Math.Min(131072, m.Context / 2) },
                ["variants"] = variants,
            };
        }
        var id = ConfigStore.Current.Agents.ProviderId;
        prov[id] = new JsonObject
        {
            ["npm"] = "@ai-sdk/openai-compatible",
            ["name"] = ConfigStore.Current.Agents.ProviderName,
            ["options"] = new JsonObject { ["baseURL"] = url, ["apiKey"] = key, ["timeout"] = false },
            ["models"] = ms,
        };
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, root.ToJsonString(Indented), new UTF8Encoding(false));
        return Loc.F("agents.doneOpencode", path, $"{id}/{models[0].Id}");
    }

    const string BlockStart = "# >>> monah-server (managed by Monah Server, edits inside are replaced) >>>";
    const string BlockEnd = "# <<< monah-server <<<";

    static string Codex(string url, string key, List<AgentModel> models)
    {
        var path = CodexPath;
        Backup(path);
        var text = File.Exists(path) ? File.ReadAllText(path) : "";
        text = Regex.Replace(text, Regex.Escape(BlockStart) + ".*?" + Regex.Escape(BlockEnd) + @"\r?\n?", "", RegexOptions.Singleline);
        var id = "monah";
        if (Regex.IsMatch(text, @"^\[model_providers\.monah\]", RegexOptions.Multiline))
            throw new InvalidOperationException(Loc.T("agents.codexExists"));
        var m = models[0];
        var sb = new StringBuilder();
        sb.AppendLine(BlockStart);
        sb.AppendLine($"[model_providers.{id}]");
        sb.AppendLine($"name = \"{ConfigStore.Current.Agents.ProviderName}\"");
        sb.AppendLine($"base_url = \"{url}\"");
        sb.AppendLine("env_key = \"MONAH_CODEX_API_KEY\"");
        sb.AppendLine("wire_api = \"responses\"");
        sb.AppendLine("stream_idle_timeout_ms = 1800000");
        foreach (var x in models)
        {
            var prof = x == m ? id : $"{id}-{Regex.Replace(x.Id, "[^a-zA-Z0-9_-]", "-")}";
            sb.AppendLine();
            sb.AppendLine($"[profiles.{prof}]");
            sb.AppendLine($"model_provider = \"{id}\"");
            sb.AppendLine($"model = \"{x.Id}\"");
            sb.AppendLine("model_reasoning_effort = \"high\"");
            sb.AppendLine($"model_context_window = {x.Context}");
        }
        sb.AppendLine(BlockEnd);
        if (text.Length > 0 && !text.EndsWith('\n')) text += Environment.NewLine;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text + sb, new UTF8Encoding(false));
        SetUserEnv("MONAH_CODEX_API_KEY", key);
        return Loc.F("agents.doneCodex", path);
    }

    static string Pi(string url, string key, List<AgentModel> models)
    {
        var path = PiPath;
        Backup(path);
        JsonObject root = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path), documentOptions: Lenient)?.AsObject() ?? new() : new() { ["$schema"] = "https://pi.dev/schemas/models.schema.json" };
        var provs = root["providers"] as JsonObject ?? new JsonObject();
        root["providers"] = provs;
        var arr = new JsonArray();
        foreach (var m in models)
            arr.Add(new JsonObject
            {
                ["id"] = m.Id,
                ["name"] = $"{m.Id} (Monah)",
                ["reasoning"] = true,
                ["input"] = new JsonArray(m.Inputs.Where(i => i is "text" or "image").Select(i => (JsonNode)JsonValue.Create(i)!).ToArray()),
                ["contextWindow"] = m.Context,
                ["maxTokens"] = Math.Min(131072, m.Context / 2),
                ["thinkingLevelMap"] = new JsonObject { ["off"] = "off", ["minimal"] = "low", ["low"] = "low", ["medium"] = "high", ["high"] = "high", ["xhigh"] = "xhigh", ["max"] = null },
                ["cost"] = new JsonObject { ["input"] = 0, ["output"] = 0, ["cacheRead"] = 0, ["cacheWrite"] = 0 },
            });
        provs[ConfigStore.Current.Agents.ProviderId] = new JsonObject
        {
            ["baseUrl"] = url,
            ["api"] = "openai-completions",
            ["apiKey"] = key,
            ["compat"] = new JsonObject { ["thinkingFormat"] = "openai" },
            ["models"] = arr,
        };
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, root.ToJsonString(Indented), new UTF8Encoding(false));
        return Loc.F("agents.donePi", path, $"{ConfigStore.Current.Agents.ProviderId}/{models[0].Id}");
    }

    static string Claude(string url, string key, List<AgentModel> models)
    {
        var baseUrl = url.EndsWith("/v1") ? url[..^3] : url;
        var m = models[0];
        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("rem Runs Claude Code against Monah Server. Generated by Monah Server; the key belongs to the API user 'Claude Code'.");
        sb.AppendLine("setlocal");
        sb.AppendLine($"set \"ANTHROPIC_BASE_URL={baseUrl}\"");
        sb.AppendLine($"set \"ANTHROPIC_AUTH_TOKEN={key}\"");
        sb.AppendLine("set \"ANTHROPIC_API_KEY=\"");
        sb.AppendLine($"set \"ANTHROPIC_MODEL={m.Id}\"");
        sb.AppendLine($"set \"ANTHROPIC_DEFAULT_OPUS_MODEL={m.Id}\"");
        sb.AppendLine($"set \"ANTHROPIC_DEFAULT_SONNET_MODEL={m.Id}\"");
        sb.AppendLine($"set \"ANTHROPIC_DEFAULT_HAIKU_MODEL={m.Id}\"");
        sb.AppendLine($"set \"ANTHROPIC_SMALL_FAST_MODEL={m.Id}\"");
        sb.AppendLine("set \"CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC=1\"");
        sb.AppendLine("set \"API_TIMEOUT_MS=3000000\"");
        sb.AppendLine("claude %*");
        Directory.CreateDirectory(Paths.AgentsDir);
        File.WriteAllText(ClaudeLauncher, sb.ToString(), new UTF8Encoding(false));
        AddToUserPath(Paths.AgentsDir);
        return Loc.F("agents.doneClaude", ClaudeLauncher);
    }

    static string Continue(string url, string key, List<AgentModel> models)
    {
        var path = ContinuePath;
        Backup(path);
        var text = File.Exists(path) ? File.ReadAllText(path) : "name: Local\nversion: 1.0.0\nschema: v1\nmodels:\n";
        text = Regex.Replace(text, @"[ \t]*" + Regex.Escape(BlockStart) + ".*?" + Regex.Escape(BlockEnd) + @"\r?\n?", "", RegexOptions.Singleline);
        var sb = new StringBuilder();
        sb.AppendLine("  " + BlockStart);
        foreach (var m in models)
        {
            sb.AppendLine($"  - name: {m.Id} (Monah)");
            sb.AppendLine("    provider: openai");
            sb.AppendLine($"    model: {m.Id}");
            sb.AppendLine($"    apiBase: {url}");
            sb.AppendLine($"    apiKey: {key}");
            sb.AppendLine("    roles: [chat, edit, apply]");
            sb.AppendLine($"    defaultCompletionOptions: {{ contextLength: {m.Context} }}");
        }
        sb.AppendLine("  " + BlockEnd);
        var idx = Regex.Match(text, @"^models:\s*\r?\n", RegexOptions.Multiline);
        if (!idx.Success) text = text.TrimEnd() + "\nmodels:\n" + sb;
        else text = text.Insert(idx.Index + idx.Length, sb.ToString());
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return Loc.F("agents.doneContinue", path);
    }

    public static string GenericSnippet(string url, string model) =>
        $"""
        # PowerShell
        $env:OPENAI_BASE_URL = "{url}"
        $env:OPENAI_API_KEY  = "<your key>"

        # bash
        export OPENAI_BASE_URL="{url}"
        export OPENAI_API_KEY="<your key>"

        # test
        curl {url}/chat/completions -H "Authorization: Bearer <your key>" -H "Content-Type: application/json" -d '{"{"}"model":"{model}","messages":[{"{"}"role":"user","content":"Hello"{"}"}]{"}"}'
        """;

    static void SetUserEnv(string name, string value)
    {
        using var k = Registry.CurrentUser.CreateSubKey("Environment");
        k.SetValue(name, value);
        Environment.SetEnvironmentVariable(name, value, EnvironmentVariableTarget.Process);
        Broadcast();
    }

    static void AddToUserPath(string dir)
    {
        using var k = Registry.CurrentUser.CreateSubKey("Environment");
        var cur = k.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
        if (cur.Split(';').Any(p => p.TrimEnd('\\').Equals(dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))) return;
        k.SetValue("Path", cur.TrimEnd(';') + ";" + dir, RegistryValueKind.ExpandString);
        Broadcast();
    }

    static void Broadcast() => SendMessageTimeout(new IntPtr(0xFFFF), 0x1A, IntPtr.Zero, "Environment", 2, 3000, out _);

    [DllImport("user32", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, string l, uint flags, uint timeout, out IntPtr result);
}
