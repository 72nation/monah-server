using System.Diagnostics;
using System.Text;
using MonahServer.Core;
using SherpaOnnx;

namespace MonahServer.Services.Speech;

/// <summary>A piece of a transcript with its time span in seconds.</summary>
public sealed record SpeechSegment(int Id, double Start, double End, string Text);

/// <summary>A finished transcription.</summary>
public sealed record Transcript(string Text, string Language, double Duration, List<SpeechSegment> Segments);

/// <summary>
/// The built-in speech runtime (sherpa-onnx, in-process, CPU). Finds installed models, downloads new ones from Hugging Face,
/// loads them on first use and unloads them when idle, and runs speech-to-text and text-to-speech. Audio formats are
/// converted with ffmpeg (Model defaults → ffmpeg folder); plain WAV works without it.
/// </summary>
public static class SpeechService
{
    sealed class Loaded : IDisposable
    {
        public required SpeechModelInfo Info;
        public OfflineRecognizer? Recognizer;
        public OfflineTts? Tts;
        public string Variant = "";
        public DateTime LastUsed = DateTime.Now;
        public int Busy;
        public void Dispose() { Recognizer?.Dispose(); Tts?.Dispose(); }
    }

    static readonly Dictionary<string, Loaded> Cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly SemaphoreSlim LoadLock = new(1, 1);
    static readonly Timer IdleTimer = new(_ => UnloadIdle(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    static List<SpeechModelInfo>? _installed;

    static SpeechRuntimeConfig Cfg => ConfigStore.Current.Integrations.Speech;

    /// <summary>Raised when models are installed, removed, loaded or unloaded.</summary>
    public static event Action? Changed;

    /// <summary>Folder that holds the speech models.</summary>
    public static string ModelsDir => string.IsNullOrWhiteSpace(Cfg.ModelsDir) ? Path.Combine(ConfigStore.Current.HuggingFace.DownloadDir, "speech") : Cfg.ModelsDir;

    /// <summary>Installed models (cached; call <see cref="Rescan"/> after changes).</summary>
    public static List<SpeechModelInfo> Installed
    {
        get
        {
            if (_installed != null) return _installed;
            var list = new List<SpeechModelInfo>();
            try
            {
                if (Directory.Exists(ModelsDir))
                    foreach (var d in Directory.GetDirectories(ModelsDir))
                        if (SpeechModelInfo.Read(d) is { } m) list.Add(m);
            }
            catch (Exception ex) { AppLog.Warn("speech", ex.Message); }
            return _installed = list.OrderBy(m => m.Kind).ThenBy(m => m.Id).ToList();
        }
    }

    /// <summary>Forgets the cached model list.</summary>
    public static void Rescan() { _installed = null; Changed?.Invoke(); }

    /// <summary>Ids of models loaded in memory now.</summary>
    public static List<string> LoadedIds { get { lock (Cache) return Cache.Values.Select(l => l.Info.Id).Distinct().ToList(); } }

    /// <summary>The installed model for an id, or the default for the kind when the id is empty or an OpenAI name (whisper-1, tts-1, gpt-4o-…).</summary>
    public static SpeechModelInfo? Resolve(string? model, string kind)
    {
        var all = Installed.Where(m => m.Kind == kind).ToList();
        if (!string.IsNullOrWhiteSpace(model))
        {
            var m = all.FirstOrDefault(x => x.Id.Equals(model, StringComparison.OrdinalIgnoreCase));
            if (m != null) return m;
            if (!IsGenericName(model)) return null;
        }
        var def = kind == "stt" ? ConfigStore.Current.Integrations.Stt.Model : ConfigStore.Current.Integrations.Tts.Model;
        return all.FirstOrDefault(x => x.Id.Equals(def, StringComparison.OrdinalIgnoreCase)) ?? all.FirstOrDefault();
    }

    /// <summary>OpenAI model names that map to the default local model.</summary>
    public static bool IsGenericName(string? m) => m is null or "" || m.StartsWith("whisper", StringComparison.OrdinalIgnoreCase) && !Installed.Any(x => x.Id.Equals(m, StringComparison.OrdinalIgnoreCase))
        || m.StartsWith("tts-", StringComparison.OrdinalIgnoreCase) || m.StartsWith("gpt-4o", StringComparison.OrdinalIgnoreCase) || m.StartsWith("gpt-realtime", StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ install

    /// <summary>Downloads a catalog model (or any sherpa-onnx repo when entry has only a repo) and registers it when done.</summary>
    public static async Task<HfDownload> InstallAsync(SpeechCatalogEntry e, CancellationToken ct = default)
    {
        var files = (await HuggingFace.FilesRecursiveAsync(e.Repo, ct)).Where(f => e.Wants(f.Path)).ToList();
        // with full-precision and int8 copies of one model, keep int8 only
        files = files.Where(f => !(f.Path.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase) && !f.Path.Contains(".int8.") &&
                                   files.Any(o => o.Path.Equals(f.Path[..^5] + ".int8.onnx", StringComparison.OrdinalIgnoreCase)))).ToList();
        files = files.Where(f => !(f.Path.EndsWith(".weights", StringComparison.OrdinalIgnoreCase))).ToList();
        if (files.Count == 0) throw new InvalidOperationException($"{e.Repo} has no files to download.");
        var dir = Path.Combine(ModelsDir, e.Id);
        return HuggingFace.EnqueueFiles("speech", $"{e.Title}", e.Repo, files, dir, null,
            f => Path.Combine(dir, f.Path.Replace('/', Path.DirectorySeparatorChar)),
            d =>
            {
                var info = SpeechModelInfo.Detect(dir, e.Id, e.Repo) ?? throw new InvalidOperationException(Loc.T("speech.unknownType"));
                info.Title = e.Title;
                info.Languages = e.Languages;
                if (e.Kind is "stt" or "tts" && info.Kind != e.Kind) AppLog.Warn("speech", $"{e.Id}: expected {e.Kind}, found {info.Kind}");
                var missing = info.Validate();
                if (missing != null) throw new InvalidOperationException(Loc.F("speech.incomplete", missing));
                info.Save();
                Rescan();
                AppLog.Info("speech", $"Installed {info.Kind} model '{info.Id}' ({info.Family}) from {e.Repo}");
                return Task.CompletedTask;
            });
    }

    /// <summary>A catalog entry for any repo typed by the user (kind detected after download).</summary>
    public static SpeechCatalogEntry CustomEntry(string repo)
    {
        repo = repo.Trim().Replace("https://huggingface.co/", "").Trim('/');
        var id = ModelFactory.SafeName(repo.Split('/').Last().Replace("sherpa-onnx-", ""));
        return new SpeechCatalogEntry(id, SpeechModelInfo.GuessKind(repo) ?? "", repo, repo.Split('/').Last(), "", 0, Array.Empty<string>(), "");
    }

    /// <summary>Unloads and deletes an installed model.</summary>
    public static void Remove(SpeechModelInfo m)
    {
        Unload(m.Id);
        Directory.Delete(m.Dir, true);
        Rescan();
        AppLog.Info("speech", $"Removed speech model '{m.Id}'");
    }

    // ------------------------------------------------------------------ load / unload

    static async Task<Loaded> GetAsync(SpeechModelInfo m, string variant, CancellationToken ct)
    {
        var key = m.Id + "|" + variant;
        lock (Cache) if (Cache.TryGetValue(key, out var l)) { l.LastUsed = DateTime.Now; return l; }
        await LoadLock.WaitAsync(ct);
        try
        {
            lock (Cache) if (Cache.TryGetValue(key, out var l)) return l;
            var sw = Stopwatch.StartNew();
            if (m.Kind == "tts" && NeedsEnglishLexicon(m)) await EnsureLexiconAsync(ct);
            var loaded = await Task.Run(() => m.Kind == "stt" ? new Loaded { Info = m, Variant = variant, Recognizer = new OfflineRecognizer(RecognizerConfig(m, variant)) }
                                                              : new Loaded { Info = m, Variant = variant, Tts = new OfflineTts(TtsConfig(m)) }, ct);
            // one whisper language/task variant per model is kept: drop other idle variants
            lock (Cache)
            {
                foreach (var (k, old) in Cache.Where(kv => kv.Value.Info.Id == m.Id && kv.Value.Busy == 0).ToList()) { Cache.Remove(k); old.Dispose(); }
                Cache[key] = loaded;
            }
            AppLog.Info("speech", $"Loaded {m.Kind} model '{m.Id}'{(variant.Length > 0 ? $" ({variant})" : "")} in {sw.ElapsedMilliseconds} ms");
            Changed?.Invoke();
            return loaded;
        }
        finally { LoadLock.Release(); }
    }

    /// <summary>Unloads a model from memory.</summary>
    public static void Unload(string id)
    {
        lock (Cache)
            foreach (var (k, l) in Cache.Where(kv => kv.Value.Info.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                if (l.Busy > 0) continue;
                Cache.Remove(k);
                l.Dispose();
            }
        Changed?.Invoke();
    }

    static void UnloadIdle()
    {
        var secs = Cfg.IdleUnloadSeconds;
        if (secs <= 0) return;
        List<string> gone = new();
        lock (Cache)
            foreach (var (k, l) in Cache.Where(kv => kv.Value.Busy == 0 && (DateTime.Now - kv.Value.LastUsed).TotalSeconds > secs).ToList())
            {
                Cache.Remove(k);
                l.Dispose();
                gone.Add(l.Info.Id);
            }
        if (gone.Count > 0) { AppLog.Info("speech", $"Unloaded idle speech models: {string.Join(", ", gone)}"); Changed?.Invoke(); }
    }

    static OfflineRecognizerConfig RecognizerConfig(SpeechModelInfo m, string variant)
    {
        var c = new OfflineRecognizerConfig();
        c.FeatConfig.SampleRate = 16000;
        c.FeatConfig.FeatureDim = 80;
        c.DecodingMethod = "greedy_search";
        var mc = c.ModelConfig;
        mc.Tokens = m.Tokens!;
        mc.NumThreads = Math.Max(1, Cfg.Threads);
        mc.Provider = "cpu";
        mc.Debug = 0;
        var (lang, task) = SplitVariant(variant);
        switch (m.Family)
        {
            case "whisper":
                mc.Whisper.Encoder = m.Find("encoder")!;
                mc.Whisper.Decoder = m.Find("decoder")!;
                mc.Whisper.Language = lang;
                mc.Whisper.Task = task;
                mc.Whisper.TailPaddings = -1;
                break;
            case "transducer":
            case "nemo-transducer":
                mc.Transducer.Encoder = m.Find("encoder")!;
                mc.Transducer.Decoder = m.Find("decoder")!;
                mc.Transducer.Joiner = m.Find("joiner")!;
                if (m.Family == "nemo-transducer") mc.ModelType = "nemo_transducer";
                break;
            case "nemo-ctc":
                mc.NeMoCtc.Model = m.MainOnnx!;
                break;
            case "sense-voice":
                mc.SenseVoice.Model = m.MainOnnx!;
                mc.SenseVoice.Language = lang.Length > 0 ? lang : "auto";
                mc.SenseVoice.UseInverseTextNormalization = 1;
                break;
            case "moonshine":
                mc.Moonshine.Preprocessor = m.Find("preprocess")!;
                mc.Moonshine.Encoder = m.Find("encode")!;
                mc.Moonshine.UncachedDecoder = m.Find("uncached")!;
                mc.Moonshine.CachedDecoder = m.Find("cached_decode")!;
                break;
            default: throw new NotSupportedException($"Speech model family '{m.Family}' is not supported for transcription.");
        }
        c.ModelConfig = mc;
        return c;
    }

    static OfflineTtsConfig TtsConfig(SpeechModelInfo m)
    {
        var c = new OfflineTtsConfig();
        var mc = c.Model;
        mc.NumThreads = Math.Max(1, Cfg.Threads);
        mc.Provider = "cpu";
        mc.Debug = 0;
        var tokens = m.Tokens!;
        var espeak = m.Opt("espeak-ng-data") ?? "";
        switch (m.Family)
        {
            case "kokoro":
                mc.Kokoro.Model = m.MainOnnx!;
                mc.Kokoro.Voices = m.Opt("voices.bin")!;
                mc.Kokoro.Tokens = tokens;
                mc.Kokoro.DataDir = espeak;
                mc.Kokoro.DictDir = m.Opt("dict") ?? "";
                mc.Kokoro.LengthScale = 1.0f;
                var lex = new[] { "lexicon-us-en.txt", "lexicon-zh.txt" }.Select(m.Opt).Where(x => x != null).ToArray();
                mc.Kokoro.Lexicon = lex.Length > 0 ? string.Join(",", lex) : SharedLexicon;
                var fsts = new[] { "date-zh.fst", "phone-zh.fst", "number-zh.fst" }.Select(m.Opt).Where(x => x != null).ToArray();
                if (fsts.Length > 0) c.RuleFsts = string.Join(",", fsts);
                break;
            case "kitten":
                mc.Kitten.Model = m.MainOnnx!;
                mc.Kitten.Voices = m.Opt("voices.bin")!;
                mc.Kitten.Tokens = tokens;
                mc.Kitten.DataDir = espeak;
                mc.Kitten.Lexicon = m.Opt("lexicon-en-us.txt") ?? m.Opt("lexicon.txt") ?? SharedLexicon;
                mc.Kitten.LengthScale = 1.0f;
                break;
            case "vits":
                mc.Vits.Model = m.MainOnnx!;
                mc.Vits.Tokens = tokens;
                mc.Vits.DataDir = espeak;
                mc.Vits.Lexicon = m.Opt("lexicon.txt") ?? (NeedsEnglishLexicon(m) ? SharedLexicon : "");
                mc.Vits.NoiseScale = 0.667f;
                mc.Vits.NoiseScaleW = 0.8f;
                mc.Vits.LengthScale = 1.0f;
                break;
            default: throw new NotSupportedException($"Speech model family '{m.Family}' is not supported for speech synthesis.");
        }
        c.Model = mc;
        c.MaxNumSentences = 1;
        return c;
    }

    // ------------------------------------------------------------------ English front end (sherpa-onnx 2.x has no espeak)

    /// <summary>The shared English lexicon (from the sherpa-onnx tts-models release), used by English voices without one.</summary>
    public static string SharedLexicon => Path.Combine(ModelsDir, "_shared", "lexicon-en-us.txt");
    const string SharedLexiconUrl = "https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/lexicon-en-us.txt";

    /// <summary>True for voices that read phonemes and ship no lexicon: Kitten, English Piper, Kokoro without lexicons.
    /// Character voices (Meta MMS) need none.</summary>
    public static bool NeedsEnglishLexicon(SpeechModelInfo m) => m.Family switch
    {
        "kitten" => m.Opt("lexicon-en-us.txt") == null && m.Opt("lexicon.txt") == null,
        "kokoro" => m.Opt("lexicon-us-en.txt") == null && m.Opt("lexicon-zh.txt") == null,
        "vits" => m.Opt("lexicon.txt") == null && System.Text.RegularExpressions.Regex.IsMatch(m.Repo + " " + m.Id, @"piper-en|en_(US|GB)|-en-|_en_", System.Text.RegularExpressions.RegexOptions.IgnoreCase),
        _ => false,
    };

    static readonly SemaphoreSlim LexiconLock = new(1, 1);

    /// <summary>Downloads the shared English lexicon once (about 6 MB).</summary>
    public static async Task EnsureLexiconAsync(CancellationToken ct = default)
    {
        if (File.Exists(SharedLexicon)) return;
        await LexiconLock.WaitAsync(ct);
        try
        {
            if (File.Exists(SharedLexicon)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(SharedLexicon)!);
            using var http = Net.Client(TimeSpan.FromMinutes(5));
            var bytes = await http.GetByteArrayAsync(SharedLexiconUrl, ct);
            await File.WriteAllBytesAsync(SharedLexicon + ".tmp", bytes, ct);
            File.Move(SharedLexicon + ".tmp", SharedLexicon, true);
            AppLog.Info("speech", $"Downloaded the English lexicon ({Fmt.Bytes(bytes.Length)})");
        }
        finally { LexiconLock.Release(); }
    }

    /// <summary>Spells out numbers, symbols and common abbreviations for lexicon-based English voices
    /// (a lexicon has no entry for "42" or "%", so they would be skipped).</summary>
    public static string NormalizeEnglish(string text)
    {
        var t = System.Text.RegularExpressions.Regex.Replace(text, @"(\d+)%", "$1 percent");
        t = t.Replace("&", " and ").Replace("@", " at ").Replace("+", " plus ").Replace("=", " equals ");
        t = System.Text.RegularExpressions.Regex.Replace(t, @"\$(\d+(?:\.\d+)?)", "$1 dollars");
        t = System.Text.RegularExpressions.Regex.Replace(t, @"(?<=\d),(?=\d{3}\b)", "");
        // acronyms the lexicon does not know (MP3, GPU, API) are read letter by letter
        var known = LexiconWords();
        t = System.Text.RegularExpressions.Regex.Replace(t, @"\b[A-Z][A-Z0-9]*[A-Z0-9]\b", mt =>
            known.Contains(mt.Value.ToLowerInvariant()) && !mt.Value.Any(char.IsDigit) ? mt.Value
                : string.Join(" ", System.Text.RegularExpressions.Regex.Matches(mt.Value, @"[A-Z]|\d+").Select(x => x.Value)));
        t = System.Text.RegularExpressions.Regex.Replace(t, @"\d+(\.\d+)?", mt =>
        {
            var parts = mt.Value.Split('.');
            var whole = long.TryParse(parts[0], out var w) && parts[0].Length <= 15 ? Words(w) : string.Join(" ", parts[0].Select(c => Words(c - '0')));
            return parts.Length > 1 ? whole + " point " + string.Join(" ", parts[1].Select(c => Words(c - '0'))) : whole;
        });
        return t;
    }

    static HashSet<string>? _lexWords;

    /// <summary>Words of the shared English lexicon (loaded once, about 170k entries).</summary>
    static HashSet<string> LexiconWords()
    {
        if (_lexWords != null) return _lexWords;
        var set = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            if (File.Exists(SharedLexicon))
                foreach (var line in File.ReadLines(SharedLexicon))
                {
                    if (line.Length == 0 || line[0] == '#') continue;
                    int i = line.IndexOf(" ||", StringComparison.Ordinal);
                    if (i > 0) set.Add(line[..i]);
                }
        }
        catch { }
        return _lexWords = set;
    }

    static readonly string[] Ones = { "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen" };
    static readonly string[] Tens = { "", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety" };

    static string Words(long n)
    {
        if (n < 20) return Ones[n];
        if (n < 100) return Tens[n / 10] + (n % 10 > 0 ? " " + Ones[n % 10] : "");
        if (n < 1000) return Ones[n / 100] + " hundred" + (n % 100 > 0 ? " " + Words(n % 100) : "");
        foreach (var (v, name) in new[] { (1_000_000_000_000L, "trillion"), (1_000_000_000L, "billion"), (1_000_000L, "million"), (1_000L, "thousand") })
            if (n >= v) return Words(n / v) + " " + name + (n % v > 0 ? " " + Words(n % v) : "");
        return n.ToString();
    }

    static (string lang, string task) SplitVariant(string v)
    {
        var p = v.Split('/');
        return (p.Length > 0 ? p[0] : "", p.Length > 1 && p[1].Length > 0 ? p[1] : "transcribe");
    }

    // ------------------------------------------------------------------ speech to text

    /// <summary>
    /// Transcribes (or, for Whisper, translates to English) an audio file of any format ffmpeg reads.
    /// Long audio is cut at quiet points into pieces of at most 28 seconds, so every model handles any length.
    /// </summary>
    public static async Task<Transcript> TranscribeAsync(SpeechModelInfo m, byte[] audio, string? language, bool translate, CancellationToken ct)
    {
        if (translate && m.Family != "whisper") throw new ArgumentException(Loc.F("speech.noTranslate", m.Id));
        var samples = await Audio.DecodeAsync(audio, 16000, ct);
        double duration = samples.Length / 16000.0;
        if (duration > Math.Max(1, Cfg.MaxAudioMinutes) * 60) throw new ArgumentException(Loc.F("speech.tooLong", Cfg.MaxAudioMinutes));
        var lang = string.IsNullOrWhiteSpace(language) || language == "auto" ? "" : language.Trim().ToLowerInvariant();
        if (lang.Length > 2 && lang.Contains('-')) lang = lang.Split('-')[0];
        string variant = m.Family switch
        {
            "whisper" => $"{lang}/{(translate ? "translate" : "transcribe")}",
            "sense-voice" => lang,
            _ => "",
        };
        var loaded = await GetAsync(m, variant, ct);
        Interlocked.Increment(ref loaded.Busy);
        try
        {
            return await Task.Run(() =>
            {
                var segs = new List<SpeechSegment>();
                foreach (var (start, end) in Audio.Split(samples, 16000, 28))
                {
                    ct.ThrowIfCancellationRequested();
                    var piece = samples[start..end];
                    using var stream = loaded.Recognizer!.CreateStream();
                    stream.AcceptWaveform(16000, piece);
                    loaded.Recognizer.Decode(stream);
                    var text = Clean(stream.Result.Text);
                    if (text.Length > 0) segs.Add(new SpeechSegment(segs.Count, start / 16000.0, end / 16000.0, text));
                }
                loaded.LastUsed = DateTime.Now;
                var joined = string.Join(" ", segs.Select(s => s.Text)).Trim();
                return new Transcript(joined, lang.Length > 0 ? lang : "auto", duration, segs);
            }, ct);
        }
        finally { Interlocked.Decrement(ref loaded.Busy); }
    }

    static string Clean(string s)
    {
        s = s.Trim();
        // SenseVoice tags like <|en|><|NEUTRAL|><|Speech|><|withitn|>
        s = System.Text.RegularExpressions.Regex.Replace(s, @"<\|[^|>]*\|>", "").Trim();
        return s;
    }

    // ------------------------------------------------------------------ text to speech

    /// <summary>Synthesizes speech; returns mono float samples and their sample rate.</summary>
    public static async Task<(float[] samples, int rate)> SynthesizeAsync(SpeechModelInfo m, string text, string? voice, double speed, CancellationToken ct)
    {
        var loaded = await GetAsync(m, "", ct);
        Interlocked.Increment(ref loaded.Busy);
        try
        {
            return await Task.Run(() =>
            {
                var tts = loaded.Tts!;
                int sid = m.SpeakerId(voice, tts.NumSpeakers);
                if (NeedsEnglishLexicon(m) || m.Family == "kitten") text = NormalizeEnglish(text);
                var audio = tts.Generate(text, (float)Math.Clamp(speed <= 0 ? 1 : speed, 0.25, 4.0), sid);
                try
                {
                    loaded.LastUsed = DateTime.Now;
                    if (audio.SampleRate <= 0 || audio.Samples.Length == 0) throw new InvalidOperationException(Loc.T("speech.nothingSpoken"));
                    return (audio.Samples, audio.SampleRate);
                }
                finally { audio.Dispose(); }
            }, ct);
        }
        finally { Interlocked.Decrement(ref loaded.Busy); }
    }

    /// <summary>Voices of a TTS model: names when known, else "0".."n-1" (loads the model to count speakers).</summary>
    public static async Task<List<string>> VoicesAsync(SpeechModelInfo m, CancellationToken ct = default)
    {
        if (m.VoiceNames.Length > 0) return m.VoiceNames.ToList();
        var loaded = await GetAsync(m, "", ct);
        return Enumerable.Range(0, Math.Max(1, loaded.Tts!.NumSpeakers)).Select(i => i.ToString()).ToList();
    }

    // ------------------------------------------------------------------ subtitles

    /// <summary>SRT text from segments.</summary>
    public static string Srt(Transcript t)
    {
        var sb = new StringBuilder();
        foreach (var s in t.Segments)
            sb.Append(s.Id + 1).Append('\n').Append(Ts(s.Start, ',')).Append(" --> ").Append(Ts(s.End, ',')).Append('\n').Append(s.Text).Append("\n\n");
        return sb.ToString();
    }

    /// <summary>WebVTT text from segments.</summary>
    public static string Vtt(Transcript t)
    {
        var sb = new StringBuilder("WEBVTT\n\n");
        foreach (var s in t.Segments)
            sb.Append(Ts(s.Start, '.')).Append(" --> ").Append(Ts(s.End, '.')).Append('\n').Append(s.Text).Append("\n\n");
        return sb.ToString();
    }

    static string Ts(double sec, char sep)
    {
        var t = TimeSpan.FromSeconds(sec);
        return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}{sep}{t.Milliseconds:000}";
    }
}
