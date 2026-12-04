using System.Globalization;
using System.Text;

namespace MonahServer.Services;

/// <summary>One [section] of the router's models.ini.</summary>
public sealed class ModelPreset
{
    public string Name { get; set; } = "";
    public List<KeyValuePair<string, string>> Values { get; } = new();

    public string? Get(string key)
    {
        var hit = Values.LastOrDefault(kv => ModelOptions.Canonical(kv.Key).Equals(key, StringComparison.OrdinalIgnoreCase));
        return hit.Key == null ? null : hit.Value;
    }

    public void Set(string key, string? value)
    {
        Values.RemoveAll(kv => ModelOptions.Canonical(kv.Key).Equals(key, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(value)) Values.Add(new(key, value.Trim()));
    }

    public ModelPreset Clone(string name)
    {
        var p = new ModelPreset { Name = name };
        p.Values.AddRange(Values);
        return p;
    }

    public string ModelPath => Get("model") ?? "";
    public string? MmprojPath => Get("mmproj");
    public long ContextTokens => long.TryParse(Get("c"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var c) ? c : 0;
    public string Context => Get("c") ?? "auto";
    public int Parallel => int.TryParse(Get("parallel"), out var n) && n > 0 ? n : 1;
    public bool LoadOnStartup => (Get("load-on-startup") ?? "false").Equals("true", StringComparison.OrdinalIgnoreCase);
    public string KvType => $"{Get("cache-type-k") ?? "f16"}/{Get("cache-type-v") ?? "f16"}";
}

/// <summary>Reads and writes the router preset INI (models.ini, UTF-8 without BOM). Keeps the [*] globals.</summary>
public sealed class PresetStore
{
    public string Path { get; set; }
    public List<string> Header { get; } = new();
    public ModelPreset Globals { get; private set; } = new() { Name = "*" };
    public List<ModelPreset> Models { get; } = new();

    public PresetStore(string path) => Path = path;

    public void Load()
    {
        Header.Clear();
        Models.Clear();
        Globals = new ModelPreset { Name = "*" };
        if (!File.Exists(Path)) return;

        ModelPreset? cur = null;
        foreach (var raw in File.ReadAllLines(Path))
        {
            var line = raw.Trim().TrimStart('﻿');
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var name = line[1..^1].Trim();
                cur = name == "*" ? Globals : new ModelPreset { Name = name };
                if (cur != Globals) Models.Add(cur);
                continue;
            }
            if (cur == null) { Header.Add(raw.TrimStart('﻿')); continue; }
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#')) continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            cur.Values.Add(new(line[..eq].Trim(), line[(eq + 1)..].Trim()));
        }
    }

    public string Render()
    {
        var sb = new StringBuilder();
        if (Header.Count == 0 || !Header.Any(h => h.TrimStart().StartsWith("version")))
        {
            sb.AppendLine("; Monah Server model list (llama-server router presets).");
            sb.AppendLine("; Each [section] name is the model id clients use. Keys are llama-server arguments without dashes.");
            sb.AppendLine("version = 1");
        }
        else foreach (var h in Header) sb.AppendLine(h);

        void Write(ModelPreset p)
        {
            sb.AppendLine();
            sb.AppendLine($"[{p.Name}]");
            foreach (var kv in p.Values) sb.AppendLine($"{kv.Key} = {kv.Value}");
        }

        if (Globals.Values.Count > 0) Write(Globals);
        foreach (var m in Models) Write(m);
        return sb.ToString();
    }

    public void Save()
    {
        if (File.Exists(Path)) File.Copy(Path, Path + ".bak", true);
        File.WriteAllText(Path, Render(), new UTF8Encoding(false));
    }

    public ModelPreset? Find(string name) =>
        Models.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}
