using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MonahServer.Core;

/// <summary>
/// Reads numbers from <see cref="JsonNode"/>s whatever their origin. <c>GetValue&lt;double&gt;()</c> throws for values
/// built in code from an int or long (only parsed JSON converts freely), and workflow graphs mix both.
/// </summary>
public static class JsonNum
{
    /// <summary>The node as a double, or null when it is not a number (numeric strings are accepted).</summary>
    public static double? Num(this JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue<JsonElement>(out var e))
            return e.ValueKind == JsonValueKind.Number ? e.GetDouble()
                 : e.ValueKind == JsonValueKind.String && double.TryParse(e.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var es) ? es : null;
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<float>(out var f)) return f;
        if (v.TryGetValue<decimal>(out var m)) return (double)m;
        if (v.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var p)) return p;
        return null;
    }

    /// <summary>The node as an int, or <paramref name="def"/>.</summary>
    public static int Int(this JsonNode? n, int def = 0) => n.Num() is { } d ? (int)d : def;
}
