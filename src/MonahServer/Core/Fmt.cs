using System.Globalization;
using Windows.UI;

namespace MonahServer.Core;

/// <summary>Number, size, time and color helpers for the UI.</summary>
public static class Fmt
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Bytes(double b)
    {
        string[] u = { "B", "KB", "MB", "GB", "TB" };
        int i = 0;
        while (b >= 1024 && i < u.Length - 1) { b /= 1024; i++; }
        return b.ToString(b >= 100 || i == 0 ? "0" : b >= 10 ? "0.0" : "0.00", Inv) + " " + u[i];
    }

    public static string Rate(double bytesPerSec) => Bytes(bytesPerSec) + "/s";

    /// <summary>Megabytes (MiB) as GB or MB text.</summary>
    public static string MiB(double mib) => mib >= 1024 ? (mib / 1024).ToString("0.0", Inv) + " GB" : mib.ToString("0", Inv) + " MB";

    public static string Num(double n)
    {
        if (n >= 1e9) return (n / 1e9).ToString("0.##", Inv) + "B";
        if (n >= 1e6) return (n / 1e6).ToString("0.##", Inv) + "M";
        if (n >= 1e4) return (n / 1e3).ToString("0.#", Inv) + "K";
        return n.ToString("#,0", Inv);
    }

    public static string Ctx(long tokens) => tokens >= 1_048_576 && tokens % 1_048_576 == 0 ? $"{tokens / 1_048_576}M"
        : tokens >= 1024 && tokens % 1024 == 0 ? $"{tokens / 1024}K" : Num(tokens);

    public static string Duration(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{(int)t.TotalDays}d {t.Hours}h" :
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m" :
        t.TotalMinutes >= 1 ? $"{t.Minutes}m {t.Seconds}s" : $"{t.Seconds}s";

    public static string Ms(double ms) => ms >= 60_000 ? Duration(TimeSpan.FromMilliseconds(ms)) : ms >= 1000 ? (ms / 1000).ToString("0.0", Inv) + " s" : ms.ToString("0", Inv) + " ms";

    public static string Ago(DateTime? t)
    {
        if (t is not DateTime d) return Loc.T("common.never", "never");
        var s = DateTime.Now - d;
        if (s.TotalSeconds < 60) return Loc.T("common.justNow", "just now");
        if (s.TotalMinutes < 60) return Loc.F("common.minAgo", (int)s.TotalMinutes);
        if (s.TotalHours < 24) return Loc.F("common.hoursAgo", (int)s.TotalHours);
        return Loc.F("common.daysAgo", (int)s.TotalDays);
    }

    public static Color Hex(string hex)
    {
        hex = hex.TrimStart('#');
        if (hex.Length == 6) hex = "FF" + hex;
        uint v = uint.Parse(hex, NumberStyles.HexNumber, Inv);
        return Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    public static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    /// <summary>Picks green → amber → red for a 0..1 load value.</summary>
    public static Color Load(double v, Color ok, Color warn, Color bad) => v < 0.75 ? ok : v < 0.92 ? warn : bad;

    public static string Inv0(double v) => v.ToString("0", Inv);
    public static string Inv1(double v) => v.ToString("0.0", Inv);
}
