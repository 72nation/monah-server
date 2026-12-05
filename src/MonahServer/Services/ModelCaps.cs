using System.Globalization;
using System.Text.RegularExpressions;
using MonahServer.Core;

namespace MonahServer.Services;

/// <summary>What a model can do and how big it is, from the Hugging Face listing (tags, pipeline, GGUF summary) and,
/// once a quant is picked, from that GGUF's own header. Shown as coloured icons on the Hugging Face page.</summary>
public sealed record ModelCaps
{
    public long? Params { get; init; }
    /// <summary>Parameters active per token for mixture-of-experts models (from the name, e.g. "A3B").</summary>
    public long? ActiveParams { get; init; }
    public long? Context { get; init; }
    public string? Architecture { get; init; }
    public bool Vision { get; init; }
    public bool Audio { get; init; }
    public bool Video { get; init; }
    public bool Tools { get; init; }
    public bool Reasoning { get; init; }
    public bool Moe { get; init; }
    public long? Experts { get; init; }
    public long? ExpertsUsed { get; init; }
    /// <summary>Multi-token prediction layers (GGUF {arch}.nextn_predict_layers): llama.cpp can use them for speculative decoding.</summary>
    public bool Mtp { get; init; }
    public bool Embedding { get; init; }
    public bool Rerank { get; init; }
    public bool Code { get; init; }
    public bool Gated { get; init; }
    public string? License { get; init; }

    static readonly Regex ActiveRx = new(@"(?i)(?<![a-z0-9])A(\d+(?:\.\d+)?)B(?![a-z])");
    static readonly Regex ExpertsRx = new(@"(?i)(?<![a-z0-9])(\d+)x(\d+(?:\.\d+)?)B(?![a-z])");
    static readonly Regex SizeRx = new(@"(?i)(?<![a-z0-9.])(\d+(?:\.\d+)?)([BM])(?![a-z])");

    /// <summary>Capabilities from a search result.</summary>
    public static ModelCaps From(HfModel m)
    {
        var tags = new HashSet<string>(m.Tags, StringComparer.OrdinalIgnoreCase);
        var name = m.Id.Contains('/') ? m.Id[(m.Id.IndexOf('/') + 1)..] : m.Id;
        var pipe = m.PipelineTag ?? "";
        var tmpl = m.ChatTemplate ?? "";
        bool Tag(params string[] t) => t.Any(tags.Contains);
        bool Name(string pattern) => Regex.IsMatch(name, pattern, RegexOptions.IgnoreCase);

        long? active = ActiveRx.Match(name) is { Success: true } am ? (long)(double.Parse(am.Groups[1].Value, CultureInfo.InvariantCulture) * 1e9) : null;
        bool moe = active != null || ExpertsRx.IsMatch(name) || Tag("moe", "mixture-of-experts") || (m.Architecture ?? "").Contains("moe", StringComparison.OrdinalIgnoreCase);
        long? parms = m.Params is > 0 ? m.Params : SizeFromName(name);
        return new ModelCaps
        {
            Params = parms,
            ActiveParams = active,
            Context = m.ContextLength is > 0 ? m.ContextLength : null,
            Architecture = m.Architecture,
            Vision = pipe is "image-text-to-text" or "visual-question-answering" or "any-to-any" or "video-text-to-text" || Tag("vision", "multimodal", "image-text-to-text") || Name(@"(?<![a-z])(vl|vision)(?![a-z])"),
            Audio = pipe is "audio-text-to-text" or "any-to-any" || Tag("audio", "audio-text-to-text", "speech") || Name("omni"),
            Video = pipe == "video-text-to-text" || Tag("video", "video-text-to-text"),
            Tools = tmpl.Contains("tools", StringComparison.Ordinal) || tmpl.Contains("tool_call", StringComparison.Ordinal) || Tag("function-calling", "tool-use", "tools", "agent"),
            Reasoning = tmpl.Contains("<think>", StringComparison.Ordinal) || tmpl.Contains("enable_thinking", StringComparison.Ordinal) || tmpl.Contains("reasoning", StringComparison.OrdinalIgnoreCase)
                        || Tag("reasoning", "thinking", "chain-of-thought") || Name(@"(?<![a-z])(r1|thinking|reasoning|qwq)(?![a-z])"),
            Moe = moe,
            Mtp = Tag("mtp", "multi-token-prediction") || Name(@"(?<![a-z])mtp(?![a-z])"),
            Embedding = pipe is "feature-extraction" or "sentence-similarity" || Tag("embedding", "embeddings", "sentence-transformers") || Name("embed"),
            Rerank = pipe == "text-ranking" || Tag("reranker", "rerank") || Name("rerank"),
            Code = Tag("code", "coder") || Name(@"(?<![a-z])(code|coder|codestral|devstral)"),
            Gated = m.Gated,
            License = tags.FirstOrDefault(t => t.StartsWith("license:", StringComparison.OrdinalIgnoreCase))?[8..],
        };
    }

    /// <summary>Adds what a GGUF header knows for sure (experts, MTP layers, context, parameter count).</summary>
    public ModelCaps With(GgufInfo h)
    {
        var arch = h.Architecture;
        long? N(string key) => h.Meta.TryGetValue(key, out var v) ? v switch { long[] a => a.Length > 0 ? a.Max() : null, string => null, _ => Convert.ToInt64(v) } : null;
        bool mtp = N($"{arch}.nextn_predict_layers") is > 0;
        return this with
        {
            Architecture = arch,
            Context = h.ContextLength > 0 ? h.ContextLength : Context,
            Moe = Moe || h.IsMoe,
            Experts = h.ExpertCount ?? Experts,
            ExpertsUsed = h.ExpertUsed ?? ExpertsUsed,
            Mtp = Mtp || mtp,
            Reasoning = Reasoning || h.ThinkingTemplate,
            Tools = Tools || (h.Meta.TryGetValue("tokenizer.chat_template", out var t) && t is string s && s.Contains("tools", StringComparison.Ordinal)),
            Params = Params ?? SizeFromLabel(h.SizeLabel),
        };
    }

    static long? SizeFromName(string name)
    {
        if (ExpertsRx.Match(name) is { Success: true } e)
            return (long)(int.Parse(e.Groups[1].Value) * double.Parse(e.Groups[2].Value, CultureInfo.InvariantCulture) * 1e9);
        // the largest "<n>B" in the name that is not the active size (Qwen3-30B-A3B → 30B)
        long? best = null;
        foreach (Match m in SizeRx.Matches(name))
        {
            if (m.Index > 0 && (name[m.Index - 1] == 'A' || name[m.Index - 1] == 'a')) continue;
            var v = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * (m.Groups[2].Value.Equals("B", StringComparison.OrdinalIgnoreCase) ? 1e9 : 1e6);
            if (best == null || v > best) best = (long)v;
        }
        return best;
    }

    static long? SizeFromLabel(string? label) => string.IsNullOrEmpty(label) ? null : SizeFromName(label);

    /// <summary>"35B", "1.5B", "600M".</summary>
    public static string ParamLabel(long p) => p >= 1e9
        ? (p / 1e9).ToString(p >= 1e10 ? "0" : "0.#", CultureInfo.InvariantCulture) + "B"
        : (p / 1e6).ToString("0", CultureInfo.InvariantCulture) + "M";

    /// <summary>"262K", "1M".</summary>
    public static string CtxLabel(long c) => c >= 1_000_000 ? (c / 1048576.0).ToString("0.#", CultureInfo.InvariantCulture) + "M" : (c / 1024) + "K";
}

/// <summary>Whether a download will fit this PC: GPU memory, then GPU plus system RAM (layers or experts offloaded).</summary>
public enum FitLevel { Unknown, Gpu, Offload, TooBig }

public sealed record FitResult(FitLevel Level, double NeedGB, double WeightsGB, double KvGB, long Context, double VramGB, double RamGB, bool Estimated);

public static class ModelFit
{
    /// <summary>Bits per weight of common quants (average, including the higher-precision tensors).</summary>
    static readonly (string Quant, double Bpw)[] Bpw =
    {
        ("IQ1_S", 1.6), ("IQ1_M", 1.8), ("IQ2_XXS", 2.1), ("IQ2_XS", 2.3), ("IQ2_S", 2.5), ("IQ2_M", 2.7), ("Q2_K", 3.0),
        ("IQ3_XXS", 3.1), ("IQ3_XS", 3.3), ("IQ3_S", 3.5), ("IQ3_M", 3.7), ("Q3_K_S", 3.5), ("Q3_K_M", 3.9), ("Q3_K_L", 4.3),
        ("IQ4_XS", 4.3), ("IQ4_NL", 4.5), ("Q4_0", 4.5), ("Q4_K_S", 4.6), ("Q4_K_M", 4.85), ("MXFP4", 4.25), ("Q5_K_S", 5.5),
        ("Q5_K_M", 5.7), ("Q6_K", 6.6), ("Q8_0", 8.5), ("BF16", 16), ("F16", 16), ("F32", 32),
    };

    public static double BitsPerWeight(string quant)
    {
        var q = quant.Replace("UD-", "", StringComparison.OrdinalIgnoreCase);
        foreach (var (k, b) in Bpw) if (q.StartsWith(k, StringComparison.OrdinalIgnoreCase)) return b;
        return 4.85;
    }

    /// <summary>The context the app would configure for a new model: the default context, capped at the trained length.</summary>
    public static long PlannedContext(long? trained)
    {
        long def = Math.Max(512, ConfigStore.Current.ModelDefaults.Context);
        return trained is > 0 ? Math.Min(def, trained.Value) : Math.Min(def, 32768);
    }

    /// <summary>KV cache bytes per token from a GGUF header (f16 cache; hybrid models count only their attention layers).</summary>
    public static double? KvBytesPerToken(GgufInfo h)
    {
        var arch = h.Architecture;
        long? N(string key) => h.Meta.TryGetValue(key, out var v) ? v switch { long[] a => a.Length > 0 ? a.Max() : null, string => null, _ => Convert.ToInt64(v) } : null;
        long layers = h.BlockCount;
        long heads = N($"{arch}.attention.head_count") ?? 0;
        long kvHeads = N($"{arch}.attention.head_count_kv") ?? heads;
        if (layers <= 0 || kvHeads <= 0 || h.EmbeddingLength <= 0 || heads <= 0) return null;
        long kLen = N($"{arch}.attention.key_length") ?? h.EmbeddingLength / heads;
        long vLen = N($"{arch}.attention.value_length") ?? kLen;
        // MLA (DeepSeek-style) caches a compressed latent instead of full heads
        if (N($"{arch}.attention.kv_lora_rank") is long rank and > 0)
            return layers * (rank + (N($"{arch}.rope.dimension_count") ?? 64)) * 2.0;
        // hybrid models (linear attention + full attention every N layers) keep KV only for the full-attention layers
        long attnLayers = N($"{arch}.full_attention_interval") is long every and > 1 ? Math.Max(1, layers / every) : layers;
        return attnLayers * kvHeads * (kLen + vLen) * 2.0;
    }

    /// <summary>Checks a download against this PC: <paramref name="weightBytes"/> = all GGUF parts plus the projector.
    /// Without a header the KV cache is estimated from the parameter count.</summary>
    public static FitResult Check(long weightBytes, long? trainedContext, GgufInfo? header, HardwareInfo hw, long? paramsCount = null, bool estimated = false)
    {
        long planned = PlannedContext(header?.ContextLength > 0 ? header.ContextLength : trainedContext);
        double? perTok = header != null ? KvBytesPerToken(header) : null;
        // without a header: about 6.5 KB per token per billion parameters (typical GQA models), capped
        perTok ??= paramsCount is > 0 ? Math.Min(paramsCount.Value / 1e9 * 6500, 400_000) : 120_000;
        double wGB = weightBytes / 1073741824.0;
        double fixedGB = wGB + 0.6 + wGB * 0.03;              // weights + compute buffers and runtime overhead
        double vram = hw.Gpus.Sum(g => g.VramMiB) / 1024.0;
        double ram = hw.RamGB;
        double gpuBudget = vram * 0.95;
        double allBudget = gpuBudget + Math.Max(0, ram - 6);  // keep ~6 GB of RAM for Windows and apps
        long minCtx = Math.Min(planned, 8192);

        // the largest context (up to the planned one) that fits a budget, in steps of 1024 tokens
        long CtxFor(double budgetGB) => Math.Min(planned, (long)Math.Max(0, (budgetGB - fixedGB) * 1073741824.0 / perTok.Value) / 1024 * 1024);
        FitLevel level;
        long ctx;
        if (vram > 0 && CtxFor(gpuBudget) >= minCtx) { level = FitLevel.Gpu; ctx = CtxFor(gpuBudget); }
        else if (CtxFor(allBudget) >= minCtx) { level = FitLevel.Offload; ctx = CtxFor(allBudget); }
        else { level = FitLevel.TooBig; ctx = minCtx; }
        if (hw.Gpus.Count == 0 && ram <= 0) level = FitLevel.Unknown;
        double kvGB = perTok.Value * ctx / 1073741824.0;
        return new FitResult(level, fixedGB + kvGB, wGB, kvGB, ctx, vram, ram, estimated || header == null);
    }

    /// <summary>Estimated fit of a search result at the preferred quant (no file sizes yet).</summary>
    public static FitResult? Estimate(ModelCaps caps, HardwareInfo hw)
    {
        if (caps.Params is not > 0) return null;
        var bytes = (long)(caps.Params.Value * BitsPerWeight(ConfigStore.Current.HuggingFace.PreferredQuant) / 8);
        return Check(bytes, caps.Context, null, hw, caps.Params, estimated: true);
    }
}
