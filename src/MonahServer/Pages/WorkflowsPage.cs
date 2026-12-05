using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using MonahServer.Controls;
using MonahServer.Core;
using MonahServer.Services;
using MonahServer.Services.Comfy;

namespace MonahServer.Pages;

/// <summary>
/// ComfyUI workflows: the ones served through the API (model id → workflow) with their model files and a test run,
/// and the ComfyUI template library by type (image, edit, 3D, video, audio) to serve more with one click.
/// </summary>
public sealed class WorkflowsPage : UserControl
{
    /// <summary>Task filters shown in the menu and on the page.</summary>
    public static readonly string[] Tasks = { "all", "image", "edit", "3d", "video", "audio" };

    string _task;
    string _query = "";
    readonly TextBlock _status = Ui.Muted(Loc.T("dash.testing"), 13);
    readonly TextBlock _activity = Ui.Text("", 13, "AppAccent");
    readonly StackPanel _served = new() { Spacing = 10 };
    readonly StackPanel _library = new() { Spacing = 10 };
    readonly Action _onComfy;
    readonly Action<HfDownload> _onDl;
    List<ComfyTemplate> _templates = new();
    readonly Dictionary<string, TextBlock> _modelState = new();

    static ImageGenConfig Cfg => ConfigStore.Current.Integrations.ImageGen;

    public WorkflowsPage(string task = "all")
    {
        _task = Tasks.Contains(task) ? task : "all";
        var (root, body, actions) = Ui.Page(Loc.T("nav.workflows") + (_task == "all" ? "" : " · " + Loc.T("wf.task." + _task)), Loc.T("wf.subtitle"));
        actions.Children.Add(Ui.Btn(Loc.T("wf.addFile"), "", async () => await AddFileAsync()));
        actions.Children.Add(Ui.Btn(Loc.T("comfy.open"), "", () => App.OpenUrl(ComfyService.BaseUrl)));
        actions.Children.Add(Ui.Btn(Loc.T("common.refresh"), "", async () => await LoadAsync(true), true));
        Content = root;

        var filter = Ui.Combo(Tasks.Select(t => (t, Loc.T("wf.task." + t))), _task);
        filter.SelectionChanged += (_, _) => { _task = Ui.ComboValue(filter); RenderServed(); RenderLibrary(); };
        var search = new TextBox { PlaceholderText = Loc.T("wf.search"), MinWidth = 220 };
        search.TextChanged += (_, _) => { _query = search.Text.Trim(); RenderLibrary(); };
        var hideApi = new ToggleSwitch { IsOn = Cfg.HideApiTemplates, OnContent = Loc.T("wf.hideApi"), OffContent = Loc.T("wf.hideApi") };
        hideApi.Toggled += (_, _) => { Cfg.HideApiTemplates = hideApi.IsOn; ConfigStore.Save(); RenderLibrary(); };

        body.Children.Add(Ui.Card(Ui.Col(6, _status, _activity, Ui.Muted(Loc.T("wf.autoNote"), 12))));
        body.Children.Add(Ui.H2(Loc.T("wf.served")));
        body.Children.Add(Ui.Muted(Loc.T("wf.servedDesc"), 13));
        body.Children.Add(_served);
        body.Children.Add(Ui.H2(Loc.T("wf.library")));
        body.Children.Add(new VariableWrap { Spacing = 10, Children = { filter, search, hideApi } });
        body.Children.Add(new ScrollViewer { Content = _library, MaxHeight = 1100, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 12, 0) });

        _onComfy = () => DispatcherQueue.TryEnqueue(() => _activity.Text = ComfyService.Activity ?? "");
        _onDl = d => DispatcherQueue.TryEnqueue(() =>
        {
            if (d.Kind != "comfy") return;
            foreach (var (name, tb) in _modelState)
                if (d.Title.EndsWith(" · " + name, StringComparison.Ordinal)) tb.Text = d.State == "downloading" ? $"{d.Fraction:P0} · {Fmt.Rate(d.Speed)}" : Loc.T("hub.state." + d.State, d.State);
        });
        Loaded += async (_, _) => { ComfyService.Changed += _onComfy; HuggingFace.Progress += _onDl; await LoadAsync(false); };
        Unloaded += (_, _) => { ComfyService.Changed -= _onComfy; HuggingFace.Progress -= _onDl; };
        RenderServed();
    }

    async Task LoadAsync(bool refresh)
    {
        _status.Text = Loc.T("dash.testing");
        _status.Text = await ComfyService.DescribeAsync();
        _activity.Text = ComfyService.Activity ?? "";
        try
        {
            _templates = await ComfyService.TemplatesAsync(CancellationToken.None, refresh);
        }
        catch (Exception ex)
        {
            _templates = new();
            _library.Children.Clear();
            _library.Children.Add(Ui.Muted(ex.Message, 13));
            return;
        }
        RenderServed();
        RenderLibrary();
    }

    // ------------------------------------------------------------------ served

    void RenderServed()
    {
        _served.Children.Clear();
        _modelState.Clear();
        var list = Cfg.Workflows.Where(w => _task == "all" || w.Task == _task).ToList();
        if (list.Count == 0) { _served.Children.Add(Ui.Muted(Loc.T("wf.noneServed"), 13)); return; }
        var grid = Ui.Cards(380, 3, 12);
        grid.EqualRowHeights = false;
        foreach (var w in list) grid.Children.Add(ServedCard(w));
        _served.Children.Add(grid);
    }

    Border ServedCard(ComfyWorkflowConfig w)
    {
        var state = Ui.Muted(Loc.T("wf.checking"), 12);
        var models = new StackPanel { Spacing = 4 };
        var enabled = new ToggleSwitch { IsOn = w.Enabled, OnContent = Loc.T("wf.serving"), OffContent = Loc.T("wf.notServing") };
        enabled.Toggled += (_, _) => { w.Enabled = enabled.IsOn; ConfigStore.Save(); };
        var id = new TextBox { Text = w.Id, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"), FlowDirection = FlowDirection.LeftToRight };
        id.LostFocus += (_, _) =>
        {
            var v = ModelFactory.SafeName(id.Text.Trim());
            if (v.Length == 0 || Cfg.Workflows.Any(x => x != w && x.Id.Equals(v, StringComparison.OrdinalIgnoreCase))) { id.Text = w.Id; return; }
            w.Id = v; id.Text = v; ConfigStore.Save();
        };
        var steps = Ui.Number(w.Steps, 0, 200);
        steps.ValueChanged += (_, _) => { w.Steps = double.IsNaN(steps.Value) ? 0 : (int)steps.Value; ConfigStore.Save(); };
        var task = Ui.Combo(Tasks.Skip(1).Select(t => (t, Loc.T("wf.task." + t))), w.Task);
        task.SelectionChanged += (_, _) => { w.Task = Ui.ComboValue(task); ConfigStore.Save(); };

        var download = Ui.Btn(Loc.T("wf.downloadModels"), "", async () =>
        {
            try
            {
                var wf = await ComfyService.LoadWorkflowAsync(w, CancellationToken.None);
                var st = await ComfyService.ModelStatusAsync(wf, CancellationToken.None);
                var dls = await ComfyService.DownloadMissingAsync(w.Title, st, CancellationToken.None);
                Notifier.Show(Loc.T("wf.downloadStarted"), Loc.F("wf.downloadCount", dls.Count), ToastKind.Info);
            }
            catch (Exception ex) { Notifier.Show(Loc.T("hub.failed"), ex.Message, ToastKind.Error); }
        });
        download.Visibility = Visibility.Collapsed;
        var test = Ui.Btn(Loc.T("wf.test"), "", () => _ = TestAsync(w), true);
        var remove = Ui.Btn(Loc.T("common.delete"), "", async () =>
        {
            if (!await Ui.ConfirmAsync(Loc.T("wf.removeTitle"), Loc.F("wf.removeBody", w.Id), Loc.T("common.delete"), true)) return;
            Cfg.Workflows.Remove(w);
            ConfigStore.Save();
            RenderServed();
            RenderLibrary();
        });
        _ = Task.Run(async () =>
        {
            try
            {
                var wf = await ComfyService.LoadWorkflowAsync(w, CancellationToken.None);
                var st = await ComfyService.ModelStatusAsync(wf, CancellationToken.None);
                DispatcherQueue.TryEnqueue(() =>
                {
                    int missing = st.Count(x => !x.Present);
                    state.Text = st.Count == 0 ? Loc.T("wf.noModelList") : missing == 0 ? Loc.T("wf.ready") : Loc.F("wf.missing", missing, st.Count);
                    state.Foreground = Ui.B(missing == 0 ? "AppSuccess" : "AppWarning");
                    download.Visibility = missing > 0 ? Visibility.Visible : Visibility.Collapsed;
                    foreach (var m in st)
                    {
                        var tb = Ui.Muted(m.Present ? Loc.T("wf.present") : Loc.T("wf.absent"), 11);
                        tb.Foreground = Ui.B(m.Present ? "AppSuccess" : "AppWarning");
                        _modelState[m.Ref.Name] = tb;
                        models.Children.Add(Ui.Row(8, Ui.Icon(m.Present ? "" : "", 12, m.Present ? "AppSuccess" : "AppWarning"), Ui.Text($"{m.Ref.Directory}/{m.Ref.Name}", 11, "AppTextMuted"), tb));
                    }
                });
            }
            catch (Exception ex) { DispatcherQueue.TryEnqueue(() => { state.Text = ex.Message; state.Foreground = Ui.B("AppDanger"); }); }
        });
        var src = w.File.Length > 0 ? w.File : Loc.F("wf.template", w.Template);
        return Ui.Card(Ui.Col(8,
            Ui.Row(8, Ui.Text(w.Title.Length > 0 ? w.Title : w.Id, 15, "AppText", true), Ui.Chip(Loc.T("wf.task." + w.Task))),
            Ui.Muted(src, 12), state, models,
            Ui.Field(Loc.T("wf.modelId"), id, Loc.T("wf.modelIdHelp")),
            Ui.Cards(150, 2, 8).With(Ui.Field(Loc.T("wf.taskLabel"), task), Ui.Field(Loc.T("integ.steps"), steps, Loc.T("wf.stepsHelp"))),
            enabled, new VariableWrap { Spacing = 8, Children = { test, download, remove } }));
    }

    // ------------------------------------------------------------------ library

    void RenderLibrary()
    {
        _library.Children.Clear();
        if (_templates.Count == 0) { _library.Children.Add(Ui.Muted(Loc.T("wf.noTemplates"), 13)); return; }
        var list = _templates.Where(t => (_task == "all" || t.Task == _task) && (!Cfg.HideApiTemplates || !t.Api) &&
            (_query.Length == 0 || t.Title.Contains(_query, StringComparison.OrdinalIgnoreCase) || t.Name.Contains(_query, StringComparison.OrdinalIgnoreCase) || t.Tags.Any(x => x.Contains(_query, StringComparison.OrdinalIgnoreCase)) || t.Models.Any(x => x.Contains(_query, StringComparison.OrdinalIgnoreCase))))
            .ToList();
        _library.Children.Add(Ui.Muted(Loc.F("wf.count", list.Count), 12));
        var grid = Ui.Cards(280, 5, 12);
        grid.EqualRowHeights = false;
        foreach (var t in list.Take(240)) grid.Children.Add(TemplateCard(t));
        _library.Children.Add(grid);
    }

    Border TemplateCard(ComfyTemplate t)
    {
        var served = Cfg.Workflows.FirstOrDefault(w => w.Template == t.Name);
        var thumb = new Image { Height = 120, Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Stretch };
        try { thumb.Source = new BitmapImage(new Uri($"{ComfyService.BaseUrl}/templates/{Uri.EscapeDataString(t.Name)}-1.webp")); } catch { }
        var chips = new VariableWrap { Spacing = 6, Children = { Ui.Chip(Loc.T("wf.task." + t.Task)) } };
        if (t.Size > 0) chips.Children.Add(Ui.Chip(Fmt.Bytes(t.Size), "AppTextMuted", "AppSurfaceAlt"));
        if (t.Api) chips.Children.Add(Ui.Chip(Loc.T("wf.api"), "AppWarning", "AppWarningSoft"));
        FrameworkElement action = served != null
            ? Ui.Chip(Loc.F("wf.servedAs", served.Id), "AppSuccess", "AppSuccessSoft", "")
            : Ui.Btn(Loc.T("wf.serve"), "", () => Serve(t), true);
        var desc = Ui.Muted(t.Description, 12);
        desc.MaxLines = 3;
        desc.TextTrimming = TextTrimming.CharacterEllipsis;
        return Ui.Card(Ui.Col(8, new Border { CornerRadius = new CornerRadius(8), Child = thumb, Background = Ui.B("AppSurfaceAlt") },
            Ui.Text(t.Title, 14, "AppText", true), desc, chips, action), 12);
    }

    void Serve(ComfyTemplate t)
    {
        var baseId = ModelFactory.SafeName(System.Text.RegularExpressions.Regex.Replace(t.Name, "^(image|video|audio|3d|api)_", "").Replace('_', '-'));
        var id = baseId;
        for (int i = 2; Cfg.Workflows.Any(w => w.Id.Equals(id, StringComparison.OrdinalIgnoreCase)); i++) id = $"{baseId}-{i}";
        Cfg.Workflows.Add(new ComfyWorkflowConfig { Id = id, Title = t.Title, Template = t.Name, Task = t.Task });
        ConfigStore.Save();
        Notifier.Show(Loc.T("wf.added"), Loc.F("wf.addedBody", t.Title, id), ToastKind.Success);
        RenderServed();
        RenderLibrary();
    }

    async Task AddFileAsync()
    {
        var f = await Ui.PickFileAsync(".json");
        if (f == null) return;
        try
        {
            var wf = JsonNode.Parse(await File.ReadAllTextAsync(f))!.AsObject();
            var info = await ComfyService.ObjectInfoAsync(CancellationToken.None);
            var api = ComfyGraph.ToApi(wf, info);
            ComfyGraph.ResetCache();
            var slots = ComfyGraph.FindSlots(api);
            var dest = Path.Combine(Paths.WorkflowsDir, Path.GetFileName(f));
            Directory.CreateDirectory(Paths.WorkflowsDir);
            if (!Path.GetFullPath(f).Equals(Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase)) File.Copy(f, dest, true);
            var id = ModelFactory.SafeName(Path.GetFileNameWithoutExtension(f));
            for (int i = 2; Cfg.Workflows.Any(w => w.Id.Equals(id, StringComparison.OrdinalIgnoreCase)); i++) id = ModelFactory.SafeName(Path.GetFileNameWithoutExtension(f)) + "-" + i;
            Cfg.Workflows.Add(new ComfyWorkflowConfig { Id = id, Title = Path.GetFileNameWithoutExtension(f), File = dest, Task = ComfyGraph.TaskOf(slots) });
            ConfigStore.Save();
            Notifier.Show(Loc.T("wf.added"), $"{id}: {slots.Summary}", ToastKind.Success);
            RenderServed();
        }
        catch (Exception ex) { Notifier.Show(Loc.T("wf.badFile"), ex.Message, ToastKind.Error); }
    }

    // ------------------------------------------------------------------ test

    async Task TestAsync(ComfyWorkflowConfig w)
    {
        var prompt = new TextBox { Text = w.Task == "3d" ? "" : "a cozy reading nook with warm light, detailed illustration", PlaceholderText = Loc.T("wf.prompt"), TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MinHeight = 60 };
        string? imagePath = null;
        var imgLabel = Ui.Muted(Loc.T("wf.noImage"), 12);
        var pick = Ui.Btn(Loc.T("wf.pickImage"), "", async () =>
        {
            imagePath = await Ui.PickFileAsync(".png", ".jpg", ".jpeg", ".webp");
            imgLabel.Text = imagePath ?? Loc.T("wf.noImage");
        });
        var panel = Ui.Col(10, Ui.Muted(Loc.T("wf.testHelp." + w.Task, Loc.T("wf.testHelp.image")), 12), prompt);
        if (w.Task is "edit" or "3d") { panel.Children.Add(pick); panel.Children.Add(imgLabel); }
        var dlg = Ui.Dialog(Loc.F("wf.testTitle", w.Title.Length > 0 ? w.Title : w.Id), panel, Loc.T("wf.run"), null, Loc.T("common.cancel"));
        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;

        var req = new ComfyRequest { Prompt = prompt.Text };
        if (imagePath != null) req.Images.Add(await File.ReadAllBytesAsync(imagePath));
        var status = Ui.Muted(Loc.T("wf.running"), 13);
        var result = new StackPanel { Spacing = 10 };
        var cts = new CancellationTokenSource();
        var running = Ui.Dialog(Loc.F("wf.testTitle", w.Id), new ScrollViewer { Content = Ui.Col(10, status, new ProgressBar { IsIndeterminate = true }, result), MaxHeight = 640 }, "", null, Loc.T("common.close"));
        running.Closed += (_, _) => cts.Cancel();
        var show = running.ShowAsync();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (w.Task == "3d" && req.Images.Count == 0)
            {
                var iw = ComfyService.Resolve(w.ImageModel, "image") ?? throw new InvalidOperationException(Loc.T("wf.need3dImage"));
                status.Text = Loc.F("wf.makingImage", iw.Id);
                var pic = (await ComfyService.RunAsync(iw, new ComfyRequest { Prompt = prompt.Text + ", single object, centered, plain white background, full view" }, cts.Token)).First(x => x.Kind == "image");
                req.Images.Add(pic.Data);
                status.Text = Loc.T("wf.running");
            }
            var outs = await ComfyService.RunAsync(w, req, cts.Token);
            var dir = Path.Combine(Paths.DataDir, "outputs");
            Directory.CreateDirectory(dir);
            foreach (var o in outs)
            {
                var file = Path.Combine(dir, $"{DateTime.Now:yyyyMMdd-HHmmss}-{o.FileName}");
                await File.WriteAllBytesAsync(file, o.Data);
                if (o.Kind == "image")
                {
                    var bmp = new BitmapImage();
                    using var ms = new MemoryStream(o.Data);
                    await bmp.SetSourceAsync(ms.AsRandomAccessStream());
                    result.Children.Add(new Image { Source = bmp, MaxHeight = 420, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform });
                }
                result.Children.Add(Ui.Row(8, Ui.Text(file, 12, "AppTextMuted"), Ui.Btn(Loc.T("wf.openFile"), "", () => App.OpenUrl(file))));
            }
            status.Text = Loc.F("wf.done", outs.Count, Fmt.Ms(sw.ElapsedMilliseconds));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { status.Text = ex.Message; status.Foreground = Ui.B("AppDanger"); }
        finally { foreach (var pb in ((running.Content as ScrollViewer)?.Content as StackPanel)?.Children.OfType<ProgressBar>().ToList() ?? new()) pb.Visibility = Visibility.Collapsed; }
        await show;
    }
}

/// <summary>Small fluent helper for panels.</summary>
public static class PanelExtensions
{
    /// <summary>Adds the children and returns the panel.</summary>
    public static T With<T>(this T panel, params UIElement[] children) where T : Panel
    {
        foreach (var c in children) panel.Children.Add(c);
        return panel;
    }
}
