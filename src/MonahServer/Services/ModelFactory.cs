using System.Globalization;
using System.Text.RegularExpressions;
using MonahServer.Core;

namespace MonahServer.Services;

/// <summary>Builds a sensible preset from a GGUF file (used by Add model and by Hugging Face downloads).</summary>
public static class ModelFactory
{
    public static string SafeName(string s)
    {
        s = Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9._-]+", "-").Trim('-');
        s = Regex.Replace(s, @"-gguf$", "");
        return s.Length == 0 ? "model" : s;
    }

    public static string UniqueName(PresetStore store, string baseName)
    {
        var n = SafeName(baseName);
        if (store.Find(n) == null) return n;
        for (int i = 2; ; i++) if (store.Find($"{n}-{i}") == null) return $"{n}-{i}";
    }

    /// <summary>Finds an mmproj next to the model file (prefers F16, then BF16, then any).</summary>
    public static string? FindMmproj(string modelPath)
    {
        try
        {
            var dir = Path.GetDirectoryName(modelPath)!;
            var c = Directory.GetFiles(dir, "*mmproj*.gguf");
            return c.OrderBy(f => f.Contains("F16", StringComparison.OrdinalIgnoreCase) && !f.Contains("BF16", StringComparison.OrdinalIgnoreCase) ? 0 : f.Contains("BF16", StringComparison.OrdinalIgnoreCase) ? 1 : 2).FirstOrDefault();
        }
        catch { return null; }
    }

    public static ModelPreset FromGguf(string name, string modelPath, string? mmproj, GgufInfo? info)
    {
        var d = ConfigStore.Current.ModelDefaults;
        var p = new ModelPreset { Name = name };
        string I(double v) => v.ToString(CultureInfo.InvariantCulture);
        p.Set("model", modelPath);
        if (!string.IsNullOrEmpty(mmproj)) p.Set("mmproj", mmproj);
        long trained = info?.ContextLength ?? 0;
        long ctx = trained > 0 ? Math.Min(trained, d.Context) : d.Context;
        p.Set("c", ctx.ToString(CultureInfo.InvariantCulture));
        p.Set("parallel", Math.Max(1, d.Parallel).ToString(CultureInfo.InvariantCulture));
        // several slots share one KV cache: concurrent requests run side by side and one long request can still
        // use the whole context (without it, each slot gets only context ÷ slots)
        if (d.Parallel > 1) p.Set("kv-unified", "true");
        p.Set("cache-type-k", d.CacheTypeK);
        p.Set("cache-type-v", d.CacheTypeV);
        if (!string.IsNullOrWhiteSpace(d.FlashAttention)) p.Set("flash-attn", d.FlashAttention);
        p.Set("temp", I(d.Temperature));
        p.Set("top-p", I(d.TopP));
        p.Set("top-k", d.TopK.ToString(CultureInfo.InvariantCulture));
        p.Set("min-p", I(d.MinP));
        p.Set("presence-penalty", I(d.PresencePenalty));
        p.Set("repeat-penalty", I(d.RepeatPenalty));
        if (!string.IsNullOrEmpty(mmproj))
        {
            p.Set("video-fps", I(d.VideoFps));
            if (Directory.Exists(d.FfmpegDir)) p.Set("video-ffmpeg-dir", d.FfmpegDir);
        }
        // embedding and reranker GGUFs (Jina, BGE, Qwen3-Embedding/Reranker, nomic, …) serve /v1/embeddings and /v1/rerank
        switch (KindOf(modelPath, info))
        {
            case "rerank":
                p.Set("reranking", "true");
                p.Set("pooling", "rank");
                p.Set("temp", null); p.Set("top-p", null); p.Set("top-k", null); p.Set("min-p", null); p.Set("presence-penalty", null); p.Set("repeat-penalty", null);
                p.Set("c", Math.Min(ctx, 8192).ToString(CultureInfo.InvariantCulture));
                p.Set("ubatch-size", Math.Min(ctx, 8192).ToString(CultureInfo.InvariantCulture));
                p.Set("batch-size", Math.Min(ctx, 8192).ToString(CultureInfo.InvariantCulture));
                break;
            case "embedding":
                p.Set("embeddings", "true");
                p.Set("temp", null); p.Set("top-p", null); p.Set("top-k", null); p.Set("min-p", null); p.Set("presence-penalty", null); p.Set("repeat-penalty", null);
                p.Set("c", Math.Min(ctx, 8192).ToString(CultureInfo.InvariantCulture));
                p.Set("ubatch-size", Math.Min(ctx, 8192).ToString(CultureInfo.InvariantCulture));
                p.Set("batch-size", Math.Min(ctx, 8192).ToString(CultureInfo.InvariantCulture));
                break;
        }
        p.Set("load-on-startup", "false");
        return p;
    }

    static readonly string[] EncoderArchs = { "bert", "nomic-bert", "nomic-bert-moe", "jina-bert-v2", "jina-bert-v3", "xlm-roberta", "modern-bert", "neo-bert", "t5encoder", "gemma-embedding" };

    /// <summary>chat, embedding or rerank, from the GGUF header and the file name.</summary>
    public static string KindOf(string modelPath, GgufInfo? info)
    {
        var name = ((info?.Name ?? "") + " " + (info?.Basename ?? "") + " " + Path.GetFileName(modelPath)).ToLowerInvariant();
        var arch = info?.Architecture ?? "";
        bool hasPooling = info?.Meta.Keys.Any(k => k.EndsWith(".pooling_type", StringComparison.Ordinal)) == true;
        bool hasLabels = info?.Meta.Keys.Any(k => k.Contains(".classifier.output_labels", StringComparison.Ordinal)) == true;
        if (name.Contains("rerank") || hasLabels && !name.Contains("embed")) return "rerank";
        if (name.Contains("embed") || EncoderArchs.Contains(arch) || hasPooling && info?.HasChatTemplate != true) return "embedding";
        return "chat";
    }

    /// <summary>Called when a Hugging Face download finishes: adds it to models.ini and reloads the router list.</summary>
    public static async Task<string?> ConfigureDownloadAsync(HfDownload dl)
    {
        var path = HuggingFace.ModelPathOf(dl);
        GgufInfo? info = null;
        try { info = GgufReader.Read(path); } catch (Exception ex) { AppLog.Warn("hf", "GGUF header: " + ex.Message); }
        var store = App.Current.Presets;
        store.Load();
        var name = UniqueName(store, dl.PresetName ?? (dl.Repo.Split('/').Last() + "-" + HuggingFace.QuantOf(path)));
        store.Models.Add(FromGguf(name, path, HuggingFace.MmprojPathOf(dl), info));
        store.Save();
        await App.Current.Router.GetModelsAsync(reload: true);
        App.Current.RaiseModelsChanged();
        AppLog.Info("models", $"Added '{name}' from {dl.Repo}");
        return name;
    }
}
