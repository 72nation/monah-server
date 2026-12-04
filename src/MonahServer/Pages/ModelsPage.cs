using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MonahServer.Controls;
using MonahServer.Core;
using MonahServer.Services;

namespace MonahServer.Pages;

/// <summary>The model list (models.ini): status, load/unload, edit, duplicate, remove, add from file or Hugging Face.</summary>
public sealed class ModelsPage : UserControl
{
    readonly App _app = App.Current;
    readonly AdaptiveGrid _grid = Ui.Cards(380, 4);
    readonly InfoBar _info = new() { IsClosable = true };
    string _sig = "";

    public ModelsPage()
    {
        var (root, body, actions) = Ui.Page(Loc.T("nav.models"), Loc.T("models.subtitle"));
        actions.Children.Add(Ui.Btn(Loc.T("models.add"), "", () => _ = AddFromFileAsync(), true));
        actions.Children.Add(Ui.Btn(Loc.T("nav.hub"), "", () => _app.MainWindowRef?.Navigate("hub")));
        actions.Children.Add(Ui.Btn(Loc.T("models.globals"), "", () => _app.MainWindowRef?.Show(new ModelEditorPage(null, globals: true))));
        actions.Children.Add(Ui.Btn(Loc.T("models.editIni"), "", () => App.OpenUrl(_app.Presets.Path)));
        actions.Children.Add(Ui.Btn(Loc.T("models.reload"), "", async () =>
        {
            _app.Presets.Load();
            await _app.Router.GetModelsAsync(reload: true);
            await _app.RefreshModelsAsync();
            Notifier.Show(Loc.T("models.reloaded"), "", ToastKind.Success);
        }));
        body.Children.Add(_info);
        body.Children.Add(_grid);
        Content = root;
        Loaded += (_, _) => { _app.ModelsChanged += Render; _app.Presets.Load(); Render(); };
        Unloaded += (_, _) => _app.ModelsChanged -= Render;
    }

    void Render()
    {
        var running = _app.Server.State == ServerState.Running;
        var sig = running + string.Join("|", _app.Presets.Models.Select(p => p.Name + ":" + string.Join(",", p.Values.Select(v => v.Value)) + ":" + (_app.LastModels.FirstOrDefault(m => m.Id == p.Name)?.Status ?? "")));
        if (sig == _sig) return;
        _sig = sig;
        _info.IsOpen = !running;
        _info.Severity = InfoBarSeverity.Informational;
        _info.Title = Loc.T("models.serverOff");
        _info.Message = Loc.T("models.serverOffBody");
        _grid.Children.Clear();
        if (_app.Presets.Models.Count == 0)
        {
            var empty = Ui.Card(Ui.Col(12, Ui.H2(Loc.T("models.emptyTitle")), Ui.Muted(Loc.T("models.emptyBody")),
                Ui.Row(8, Ui.Btn(Loc.T("models.add"), "", () => _ = AddFromFileAsync(), true), Ui.Btn(Loc.T("nav.hub"), "", () => _app.MainWindowRef?.Navigate("hub")))));
            AdaptiveGrid.SetFullRow(empty, true);
            _grid.Children.Add(empty);
            return;
        }
        foreach (var p in _app.Presets.Models) _grid.Children.Add(Card(p, running));
    }

    Border Card(ModelPreset p, bool running)
    {
        var rm = _app.LastModels.FirstOrDefault(m => m.Id == p.Name);
        var st = rm?.Status ?? (running ? "unloaded" : "stopped");
        var name = p.Name;

        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var badge = new Border
        {
            Width = 44, Height = 44, CornerRadius = new CornerRadius(12), Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AppHeroGradient"],
            Child = new TextBlock { Text = name[..1].ToUpperInvariant(), FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = Ui.B("AppOnAccent"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        head.Children.Add(badge);
        var title = Ui.Col(2, Ui.Text(name, 17, "AppText", true, false), Ui.Muted(Path.GetFileName(p.ModelPath), 12));
        Grid.SetColumn(title, 1);
        head.Children.Add(title);
        var chip = Ui.StatusChip(st);
        Grid.SetColumn(chip, 2);
        head.Children.Add(chip);

        var chips = new List<UIElement>
        {
            Ui.Chip($"{Fmt.Ctx(p.ContextTokens)} ctx", "AppAccent", "AppAccentSoft", ""),
            Ui.Chip(Loc.F("models.slotsN", p.Parallel), "AppAccent2", "AppSurfaceAlt", ""),
            Ui.Chip("KV " + p.KvType, "AppTextMuted", "AppSurfaceAlt"),
        };
        var inputs = rm?.Inputs is { Length: > 0 } ins ? ins : p.MmprojPath != null ? new[] { "text", "image" } : new[] { "text" };
        foreach (var i in inputs) chips.Add(Ui.Chip(Loc.T("input." + i, i), "AppSuccess", "AppSuccessSoft"));
        if (rm?.Quant != null) chips.Add(Ui.Chip(rm.Quant, "AppTextMuted", "AppSurfaceAlt"));
        if (rm?.SizeBytes is long sz) chips.Add(Ui.Chip(Fmt.Bytes(sz), "AppTextMuted", "AppSurfaceAlt"));
        if (p.LoadOnStartup) chips.Add(Ui.Chip(Loc.T("models.autoload"), "AppWarning", "AppWarningSoft", ""));
        if (!File.Exists(p.ModelPath)) chips.Add(Ui.Chip(Loc.T("models.fileMissing"), "AppDanger", "AppDangerSoft", ""));

        var buttons = new VariableWrap { Spacing = 8 };
        if (st is "loaded" or "loading")
            buttons.Children.Add(Ui.Btn(Loc.T("models.unload"), "", () => _ = _app.UnloadModelAsync(name)));
        else
        {
            var load = Ui.Btn(Loc.T("models.load"), "", () => _ = _app.LoadModelAsync(name), true);
            load.IsEnabled = running;
            buttons.Children.Add(load);
        }
        buttons.Children.Add(Ui.Btn(Loc.T("common.edit"), "", () => _app.MainWindowRef?.Show(new ModelEditorPage(name))));
        buttons.Children.Add(Ui.IconBtn("", Loc.T("models.duplicate"), () => Duplicate(name)));
        buttons.Children.Add(Ui.IconBtn("", Loc.T("models.tryChat"), () => _app.MainWindowRef?.Show(new PlaygroundPage(name))));
        buttons.Children.Add(Ui.IconBtn("", Loc.T("common.remove"), () => _ = RemoveAsync(name)));

        var details = Ui.Col(4,
            Ui.Muted(p.ModelPath, 11),
            Ui.Muted(p.MmprojPath != null ? "mmproj: " + Path.GetFileName(p.MmprojPath) : Loc.T("models.noMmproj"), 11),
            Ui.Muted(Loc.F("models.sampling", p.Get("temp") ?? "—", p.Get("top-p") ?? "—", p.Get("top-k") ?? "—", p.Get("presence-penalty") ?? "0"), 11));
        return Ui.Card(Ui.Col(14, head, Ui.WrapPanel(6, chips), details, buttons));
    }

    void Duplicate(string name)
    {
        var src = _app.Presets.Find(name);
        if (src == null) return;
        var copy = src.Clone(ModelFactory.UniqueName(_app.Presets, name + "-copy"));
        copy.Set("load-on-startup", "false");
        _app.Presets.Models.Add(copy);
        _app.Presets.Save();
        _ = AfterChangeAsync();
        _app.MainWindowRef?.Show(new ModelEditorPage(copy.Name));
    }

    async Task RemoveAsync(string name)
    {
        if (!await Ui.ConfirmAsync(Loc.T("models.removeTitle"), Loc.F("models.removeBody", name), Loc.T("common.remove"), true)) return;
        if (_app.LastModels.FirstOrDefault(m => m.Id == name)?.Status is "loaded" or "loading") await _app.Router.UnloadAsync(name);
        _app.Presets.Models.RemoveAll(m => m.Name == name);
        _app.Presets.Save();
        await AfterChangeAsync();
        Notifier.Show(Loc.F("models.removed", name), Loc.T("models.filesKept"), ToastKind.Success);
    }

    async Task AfterChangeAsync()
    {
        await _app.Router.GetModelsAsync(reload: true);
        await _app.RefreshModelsAsync();
        _sig = "";
        Render();
    }

    async Task AddFromFileAsync()
    {
        var path = await Ui.PickFileAsync(".gguf");
        if (path == null) return;
        GgufInfo? info = null;
        try { info = GgufReader.Read(path); }
        catch (Exception ex) { await Ui.InfoAsync(Loc.T("models.readFailed"), ex.Message); return; }
        if (info.IsProjector) { await Ui.InfoAsync(Loc.T("models.isProjectorTitle"), Loc.T("models.isProjectorBody")); return; }
        var baseName = info.Basename ?? info.Name ?? Path.GetFileNameWithoutExtension(path);
        var name = ModelFactory.UniqueName(_app.Presets, baseName + (info.FileType != null ? "-" + info.FileType : ""));
        var preset = ModelFactory.FromGguf(name, path, ModelFactory.FindMmproj(path), info);
        _app.MainWindowRef?.Show(new ModelEditorPage(preset, info));
    }
}
