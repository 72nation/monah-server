using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace MonahServer.Core;

public sealed record ThemeDef(
    string Id, string Name, bool Dark, bool Mica,
    string Background, string Surface, string SurfaceAlt, string Border,
    string Text, string TextMuted, string Accent, string Accent2,
    string Success, string Warning, string Danger, string Info);

/// <summary>
/// App themes. Every app brush (AppBackground, AppAccent, Chart1…) is a shared SolidColorBrush in App.Resources,
/// so changing its Color repaints every control that uses it without reloading pages.
/// A few WinUI brushes (accent fills, text, cards) are retinted too and restored for the system themes.
/// </summary>
public static class ThemeService
{
    public static readonly ThemeDef[] Themes =
    {
        new("system", "System", true, true, "#00000000", "#0DFFFFFF", "#08FFFFFF", "#1FFFFFFF", "", "", "#6366F1", "#22D3EE", "#22C55E", "#F59E0B", "#EF4444", "#38BDF8"),
        new("dark", "Dark", true, true, "#00000000", "#0DFFFFFF", "#08FFFFFF", "#1FFFFFFF", "", "", "#6366F1", "#22D3EE", "#22C55E", "#F59E0B", "#EF4444", "#38BDF8"),
        new("light", "Light", false, true, "#00000000", "#B3FFFFFF", "#80FFFFFF", "#14000000", "", "", "#4F46E5", "#0891B2", "#16A34A", "#D97706", "#DC2626", "#0284C7"),
        new("arc", "Arc Dark", true, false, "#383C4A", "#404552", "#4B5162", "#2B2E39", "#D3DAE3", "#9DA3B0", "#5294E2", "#6BB5FF", "#73D216", "#F27835", "#FC4138", "#5294E2"),
        new("solarized-dark", "Solarized Dark", true, false, "#002B36", "#073642", "#0A4250", "#0E4B59", "#93A1A1", "#657B83", "#268BD2", "#2AA198", "#859900", "#B58900", "#DC322F", "#6C71C4"),
        new("solarized-light", "Solarized Light", false, false, "#FDF6E3", "#EEE8D5", "#E6DFC8", "#D9D2BC", "#586E75", "#839496", "#268BD2", "#2AA198", "#859900", "#B58900", "#DC322F", "#6C71C4"),
        new("space", "Deep Space", true, false, "#0B0E1A", "#141A2E", "#1B2340", "#232D52", "#E6E9F5", "#8F98B8", "#7C5CFF", "#00D4FF", "#2EE59D", "#FFB547", "#FF5C7A", "#5CC8FF"),
        new("dracula", "Dracula", true, false, "#282A36", "#343746", "#3E4154", "#44475A", "#F8F8F2", "#A6ACCD", "#BD93F9", "#FF79C6", "#50FA7B", "#FFB86C", "#FF5555", "#8BE9FD"),
        new("nord", "Nord", true, false, "#2E3440", "#3B4252", "#434C5E", "#4C566A", "#ECEFF4", "#A3ABBA", "#88C0D0", "#81A1C1", "#A3BE8C", "#EBCB8B", "#BF616A", "#5E81AC"),
        new("monokai", "Monokai", true, false, "#272822", "#33342B", "#3E3D32", "#49483E", "#F8F8F2", "#A59F85", "#A6E22E", "#F92672", "#A6E22E", "#FD971F", "#F92672", "#66D9EF"),
        new("one-dark", "One Dark", true, false, "#282C34", "#2F343F", "#353B47", "#3E4451", "#ABB2BF", "#7F8796", "#61AFEF", "#C678DD", "#98C379", "#E5C07B", "#E06C75", "#56B6C2"),
        new("tokyo-night", "Tokyo Night", true, false, "#1A1B26", "#24283B", "#2A2F45", "#33395A", "#C0CAF5", "#7F88B3", "#7AA2F7", "#BB9AF7", "#9ECE6A", "#E0AF68", "#F7768E", "#7DCFFF"),
        new("catppuccin-mocha", "Catppuccin Mocha", true, false, "#1E1E2E", "#28283B", "#313244", "#45475A", "#CDD6F4", "#A6ADC8", "#CBA6F7", "#89B4FA", "#A6E3A1", "#F9E2AF", "#F38BA8", "#89DCEB"),
        new("catppuccin-latte", "Catppuccin Latte", false, false, "#EFF1F5", "#E6E9EF", "#DCE0E8", "#CCD0DA", "#4C4F69", "#6C6F85", "#8839EF", "#1E66F5", "#40A02B", "#DF8E1D", "#D20F39", "#04A5E5"),
        new("rose-pine", "Rosé Pine", true, false, "#191724", "#1F1D2E", "#26233A", "#2F2B45", "#E0DEF4", "#908CAA", "#EBBCBA", "#C4A7E7", "#9CCFD8", "#F6C177", "#EB6F92", "#31748F"),
        new("github-dark", "GitHub Dark", true, false, "#0D1117", "#161B22", "#1C2128", "#30363D", "#E6EDF3", "#8D96A0", "#2F81F7", "#A371F7", "#3FB950", "#D29922", "#F85149", "#58A6FF"),
        new("github-light", "GitHub Light", false, false, "#FFFFFF", "#F6F8FA", "#EEF1F4", "#D0D7DE", "#1F2328", "#656D76", "#0969DA", "#8250DF", "#1A7F37", "#9A6700", "#CF222E", "#0969DA"),
        new("gruvbox", "Gruvbox", true, false, "#282828", "#32302F", "#3C3836", "#504945", "#EBDBB2", "#A89984", "#FABD2F", "#FE8019", "#B8BB26", "#FABD2F", "#FB4934", "#83A598"),
        new("synthwave", "Synthwave '84", true, false, "#262335", "#2E2A44", "#34294F", "#463465", "#FFFFFF", "#B6B1D0", "#FF7EDB", "#36F9F6", "#72F1B8", "#FEDE5D", "#FE4450", "#36F9F6"),
        new("oled", "Midnight OLED", true, false, "#000000", "#0E0E10", "#151518", "#222226", "#EDEDED", "#8A8A90", "#00E5A0", "#00B3FF", "#00E5A0", "#FFC247", "#FF4D6A", "#00B3FF"),
    };

    public static ThemeDef Current { get; private set; } = Themes[0];
    public static event Action? Changed;

    static readonly Dictionary<string, Color> Originals = new();

    static readonly string[] WinUiAccentKeys =
    {
        "AccentFillColorDefaultBrush", "AccentFillColorSecondaryBrush", "AccentFillColorTertiaryBrush",
        "AccentTextFillColorPrimaryBrush", "AccentTextFillColorSecondaryBrush", "AccentTextFillColorTertiaryBrush",
        "SystemControlHighlightAccentBrush", "SystemControlForegroundAccentBrush", "NavigationViewSelectionIndicatorForeground",
        "ToggleSwitchFillOn", "ToggleSwitchFillOnPointerOver", "SliderTrackValueFill", "SliderThumbBackground", "ProgressBarForeground",
        "HyperlinkButtonForeground", "TextControlBorderBrushFocused", "CheckBoxCheckBackgroundFillChecked", "RadioButtonOuterEllipseCheckedFill",
    };

    static readonly string[] WinUiTextKeys = { "TextFillColorPrimaryBrush", "SystemControlForegroundBaseHighBrush", "DefaultTextForegroundThemeBrush" };
    static readonly string[] WinUiMutedKeys = { "TextFillColorSecondaryBrush", "TextFillColorTertiaryBrush" };
    static readonly string[] WinUiSurfaceKeys = { "CardBackgroundFillColorDefaultBrush", "LayerFillColorDefaultBrush", "ExpanderHeaderBackground", "ExpanderContentBackground", "ContentDialogBackground", "FlyoutPresenterBackground", "MenuFlyoutPresenterBackground" };
    static readonly string[] WinUiControlKeys = { "ControlFillColorDefaultBrush", "TextControlBackground", "ComboBoxBackground", "ButtonBackground" };

    public static bool SystemIsDark()
    {
        try
        {
            var c = new UISettings().GetColorValue(UIColorType.Background);
            return c.R < 128;
        }
        catch { return true; }
    }

    public static ThemeDef Find(string id) => Themes.FirstOrDefault(t => t.Id == id) ?? Themes[0];

    /// <summary>Applies the theme to the window root and the shared brushes.</summary>
    public static void Apply(string id, FrameworkElement root)
    {
        var t = Find(id);
        Current = t;
        bool dark = t.Id == "system" ? SystemIsDark() : t.Dark;
        root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;

        var res = Application.Current.Resources;
        var accent = Fmt.Hex(ConfigStore.Current.Appearance.AccentOverride is { Length: > 0 } a ? a : t.Accent);
        var accent2 = Fmt.Hex(t.Accent2);
        bool custom = !t.Mica;

        // App brushes
        Color text = t.Text.Length > 0 ? Fmt.Hex(t.Text) : dark ? Fmt.Hex("#F3F4F6") : Fmt.Hex("#111827");
        Color muted = t.TextMuted.Length > 0 ? Fmt.Hex(t.TextMuted) : dark ? Fmt.Hex("#9CA3AF") : Fmt.Hex("#6B7280");
        Color surface = t.Id == "light" ? Fmt.Hex("#B3FFFFFF") : Fmt.Hex(t.Surface);
        Set(res, "AppBackground", Fmt.Hex(t.Background));
        Set(res, "AppSurface", surface);
        Set(res, "AppSurfaceAlt", Fmt.Hex(t.SurfaceAlt));
        Set(res, "AppBorder", Fmt.Hex(t.Border));
        Set(res, "AppText", text);
        Set(res, "AppTextMuted", muted);
        Set(res, "AppAccent", accent);
        Set(res, "AppAccent2", accent2);
        Set(res, "AppAccentSoft", Fmt.WithAlpha(accent, 0x33));
        Set(res, "AppOnAccent", Lum(accent) > 0.6 ? Fmt.Hex("#111111") : Microsoft.UI.Colors.White);
        Set(res, "AppSuccess", Fmt.Hex(t.Success));
        Set(res, "AppWarning", Fmt.Hex(t.Warning));
        Set(res, "AppDanger", Fmt.Hex(t.Danger));
        Set(res, "AppInfo", Fmt.Hex(t.Info));
        Set(res, "AppSuccessSoft", Fmt.WithAlpha(Fmt.Hex(t.Success), 0x2E));
        Set(res, "AppWarningSoft", Fmt.WithAlpha(Fmt.Hex(t.Warning), 0x2E));
        Set(res, "AppDangerSoft", Fmt.WithAlpha(Fmt.Hex(t.Danger), 0x2E));
        Set(res, "ChartGrid", Fmt.WithAlpha(text, 0x18));
        var series = new[] { accent, accent2, Fmt.Hex(t.Success), Fmt.Hex(t.Warning), Fmt.Hex(t.Danger), Fmt.Hex(t.Info) };
        for (int i = 0; i < series.Length; i++) Set(res, $"Chart{i + 1}", series[i]);
        // Fixed colour palette for icons (navigation, settings sections, model capabilities): the same colour always means
        // the same thing in every theme; lighter tones on dark themes, deeper tones on light ones.
        foreach (var (name, onDark, onLight) in IconPalette)
        {
            var c = Fmt.Hex(dark ? onDark : onLight);
            Set(res, "Ico" + name, c);
            Set(res, "Ico" + name + "Soft", Fmt.WithAlpha(c, dark ? (byte)0x2E : (byte)0x24));
        }
        if (res["AppHeroGradient"] is LinearGradientBrush g && g.GradientStops.Count >= 2)
        {
            g.GradientStops[0].Color = accent;
            g.GradientStops[1].Color = accent2;
        }
        if (res["AppHeroGradientSoft"] is LinearGradientBrush gs && gs.GradientStops.Count >= 2)
        {
            gs.GradientStops[0].Color = Fmt.WithAlpha(accent, 0x40);
            gs.GradientStops[1].Color = Fmt.WithAlpha(accent2, 0x18);
        }

        // WinUI brushes for the current light/dark dictionary
        var probe = dark ? "D" : "L";
        foreach (var k in WinUiAccentKeys) Tint(res, k, probe, accent, accent != Fmt.Hex("#6366F1") || custom);
        foreach (var k in WinUiTextKeys) Tint(res, k, probe, text, custom);
        foreach (var k in WinUiMutedKeys) Tint(res, k, probe, muted, custom);
        foreach (var k in WinUiSurfaceKeys) Tint(res, k, probe, Fmt.Hex(t.Surface), custom);
        foreach (var k in WinUiControlKeys) Tint(res, k, probe, Fmt.Mix(Fmt.Hex(t.SurfaceAlt), text, 0.04), custom);

        Changed?.Invoke();
    }

    static double Lum(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;

    /// <summary>Icon colours as brushes Ico{Name} and Ico{Name}Soft: (name, on dark themes, on light themes).</summary>
    public static readonly (string Name, string OnDark, string OnLight)[] IconPalette =
    {
        ("Blue", "#60A5FA", "#2563EB"), ("Indigo", "#818CF8", "#4F46E5"), ("Violet", "#A78BFA", "#7C3AED"),
        ("Pink", "#F472B6", "#DB2777"), ("Red", "#F87171", "#DC2626"), ("Orange", "#FB923C", "#EA580C"),
        ("Amber", "#FBBF24", "#B45309"), ("Lime", "#A3E635", "#4D7C0F"), ("Green", "#34D399", "#059669"),
        ("Teal", "#2DD4BF", "#0D9488"), ("Cyan", "#22D3EE", "#0891B2"), ("Slate", "#94A3B8", "#475569"),
    };

    static void Set(ResourceDictionary res, string key, Color c)
    {
        if (res.TryGetValue(key, out var o) && o is SolidColorBrush b)
        {
            try { b.Color = c; return; } catch (UnauthorizedAccessException) { }
        }
        res[key] = new SolidColorBrush(c);
    }

    /// <summary>Retints a framework brush, remembering its original color so system themes can restore it.</summary>
    static void Tint(ResourceDictionary res, string key, string themeTag, Color c, bool apply)
    {
        foreach (var b in FindBrushes(res, key, themeTag == "D" ? "Dark" : "Light"))
        {
            var id = themeTag + key + b.GetHashCode();
            if (!Originals.ContainsKey(id)) Originals[id] = b.Color;
            // Some framework brushes are sealed system brushes (setting Color throws E_ACCESSDENIED): leave those alone.
            try { b.Color = apply ? c : Originals[id]; }
            catch (UnauthorizedAccessException) { }
            catch (System.Runtime.InteropServices.COMException) { }
        }
    }

    static IEnumerable<SolidColorBrush> FindBrushes(ResourceDictionary res, string key, string theme)
    {
        var seen = new HashSet<SolidColorBrush>();
        IEnumerable<ResourceDictionary> Walk(ResourceDictionary d)
        {
            yield return d;
            if (d.ThemeDictionaries.TryGetValue(theme, out var td) && td is ResourceDictionary t)
                foreach (var x in Walk(t)) yield return x;
            if (theme == "Dark" && d.ThemeDictionaries.TryGetValue("Default", out var dd) && dd is ResourceDictionary t2)
                foreach (var x in Walk(t2)) yield return x;
            foreach (var m in d.MergedDictionaries)
                foreach (var x in Walk(m)) yield return x;
        }
        foreach (var d in Walk(res))
        {
            object? o = null;
            try { if (d.ContainsKey(key)) o = d[key]; } catch { }
            if (o is SolidColorBrush b && seen.Add(b)) yield return b;
        }
    }
}
