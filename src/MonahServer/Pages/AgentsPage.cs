using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MonahServer.Controls;
using MonahServer.Core;
using MonahServer.Services;

namespace MonahServer.Pages;

/// <summary>One-click setup of coding agents (opencode, Codex, pi, Claude Code, Continue) and manual guides for the rest.</summary>
public sealed class AgentsPage : UserControl
{
    readonly StackPanel _models = new() { Spacing = 2 };
    readonly List<CheckBox> _modelBoxes = new();
    readonly ToggleSwitch _public;
    readonly AdaptiveGrid _grid = Ui.Cards(360, 3);

    public AgentsPage()
    {
        var (root, body, actions) = Ui.Page(Loc.T("nav.agents"), Loc.T("agents.subtitle"));
        actions.Children.Add(Ui.Btn(Loc.T("agents.backups"), "", () => { Directory.CreateDirectory(Path.Combine(Paths.AgentsDir, "backups")); App.OpenUrl(Path.Combine(Paths.AgentsDir, "backups")); }));
        Content = root;
        _public = Ui.Toggle(ConfigStore.Current.Agents.UsePublicUrl, v => { ConfigStore.Current.Agents.UsePublicUrl = v; ConfigStore.Save(); Render(); });
        var opts = Ui.Cards(320, 2);
        opts.Children.Add(Ui.Card(Ui.Col(10, Ui.Label(Loc.T("agents.models")), Ui.Muted(Loc.T("agents.modelsHelp"), 12), _models)));
        opts.Children.Add(Ui.Card(Ui.Col(6, Ui.Label(Loc.T("agents.endpoint")), Ui.SettingRow(Loc.T("agents.usePublic"), Loc.T("agents.usePublicHelp"), _public), Ui.Muted(Loc.T("agents.keysNote"), 12))));
        body.Children.Add(opts);
        body.Children.Add(_grid);
        Loaded += (_, _) =>
        {
            _models.Children.Clear();
            _modelBoxes.Clear();
            foreach (var p in App.Current.Presets.Models)
            {
                var cb = new CheckBox { Content = $"{p.Name}  ·  {Fmt.Ctx(p.ContextTokens)}", Tag = p.Name, IsChecked = true };
                _modelBoxes.Add(cb);
                _models.Children.Add(cb);
            }
            if (_modelBoxes.Count == 0) _models.Children.Add(Ui.Muted(Loc.T("models.none")));
            Render();
        };
    }

    List<AgentModel> SelectedModels()
    {
        var list = new List<AgentModel>();
        foreach (var cb in _modelBoxes.Where(b => b.IsChecked == true))
        {
            var p = App.Current.Presets.Find((string)cb.Tag);
            if (p == null) continue;
            var rm = App.Current.LastModels.FirstOrDefault(m => m.Id == p.Name);
            var inputs = rm?.Inputs is { Length: > 0 } i ? i : p.MmprojPath != null ? new[] { "text", "image" } : new[] { "text" };
            long ctx = p.ContextTokens > 0 ? p.ContextTokens / Math.Max(1, p.Get("kv-unified") == "true" ? 1 : p.Parallel) : rm?.Context ?? 131072;
            list.Add(new AgentModel(p.Name, ctx, inputs));
        }
        return list;
    }

    void Render()
    {
        _grid.Children.Clear();
        var url = AgentConfigurator.BaseUrl(ConfigStore.Current.Agents.UsePublicUrl);
        foreach (var t in AgentConfigurator.Targets)
        {
            bool found = t.Detect();
            var head = new Grid { ColumnSpacing = 12 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.Children.Add(new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(10), Background = Ui.B(Ui.GlyphColor(t.Glyph) + "Soft"), Child = Ui.Icon(t.Glyph, 18) });
            var title = Ui.Col(2, Ui.Text(t.Name, 16, "AppText", true), Ui.Muted(t.Automatic ? Loc.T("agents.auto") : Loc.T("agents.manual"), 12));
            Grid.SetColumn(title, 1);
            head.Children.Add(title);
            var chip = found ? Ui.Chip(Loc.T("agents.found"), "AppSuccess", "AppSuccessSoft", "") : Ui.Chip(Loc.T("agents.notFound"), "AppTextMuted", "AppSurfaceAlt");
            Grid.SetColumn(chip, 2);
            head.Children.Add(chip);
            var col = Ui.Col(12, head, Ui.Muted(Loc.T("agent." + t.Id + ".desc", t.Description), 13));
            if (found && t.FoundAt() is { Length: > 0 } where) col.Children.Add(Ui.Muted(Loc.F("agents.foundAt", where), 11));
            if (t.Automatic)
            {
                col.Children.Add(Ui.Muted(t.ConfigPath(), 11));
                if (ConfigStore.Current.Agents.LastConfigured.TryGetValue(t.Id, out var when))
                    col.Children.Add(Ui.Chip(Loc.F("agents.lastDone", when.ToString("g")), "AppAccent", "AppAccentSoft", ""));
                var status = Ui.Muted("", 12);
                var target = t;
                var btn = Ui.Btn(found ? Loc.T("agents.configure") : Loc.T("agents.configureAnyway"), "", async () =>
                {
                    var models = SelectedModels();
                    if (!await Ui.ConfirmAsync(Loc.F("agents.confirmTitle", target.Name), Loc.F("agents.confirmBody", target.Name, string.Join(", ", models.Select(m => m.Id)), url, target.ConfigPath()), Loc.T("agents.configure"))) return;
                    try
                    {
                        status.Text = await AgentConfigurator.ConfigureAsync(target, models, ConfigStore.Current.Agents.UsePublicUrl);
                        status.Foreground = Ui.B("AppSuccess");
                    }
                    catch (Exception ex) { status.Text = ex.Message; status.Foreground = Ui.B("AppDanger"); }
                }, found);
                var actionsRow = new VariableWrap { Spacing = 8, Children = { btn, Ui.Btn(Loc.T("agents.openConfig"), "", () => App.OpenInEditor(target.ConfigPath())) } };
                foreach (var other in target.OtherFiles())
                    actionsRow.Children.Add(Ui.Btn(Loc.F("agents.openFile", Path.GetFileName(other)), "", () => App.OpenInEditor(other)));
                col.Children.Add(actionsRow);
                col.Children.Add(status);
            }
            else
            {
                var manualUrl = t.Id == "cursor" ? ConfigStore.Current.Network.PublicUrl : url;
                var model = SelectedModels().FirstOrDefault()?.Id ?? "monah";
                Grid Copy(string label, string value)
                {
                    var g = new Grid { ColumnSpacing = 6 };
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    g.Children.Add(Ui.Col(0, Ui.Muted(label, 11), Ui.Text(value, 13, "AppText", true, false)));
                    var b = Ui.IconBtn("", Loc.T("common.copy"), () => { App.CopyText(value); Notifier.Show(Loc.T("common.copied"), value, ToastKind.Success); });
                    Grid.SetColumn(b, 1);
                    g.Children.Add(b);
                    return g;
                }
                col.Children.Add(Copy(Loc.T("agents.baseUrl"), manualUrl));
                col.Children.Add(Copy(Loc.T("agents.modelId"), model));
                var target = t;
                col.Children.Add(Ui.Btn(Loc.F("agents.makeKey", t.Name), "", async () =>
                {
                    var key = AgentConfigurator.KeyFor(target.Id, target.Name);
                    await Ui.ShowKeyOnceAsync(Loc.F("users.keyFor", target.Name), key, Loc.T("users.keyOnceBody"));
                }, true));
                if (t.Id == "generic")
                {
                    var snippet = new TextBox { Text = AgentConfigurator.GenericSnippet(url, model), IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 12 };
                    ScrollViewer.SetHorizontalScrollBarVisibility(snippet, ScrollBarVisibility.Auto);
                    col.Children.Add(snippet);
                }
            }
            _grid.Children.Add(Ui.Card(col));
        }
    }
}
