using System.Diagnostics;
using MonahServer.Core;

namespace MonahServer.Services.Speech;

/// <summary>Audio decoding, encoding and splitting. Uses ffmpeg (Model defaults → ffmpeg folder) for compressed formats.</summary>
public static class Audio
{
    /// <summary>ffmpeg.exe from the configured folder, else from PATH, else null.</summary>
    public static string? Ffmpeg
    {
        get
        {
            var dir = ConfigStore.Current.ModelDefaults.FfmpegDir;
            var p = string.IsNullOrWhiteSpace(dir) ? null : Path.Combine(dir, "ffmpeg.exe");
            if (p != null && File.Exists(p)) return p;
            foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                try { var c = Path.Combine(d.Trim(), "ffmpeg.exe"); if (File.Exists(c)) return c; } catch { }
            }
            return null;
        }
    }

    /// <summary>Decodes any audio (or video) file to mono float samples at the given rate.</summary>
    public static async Task<float[]> DecodeAsync(byte[] data, int rate, CancellationToken ct)
    {
        if (TryWav(data, out var wav, out var wavRate, out var channels) && wavRate == rate && channels == 1) return wav;
        var ff = Ffmpeg;
        if (ff == null)
        {
            if (wav != null) return Resample(Mono(wav, channels), wavRate, rate);
            throw new InvalidOperationException(Loc.T("speech.needFfmpeg"));
        }
        // a temp file, not stdin: containers like m4a/mp4 need seeking
        var tmp = Path.Combine(Path.GetTempPath(), "monah-audio-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllBytesAsync(tmp, data, ct);
        try
        {
            var raw = await RunAsync(ff, $"-v error -nostdin -i \"{tmp}\" -vn -ac 1 -ar {rate} -f f32le pipe:1", null, ct);
            var f = new float[raw.Length / 4];
            Buffer.BlockCopy(raw, 0, f, 0, f.Length * 4);
            return f;
        }
        finally { try { File.Delete(tmp); } catch { } }
    }

    /// <summary>
    /// Encodes mono float samples. Formats: wav, pcm (16-bit little-endian, 24 kHz like OpenAI), mp3, opus, aac, flac.
    /// Everything except wav needs ffmpeg. Returns the bytes and the MIME type.
    /// </summary>
    public static async Task<(byte[] data, string mime)> EncodeAsync(float[] samples, int rate, string format, CancellationToken ct)
    {
        format = (format ?? "mp3").ToLowerInvariant();
        if (format == "wav") return (Wav(samples, rate), "audio/wav");
        var ff = Ffmpeg;
        if (ff == null)
        {
            if (format == "pcm") return (Pcm16(samples), "audio/pcm");
            throw new InvalidOperationException(Loc.T("speech.needFfmpegOut"));
        }
        string args = format switch
        {
            "mp3" => "-c:a libmp3lame -b:a 128k -f mp3",
            "opus" => "-c:a libopus -b:a 64k -f ogg",
            "aac" => "-c:a aac -b:a 128k -f adts",
            "flac" => "-c:a flac -f flac",
            "pcm" => "-ar 24000 -f s16le -c:a pcm_s16le",
            _ => throw new ArgumentException($"Unsupported response_format '{format}'. Use mp3, opus, aac, flac, wav or pcm."),
        };
        var data = await RunAsync(ff, $"-v error -nostdin -f s16le -ar {rate} -ac 1 -i pipe:0 {args} pipe:1", Pcm16(samples), ct);
        string mime = format switch { "mp3" => "audio/mpeg", "opus" => "audio/ogg", "aac" => "audio/aac", "flac" => "audio/flac", _ => "audio/pcm" };
        return (data, mime);
    }

    static async Task<byte[]> RunAsync(string exe, string args, byte[]? stdin, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = stdin != null };
        using var p = Process.Start(psi)!;
        var errTask = p.StandardError.ReadToEndAsync(ct);
        using var ms = new MemoryStream();
        var outTask = p.StandardOutput.BaseStream.CopyToAsync(ms, ct);
        if (stdin != null)
        {
            await p.StandardInput.BaseStream.WriteAsync(stdin, ct);
            p.StandardInput.Close();
        }
        try
        {
            await outTask;
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
        if (p.ExitCode != 0)
        {
            var err = (await errTask).Trim();
            throw new InvalidOperationException("ffmpeg: " + (err.Length > 300 ? err[..300] : err));
        }
        return ms.ToArray();
    }

    /// <summary>Reads 16-bit, 32-bit float or 8-bit PCM WAV.</summary>
    public static bool TryWav(byte[] b, out float[]? samples, out int rate, out int channels)
    {
        samples = null; rate = 0; channels = 0;
        if (b.Length < 44 || b[0] != 'R' || b[1] != 'I' || b[2] != 'F' || b[3] != 'F' || b[8] != 'W' || b[9] != 'A' || b[10] != 'V' || b[11] != 'E') return false;
        int pos = 12, fmt = 0, bits = 0;
        while (pos + 8 <= b.Length)
        {
            var id = System.Text.Encoding.ASCII.GetString(b, pos, 4);
            int size = BitConverter.ToInt32(b, pos + 4);
            int body = pos + 8;
            if (id == "fmt ")
            {
                fmt = BitConverter.ToInt16(b, body);
                channels = BitConverter.ToInt16(b, body + 2);
                rate = BitConverter.ToInt32(b, body + 4);
                bits = BitConverter.ToInt16(b, body + 14);
                if (fmt == -2 && size >= 26) fmt = BitConverter.ToInt16(b, body + 24); // WAVE_FORMAT_EXTENSIBLE
            }
            else if (id == "data")
            {
                int len = Math.Min(size < 0 ? b.Length - body : size, b.Length - body);
                if (fmt == 1 && bits == 16)
                {
                    samples = new float[len / 2];
                    for (int i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(b, body + i * 2) / 32768f;
                }
                else if (fmt == 3 && bits == 32)
                {
                    samples = new float[len / 4];
                    Buffer.BlockCopy(b, body, samples, 0, samples.Length * 4);
                }
                else if (fmt == 1 && bits == 8)
                {
                    samples = new float[len];
                    for (int i = 0; i < len; i++) samples[i] = (b[body + i] - 128) / 128f;
                }
                return samples != null && channels > 0 && rate > 0;
            }
            pos = body + size + (size & 1);
        }
        return false;
    }

    static float[] Mono(float[] s, int channels)
    {
        if (channels <= 1) return s;
        var m = new float[s.Length / channels];
        for (int i = 0; i < m.Length; i++) { float sum = 0; for (int c = 0; c < channels; c++) sum += s[i * channels + c]; m[i] = sum / channels; }
        return m;
    }

    /// <summary>Linear resampling (used only without ffmpeg).</summary>
    static float[] Resample(float[] s, int from, int to)
    {
        if (from == to || s.Length == 0) return s;
        var n = (int)((long)s.Length * to / from);
        var r = new float[n];
        double step = (double)from / to;
        for (int i = 0; i < n; i++)
        {
            double x = i * step;
            int a = (int)x;
            int b2 = Math.Min(a + 1, s.Length - 1);
            r[i] = (float)(s[a] + (s[b2] - s[a]) * (x - a));
        }
        return r;
    }

    static byte[] Pcm16(float[] s)
    {
        var b = new byte[s.Length * 2];
        for (int i = 0; i < s.Length; i++)
        {
            short v = (short)Math.Clamp((int)Math.Round(s[i] * 32767), short.MinValue, short.MaxValue);
            b[i * 2] = (byte)v;
            b[i * 2 + 1] = (byte)(v >> 8);
        }
        return b;
    }

    /// <summary>16-bit PCM WAV bytes.</summary>
    public static byte[] Wav(float[] s, int rate)
    {
        var pcm = Pcm16(s);
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + pcm.Length); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(pcm.Length); w.Write(pcm);
        w.Flush();
        return ms.ToArray();
    }

    /// <summary>
    /// Cuts audio into pieces of at most maxSeconds at the quietest point of each piece's last 6 seconds,
    /// and skips pieces that are silent. Returns sample ranges.
    /// </summary>
    public static List<(int start, int end)> Split(float[] s, int rate, int maxSeconds)
    {
        var list = new List<(int, int)>();
        int frame = rate / 50; // 20 ms
        int frames = s.Length / frame + 1;
        var rms = new double[frames];
        for (int f = 0; f < frames; f++)
        {
            int a = f * frame, b = Math.Min(s.Length, a + frame);
            double sum = 0;
            for (int i = a; i < b; i++) sum += s[i] * s[i];
            rms[f] = b > a ? Math.Sqrt(sum / (b - a)) : 0;
        }
        double loud = rms.Length > 0 ? rms.OrderBy(x => x).ElementAt((int)(rms.Length * 0.9)) : 0;
        double silence = Math.Max(0.002, loud * 0.05);
        int maxLen = maxSeconds * rate, start = 0;
        while (start < s.Length)
        {
            int end = Math.Min(s.Length, start + maxLen);
            if (end < s.Length)
            {
                int fromF = Math.Max(start / frame + 1, (end - 6 * rate) / frame), toF = end / frame;
                int best = toF;
                double bestV = double.MaxValue;
                for (int f = fromF; f < toF && f < rms.Length; f++) if (rms[f] < bestV) { bestV = rms[f]; best = f; }
                end = Math.Clamp(best * frame, start + rate, s.Length);
            }
            // skip silent pieces (they make Whisper invent text)
            int fa = start / frame, fb = Math.Min(rms.Length, end / frame + 1);
            bool voiced = false;
            for (int f = fa; f < fb && !voiced; f++) voiced = rms[f] > silence;
            if (voiced && end - start >= rate / 5) list.Add((start, end));
            start = end;
        }
        return list;
    }
}
