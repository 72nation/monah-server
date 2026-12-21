using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace MonahServer.Services;

/// <summary>Device IDs and memory as reported by this exact llama.cpp backend, including visibility masks.</summary>
internal sealed record InferenceDevice(string Id, int TotalMiB, int FreeMiB);

/// <summary>Plans model placement at startup, on reload and before cold loads. Never edits the user's INI.</summary>
internal static class GpuPlacement
{
    static readonly string[] Manual = ["device", "split-mode", "tensor-split", "main-gpu", "n-gpu-layers",
        "cpu-moe", "n-cpu-moe", "override-tensor", "model-draft", "spec-draft-model", "spec-draft-device"];

    internal static List<InferenceDevice> Parse(string output)
    {
        var devices = new List<InferenceDevice>();
        foreach (var line in output.Split('\n'))
        {
            var m = Regex.Match(line, @"^\s*([A-Za-z][\w.-]*\d+):\s+.+\((\d+) MiB, (\d+) MiB free\)\s*$");
            if (!m.Success || !int.TryParse(m.Groups[2].Value, out int total)
                || !int.TryParse(m.Groups[3].Value, out int free) || total <= 0 || free > total) continue;
            string id = m.Groups[1].Value;
            if (!id.StartsWith("CPU", StringComparison.OrdinalIgnoreCase) && !devices.Any(g => g.Id == id))
                devices.Add(new(id, total, free));
        }
        return devices;
    }

    internal static async Task<List<InferenceDevice>> ProbeAsync(string exe)
    {
        using var process = Process.Start(new ProcessStartInfo(exe, "--list-devices")
        {
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        })!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            var output = await stdout + "\n" + await stderr;
            return process.ExitCode == 0 ? Parse(output) : [];
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            return [];
        }
    }

    static double? Estimate(ModelPreset model, ModelPreset globals)
    {
        string? Get(string key) => model.Get(key) ?? globals.Get(key);
        var info = GgufReader.Read(model.ModelPath);
        if (info.TotalBytes <= 0 || info.SplitCount > 1 && info.TotalBytes <= new FileInfo(model.ModelPath).Length)
            return null;
        double weights = info.TotalBytes;
        if (Get("mmproj") is string projector) weights += new FileInfo(projector).Length;
        long context = long.TryParse(Get("c"), out var tokens) && tokens > 0 ? tokens : info.ContextLength;
        if (context <= 0 || ModelFit.KvBytesPerToken(info) is not double perToken || perToken <= 0) return null;
        double ratio = (Get("cache-type-k"), Get("cache-type-v")) switch
        {
            ("q8_0", "q8_0") => 0.55,
            ("f32", _) or (_, "f32") => 2,
            _ => 1
        };
        return 640 + (weights * 1.03 + context * perToken * ratio) / 1048576;
    }

    internal static bool Apply(ModelPreset model, ModelPreset globals, IReadOnlyList<InferenceDevice> devices,
        int reserve, Func<ModelPreset, ModelPreset, double?> estimate)
    {
        string? Get(string key) => model.Get(key) ?? globals.Get(key);
        if (devices.Count < 2 || Manual.Any(k => Get(k) != null)
            || Get("fit")?.ToLowerInvariant() is not (null or "true" or "1" or "on")) return false;

        string[] targets = (Get("fit-target") ?? "1024").Split(',');
        if (targets.Length != 1 && targets.Length != devices.Count) return false;
        var candidates = new List<(string Id, int Budget, int Target)>();
        for (int i = 0; i < devices.Count; i++)
        {
            if (!int.TryParse(targets.Length == 1 ? targets[0] : targets[i], out var target) || target < 0) return false;
            int margin = Math.Max(target, reserve);
            if (devices[i].FreeMiB > margin) candidates.Add((devices[i].Id, devices[i].FreeMiB - margin, margin));
        }
        if (candidates.Count == 0 || estimate(model, globals) is not double need || !double.IsFinite(need) || need <= 0)
            return false;

        // Prefer one GPU. Never add memory across backends that may expose the same physical card twice.
        var selected = candidates.GroupBy(g => g.Id.TrimEnd("0123456789".ToCharArray()))
            .Select(group =>
            {
                var ranked = group.OrderByDescending(g => g.Budget).ToList();
                double sum = 0;
                for (int i = 0; i < ranked.Count; i++)
                {
                    sum += ranked[i].Budget;
                    if (sum >= need) return ranked.GetRange(0, i + 1);
                }
                return new List<(string Id, int Budget, int Target)>();
            }).Where(list => list.Count > 0).OrderBy(list => list.Count)
            .ThenByDescending(list => list[0].Budget).FirstOrDefault();
        if (selected == null) return false; // leave CPU spill and unknown layouts to native auto-fit
        model.Set("device", string.Join(",", selected.Select(g => g.Id)));
        model.Set("fit-target", string.Join(",", selected.Select(g => g.Target)));
        if (selected.Count > 1) model.Set("split-mode", "layer");
        return true;
    }

    internal static async Task<bool> WriteAsync(string exe, string source, string destination, int reserve,
        Action<string> log, string? coldModel = null)
    {
        var store = new PresetStore(source);
        store.Load();
        var devices = await ProbeAsync(exe);
        bool Plan(ModelPreset model)
        {
            try
            {
                if (!Apply(model, store.Globals, devices, reserve, Estimate)) return false;
                log($"[{model.Name}] → {model.Get("device")}");
                return true;
            }
            catch (Exception ex) { log($"[{model.Name}] native placement ({ex.GetType().Name})"); return false; }
        }

        string text;
        if (coldModel != null)
        {
            // Recheck after eviction. Leave every other section alone, including models already serving requests.
            var runtime = new PresetStore(destination);
            runtime.Load();
            if (store.Find(coldModel) is not { } model || runtime.Find(coldModel) is not { } old) return false;
            Plan(model);
            if (old.Values.SequenceEqual(model.Values)) return false;
            runtime.Models[runtime.Models.IndexOf(old)] = model;
            text = runtime.Render();
        }
        else
        {
            bool changed = false;
            foreach (var model in store.Models) changed |= Plan(model);
            text = changed ? store.Render() : File.ReadAllText(source);
        }
        string temp = destination + ".tmp";
        File.WriteAllText(temp, text, new UTF8Encoding(false));
        File.Move(temp, destination, true);
        return true;
    }
}
