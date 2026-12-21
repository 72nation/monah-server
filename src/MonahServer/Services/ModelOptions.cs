namespace MonahServer.Services;

public enum OptKind { Text, File, Int, Number, Bool, Choice, Size }

/// <summary>One llama-server option that a model preset can set (INI key = flag without dashes).</summary>
public sealed record ModelOption(string Key, string Group, OptKind Kind, string Label, string Help, string? Default = null, string[]? Choices = null, double Min = 0, double Max = 0, string? Placeholder = null);

/// <summary>
/// The model form is generated from this catalog, so every option below is editable in the app.
/// Anything not listed can still be added in the form's "Other options" box.
/// </summary>
public static class ModelOptions
{
    public const string GModel = "model", GContext = "context", GHardware = "hardware", GSampling = "sampling",
        GReasoning = "reasoning", GMultimodal = "multimodal", GServer = "server", GSpec = "spec", GAdvanced = "advanced";

    public static readonly string[] Groups = { GModel, GContext, GHardware, GSampling, GReasoning, GMultimodal, GServer, GSpec, GAdvanced };

    static readonly string[] CacheTypes = { "f16", "bf16", "q8_0", "q5_1", "q5_0", "q4_1", "q4_0", "iq4_nl", "f32" };

    public static readonly ModelOption[] All =
    {
        // Model files
        new("model", GModel, OptKind.File, "GGUF model file", "The first shard if the model is split (…-00001-of-0000N.gguf)."),
        new("mmproj", GModel, OptKind.File, "Vision/audio projector (mmproj)", "Enables image, video or audio input for multimodal models."),
        new("alias", GModel, OptKind.Text, "Extra alias", "Another name clients can use for this model."),
        new("chat-template-file", GModel, OptKind.File, "Chat template file", "A Jinja file that replaces the template in the GGUF."),
        new("jinja", GModel, OptKind.Bool, "Use Jinja templates", "Needed for tool calling and reasoning with most modern models.", "true"),
        new("lora", GModel, OptKind.File, "LoRA adapter", "Optional LoRA adapter GGUF."),

        // Context and concurrency
        new("c", GContext, OptKind.Size, "Context length (tokens)", "Total KV cache, shared by all parallel slots. 0 = the model's trained length.", "262144", Min: 0, Max: 4194304),
        new("parallel", GContext, OptKind.Int, "Concurrent requests (slots)", "How many requests run at the same time. Each slot gets context ÷ slots unless the KV cache is unified.", "1", Min: 1, Max: 64),
        new("kv-unified", GContext, OptKind.Bool, "Unified KV cache", "All slots share one cache, so a single long request can still use the full context.", "false"),
        new("cache-type-k", GContext, OptKind.Choice, "K cache type", "q8_0 halves memory with almost no quality loss.", "q8_0", CacheTypes),
        new("cache-type-v", GContext, OptKind.Choice, "V cache type", "Needs flash attention for quantized types.", "q8_0", CacheTypes),
        new("flash-attn", GContext, OptKind.Choice, "Flash attention", "Faster and smaller KV cache.", "on", new[] { "on", "off", "auto" }),
        new("cache-reuse", GContext, OptKind.Int, "Cache reuse chunk", "Reuse prompt cache through KV shifting (0 = off).", "0", Min: 0, Max: 4096),
        new("ctx-checkpoints", GContext, OptKind.Int, "Context checkpoints", "Saved states per slot for hybrid/SWA models.", null, Min: 0, Max: 128),
        new("swa-full", GContext, OptKind.Bool, "Full-size SWA cache", "Uses more memory, allows prompt reuse on sliding-window models.", "false"),
        new("rope-scaling", GContext, OptKind.Choice, "RoPE scaling", "Only for stretching context past the trained length.", null, new[] { "none", "linear", "yarn" }),
        new("rope-scale", GContext, OptKind.Number, "RoPE scale factor", "Context expansion factor.", null, Min: 0, Max: 64),

        // Hardware
        new("fit", GHardware, OptKind.Choice, "Auto-fit to memory", "Lets llama.cpp place layers on the GPUs and CPU so the model fits. Do not combine with manual GPU layers or tensor overrides.", "on", new[] { "on", "off" }),
        new("fit-target", GHardware, OptKind.Text, "Free memory per GPU (MiB)", "Comma list, one per device, kept free by auto-fit.", "1024,768", Placeholder: "1024,768"),
        new("n-gpu-layers", GHardware, OptKind.Text, "GPU layers", "Number, 'auto' or 'all'. Only when auto-fit is off.", null, Placeholder: "auto"),
        new("device", GHardware, OptKind.Text, "Devices", "Comma list such as CUDA0,CUDA1. Empty = all.", null, Placeholder: "CUDA0,CUDA1"),
        new("split-mode", GHardware, OptKind.Choice, "Multi-GPU split", "layer is best for most setups.", null, new[] { "layer", "row", "none" }),
        new("tensor-split", GHardware, OptKind.Text, "Tensor split", "Share per GPU, e.g. 24,10.", null, Placeholder: "24,10"),
        new("main-gpu", GHardware, OptKind.Int, "Main GPU", "Device index for small tensors and scratch.", null, Min: 0, Max: 16),
        new("n-cpu-moe", GHardware, OptKind.Int, "MoE layers on CPU", "Keep the experts of the first N layers in RAM.", null, Min: 0, Max: 256),
        new("cpu-moe", GHardware, OptKind.Bool, "All MoE experts on CPU", "Keep every expert in RAM (slow, smallest VRAM).", "false"),
        new("override-tensor", GHardware, OptKind.Text, "Tensor overrides", "Regex=buffer pairs, e.g. per_layer_token_embd=CPU.", null),
        new("threads", GHardware, OptKind.Int, "CPU threads", "-1 = automatic.", "-1", Min: -1, Max: 256),
        new("threads-batch", GHardware, OptKind.Int, "CPU threads (prompt)", "-1 = same as threads.", null, Min: -1, Max: 256),
        new("batch-size", GHardware, OptKind.Int, "Batch size", "Logical batch for prompt processing.", "2048", Min: 32, Max: 65536),
        new("ubatch-size", GHardware, OptKind.Int, "Micro-batch size", "Physical batch. Larger = faster prompt reading, more VRAM.", "512", Min: 32, Max: 65536),
        new("load-mode", GHardware, OptKind.Choice, "Load mode", "mmap loads fastest; mlock keeps the model in RAM; none can be faster when many tensors live on the CPU.", "auto", new[] { "auto", "mmap", "mlock", "none" }),
        new("lazy-mode", GHardware, OptKind.Choice, "Lazy tensors", "Reads very large tensors (n-gram embeddings) from disk on demand.", "auto", new[] { "auto", "on", "off" }),

        // Sampling (defaults are Qwen's official thinking-mode values)
        new("temp", GSampling, OptKind.Number, "Temperature", "Randomness. Qwen thinking 1.0, instruct 0.7.", "1.0", Min: 0, Max: 2),
        new("top-p", GSampling, OptKind.Number, "Top-p", "Nucleus sampling.", "0.95", Min: 0, Max: 1),
        new("top-k", GSampling, OptKind.Int, "Top-k", "0 = off.", "20", Min: 0, Max: 1000),
        new("min-p", GSampling, OptKind.Number, "Min-p", "Drops tokens below this share of the top token.", "0", Min: 0, Max: 1),
        new("presence-penalty", GSampling, OptKind.Number, "Presence penalty", "Discourages repeating topics. Qwen instruct 1.5.", "0", Min: -2, Max: 2),
        new("frequency-penalty", GSampling, OptKind.Number, "Frequency penalty", "", "0", Min: -2, Max: 2),
        new("repeat-penalty", GSampling, OptKind.Number, "Repeat penalty", "1.0 = off.", "1.0", Min: 0, Max: 2),
        new("repeat-last-n", GSampling, OptKind.Int, "Repeat window", "Tokens considered for the repeat penalty.", null, Min: -1, Max: 65536),
        new("dry-multiplier", GSampling, OptKind.Number, "DRY multiplier", "Anti-repetition (0 = off).", null, Min: 0, Max: 5),
        new("xtc-probability", GSampling, OptKind.Number, "XTC probability", "", null, Min: 0, Max: 1),
        new("seed", GSampling, OptKind.Int, "Seed", "-1 = random.", null, Min: -1, Max: int.MaxValue),
        new("n-predict", GSampling, OptKind.Int, "Max output tokens", "-1 = until the context ends.", null, Min: -1, Max: 1048576),

        // Reasoning
        new("reasoning-format", GReasoning, OptKind.Choice, "Reasoning format", "deepseek puts thinking in reasoning_content.", "deepseek", new[] { "deepseek", "deepseek-legacy", "none", "auto" }),
        new("reasoning", GReasoning, OptKind.Choice, "Thinking", "auto lets the request decide.", null, new[] { "auto", "on", "off" }),
        new("reasoning-effort", GReasoning, OptKind.Text, "Default reasoning effort", "Used when a request sends none, e.g. high. Qwen4: off, low, high, xhigh.", null, Placeholder: "high"),
        new("reasoning-budget", GReasoning, OptKind.Int, "Thinking budget (tokens)", "-1 = unlimited.", null, Min: -1, Max: 1048576),
        new("reasoning-preserve", GReasoning, OptKind.Bool, "Keep earlier thinking", "Sends past reasoning back to the model in multi-turn chats.", null),
        new("chat-template-kwargs", GReasoning, OptKind.Text, "Template arguments (JSON)", "Extra values for the chat template.", null, Placeholder: "{\"enable_thinking\": true}"),

        // Multimodal
        new("video-fps", GMultimodal, OptKind.Number, "Video frames per second", "Frames sampled from video input.", "2", Min: 0.1, Max: 30),
        new("video-ffmpeg-dir", GMultimodal, OptKind.Text, "ffmpeg folder", "Needed for video input.", Path.Combine(Core.Paths.DataDir, "tools", "ffmpeg")),
        new("image-min-tokens", GMultimodal, OptKind.Int, "Min image tokens", "Qwen-VL grounding needs 1024.", null, Min: 0, Max: 16384),
        new("image-max-tokens", GMultimodal, OptKind.Int, "Max image tokens", "", null, Min: 0, Max: 65536),
        new("mmproj-offload", GMultimodal, OptKind.Bool, "Projector on GPU", "", "true"),

        // Server behaviour for this model
        new("load-on-startup", GServer, OptKind.Bool, "Load when the server starts", "Otherwise it loads on the first request.", "false"),
        new("stop-timeout", GServer, OptKind.Int, "Unload grace (s)", "Seconds to wait for running requests before a forced unload.", null, Min: 0, Max: 3600),
        new("timeout", GServer, OptKind.Int, "Request timeout (s)", "", null, Min: 0, Max: 86400),
        new("slot-save-path", GServer, OptKind.Text, "Slot save folder", "Allows saving and restoring prompt caches.", null),
        new("embeddings", GServer, OptKind.Bool, "Embeddings model", "Serve /v1/embeddings.", "false"),
        new("rerank", GServer, OptKind.Bool, "Reranking model", "Serve /v1/rerank.", "false"),
        new("pooling", GServer, OptKind.Choice, "Pooling", "For embedding models.", null, new[] { "none", "mean", "cls", "last", "rank" }),

        // Speculative decoding
        new("model-draft", GSpec, OptKind.File, "Draft model", "Small model or MTP head for speculative decoding. Can be slower when VRAM is tight.", null),
        new("spec-type", GSpec, OptKind.Text, "Speculative type", "e.g. draft, draft-mtp, ngram.", null),
        new("spec-draft-n-max", GSpec, OptKind.Int, "Draft tokens (max)", "", null, Min: 0, Max: 64),
        new("spec-draft-n-min", GSpec, OptKind.Int, "Draft tokens (min)", "", null, Min: 0, Max: 64),

        // Advanced
        new("keep", GAdvanced, OptKind.Int, "Keep prompt tokens", "Tokens kept when the context shifts.", null, Min: -1, Max: 1048576),
        new("context-shift", GAdvanced, OptKind.Bool, "Context shift", "Drop old tokens instead of failing when the context is full.", null),
        new("cont-batching", GAdvanced, OptKind.Bool, "Continuous batching", "", "true"),
        new("cache-ram", GAdvanced, OptKind.Int, "Prompt cache RAM (MiB)", "", null, Min: -1, Max: 1048576),
        new("check-tensors", GAdvanced, OptKind.Bool, "Validate tensors on load", "", "false"),
    };

    public static ModelOption? Find(string key) => All.FirstOrDefault(o => o.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    /// <summary>Normalizes INI aliases (m → model, ctx-size → c, np → parallel, ...).</summary>
    public static string Canonical(string key) => key switch
    {
        "m" => "model", "ctx-size" => "c", "np" => "parallel", "ctk" => "cache-type-k", "ctv" => "cache-type-v", "fa" => "flash-attn",
        "fitt" => "fit-target", "ngl" or "gpu-layers" => "n-gpu-layers", "ts" => "tensor-split", "sm" => "split-mode", "mg" => "main-gpu", "t" => "threads",
        "tb" => "threads-batch", "b" => "batch-size", "ub" => "ubatch-size", "ot" => "override-tensor", "dev" => "device", "temperature" => "temp",
        "n" => "n-predict", "s" => "seed", "md" => "model-draft", "ncmoe" => "n-cpu-moe", "cmoe" => "cpu-moe", "kvu" => "kv-unified", "lzm" => "lazy-mode",
        "ctxcp" => "ctx-checkpoints", "rea" => "reasoning", "a" => "alias", "lm" => "load-mode", "draft-max" => "spec-draft-n-max", "draft-min" => "spec-draft-n-min",
        _ => key,
    };
}
