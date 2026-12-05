using System.Text;

namespace MonahServer.Services;

/// <summary>Facts read from a GGUF header, used to fill the model form automatically.</summary>
public sealed record GgufInfo(
    string Path, string Architecture, string? Name, long ContextLength, long BlockCount, long EmbeddingLength,
    long? ExpertCount, long? ExpertUsed, string? FileType, bool HasChatTemplate, bool ThinkingTemplate,
    int SplitCount, long TotalBytes, string? Basename, string? SizeLabel, IReadOnlyDictionary<string, object> Meta)
{
    public bool IsMoe => ExpertCount is > 1;
    public bool IsProjector => Architecture == "clip" || Meta.ContainsKey("clip.has_vision_encoder") || Meta.ContainsKey("clip.projector_type");
}

/// <summary>Minimal GGUF v2/v3 metadata reader (header key/values only, arrays summarized).</summary>
public static class GgufReader
{
    static readonly string[] FileTypes =
    {
        "F32", "F16", "Q4_0", "Q4_1", "Q4_1_F16", "Q4_2", "Q4_3", "Q8_0", "Q5_0", "Q5_1", "Q2_K", "Q3_K_S", "Q3_K_M", "Q3_K_L", "Q4_K_S", "Q4_K_M",
        "Q5_K_S", "Q5_K_M", "Q6_K", "IQ2_XXS", "IQ2_XS", "Q2_K_S", "IQ3_XS", "IQ3_XXS", "IQ1_S", "IQ4_NL", "IQ3_S", "IQ3_M", "IQ2_S", "IQ2_M",
        "IQ4_XS", "IQ1_M", "BF16", "Q4_0_4_4", "Q4_0_4_8", "Q4_0_8_8", "TQ1_0", "TQ2_0", "MXFP4",
    };

    public static GgufInfo Read(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
        var meta = ReadMeta(fs);
        return Info(meta, path, new FileInfo(path).Length, true);
    }

    /// <summary>Reads the header key/values from a stream that may hold only the start of the file (for example a
    /// ranged download). Throws <see cref="EndOfStreamException"/> when the stream ends inside the header.</summary>
    public static Dictionary<string, object> ReadMeta(Stream stream)
    {
        using var br = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (br.ReadUInt32() != 0x46554747) throw new InvalidDataException("Not a GGUF file");
        uint version = br.ReadUInt32();
        if (version < 2) throw new InvalidDataException("GGUF v1 is not supported");
        br.ReadUInt64(); // tensors
        ulong kvCount = br.ReadUInt64();
        var meta = new Dictionary<string, object>(StringComparer.Ordinal);
        for (ulong i = 0; i < kvCount && i < 100_000; i++)
        {
            var key = Str(br);
            var type = br.ReadUInt32();
            meta[key] = Value(br, type, key);
        }
        return meta;
    }

    /// <summary>Builds the summary from header values. <paramref name="local"/> also sums the sizes of the other shards
    /// next to <paramref name="path"/>.</summary>
    public static GgufInfo Info(Dictionary<string, object> meta, string path, long fileBytes, bool local = false)
    {

        string arch = meta.TryGetValue("general.architecture", out var a) ? a.ToString()! : "unknown";
        long L(string k) => meta.TryGetValue(k, out var v) ? Convert.ToInt64(v) : 0;
        long? LN(string k) => meta.TryGetValue(k, out var v) ? Convert.ToInt64(v) : null;
        string? S(string k) => meta.TryGetValue(k, out var v) ? v.ToString() : null;

        string? ft = null;
        if (meta.TryGetValue("general.file_type", out var ftv))
        {
            var n = Convert.ToInt32(ftv);
            ft = n >= 0 && n < FileTypes.Length ? FileTypes[n] : n.ToString();
        }
        var tmpl = S("tokenizer.chat_template") ?? "";
        int splits = (int)(LN("split.count") ?? 1);
        long total = fileBytes;
        if (splits > 1 && local)
        {
            var dir = System.IO.Path.GetDirectoryName(path)!;
            var stem = System.Text.RegularExpressions.Regex.Replace(System.IO.Path.GetFileName(path), @"-\d{5}-of-\d{5}\.gguf$", "");
            total = Directory.GetFiles(dir, stem + "-*-of-*.gguf").Sum(f => new FileInfo(f).Length);
        }

        return new GgufInfo(path, arch, S("general.name"), L($"{arch}.context_length"), L($"{arch}.block_count"), L($"{arch}.embedding_length"),
            LN($"{arch}.expert_count"), LN($"{arch}.expert_used_count"), ft, tmpl.Length > 0,
            tmpl.Contains("think", StringComparison.OrdinalIgnoreCase) || tmpl.Contains("reasoning", StringComparison.OrdinalIgnoreCase),
            splits, total, S("general.basename"), S("general.size_label"), meta);
    }

    static string Str(BinaryReader br)
    {
        ulong len = br.ReadUInt64();
        if (len > 64 * 1024 * 1024) throw new InvalidDataException("String too long");
        return Encoding.UTF8.GetString(br.ReadBytes((int)len));
    }

    static object Value(BinaryReader br, uint type, string key) => type switch
    {
        0 => br.ReadByte(),
        1 => br.ReadSByte(),
        2 => br.ReadUInt16(),
        3 => br.ReadInt16(),
        4 => br.ReadUInt32(),
        5 => br.ReadInt32(),
        6 => br.ReadSingle(),
        7 => br.ReadByte() != 0,
        8 => Str(br),
        9 => Array(br, key),
        10 => br.ReadUInt64(),
        11 => br.ReadInt64(),
        12 => br.ReadDouble(),
        _ => throw new InvalidDataException($"Unknown GGUF type {type}"),
    };

    static object Array(BinaryReader br, string key)
    {
        uint et = br.ReadUInt32();
        ulong n = br.ReadUInt64();
        int fixedSize = et switch { 0 or 1 or 7 => 1, 2 or 3 => 2, 4 or 5 or 6 => 4, 10 or 11 or 12 => 8, _ => 0 };
        if (fixedSize > 0 && n <= 4096 && et is 0 or 1 or 2 or 3 or 4 or 5 or 10 or 11)
        {
            // small integer arrays (per-layer head counts, …) are kept: they matter for memory estimates
            var vals = new long[n];
            for (ulong i = 0; i < n; i++) vals[i] = Convert.ToInt64(Value(br, et, key));
            return vals;
        }
        if (fixedSize > 0)
        {
            br.BaseStream.Seek((long)n * fixedSize, SeekOrigin.Current);
            if (br.BaseStream.Position > br.BaseStream.Length) throw new EndOfStreamException();
            return $"[{n} items]";
        }
        for (ulong i = 0; i < n; i++) Value(br, et, key);
        return $"[{n} items]";
    }
}
