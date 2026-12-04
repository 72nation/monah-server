using System.Text.Json;
using System.Text.RegularExpressions;

namespace MonahServer.Services.Speech;

/// <summary>A downloadable speech model (sherpa-onnx format on Hugging Face).</summary>
/// <param name="Id">Model id clients send, and the folder name.</param>
/// <param name="Kind">stt or tts.</param>
/// <param name="Repo">Hugging Face repo.</param>
/// <param name="Title">Display name.</param>
/// <param name="Languages">Languages, short text.</param>
/// <param name="Size">Approximate download size in bytes.</param>
/// <param name="Include">Regexes of repo paths to download; empty = everything useful (see <see cref="SpeechCatalog.DefaultSkip"/>).</param>
/// <param name="Notes">One line about quality and speed.</param>
public sealed record SpeechCatalogEntry(string Id, string Kind, string Repo, string Title, string Languages, long Size, string[] Include, string Notes)
{
    /// <summary>True when the path should be downloaded.</summary>
    public bool Wants(string path) =>
        !SpeechCatalog.DefaultSkip.IsMatch(path) && (Include.Length == 0 || Include.Any(p => Regex.IsMatch(path, p, RegexOptions.IgnoreCase)));
}

/// <summary>
/// Curated free, open speech models that run in the built-in sherpa-onnx runtime, plus a Hugging Face search for more.
/// Every repo and file name here was checked on the Hub. Any other sherpa-onnx repo can be added by name: its type is
/// detected from the files (see <see cref="SpeechModelInfo.Detect"/>).
/// </summary>
public static class SpeechCatalog
{
    /// <summary>Files never downloaded: samples, scripts, git metadata and espeak-ng data (sherpa-onnx 2.x has no espeak
    /// front end: English voices use the shared lexicon-en-us.txt instead, see SpeechService.EnsureLexiconAsync).</summary>
    public static readonly Regex DefaultSkip = new(@"(^|/)(test_wavs|\.git|__pycache__|espeak-ng-data)(/|$)|\.(py|sh|md|ipynb|wav|mp3|png|jpg)$|(^|/)\.gitattributes$|(^|/)export[^/]*$", RegexOptions.IgnoreCase);

    const long MB = 1024 * 1024;

    /// <summary>The curated list, best first within each kind.</summary>
    public static readonly SpeechCatalogEntry[] Entries =
    {
        // ---- speech to text
        new("whisper-turbo", "stt", "csukuangfj/sherpa-onnx-whisper-turbo", "Whisper large-v3 turbo (int8)", "99 languages incl. Hebrew · translate to English", 1036 * MB,
            new[] { @"^turbo-(encoder|decoder)\.int8\.onnx$", @"^turbo-tokens\.txt$" }, "Best multilingual accuracy; slower on CPU."),
        new("whisper-small", "stt", "csukuangfj/sherpa-onnx-whisper-small", "Whisper small (int8)", "99 languages incl. Hebrew · translate to English", 375 * MB,
            new[] { @"^small-(encoder|decoder)\.int8\.onnx$", @"^small-tokens\.txt$" }, "Good balance of speed and accuracy."),
        new("whisper-base", "stt", "csukuangfj/sherpa-onnx-whisper-base", "Whisper base (int8)", "99 languages · translate to English", 160 * MB,
            new[] { @"^base-(encoder|decoder)\.int8\.onnx$", @"^base-tokens\.txt$" }, "Fast, lower accuracy."),
        new("whisper-tiny", "stt", "csukuangfj/sherpa-onnx-whisper-tiny", "Whisper tiny (int8)", "99 languages · translate to English", 104 * MB,
            new[] { @"^tiny-(encoder|decoder)\.int8\.onnx$", @"^tiny-tokens\.txt$" }, "Fastest; for tests and short commands."),
        new("whisper-large-v3", "stt", "csukuangfj/sherpa-onnx-whisper-large-v3", "Whisper large-v3 (int8)", "99 languages incl. Hebrew · translate to English", 1775 * MB,
            new[] { @"^large-v3-(encoder|decoder)\.int8\.onnx$", @"^large-v3-tokens\.txt$" }, "Highest accuracy; slowest."),
        new("parakeet-tdt-0.6b-v3", "stt", "csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8", "NVIDIA Parakeet TDT 0.6B v3 (int8)", "25 European languages", 671 * MB,
            Array.Empty<string>(), "Very accurate and fast, with punctuation."),
        new("parakeet-tdt-0.6b-v2", "stt", "csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8", "NVIDIA Parakeet TDT 0.6B v2 (int8)", "English", 661 * MB,
            Array.Empty<string>(), "Top English accuracy, fast."),
        new("sense-voice", "stt", "csukuangfj/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17", "SenseVoice small (int8)", "Chinese, English, Japanese, Korean, Cantonese", 240 * MB,
            new[] { @"^model\.int8\.onnx$", @"^tokens\.txt$" }, "Very fast, with punctuation."),
        new("moonshine-base", "stt", "csukuangfj/sherpa-onnx-moonshine-base-en-int8", "Moonshine base (int8)", "English", 287 * MB,
            Array.Empty<string>(), "Small and fast for English."),

        // ---- text to speech
        new("kokoro-v1.0", "tts", "csukuangfj/kokoro-multi-lang-v1_0", "Kokoro 82M v1.0", "English (US, UK), Chinese · 53 voices", 375 * MB,
            Array.Empty<string>(), "Natural voices; OpenAI voice names map to similar voices."),
        new("kokoro-v1.1-int8", "tts", "csukuangfj/kokoro-int8-multi-lang-v1_1", "Kokoro 82M v1.1 (int8)", "English, Chinese · 103 voices", 180 * MB,
            Array.Empty<string>(), "Smaller and faster Kokoro."),
        new("kitten-nano", "tts", "csukuangfj/kitten-nano-en-v0_2-fp16", "Kitten TTS nano v0.2", "English · 8 voices", 35 * MB,
            Array.Empty<string>(), "Tiny and very fast."),
        new("piper-en-lessac", "tts", "csukuangfj/vits-piper-en_US-lessac-medium", "Piper en_US lessac (medium)", "English (US) · 1 voice", 80 * MB,
            Array.Empty<string>(), "Clear, fast single voice."),
        new("mms-deu", "tts", "csukuangfj/vits-mms-deu", "Meta MMS German", "German · 1 voice", 110 * MB, Array.Empty<string>(), "MMS VITS voice."),
        new("mms-fra", "tts", "csukuangfj/vits-mms-fra", "Meta MMS French", "French · 1 voice", 110 * MB, Array.Empty<string>(), "MMS VITS voice."),
        new("mms-spa", "tts", "csukuangfj/vits-mms-spa", "Meta MMS Spanish", "Spanish · 1 voice", 110 * MB, Array.Empty<string>(), "MMS VITS voice."),
        new("mms-ukr", "tts", "csukuangfj/vits-mms-ukr", "Meta MMS Ukrainian", "Ukrainian · 1 voice", 110 * MB, Array.Empty<string>(), "MMS VITS voice."),
        new("mms-rus", "tts", "csukuangfj/vits-mms-rus", "Meta MMS Russian", "Russian · 1 voice", 110 * MB, Array.Empty<string>(), "MMS VITS voice."),
    };

    /// <summary>Searches the Hub for more sherpa-onnx speech models (repos by the k2-fsa maintainers).</summary>
    public static async Task<List<HfModel>> SearchAsync(string query, string kind, CancellationToken ct = default)
    {
        var q = query.Trim();
        var terms = kind == "tts" ? new[] { "vits-piper", "kokoro", "kitten", "vits-mms", "matcha" } : new[] { "sherpa-onnx-whisper", "sherpa-onnx-nemo", "sherpa-onnx-sense-voice", "sherpa-onnx-moonshine", "sherpa-onnx-zipformer" };
        var results = new List<HfModel>();
        using var http = Core.Net.Client(TimeSpan.FromSeconds(20));
        foreach (var t in q.Length > 0 ? new[] { q } : terms)
        {
            var url = $"https://huggingface.co/api/models?author=csukuangfj&search={Uri.EscapeDataString(t)}&limit=60&sort=downloads&direction=-1";
            try
            {
                using var doc = JsonDocument.Parse(await http.GetStringAsync(url, ct));
                foreach (var m in doc.RootElement.EnumerateArray())
                {
                    var id = m.GetProperty("id").GetString() ?? "";
                    if (results.Any(r => r.Id == id)) continue;
                    var guess = SpeechModelInfo.GuessKind(id);
                    if (guess != null && guess != kind) continue;
                    results.Add(new HfModel(id, m.TryGetProperty("downloads", out var d) && d.TryGetInt64(out var dl) ? dl : 0,
                        m.TryGetProperty("likes", out var l) && l.TryGetInt64(out var lk) ? lk : 0, null, Array.Empty<string>(), false, null));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { Core.AppLog.Debug("speech", "search: " + ex.Message); }
        }
        return results;
    }
}
