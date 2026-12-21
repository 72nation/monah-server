using System.Text.Json;
using System.Text.Json.Serialization;

namespace MonahServer.Core;

/// <summary>
/// The single configuration file of Monah Server (config\monah.json in the data folder).
/// Every section is a partial class so features can add fields in their own files.
/// Secrets are stored DPAPI-protected (see <see cref="Secret"/>); API keys are stored as hashes in users.json.
/// </summary>
public sealed partial class AppConfig
{
    /// <summary>Schema version of this file (2 = Monah Server v2).</summary>
    public int Version { get; set; } = 3;
    public GeneralConfig General { get; set; } = new();
    public AppearanceConfig Appearance { get; set; } = new();
    public ServerConfig Server { get; set; } = new();
    public NetworkConfig Network { get; set; } = new();
    public HardwareConfig Hardware { get; set; } = new();
    public ModelDefaultsConfig ModelDefaults { get; set; } = new();
    public NotificationsConfig Notifications { get; set; } = new();
    public MonitoringConfig Monitoring { get; set; } = new();
    public HuggingFaceConfig HuggingFace { get; set; } = new();
    public IntegrationsConfig Integrations { get; set; } = new();
    public AgentsConfig Agents { get; set; } = new();
    public ResourcesConfig Resources { get; set; } = new();
    public UpdatesConfig Updates { get; set; } = new();
    public DataConfig Data { get; set; } = new();
}

/// <summary>Startup, tray and window behaviour (Settings → General).</summary>
public sealed partial class GeneralConfig
{
    /// <summary>Start Monah Server when you sign in to Windows (a Run key that passes --tray).</summary>
    public bool StartWithWindows { get; set; } = true;
    /// <summary>When started by Windows, stay in the tray instead of opening the window.</summary>
    public bool StartMinimizedToTray { get; set; } = true;
    /// <summary>Start llama-server (the model router) as soon as the app opens.</summary>
    public bool StartServerOnLaunch { get; set; } = true;
    /// <summary>Restart llama-server automatically when it exits unexpectedly (see Server.RestartLimitPer10Min).</summary>
    public bool AutoRestartServer { get; set; } = true;
    /// <summary>The window's close button hides to the tray; off = closing exits the app.</summary>
    public bool CloseToTray { get; set; } = true;
    /// <summary>Ask for confirmation before exiting (exiting stops the server and the gateway).</summary>
    public bool ConfirmExit { get; set; } = true;
    /// <summary>Your display name inside the app.</summary>
    public string AdminName { get; set; } = "Admin";
}

/// <summary>Look and feel (Settings → Appearance and Personalization).</summary>
public sealed partial class AppearanceConfig
{
    /// <summary>Theme id, see ThemeService.Themes (system, light, dark, arc, solarized-dark, dracula, nord, ...).</summary>
    public string Theme { get; set; } = "system";
    /// <summary>UI language code: en or he (Hebrew switches to right-to-left). More languages are JSON files in Assets\i18n.</summary>
    public string Language { get; set; } = "en";
    /// <summary>Use the Windows 11 Mica backdrop for the System, Light and Dark themes.</summary>
    public bool UseMica { get; set; } = true;
    /// <summary>Interface size (zoom) of the whole window, 0.6 to 1.5; 0.9 by default. Ctrl + plus / minus / 0 change it.</summary>
    public double UiScale { get; set; } = 0.9;
    /// <summary>Height of the dashboard's live charts in pixels (before zoom), 80 to 400.</summary>
    public int ChartHeight { get; set; } = 140;
    /// <summary>Dashboard sections that are hidden: any of hero, endpoints, stats, gauges, charts, details.</summary>
    public List<string> DashboardHidden { get; set; } = new();
    /// <summary>Maximum width of page content in pixels; 0 = use the whole window.</summary>
    public int MaxContentWidth { get; set; } = 1600;
    /// <summary>Accent color (#RRGGBB) that replaces the theme's accent; null = the theme's own.</summary>
    public string? AccentOverride { get; set; }
}

/// <summary>The llama-server process in router mode (Settings → Server).</summary>
public sealed partial class ServerConfig
{
    /// <summary>Path of llama-server.exe (the llama.cpp build to run).</summary>
    public string LlamaServerPath { get; set; } = Path.Combine(Paths.DataDir, "llama.cpp", "llama-server.exe");
    /// <summary>Path of the model list (llama.cpp --models-preset INI, UTF-8 without BOM).</summary>
    public string PresetPath { get; set; } = Path.Combine(Paths.DataDir, "models.ini");
    /// <summary>Loopback port llama-server's router listens on. Only the gateway talks to it.</summary>
    public int InternalPort { get; set; } = 8505;
    /// <summary>Models loaded at the same time (--models-max); loading another unloads the least recently used.</summary>
    public int ModelsMax { get; set; } = 1;
    /// <summary>Unload a model after this many idle seconds (--sleep-idle-seconds); 0 = never.</summary>
    public int IdleUnloadSeconds { get; set; } = 1800;
    /// <summary>VRAM in MiB kept free per device when loading (--models-memory-margin).</summary>
    public int ModelsMemoryMarginMiB { get; set; } = 0;
    /// <summary>Load a model when a request names it; off adds --no-models-autoload (load from the app or the admin API only).</summary>
    public bool Autoload { get; set; } = true;
    /// <summary>Enable llama-server's Prometheus /metrics (exposed to admin keys only).</summary>
    public bool EnableMetrics { get; set; } = true;
    /// <summary>llama-server --log-verbosity: 0 = errors only … 4 = debug.</summary>
    public int LogVerbosity { get; set; } = 3;
    /// <summary>Extra command-line arguments appended to the router command line.</summary>
    public string ExtraArgs { get; set; } = "";
    /// <summary>Automatic restarts allowed within 10 minutes before auto-restart pauses.</summary>
    public int RestartLimitPer10Min { get; set; } = 5;
}

/// <summary>The public gateway that clients connect to (Settings → Network and security).</summary>
public sealed partial class NetworkConfig
{
    /// <summary>Address the gateway listens on: 0.0.0.0 (all, for LAN and reverse proxy) or 127.0.0.1 (this PC only).</summary>
    public string Host { get; set; } = "0.0.0.0";
    /// <summary>Gateway port that clients and the reverse proxy connect to.</summary>
    public int Port { get; set; } = 8504;
    /// <summary>The internet address of the API, shown on the dashboard and given to agents.</summary>
    /// <summary>Use the Windows proxy settings for internet downloads (Hugging Face, GitHub). Off = direct connections,
    /// which avoids slow WPAD proxy detection.</summary>
    public bool UseSystemProxy { get; set; } = false;
    public string PublicUrl { get; set; } = "";
    /// <summary>Require a valid API key on every API request. Turn off only on a trusted private network.</summary>
    public bool RequireApiKey { get; set; } = true;
    /// <summary>CORS allowed origins: * or a comma list of origins.</summary>
    public string CorsOrigins { get; set; } = "*";
    /// <summary>Record the client IP from X-Forwarded-For (set by the reverse proxy).</summary>
    public bool TrustForwardedHeaders { get; set; } = true;
    /// <summary>Maximum request body in MB (large images and videos need more).</summary>
    public int MaxRequestBodyMB { get; set; } = 512;
    /// <summary>Requests taking longer than this are cancelled.</summary>
    public int RequestTimeoutMinutes { get; set; } = 120;
    /// <summary>Also forward non-API paths (llama.cpp's built-in web chat). Off = only /v1, /health and admin endpoints.</summary>
    public bool ExposeWebUi { get; set; } = false;
    /// <summary>The firewall rule created from Settings admits only the local subnet (where the reverse proxy is).</summary>
    public bool LanOnlyFirewall { get; set; } = true;
    /// <summary>Rewrites of reasoning_effort values a model rejects (Qwen4 accepts off/low/high/xhigh, not medium/minimal/max).</summary>
    public Dictionary<string, string> ReasoningEffortAliases { get; set; } = new() { ["medium"] = "high", ["minimal"] = "low", ["max"] = "xhigh" };
}

/// <summary>Hardware alerts. GPU placement (devices, tensor split, threads) lives in models.ini's [*] section.</summary>
public sealed partial class HardwareConfig
{
    /// <summary>Automatically place models on suitable GPUs and select a free GPU when launching local ComfyUI Desktop.</summary>
    public bool AutoGpuPlacement { get; set; } = true;
    /// <summary>Default free VRAM per GPU in MiB for auto-fit (fit-target), one value per device.</summary>
    public string FitTargetMiB { get; set; } = "1024,768";
    /// <summary>Notify when a GPU reaches this temperature (°C).</summary>
    public int GpuTempWarnC { get; set; } = 84;
    /// <summary>Notify when a GPU's memory use reaches this percentage.</summary>
    public int VramWarnPercent { get; set; } = 98;
}

/// <summary>Values written into a new model's preset when it is added (Qwen's official thinking-mode sampling by default).</summary>
public sealed partial class ModelDefaultsConfig
{
    /// <summary>Context length in tokens, capped at the model's trained length.</summary>
    public int Context { get; set; } = 262144;
    /// <summary>Concurrent requests (slots) per model.</summary>
    public int Parallel { get; set; } = 1;
    /// <summary>KV cache type for K (f16, q8_0, q4_0, ...).</summary>
    public string CacheTypeK { get; set; } = "q8_0";
    /// <summary>KV cache type for V; quantized types need flash attention.</summary>
    public string CacheTypeV { get; set; } = "q8_0";
    /// <summary>Flash attention: on, off or auto.</summary>
    public string FlashAttention { get; set; } = "on";
    /// <summary>Sampling temperature.</summary>
    public double Temperature { get; set; } = 1.0;
    /// <summary>Nucleus sampling (top-p).</summary>
    public double TopP { get; set; } = 0.95;
    /// <summary>Top-k sampling.</summary>
    public int TopK { get; set; } = 20;
    /// <summary>Min-p sampling.</summary>
    public double MinP { get; set; } = 0;
    /// <summary>Presence penalty.</summary>
    public double PresencePenalty { get; set; } = 0;
    /// <summary>Repeat penalty (1 = off).</summary>
    public double RepeatPenalty { get; set; } = 1.0;
    /// <summary>Frames per second sampled from video input (models with a projector).</summary>
    public double VideoFps { get; set; } = 2;
    /// <summary>Folder with ffmpeg.exe, needed for video input.</summary>
    public string FfmpegDir { get; set; } = Path.Combine(Paths.DataDir, "tools", "ffmpeg");
}

/// <summary>Toasts and Windows notifications (Settings → Notifications).</summary>
public sealed partial class NotificationsConfig
{
    /// <summary>Show toasts in the corner of the window.</summary>
    public bool InApp { get; set; } = true;
    /// <summary>Show Windows notifications (also when the window is hidden).</summary>
    public bool Windows { get; set; } = true;
    /// <summary>Play the Windows notification sound.</summary>
    public bool Sounds { get; set; } = false;
    /// <summary>How long an in-app toast stays, in seconds.</summary>
    public int ToastSeconds { get; set; } = 6;
    /// <summary>Per event: "both", "app", "windows" or "off". Keys are listed in Notifier.EventKeys.</summary>
    public Dictionary<string, string> Events { get; set; } = new()
    {
        ["server.started"] = "app",
        ["server.stopped"] = "app",
        ["server.crashed"] = "both",
        ["model.loaded"] = "both",
        ["model.unloaded"] = "app",
        ["model.failed"] = "both",
        ["download.done"] = "both",
        ["download.failed"] = "both",
        ["gpu.hot"] = "both",
        ["vram.full"] = "app",
        ["auth.failed"] = "app",
        ["user.created"] = "app",
        ["quota.exceeded"] = "both",
        ["agent.configured"] = "app",
        ["comfy.started"] = "app",
        ["comfy.downloading"] = "both",
        ["model.evicted"] = "app",
        ["update.installed"] = "both",
        ["update.failed"] = "both",
    };
}

/// <summary>Live hardware and traffic sampling for the dashboard.</summary>
public sealed partial class MonitoringConfig
{
    /// <summary>Sampling interval in milliseconds (CPU, RAM, GPUs, network, traffic).</summary>
    public int SampleIntervalMs { get; set; } = 1000;
    /// <summary>Minutes of history kept for the live charts.</summary>
    public int HistoryMinutes { get; set; } = 15;
}

/// <summary>Hugging Face Hub search and downloads.</summary>
public sealed partial class HuggingFaceConfig
{
    /// <summary>Access token (DPAPI-encrypted), needed for gated models. Set it in Settings → Hugging Face.</summary>
    public Secret Token { get; set; } = new();
    /// <summary>Folder where downloaded GGUF files are saved (one subfolder per repo).</summary>
    public string DownloadDir { get; set; } = Path.Combine(Paths.DataDir, "models");
    /// <summary>Quantization highlighted and picked first in file lists.</summary>
    public string PreferredQuant { get; set; } = "Q4_K_M";
    /// <summary>Resume model downloads that were cut off (app closed, PC restarted, network lost) when the app starts.</summary>
    public bool ResumeDownloads { get; set; } = true;
}

/// <summary>Image, 3D and speech services exposed through the gateway (Integrations page).</summary>
public sealed partial class IntegrationsConfig
{
    /// <summary>ComfyUI (image, image-edit and 3D generation) or a custom OpenAI-compatible images endpoint.</summary>
    public ImageGenConfig ImageGen { get; set; } = new();
    /// <summary>/v1/audio/transcriptions and /v1/audio/translations backend.</summary>
    public SpeechConfig Stt { get; set; } = new() { Provider = "local", Url = "http://127.0.0.1:8080", Model = "" };
    /// <summary>/v1/audio/speech backend.</summary>
    public SpeechConfig Tts { get; set; } = new() { Provider = "local", Url = "", Model = "", Voice = "" };
    /// <summary>The built-in speech runtime (sherpa-onnx) that runs downloaded STT and TTS models inside the app.</summary>
    public SpeechRuntimeConfig Speech { get; set; } = new();
    /// <summary>Generated images, 3D models and audio served at /v1/generated/… links.</summary>
    public GeneratedFilesConfig Files { get; set; } = new();
}

/// <summary>Image and 3D generation backend.</summary>
public sealed partial class ImageGenConfig
{
    /// <summary>"comfyui" (ComfyUI Desktop or a ComfyUI server), "openai" (custom OpenAI-compatible endpoint) or "off".</summary>
    public string Provider { get; set; } = "comfyui";
    /// <summary>Find ComfyUI Desktop on this PC (its installation and the port it runs on) and connect to it automatically.</summary>
    public bool AutoDetect { get; set; } = true;
    /// <summary>Start ComfyUI Desktop when a request needs it and it is not running.</summary>
    public bool AutoLaunch { get; set; } = true;
    /// <summary>Path of "Comfy Desktop.exe"; empty = found automatically.</summary>
    public string DesktopExe { get; set; } = "";
    /// <summary>ComfyUI address used when auto-detection is off or finds nothing.</summary>
    public string ComfyUrl { get; set; } = "http://127.0.0.1:8188";
    /// <summary>Seconds to wait for ComfyUI Desktop to start.</summary>
    public int LaunchTimeoutSeconds { get; set; } = 180;
    /// <summary>Longest a single ComfyUI job may run, in minutes.</summary>
    public int JobTimeoutMinutes { get; set; } = 30;
    /// <summary>When a workflow needs model files ComfyUI does not have, download them into ComfyUI's model folders automatically.</summary>
    public bool AutoDownloadModels { get; set; } = true;
    /// <summary>Minutes a request waits for an automatic model download before answering 503 (the download continues).</summary>
    public int DownloadWaitMinutes { get; set; } = 20;
    /// <summary>Hide paid API templates (they need a Comfy account and credits) from the workflow browser.</summary>
    public bool HideApiTemplates { get; set; } = true;
    /// <summary>Workflows served as models (model id → ComfyUI workflow).</summary>
    public List<ComfyWorkflowConfig> Workflows { get; set; } = new()
    {
        new() { Id = "z-image-turbo", Title = "Z-Image Turbo", Template = "image_z_image_turbo", Task = "image" },
        new() { Id = "hunyuan3d-2.1", Title = "Hunyuan3D 2.1 (image to 3D)", Template = "3d_hunyuan3d-v2.1", Task = "3d" },
    };
    /// <summary>Model used by /v1/images/generations when the request names none; empty = the first image workflow.</summary>
    public string DefaultImageModel { get; set; } = "";
    /// <summary>Model used by /v1/images/edits when the request names none; empty = the first edit workflow.</summary>
    public string DefaultEditModel { get; set; } = "";
    /// <summary>Model used by /v1/3d/generations when the request names none; empty = the first 3D workflow.</summary>
    public string Default3dModel { get; set; } = "";
    /// <summary>Base URL of a custom OpenAI-compatible images API (provider "openai").</summary>
    public string CustomUrl { get; set; } = "";
    /// <summary>API key for the custom endpoint (DPAPI-encrypted).</summary>
    public Secret CustomKey { get; set; } = new();
}

/// <summary>A ComfyUI workflow served through the API under its own model id.</summary>
public sealed partial class ComfyWorkflowConfig
{
    /// <summary>Model id clients send (e.g. z-image-turbo).</summary>
    public string Id { get; set; } = "";
    /// <summary>Display name.</summary>
    public string Title { get; set; } = "";
    /// <summary>Name of a ComfyUI template (from the ComfyUI install); used when File is empty.</summary>
    public string Template { get; set; } = "";
    /// <summary>Path of a workflow file (UI or API format) instead of a template.</summary>
    public string File { get; set; } = "";
    /// <summary>What it does: image (text to image), edit (image + prompt to image), 3d (image or prompt to 3D model), video or audio.</summary>
    public string Task { get; set; } = "image";
    /// <summary>Serve it through the API.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Sampler steps; 0 = the workflow's own value.</summary>
    public int Steps { get; set; } = 0;
    /// <summary>For 3D from a text prompt: the image workflow that makes the picture first; empty = the default image model.</summary>
    public string ImageModel { get; set; } = "";
}

/// <summary>Speech-to-text or text-to-speech backend.</summary>
public sealed partial class SpeechConfig
{
    /// <summary>"local" (models downloaded into the built-in speech runtime), "whisper" (whisper.cpp server), "openai" (OpenAI-compatible server) or "off".</summary>
    public string Provider { get; set; } = "local";
    /// <summary>Base URL of the external service (whisper and openai providers).</summary>
    public string Url { get; set; } = "";
    /// <summary>Optional API key for the external service (DPAPI-encrypted).</summary>
    public Secret Key { get; set; } = new();
    /// <summary>Default model: a local speech model id, or the model name sent to the external service. Empty = the first installed one.</summary>
    public string Model { get; set; } = "";
    /// <summary>Default TTS voice (a voice name or speaker number); empty = the model's first voice.</summary>
    public string Voice { get; set; } = "";
    /// <summary>Default STT language code, or auto.</summary>
    public string Language { get; set; } = "auto";
}

/// <summary>The built-in speech runtime (sherpa-onnx, runs on the CPU).</summary>
public sealed partial class SpeechRuntimeConfig
{
    /// <summary>Folder where speech models are downloaded (one subfolder per model); empty = "speech" inside the Hugging Face download folder.</summary>
    public string ModelsDir { get; set; } = "";
    /// <summary>CPU threads per loaded speech model.</summary>
    public int Threads { get; set; } = 4;
    /// <summary>Requests run at the same time per speech model; more wait in a queue.</summary>
    public int MaxConcurrent { get; set; } = 2;
    /// <summary>Unload a speech model from memory after this many idle seconds; 0 = keep loaded.</summary>
    public int IdleUnloadSeconds { get; set; } = 900;
    /// <summary>Longest audio accepted for transcription, in minutes.</summary>
    public int MaxAudioMinutes { get; set; } = 30;
}

/// <summary>Files produced by generation endpoints (response_format "url").</summary>
public sealed partial class GeneratedFilesConfig
{
    /// <summary>Minutes a generated file stays downloadable at its link.</summary>
    public int TtlMinutes { get; set; } = 60;
    /// <summary>Base address used in returned links; empty = the address the client called.</summary>
    public string BaseUrl { get; set; } = "";
}

/// <summary>Smart VRAM and model management across llama.cpp models, ComfyUI jobs and speech models (Resources page).</summary>
public sealed partial class ResourcesConfig
{
    /// <summary>"auto" (fit models into free VRAM and unload idle ones when something needs room), "exclusive" (one GPU workload at a time) or "manual" (no automatic unloading).</summary>
    public string Policy { get; set; } = "auto";
    /// <summary>Models that are never unloaded automatically.</summary>
    public List<string> Pinned { get; set; } = new();
    /// <summary>VRAM in MiB always left free on each GPU.</summary>
    public int ReserveMiB { get; set; } = 512;
    /// <summary>A model counts as idle after this many seconds without requests; only idle models are unloaded for others.</summary>
    public int IdleSeconds { get; set; } = 15;
    /// <summary>VRAM in MiB assumed for a ComfyUI job until its real peak has been measured.</summary>
    public int ComfyJobMiB { get; set; } = 12288;
    /// <summary>After a ComfyUI job, free ComfyUI's VRAM and load again the models unloaded for it.</summary>
    public bool RestoreAfterJob { get; set; } = true;
    /// <summary>Ask ComfyUI to free its VRAM before a llama.cpp model loads.</summary>
    public bool FreeComfyForModels { get; set; } = true;
    /// <summary>Longest a request waits for memory or its turn before failing with 503, in seconds.</summary>
    public int QueueTimeoutSeconds { get; set; } = 900;
    /// <summary>ComfyUI jobs run at the same time (ComfyUI runs one at a time anyway; more wait here).</summary>
    public int ComfyConcurrent { get; set; } = 1;
}

/// <summary>Coding-agent setup (Agents page).</summary>
public sealed partial class AgentsConfig
{
    /// <summary>Provider id written into agent configs.</summary>
    public string ProviderId { get; set; } = "monah-server";
    /// <summary>Provider display name written into agent configs.</summary>
    public string ProviderName { get; set; } = "Monah Server";
    /// <summary>Give agents the public URL instead of http://127.0.0.1.</summary>
    public bool UsePublicUrl { get; set; } = false;
    /// <summary>When each agent was last configured (agent id → time).</summary>
    public Dictionary<string, DateTime> LastConfigured { get; set; } = new();
}

/// <summary>Updates of the app and of its components (Settings → Updates, Help page).</summary>
public sealed partial class UpdatesConfig
{
    /// <summary>Look for updates at startup and then every CheckIntervalHours.</summary>
    public bool AutoCheck { get; set; } = true;
    /// <summary>Hours between update checks.</summary>
    public int CheckIntervalHours { get; set; } = 12;
    /// <summary>Minutes between quick checks for a new Monah Server release (0 = off). A new release then installs
    /// within minutes of being published (with AutoInstallApp), instead of at the next full check.</summary>
    public int WatchMinutes { get; set; } = 5;
    /// <summary>"stable" (releases) or "beta" (pre-releases too) for app updates.</summary>
    public string Channel { get; set; } = "stable";
    /// <summary>Install app updates automatically when no request is running (the app restarts by itself).</summary>
    public bool AutoInstallApp { get; set; } = true;
    /// <summary>GitHub repository (owner/name) that publishes Monah Server releases.</summary>
    public string AppRepo { get; set; } = "72nation/monah-server";
    /// <summary>Update llama.cpp automatically to the newest build (backup kept; rolled back if the new build does not start).</summary>
    public bool AutoUpdateLlama { get; set; } = true;
    /// <summary>llama.cpp build to download: auto (by GPU and driver), cuda-13.5, cuda-12.4, vulkan or cpu.</summary>
    public string LlamaVariant { get; set; } = "auto";
    /// <summary>Update the ffmpeg copy that Monah Server installed (ffmpeg elsewhere is never changed).</summary>
    public bool AutoUpdateFfmpeg { get; set; } = true;
    /// <summary>Install updates only while no API request or generation job is running.</summary>
    public bool OnlyWhenIdle { get; set; } = true;
    /// <summary>When updates were last checked.</summary>
    public DateTime? LastCheck { get; set; }
    /// <summary>Versions the user chose to skip (component:version).</summary>
    public List<string> Skipped { get; set; } = new();

    /// <summary>Newest version of each component found by the last online check (shown at startup before the next check).</summary>
    public Dictionary<string, string> KnownLatest { get; set; } = new();
    /// <summary>App version whose update was started but not finished; the app resumes it on the next start.</summary>
    public string PendingApp { get; set; } = "";
}

/// <summary>Retention of logs and usage (Settings → Data and backup).</summary>
public sealed partial class DataConfig
{
    /// <summary>Daily log files older than this are deleted at startup.</summary>
    public int LogRetentionDays { get; set; } = 30;
    /// <summary>Usage rows older than this are deleted at startup.</summary>
    public int UsageRetentionDays { get; set; } = 365;
}

/// <summary>A secret value kept DPAPI-encrypted (current Windows user) inside the config file.</summary>
[JsonConverter(typeof(SecretConverter))]
public sealed class Secret
{
    public string Protected { get; set; } = "";

    [JsonIgnore]
    public string Value
    {
        get => Secrets.Unprotect(Protected);
        set => Protected = string.IsNullOrEmpty(value) ? "" : Secrets.Protect(value);
    }

    [JsonIgnore] public bool HasValue => !string.IsNullOrEmpty(Protected);
}

public sealed class SecretConverter : JsonConverter<Secret>
{
    public override Secret Read(ref Utf8JsonReader reader, Type t, JsonSerializerOptions o) =>
        new() { Protected = reader.TokenType == JsonTokenType.String ? reader.GetString() ?? "" : "" };

    public override void Write(Utf8JsonWriter writer, Secret value, JsonSerializerOptions o) =>
        writer.WriteStringValue(value.Protected);
}

/// <summary>Loads and saves <see cref="AppConfig"/>; raises <see cref="Changed"/> on save.</summary>
public static class ConfigStore
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = null,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static AppConfig Current { get; private set; } = new();
    public static event Action? Changed;

    public static AppConfig Load()
    {
        Paths.Ensure();
        try
        {
            if (File.Exists(Paths.ConfigFile))
            {
                Current = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(Paths.ConfigFile), Json) ?? new AppConfig();
                if (Migrate(Current)) Save();
            }
            else
            {
                Current = new AppConfig();
                Save();
            }
        }
        catch (Exception ex)
        {
            var bad = Paths.ConfigFile + $".broken-{DateTime.Now:yyyyMMdd-HHmmss}";
            try { File.Copy(Paths.ConfigFile, bad, true); } catch { }
            AppLog.Error("app", $"Config could not be read ({ex.Message}); defaults loaded, the old file was kept as {Path.GetFileName(bad)}");
            Current = new AppConfig();
        }
        ApplySeed();
        return Current;
    }

    /// <summary>Applies config\setup-seed.json written by the installer (paths of the llama.cpp and ffmpeg it installed), once.</summary>
    static void ApplySeed()
    {
        var seed = Path.Combine(Paths.ConfigDir, "setup-seed.json");
        if (!File.Exists(seed)) return;
        try
        {
            var cur = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(Current, Json))!.AsObject();
            var add = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(seed).TrimStart((char)0xFEFF))!.AsObject();
            foreach (var (section, values) in add)
            {
                if (values is not System.Text.Json.Nodes.JsonObject vo) continue;
                var target = cur.FirstOrDefault(kv => kv.Key.Equals(section, StringComparison.OrdinalIgnoreCase)).Value as System.Text.Json.Nodes.JsonObject;
                if (target == null) continue;
                foreach (var (k, v) in vo)
                {
                    var name = target.FirstOrDefault(kv => kv.Key.Equals(k, StringComparison.OrdinalIgnoreCase)).Key ?? k;
                    target[name] = v?.DeepClone();
                }
            }
            Current = cur.Deserialize<AppConfig>(Json) ?? Current;
            Save();
            File.Delete(seed);
            AppLog.Info("app", "Applied the installer's settings");
        }
        catch (Exception ex) { AppLog.Warn("app", "Installer settings not applied: " + ex.Message); }
    }

    /// <summary>Upgrades a config written by an older version. Returns true when something changed.</summary>
    static bool Migrate(AppConfig c)
    {
        bool changed = false;
        // the repository moved to the 72nation organization (GitHub redirects the old path, but follow it properly)
        if (string.Equals(c.Updates.AppRepo, "ross-sec/monah-server", StringComparison.OrdinalIgnoreCase))
        {
            c.Updates.AppRepo = "72nation/monah-server";
            changed = true;
        }
        if (c.Version >= 3) return changed;
        // 1.0.0: speech runs locally by default, and the resource manager (not the router's LRU) decides what stays loaded
        if (c.Integrations.Stt.Provider == "off") c.Integrations.Stt.Provider = "local";
        if (c.Integrations.Tts.Provider == "off") c.Integrations.Tts.Provider = "local";
        if (c.Server.ModelsMax <= 1) c.Server.ModelsMax = 4;
        foreach (var (k, v) in new NotificationsConfig().Events) c.Notifications.Events.TryAdd(k, v);
        AppLog.Info("app", $"Config upgraded from version {c.Version} to 3");
        c.Version = 3;
        return true;
    }

    public static void Save()
    {
        Paths.Ensure();
        var tmp = Paths.ConfigFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Json));
        File.Move(tmp, Paths.ConfigFile, true);
        Changed?.Invoke();
    }

    public static string Export() => JsonSerializer.Serialize(Current, Json);

    public static void Import(string json)
    {
        var cfg = JsonSerializer.Deserialize<AppConfig>(json, Json) ?? throw new InvalidDataException("Empty config");
        Current = cfg;
        Save();
    }
}
