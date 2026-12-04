using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Markup;

namespace MonahServer.Core;

/// <summary>
/// UI strings from Assets\i18n\{lang}.json (flat "key": "text" maps). English is the fallback.
/// A new language = a new JSON file plus an entry in <see cref="Languages"/>; RTL is a flag.
/// </summary>
public static class Loc
{
    public sealed record Language(string Code, string Name, string NativeName, bool Rtl);

    public static readonly Language[] Languages =
    {
        new("en", "English", "English", false),
        new("he", "Hebrew", "עברית", true),
    };

    static Dictionary<string, string> _en = new();
    static Dictionary<string, string> _cur = new();
    public static string Code { get; private set; } = "en";
    public static bool IsRtl => Languages.FirstOrDefault(l => l.Code == Code)?.Rtl == true;
    public static FlowDirection Flow => IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    public static event Action? Changed;

    static Dictionary<string, string> Read(string code)
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "i18n", code + ".json");
            if (File.Exists(path))
                return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path), new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) ?? new();
        }
        catch (Exception ex) { AppLog.Error("i18n", $"{code}.json could not be read: {ex.Message}"); }
        return new();
    }

    public static void Load(string code)
    {
        _en = Read("en");
        Code = Languages.Any(l => l.Code == code) ? code : "en";
        _cur = Code == "en" ? _en : Read(Code);
        try { CultureInfo.CurrentUICulture = new CultureInfo(Code); } catch { }
        Changed?.Invoke();
    }

    /// <summary>Translated text for key, else English, else the fallback (or the key).</summary>
    public static string T(string key, string? fallback = null) =>
        _cur.TryGetValue(key, out var s) ? s : _en.TryGetValue(key, out s) ? s : fallback ?? key;

    public static string F(string key, params object[] args)
    {
        try { return string.Format(T(key), args); } catch { return T(key); }
    }
}

/// <summary>XAML: Text="{loc:T Key=nav.dashboard}".</summary>
[MarkupExtensionReturnType(ReturnType = typeof(string))]
public sealed class T : MarkupExtension
{
    public string Key { get; set; } = "";
    protected override object ProvideValue() => Loc.T(Key);
}
