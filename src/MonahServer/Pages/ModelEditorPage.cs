using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MonahServer.Controls;
using MonahServer.Core;
using MonahServer.Services;

namespace MonahServer.Pages;

/// <summary>
/// Full model form generated from <see cref="ModelOptions"/>: every llama-server option a preset can hold,
/// grouped in expanders, with GGUF auto-detection. Also edits the [*] globals that apply to every model.
/// </summary>
public sealed class ModelEditorPage : UserControl
{
    readonly App _app = App.Current;
    readonly ModelPreset _preset;
    readonly bool _isNew, _globals;
    readonly string _originalName;
    readonly TextBox _name = new();
    readonly TextBox _other = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas") };
    readonly Dictionary<string, Func<string?>> _getters = new();
    readonly Dictionary<string, Action<string?>> _setters = new();
    readonly StackPanel _ggufInfo = new() { Spacing = 6 };
    readonly InfoBar _error = new() { Severity = InfoBarSeverity.Error, IsClosable = true };

    public ModelEditorPage(string? name, bool globals = false)
        : this(globals ? App.Current.Presets.Globals : App.Current.Presets.Find(name ?? "") ?? new ModelPreset { Name = name ?? "" }, null, isNew: false, globals) { }

    public ModelEditorPage(ModelPreset preset, GgufInfo? info) : this(preset, info, isNew: true, false) { }

    ModelEditorPage(ModelPreset preset, GgufInfo? info, bool isNew, bool globals)
    {
        _preset = preset;
        _isNew = isNew;
        _globals = globals;
        _originalName = preset.Name;
        var title = globals ? Loc.T("editor.globalsTitle") : isNew ? Loc.T("editor.newTitle") : Loc.F("editor.editTitle", preset.Name);
        var (root, body, actions) = Ui.Page(title, globals ? Loc.T("editor.globalsSub") : Loc.T("editor.sub"));
        actions.Children.Add(Ui.Btn(Loc.T("common.save"), "", () => _ = SaveAsync(false), true));
        if (!globals) actions.Children.Add(Ui.Btn(Loc.T("editor.saveLoad"), "", () => _ = SaveAsync(true)));
        actions.Children.Add(Ui.Btn(Loc.T("common.cancel"), "", () => _app.MainWindowRef?.Navigate("models", force: true)));
        body.Children.Add(_error);
        Content = root;

        // identity + quick essentials
        var top = Ui.Cards(320, 4);
        if (!globals)
        {
            _name.Text = preset.Name;
            top.Children.Add(Ui.Card(Ui.Field(Loc.T("editor.id"), _name, Loc.T("editor.idHelp"))));
        }
        body.Children.Add(top);

        // GGUF info card
        if (!globals)
        {
            var infoCard = Ui.Card(Ui.Col(10, Ui.Label(Loc.T("editor.detected")), _ggufInfo));
            AdaptiveGrid.SetSpan(infoCard, 2);
            top.Children.Add(infoCard);
            ShowInfo(info ?? TryRead(preset.ModelPath));
        }

        // groups
        foreach (var g in ModelOptions.Groups)
        {
            var opts = ModelOptions.All.Where(o => o.Group == g && !(globals && o.Key is "model" or "mmproj" or "alias" or "load-on-startup")).ToList();
            if (opts.Count == 0) continue;
            var grid = Ui.Cards(280, 4, 14);
            foreach (var o in opts) grid.Children.Add(FieldFor(o));
            var exp = new Expander
            {
                Header = Ui.Row(10, Ui.Icon(GroupGlyph(g), 16, "AppAccent"), Ui.Col(0, Ui.Text(Loc.T("group." + g), 15, "AppText", true), Ui.Muted(Loc.T("group." + g + ".desc"), 12))),
                Content = grid,
                IsExpanded = g is ModelOptions.GModel or ModelOptions.GContext,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            body.Children.Add(exp);
        }

        // other options
        var known = new HashSet<string>(ModelOptions.All.Select(o => o.Key));
        _other.Text = string.Join(Environment.NewLine, preset.Values.Where(kv => !known.Contains(ModelOptions.Canonical(kv.Key))).Select(kv => $"{kv.Key} = {kv.Value}"));
        body.Children.Add(Ui.Card(Ui.Field(Loc.T("editor.other"), _other, Loc.T("editor.otherHelp"))));

        foreach (var o in ModelOptions.All) if (_setters.TryGetValue(o.Key, out var set)) set(preset.Get(o.Key));
    }

    static string GroupGlyph(string g) => g switch
    {
        ModelOptions.GModel => "", ModelOptions.GContext => "", ModelOptions.GHardware => "", ModelOptions.GSampling => "",
        ModelOptions.GReasoning => "", ModelOptions.GMultimodal => "", ModelOptions.GServer => "", ModelOptions.GSpec => "", _ => "",
    };

    static GgufInfo? TryRead(string path)
    {
        try { return File.Exists(path) ? GgufReader.Read(path) : null; } catch { return null; }
    }

    void ShowInfo(GgufInfo? i)
    {
        _ggufInfo.Children.Clear();
        if (i == null) { _ggufInfo.Children.Add(Ui.Muted(Loc.T("editor.noInfo"))); return; }
        var chips = new List<UIElement>
        {
            Ui.Chip(i.Architecture, "AppAccent", "AppAccentSoft"),
            Ui.Chip(Loc.F("editor.trained", Fmt.Ctx(i.ContextLength)), "AppAccent2", "AppSurfaceAlt"),
            Ui.Chip(Fmt.Bytes(i.TotalBytes), "AppTextMuted", "AppSurfaceAlt"),
            Ui.Chip(Loc.F("editor.layers", i.BlockCount), "AppTextMuted", "AppSurfaceAlt"),
        };
        if (i.FileType != null) chips.Add(Ui.Chip(i.FileType, "AppTextMuted", "AppSurfaceAlt"));
        if (i.SizeLabel != null) chips.Add(Ui.Chip(i.SizeLabel, "AppTextMuted", "AppSurfaceAlt"));
        if (i.IsMoe) chips.Add(Ui.Chip(Loc.F("editor.moe", i.ExpertCount ?? 0, i.ExpertUsed ?? 0), "AppWarning", "AppWarningSoft"));
        if (i.SplitCount > 1) chips.Add(Ui.Chip(Loc.F("editor.parts", i.SplitCount), "AppTextMuted", "AppSurfaceAlt"));
        if (i.ThinkingTemplate) chips.Add(Ui.Chip(Loc.T("editor.thinking"), "AppSuccess", "AppSuccessSoft"));
        _ggufInfo.Children.Add(Ui.Text(i.Name ?? Path.GetFileName(i.Path), 15, "AppText", true));
        _ggufInfo.Children.Add(Ui.WrapPanel(6, chips));
        _ggufInfo.Children.Add(Ui.Muted(Loc.F("editor.ctxHint", Fmt.Ctx(i.ContextLength)), 12));
    }

    FrameworkElement FieldFor(ModelOption o)
    {
        string label = Loc.T("opt." + o.Key, o.Label);
        string help = Loc.T("opt." + o.Key + ".help", o.Help) + (o.Default != null ? "  " + Loc.F("editor.default", o.Default) : "");
        FrameworkElement control;
        switch (o.Kind)
        {
            case OptKind.Bool:
            case OptKind.Choice:
            {
                var items = new List<(string, string)> { ("", Loc.T("editor.unset")) };
                if (o.Kind == OptKind.Bool) { items.Add(("true", Loc.T("common.on"))); items.Add(("false", Loc.T("common.off"))); }
                else items.AddRange(o.Choices!.Select(c => (c, c)));
                var cb = Ui.Combo(items, "");
                _getters[o.Key] = () => Ui.ComboValue(cb) is { Length: > 0 } v ? v : null;
                _setters[o.Key] = v =>
                {
                    var hit = cb.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == (v ?? "").ToLowerInvariant());
                    if (hit == null && v != null) { hit = new ComboBoxItem { Content = v, Tag = v }; cb.Items.Add(hit); }
                    cb.SelectedItem = hit ?? cb.Items[0];
                };
                control = cb;
                break;
            }
            case OptKind.Int:
            case OptKind.Number:
            case OptKind.Size:
            {
                var nb = new NumberBox { Minimum = o.Min, Maximum = o.Max > 0 ? o.Max : double.MaxValue, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, Value = double.NaN, PlaceholderText = o.Default ?? Loc.T("editor.unset"), SmallChange = o.Kind == OptKind.Number ? 0.05 : 1 };
                nb.NumberFormatter = new Windows.Globalization.NumberFormatting.DecimalFormatter { FractionDigits = o.Kind == OptKind.Number ? 2 : 0, IsGrouped = o.Kind == OptKind.Size, NumberRounder = o.Kind == OptKind.Number ? new Windows.Globalization.NumberFormatting.IncrementNumberRounder { Increment = 0.01 } : new Windows.Globalization.NumberFormatting.IncrementNumberRounder { Increment = 1 } };
                _getters[o.Key] = () => double.IsNaN(nb.Value) ? null : nb.Value.ToString(o.Kind == OptKind.Number ? "0.###" : "0", CultureInfo.InvariantCulture);
                _setters[o.Key] = v => nb.Value = double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN;
                if (o.Kind == OptKind.Size)
                {
                    var presets = new VariableWrap { Spacing = 6 };
                    foreach (var (lbl, val) in new[] { ("32K", 32768), ("128K", 131072), ("256K", 262144), ("512K", 524288), ("1M", 1048576) })
                    {
                        var b = new Button { Content = lbl, Padding = new Thickness(8, 2, 8, 2), FontSize = 12 };
                        b.Click += (_, _) => nb.Value = val;
                        presets.Children.Add(b);
                    }
                    control = Ui.Col(6, nb, presets);
                }
                else control = nb;
                break;
            }
            case OptKind.File:
            {
                var (row, box) = Ui.PathBox("", false, ".gguf", ".jinja", "*");
                if (o.Key == "model") box.TextChanged += (_, _) => { if (File.Exists(box.Text)) ShowInfo(TryRead(box.Text)); };
                box.PlaceholderText = o.Placeholder ?? "";
                _getters[o.Key] = () => box.Text.Trim().Trim('"') is { Length: > 0 } v ? v : null;
                _setters[o.Key] = v => box.Text = v ?? "";
                control = row;
                break;
            }
            default:
            {
                var tb = new TextBox { PlaceholderText = o.Placeholder ?? o.Default ?? "" };
                _getters[o.Key] = () => tb.Text.Trim() is { Length: > 0 } v ? v : null;
                _setters[o.Key] = v => tb.Text = v ?? "";
                control = tb;
                break;
            }
        }
        var f = Ui.Field(label, control, help);
        if (o.Key == "parallel") f.Children.Insert(1, Ui.Chip(Loc.T("editor.concurrency"), "AppAccent2", "AppSurfaceAlt", ""));
        return Ui.Card(f, 14, "AppSurfaceAlt");
    }

    async Task SaveAsync(bool load)
    {
        _error.IsOpen = false;
        var name = _globals ? "*" : ModelFactory.SafeName(_name.Text.Trim());
        if (!_globals)
        {
            if (name.Length == 0) { Fail(Loc.T("editor.errName")); return; }
            var clash = _app.Presets.Find(name);
            if (clash != null && !ReferenceEquals(clash, _preset)) { Fail(Loc.F("editor.errExists", name)); return; }
            var model = _getters["model"]();
            if (string.IsNullOrEmpty(model) || !File.Exists(model)) { Fail(Loc.T("editor.errModel")); return; }
            if (_getters["fit"]() == "on" && (_getters["n-gpu-layers"]() != null || _getters["override-tensor"]() != null))
            { Fail(Loc.T("editor.errFit")); return; }
        }

        var p = _preset;
        var order = new List<KeyValuePair<string, string>>();
        foreach (var o in ModelOptions.All)
            if (_getters.TryGetValue(o.Key, out var get) && get() is string v) order.Add(new(o.Key, v));
        foreach (var line in _other.Text.Split('\n'))
        {
            var t = line.Trim();
            if (t.Length == 0 || t.StartsWith(';') || t.StartsWith('#')) continue;
            int eq = t.IndexOf('=');
            if (eq <= 0) { Fail(Loc.F("editor.errLine", t)); return; }
            order.Add(new(t[..eq].Trim(), t[(eq + 1)..].Trim()));
        }
        p.Values.Clear();
        p.Values.AddRange(order);
        if (!_globals)
        {
            p.Name = name;
            if (_isNew && _app.Presets.Find(name) == null) _app.Presets.Models.Add(p);
            if (!_isNew && _originalName != name && _app.LastModels.FirstOrDefault(m => m.Id == _originalName)?.Status is "loaded" or "loading")
                await _app.Router.UnloadAsync(_originalName);
        }
        try { _app.Presets.Save(); }
        catch (Exception ex) { Fail(ex.Message); return; }

        AppLog.Info("models", _globals ? "Global model options saved" : $"Model '{name}' saved");
        bool wasLoaded = !_globals && _app.LastModels.FirstOrDefault(m => m.Id == name)?.Status is "loaded";
        if (_globals)
        {
            Notifier.Show(Loc.T("editor.savedGlobals"), Loc.T("editor.restartNeeded"), ToastKind.Success);
            if (await Ui.ConfirmAsync(Loc.T("editor.restartTitle"), Loc.T("editor.restartBody"), Loc.T("server.restart"))) await _app.Server.RestartAsync();
        }
        else
        {
            await _app.Router.GetModelsAsync(reload: true);
            if (wasLoaded && await Ui.ConfirmAsync(Loc.T("editor.reloadTitle"), Loc.F("editor.reloadBody", name), Loc.T("editor.reloadNow")))
            {
                await _app.Router.UnloadAsync(name);
                load = true;
            }
            Notifier.Show(Loc.F("editor.saved", name), "", ToastKind.Success);
            if (load) _ = _app.LoadModelAsync(name);
        }
        await _app.RefreshModelsAsync();
        _app.MainWindowRef?.Navigate("models", force: true);
    }

    void Fail(string msg)
    {
        _error.Title = Loc.T("editor.errTitle");
        _error.Message = msg;
        _error.IsOpen = true;
    }
}
