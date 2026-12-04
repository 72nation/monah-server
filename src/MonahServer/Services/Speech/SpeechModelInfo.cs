using System.Text.Json;
using System.Text.Json.Serialization;

namespace MonahServer.Services.Speech;

/// <summary>
/// An installed speech model: what it is and where its files are. Saved as monah-speech.json in the model folder,
/// and re-detected from the file names when that file is missing.
/// </summary>
public sealed class SpeechModelInfo
{
    /// <summary>Model id (the folder name).</summary>
    public string Id { get; set; } = "";
    /// <summary>stt or tts.</summary>
    public string Kind { get; set; } = "stt";
    /// <summary>whisper, transducer, nemo-transducer, nemo-ctc, sense-voice, moonshine, kokoro, kitten, vits.</summary>
    public string Family { get; set; } = "";
    /// <summary>Hugging Face repo it came from.</summary>
    public string Repo { get; set; } = "";
    /// <summary>Display name.</summary>
    public string Title { get; set; } = "";
    /// <summary>Languages, short text.</summary>
    public string Languages { get; set; } = "";
    /// <summary>Folder with the files.</summary>
    [JsonIgnore] public string Dir { get; set; } = "";
    /// <summary>Total size on disk.</summary>
    [JsonIgnore] public long Bytes { get; set; }

    const string ManifestName = "monah-speech.json";

    /// <summary>Saves the manifest into the model folder.</summary>
    public void Save() => File.WriteAllText(Path.Combine(Dir, ManifestName), JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));

    /// <summary>Reads a model folder: the manifest if present, else detection from the files. Null when it is not a speech model.</summary>
    public static SpeechModelInfo? Read(string dir)
    {
        try
        {
            SpeechModelInfo? m = null;
            var manifest = Path.Combine(dir, ManifestName);
            if (File.Exists(manifest)) m = JsonSerializer.Deserialize<SpeechModelInfo>(File.ReadAllText(manifest));
            m ??= Detect(dir, Path.GetFileName(dir), "");
            if (m == null) return null;
            m.Dir = dir;
            if (m.Id.Length == 0) m.Id = Path.GetFileName(dir);
            m.Bytes = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
            return m.Validate() == null ? m : null;
        }
        catch { return null; }
    }

    /// <summary>A guess of stt/tts from a repo name, or null.</summary>
    public static string? GuessKind(string repo)
    {
        var r = repo.ToLowerInvariant();
        if (r.Contains("whisper") || r.Contains("parakeet") || r.Contains("sense-voice") || r.Contains("moonshine") || r.Contains("zipformer") || r.Contains("paraformer") || r.Contains("nemo")) return "stt";
        if (r.Contains("vits") || r.Contains("piper") || r.Contains("kokoro") || r.Contains("kitten") || r.Contains("matcha") || r.Contains("mms")) return "tts";
        return null;
    }

    /// <summary>Detects the model family from the files in a folder.</summary>
    public static SpeechModelInfo? Detect(string dir, string id, string repo)
    {
        var files = Directory.EnumerateFiles(dir, "*.onnx", SearchOption.TopDirectoryOnly).Select(Path.GetFileName).Select(f => f!.ToLowerInvariant()).ToList();
        bool has(string s) => files.Any(f => f.Contains(s));
        var name = (repo + " " + id).ToLowerInvariant();
        string? kind = null, family = null;
        if (has("-encoder") && has("-decoder") && !has("joiner")) { kind = "stt"; family = "whisper"; }
        else if (has("encoder") && has("decoder") && has("joiner")) { kind = "stt"; family = name.Contains("nemo") || name.Contains("parakeet") ? "nemo-transducer" : "transducer"; }
        else if (has("preprocess") && has("encode") && has("uncached_decode")) { kind = "stt"; family = "moonshine"; }
        else if (File.Exists(Path.Combine(dir, "voices.bin")) && files.Count > 0) { kind = "tts"; family = name.Contains("kitten") ? "kitten" : "kokoro"; }
        else if (name.Contains("sense-voice") || name.Contains("sense_voice")) { kind = "stt"; family = "sense-voice"; }
        else if (name.Contains("nemo") && name.Contains("ctc")) { kind = "stt"; family = "nemo-ctc"; }
        else if (files.Count > 0 && File.Exists(Path.Combine(dir, "tokens.txt")) && (name.Contains("vits") || name.Contains("piper") || name.Contains("mms"))) { kind = "tts"; family = "vits"; }
        if (kind == null) return null;
        return new SpeechModelInfo { Id = id, Kind = kind, Family = family!, Repo = repo, Title = id, Dir = dir };
    }

    // ------------------------------------------------------------------ files

    /// <summary>The file in the folder whose name contains all parts, preferring int8 then the smallest name.</summary>
    public string? Find(params string[] parts)
    {
        if (!Directory.Exists(Dir)) return null;
        return Directory.EnumerateFiles(Dir, "*.onnx").Select(f => (f, n: Path.GetFileName(f).ToLowerInvariant()))
            .Where(x => parts.All(p => x.n.Contains(p)))
            .OrderBy(x => x.n.Contains("int8") ? 0 : x.n.Contains("fp16") ? 1 : 2).ThenBy(x => x.n.Length)
            .Select(x => x.f).FirstOrDefault();
    }

    /// <summary>tokens.txt (or "*-tokens.txt" for whisper).</summary>
    public string? Tokens => new[] { Path.Combine(Dir, "tokens.txt") }.Concat(Directory.Exists(Dir) ? Directory.GetFiles(Dir, "*tokens.txt") : Array.Empty<string>()).FirstOrDefault(File.Exists);

    /// <summary>An ONNX file that is not one of the named parts (single-file models).</summary>
    public string? MainOnnx => Find("model") ?? (Directory.Exists(Dir) ? Directory.GetFiles(Dir, "*.onnx").OrderBy(f => f.Contains("int8") ? 0 : 1).FirstOrDefault() : null);

    /// <summary>Optional folder or file inside the model folder.</summary>
    public string? Opt(string name) { var p = Path.Combine(Dir, name); return Directory.Exists(p) || File.Exists(p) ? p : null; }

    /// <summary>Null when every file the family needs is present, else what is missing.</summary>
    public string? Validate()
    {
        if (Tokens == null) return "tokens.txt";
        return Family switch
        {
            "whisper" => Find("encoder") == null || Find("decoder") == null ? "encoder/decoder" : null,
            "transducer" or "nemo-transducer" => Find("encoder") == null || Find("decoder") == null || Find("joiner") == null ? "encoder/decoder/joiner" : null,
            "moonshine" => Find("preprocess") == null || Find("encode") == null || Find("uncached") == null || Find("cached_decode") == null ? "moonshine parts" : null,
            "kokoro" or "kitten" => MainOnnx == null || Opt("voices.bin") == null ? "model.onnx/voices.bin" : null,
            _ => MainOnnx == null ? "model.onnx" : null,
        };
    }

    /// <summary>Voice names of a TTS model, in speaker-id order (empty = numbered voices only).</summary>
    public string[] VoiceNames => Family switch
    {
        "kokoro" when Repo.Contains("v1_0", StringComparison.OrdinalIgnoreCase) || Id.Contains("v1.0") => Kokoro10,
        "kokoro" when Repo.Contains("en-v0_19", StringComparison.OrdinalIgnoreCase) || Id.Contains("v0.19") => Kokoro019,
        "kitten" => Kitten,
        _ => Array.Empty<string>(),
    };

    static readonly string[] Kokoro10 =
    {
        "af_alloy", "af_aoede", "af_bella", "af_heart", "af_jessica", "af_kore", "af_nicole", "af_nova", "af_river", "af_sarah", "af_sky",
        "am_adam", "am_echo", "am_eric", "am_fenrir", "am_liam", "am_michael", "am_onyx", "am_puck", "am_santa",
        "bf_alice", "bf_emma", "bf_isabella", "bf_lily", "bm_daniel", "bm_fable", "bm_george", "bm_lewis",
        "ef_dora", "em_alex", "ff_siwis", "hf_alpha", "hf_beta", "hm_omega", "hm_psi", "if_sara", "im_nicola",
        "jf_alpha", "jf_gongitsune", "jf_nezumi", "jf_tebukuro", "jm_kumo", "pf_dora", "pm_alex", "pm_santa",
        "zf_xiaobei", "zf_xiaoni", "zf_xiaoxiao", "zf_xiaoyi", "zm_yunjian", "zm_yunxi", "zm_yunxia", "zm_yunyang",
    };

    static readonly string[] Kokoro019 = { "af", "af_bella", "af_nicole", "af_sarah", "af_sky", "am_adam", "am_michael", "bf_emma", "bf_isabella", "bm_george", "bm_lewis" };

    static readonly string[] Kitten = { "expr-voice-2-m", "expr-voice-2-f", "expr-voice-3-m", "expr-voice-3-f", "expr-voice-4-m", "expr-voice-4-f", "expr-voice-5-m", "expr-voice-5-f" };

    /// <summary>OpenAI voice names mapped to similar Kokoro voices.</summary>
    static readonly Dictionary<string, string> OpenAiVoices = new(StringComparer.OrdinalIgnoreCase)
    {
        ["alloy"] = "af_alloy", ["echo"] = "am_echo", ["fable"] = "bm_fable", ["onyx"] = "am_onyx", ["nova"] = "af_nova", ["shimmer"] = "af_bella",
        ["ash"] = "am_michael", ["ballad"] = "bm_george", ["coral"] = "af_heart", ["sage"] = "af_sarah", ["verse"] = "am_adam", ["marin"] = "af_kore", ["cedar"] = "am_liam",
    };

    /// <summary>Speaker id for a voice: a number, a voice name, an OpenAI voice name, else 0.</summary>
    public int SpeakerId(string? voice, int numSpeakers)
    {
        if (string.IsNullOrWhiteSpace(voice)) return 0;
        if (int.TryParse(voice, out var n)) return Math.Clamp(n, 0, Math.Max(0, numSpeakers - 1));
        var names = VoiceNames;
        int i = Array.FindIndex(names, x => x.Equals(voice, StringComparison.OrdinalIgnoreCase));
        if (i < 0 && OpenAiVoices.TryGetValue(voice, out var mapped)) i = Array.FindIndex(names, x => x.Equals(mapped, StringComparison.OrdinalIgnoreCase));
        if (i < 0 && Family == "kitten") i = voice.ToLowerInvariant() switch { "echo" or "onyx" or "ash" or "verse" or "fable" or "ballad" or "cedar" => 0, _ => 1 };
        return i >= 0 && (numSpeakers <= 0 || i < numSpeakers) ? i : 0;
    }
}
