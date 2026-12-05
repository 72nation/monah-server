using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MonahServer.Controls;
using MonahServer.Core;
using MonahServer.Services;

namespace MonahServer.Pages;

/// <summary>Hugging Face: search GGUF repos with capability icons, see the model card, check the fit on this PC
/// before downloading, pick a quant (+ projector) and download with resume, auto-added to the models.</summary>
public sealed class HubPage : UserControl
{
    readonly AutoSuggestBox _search = new() { PlaceholderText = Loc.T("hub.searchHint"), QueryIcon = new SymbolIcon(Symbol.Find) };
    readonly ComboBox _sort = Ui.Combo(new[] { ("downloads", Loc.T("hub.sortDownloads")), ("likes", Loc.T("hub.sortLikes")), ("lastModified", Loc.T("hub.sortRecent")), ("trendingScore", Loc.T("hub.sortTrending")) }, "downloads");
    readonly ComboBox _kind = Ui.Combo(HuggingFace.SearchKinds.Select(k => (k.Id, Loc.T("hub.kind." + k.Id))), "all");
    readonly AdaptiveGrid _results = Ui.Cards(300, 4, 12);
    readonly StackPanel _detail = new() { Spacing = 12 };
    readonly StackPanel _card = new() { Spacing = 10 };
    readonly StackPanel _downloads = new() { Spacing = 12 };
    readonly TextBlock _token = Ui.Muted("", 12);
    readonly ProgressRing _busy = new() { IsActive = false, Width = 20, Height = 20 };
    readonly Dictionary<string, (ProgressBar bar, TextBlock text, Border chip, StackPanel holder)> _dl = new();
    readonly Dictionary<string, HfModel> _models = new(StringComparer.OrdinalIgnoreCase);
    HardwareInfo? _hw;
    CancellationTokenSource? _openCts;

    public HubPage()
    {
        var (root, body, actions) = Ui.Page(Loc.T("nav.hub"), Loc.T("hub.subtitle"));
        actions.Children.Add(Ui.Btn(Loc.T("hub.openFolder"), "", () => { Directory.CreateDirectory(ConfigStore.Current.HuggingFace.DownloadDir); App.OpenUrl(ConfigStore.Current.HuggingFace.DownloadDir); }));
        actions.Children.Add(Ui.Btn(Loc.T("hub.tokenSettings"), "", () => App.Current.MainWindowRef?.Navigate("settings")));
        Content = root;

        var bar = new Grid { ColumnSpacing = 10 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.Children.Add(_search);
        Grid.SetColumn(_busy, 1);
        bar.Children.Add(_busy);
        _sort.MinWidth = 150;
        _kind.MinWidth = 170;
        var filters = new VariableWrap { Spacing = 10, Children = { _kind, _sort } };
        body.Children.Add(Ui.Card(Ui.Col(10, bar, filters, Ui.Muted(Loc.T("hub.supportedOnly"), 12), Legend(), _token), 14));

        var layout = Ui.Cards(420, 2);
        // long lists scroll inside their card instead of stretching the page
        var resScroll = new ScrollViewer { Content = _results, MaxHeight = 980, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 12, 0) };
        var resCard = Ui.Card(Ui.Col(12, Ui.Label(Loc.T("hub.results")), resScroll));
        var right = Ui.Col(16,
            Ui.Card(Ui.Col(12, Ui.Label(Loc.T("hub.files")), _detail)),
            Ui.Card(Ui.Col(12, Ui.Label(Loc.T("hub.card")), _card)),
            Ui.Card(Ui.Col(12, Ui.Label(Loc.T("hub.downloads")), _downloads)));
        layout.Children.Add(resCard);
        layout.Children.Add(right);
        layout.EqualRowHeights = false;
        body.Children.Add(layout);
        _detail.Children.Add(Ui.Muted(Loc.T("hub.pickRepo")));
        _card.Children.Add(Ui.Muted(Loc.T("hub.cardPick")));

        _search.QuerySubmitted += (s, e) => _ = SearchAsync(e.QueryText);
        _sort.SelectionChanged += (_, _) => _ = SearchAsync(_search.Text);
        _kind.SelectionChanged += (_, _) => _ = SearchAsync(_search.Text);
        HuggingFace.Progress += OnProgress;
        Unloaded += (_, _) => HuggingFace.Progress -= OnProgress;
        Loaded += async (_, _) =>
        {
            RenderDownloads();
            _hw ??= await Hardware.DetectAsync();
            if (!ConfigStore.Current.HuggingFace.Token.HasValue) _token.Text = Loc.T("hub.noToken");
            else
            {
                var (ok, who) = await HuggingFace.WhoAmIAsync();
                _token.Text = ok ? Loc.F("hub.signedIn", who) : Loc.F("hub.tokenBad", who);
            }
            if (_results.Children.Count == 0) await SearchAsync("");
        };
    }

    // ------------------------------------------------------------------ capability icons

    /// <summary>One capability: glyph, colour (Ico* brush), label key.</summary>
    static readonly (string Id, string Glyph, string Color)[] CapDefs =
    {
        ("vision", "", "IcoTeal"), ("audio", "", "IcoPink"), ("video", "", "IcoRed"), ("tools", "", "IcoOrange"),
        ("reasoning", "", "IcoAmber"), ("moe", "", "IcoViolet"), ("mtp", "", "IcoCyan"), ("embedding", "", "IcoIndigo"),
        ("rerank", "", "IcoLime"), ("code", "", "IcoGreen"), ("gated", "", "IcoRed"),
    };

    static bool Has(ModelCaps c, string id) => id switch
    {
        "vision" => c.Vision, "audio" => c.Audio, "video" => c.Video, "tools" => c.Tools, "reasoning" => c.Reasoning, "moe" => c.Moe,
        "mtp" => c.Mtp, "embedding" => c.Embedding, "rerank" => c.Rerank, "code" => c.Code, "gated" => c.Gated, _ => false,
    };

    static Border Badge(string glyph, string color, string tip)
    {
        var b = new Border
        {
            Width = 26, Height = 26, CornerRadius = new CornerRadius(7), Background = Ui.B(color + "Soft"), Tag = "cap",
            Child = new FontIcon { Glyph = glyph, FontSize = 13, Foreground = Ui.B(color) },
        };
        ToolTipService.SetToolTip(b, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, tip);
        return b;
    }

    static Border Pill(string text, string glyph, string color, string tip)
    {
        var chip = Ui.Chip(text, color, color + "Soft", glyph);
        ToolTipService.SetToolTip(chip, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, tip);
        return chip;
    }

    static string CapTip(ModelCaps c, string id) => id switch
    {
        "moe" when c.Experts is > 0 => Loc.F("hub.cap.moeExperts", c.Experts, c.ExpertsUsed ?? 0) + (c.ActiveParams is > 0 ? " · " + Loc.F("hub.cap.active", ModelCaps.ParamLabel(c.ActiveParams.Value)) : ""),
        "moe" when c.ActiveParams is > 0 => Loc.T("hub.cap.moe") + " · " + Loc.F("hub.cap.active", ModelCaps.ParamLabel(c.ActiveParams.Value)),
        _ => Loc.T("hub.cap." + id),
    };

    static (string text, string color, string tip) FitLook(FitResult f)
    {
        var detail = Loc.F("hub.fit.detail", f.NeedGB.ToString("0.#"), f.WeightsGB.ToString("0.#"), f.KvGB.ToString("0.#"), ModelCaps.CtxLabel(f.Context), f.VramGB.ToString("0.#"), f.RamGB.ToString("0"))
                     + (f.Estimated ? "\n" + Loc.T("hub.fit.estimated") : "");
        var ctx = " · " + ModelCaps.CtxLabel(f.Context);
        return f.Level switch
        {
            FitLevel.Gpu => (Loc.T("hub.fit.gpu") + ctx, "IcoGreen", Loc.T("hub.fit.gpuTip") + "\n" + detail),
            FitLevel.Offload => (Loc.T("hub.fit.offload") + ctx, "IcoAmber", Loc.T("hub.fit.offloadTip") + "\n" + detail),
            FitLevel.TooBig => (Loc.T("hub.fit.tooBig"), "IcoRed", Loc.T("hub.fit.tooBigTip") + "\n" + detail),
            _ => (Loc.T("hub.fit.unknown"), "IcoSlate", detail),
        };
    }

    /// <summary>Size, context and fit pills followed by one icon per capability.</summary>
    List<UIElement> CapRow(ModelCaps c, FitResult? fit)
    {
        var items = new List<UIElement>();
        if (c.Params is > 0)
            items.Add(Pill(ModelCaps.ParamLabel(c.Params.Value) + (c.ActiveParams is > 0 ? "·A" + ModelCaps.ParamLabel(c.ActiveParams.Value) : ""), "", "IcoBlue",
                Loc.F("hub.cap.params", c.Params.Value.ToString("N0")) + (c.ActiveParams is > 0 ? "\n" + Loc.F("hub.cap.active", ModelCaps.ParamLabel(c.ActiveParams.Value)) : "")));
        if (c.Context is > 0)
            items.Add(Pill(ModelCaps.CtxLabel(c.Context.Value), "", "IcoSlate", Loc.F("hub.cap.context", c.Context.Value.ToString("N0"))));
        if (fit != null)
        {
            var (text, color, tip) = FitLook(fit);
            items.Add(Pill(text, "", color, tip));
        }
        foreach (var (id, glyph, color) in CapDefs)
            if (Has(c, id)) items.Add(Badge(glyph, color, CapTip(c, id)));
        return items;
    }

    /// <summary>The icon legend under the search box.</summary>
    static UIElement Legend()
    {
        var items = new List<UIElement>();
        foreach (var (id, glyph, color) in CapDefs)
        {
            var sp = Ui.Row(5, Badge(glyph, color, Loc.T("hub.cap." + id)), Ui.Muted(Loc.T("hub.capName." + id), 12));
            sp.VerticalAlignment = VerticalAlignment.Center;
            items.Add(sp);
        }
        return Ui.WrapPanel(12, items);
    }

    // ------------------------------------------------------------------ search

    async Task SearchAsync(string q)
    {
        _busy.IsActive = true;
        try
        {
            var kind = Ui.ComboValue(_kind);
            var list = await HuggingFace.SearchAsync(q.Trim(), Ui.ComboValue(_sort), 40, kind);
            _hw ??= await Hardware.DetectAsync();
            _results.Children.Clear();
            if (list.Count == 0) _results.Children.Add(Ui.Muted(Loc.T("hub.noResults")));
            foreach (var m in list)
            {
                _models[m.Id] = m;
                var author = m.Id.Contains('/') ? m.Id.Split('/')[0] : "";
                var name = m.Id.Contains('/') ? m.Id.Split('/')[1] : m.Id;
                var stats = new List<UIElement> { Ui.Chip("↓ " + Fmt.Num(m.Downloads), "IcoBlue", "IcoBlueSoft"), Ui.Chip("♥ " + Fmt.Num(m.Likes), "IcoPink", "IcoPinkSoft") };
                if (m.PipelineTag != null) stats.Add(Ui.Chip(m.PipelineTag, "AppTextMuted", "AppSurfaceAlt"));
                var col = Ui.Col(6, Ui.Text(name, 14, "AppText", true), Ui.Muted(author + " · " + Fmt.Ago(m.Modified), 12), Ui.WrapPanel(6, stats));
                if (kind is not ("stt" or "tts"))
                {
                    var caps = ModelCaps.From(m);
                    // size, context and fit on one line, capability icons on the next: every card has the same structure
                    var items = CapRow(caps, _hw != null ? ModelFit.Estimate(caps, _hw) : null);
                    col.Children.Add(Ui.WrapPanel(6, items.Where(i => (i as FrameworkElement)?.Tag as string != "cap").ToList()));
                    var icons = Ui.WrapPanel(6, items.Where(i => (i as FrameworkElement)?.Tag as string == "cap").ToList());
                    ((FrameworkElement)icons).MinHeight = 26;
                    col.Children.Add(icons);
                }
                var card = Ui.Card(col, 14, "AppSurfaceAlt");
                card.VerticalAlignment = VerticalAlignment.Stretch;
                var btn = new Button { Content = card, Padding = new Thickness(0), Background = null, BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
                var id = m.Id;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, m.Id);
                if (kind is "stt" or "tts") btn.Click += (_, _) => _ = InstallSpeechAsync(id, kind);
                else btn.Click += (_, _) => _ = OpenRepoAsync(id);
                _results.Children.Add(btn);
            }
        }
        catch (Exception ex) { _results.Children.Clear(); _results.Children.Add(Ui.Muted(Loc.T("hub.searchFailed") + " " + ex.Message)); }
        _busy.IsActive = false;
    }

    async Task InstallSpeechAsync(string repo, string kind)
    {
        if (!await Ui.ConfirmAsync(Loc.T("hub.speechTitle"), Loc.F("hub.speechBody", repo), Loc.T("hub.download"))) return;
        try
        {
            await Services.Speech.SpeechService.InstallAsync(Services.Speech.SpeechService.CustomEntry(repo) with { Kind = kind });
            Notifier.Show(Loc.T("speech.downloading"), repo, ToastKind.Info);
            RenderDownloads();
        }
        catch (Exception ex) { Notifier.Show(Loc.T("hub.failed"), ex.Message, ToastKind.Error); }
    }

    // ------------------------------------------------------------------ repo detail

    async Task OpenRepoAsync(string repo)
    {
        _openCts?.Cancel();
        var cts = _openCts = new CancellationTokenSource();
        _detail.Children.Clear();
        _detail.Children.Add(Ui.Row(10, new ProgressRing { IsActive = true, Width = 18, Height = 18 }, Ui.Muted(Loc.F("hub.loadingRepo", repo))));
        _ = LoadCardAsync(repo, cts.Token);
        try
        {
            _hw ??= await Hardware.DetectAsync();
            var model = _models.TryGetValue(repo, out var hit) ? hit : await HuggingFace.InfoAsync(repo) ?? new HfModel(repo, 0, 0, null, Array.Empty<string>(), false, null);
            var files = await HuggingFace.FilesAsync(repo);
            if (cts.IsCancellationRequested) return;
            var (variants, mmprojs) = HuggingFace.Variants(repo, files);
            var caps = ModelCaps.From(model) with { Vision = ModelCaps.From(model).Vision || mmprojs.Count > 0 };
            _detail.Children.Clear();

            // header: name, links to Hugging Face
            var links = new List<UIElement> { Ui.Btn(Loc.T("hub.openHf"), "", () => App.OpenUrl("https://huggingface.co/" + repo)) };
            if (!string.IsNullOrEmpty(model.BaseModel))
                links.Add(Ui.Btn(Loc.F("hub.baseModel", model.BaseModel), "", () => App.OpenUrl("https://huggingface.co/" + model.BaseModel)));
            _detail.Children.Add(Ui.Text(repo, 16, "AppText", true));
            _detail.Children.Add(Ui.WrapPanel(8, links));
            var capsHolder = new StackPanel();
            capsHolder.Children.Add(Ui.WrapPanel(6, CapRow(caps, null)));
            _detail.Children.Add(capsHolder);
            if (variants.Count == 0) { _detail.Children.Add(Ui.Muted(Loc.T("hub.noGguf"))); return; }

            var pref = ConfigStore.Current.HuggingFace.PreferredQuant;
            var free = new DriveInfo(Path.GetPathRoot(ConfigStore.Current.HuggingFace.DownloadDir)!).AvailableFreeSpace;
            var mm = Ui.Combo(new[] { ("", Loc.T("hub.noMmproj")) }.Concat(mmprojs.Select(f => (f.Path, $"{Path.GetFileName(f.Path)} · {Fmt.Bytes(f.Size)}"))), mmprojs.FirstOrDefault(f => f.Path.Contains("F16") && !f.Path.Contains("BF16"))?.Path ?? mmprojs.FirstOrDefault()?.Path ?? "");
            var quant = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var v in variants) quant.Items.Add(new ComboBoxItem { Content = v.Label, Tag = v.Stem });
            quant.SelectedIndex = Math.Max(0, variants.FindIndex(v => v.Quant.Contains(pref, StringComparison.OrdinalIgnoreCase)));
            var auto = new CheckBox { Content = Loc.T("hub.autoConfig"), IsChecked = true };
            var nameBox = new TextBox { PlaceholderText = Loc.T("hub.presetNameHint") };
            var opts = Ui.Cards(220, 3, 10);
            opts.Children.Add(Ui.Field(Loc.T("hub.quant"), quant, Loc.F("hub.quantHelp", pref)));
            if (mmprojs.Count > 0) opts.Children.Add(Ui.Field(Loc.T("hub.projector"), mm, Loc.T("hub.projectorHelp")));
            opts.Children.Add(Ui.Field(Loc.T("hub.presetName"), nameBox));
            opts.Children.Add(Ui.Col(6, Ui.Text(Loc.T("hub.after"), 13, "AppText", true), auto));
            _detail.Children.Add(opts);

            var fitPanel = new StackPanel { Spacing = 6 };
            var allQuants = new StackPanel { Spacing = 2 };
            var download = Ui.Btn(Loc.T("hub.download"), "", () => { }, true);
            _detail.Children.Add(Ui.Card(fitPanel, 12, "AppSurfaceAlt"));
            _detail.Children.Add(Ui.Row(10, download, Ui.Muted(Loc.F("hub.freeSpace", ConfigStore.Current.HuggingFace.DownloadDir, Fmt.Bytes(free)), 12)));
            _detail.Children.Add(Ui.Text(Loc.T("hub.allQuants"), 13, "AppText", true));
            // the quant list scrolls inside its box, so the model card below stays close
            _detail.Children.Add(new ScrollViewer { Content = allQuants, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 12, 0) });

            GgufInfo? header = null;
            HfVariant Selected() => variants[Math.Max(0, quant.SelectedIndex)];
            HfFile? Mmproj() { var mp = Ui.ComboValue(mm); return mmprojs.FirstOrDefault(f => f.Path == mp); }
            FitResult FitOf(HfVariant v) => ModelFit.Check(v.Size + (Mmproj()?.Size ?? 0), caps.Context, header, _hw!, caps.Params);

            void Refresh()
            {
                var v = Selected();
                var fit = FitOf(v);
                var (text, color, tip) = FitLook(fit);
                fitPanel.Children.Clear();
                fitPanel.Children.Add(Ui.Row(8, Pill(text, "", color, tip), Ui.Text(v.Quant + " · " + Fmt.Bytes(v.Size), 13, "AppText", true)));
                fitPanel.Children.Add(Ui.Muted(tip, 12));
                if (v.Size >= free) fitPanel.Children.Add(Ui.Text(Loc.T("hub.noSpace"), 12, "AppDanger"));
                download.IsEnabled = v.Size < free;

                allQuants.Children.Clear();
                for (int i = 0; i < variants.Count; i++)
                {
                    var vv = variants[i];
                    var (t2, c2, tip2) = FitLook(FitOf(vv));
                    var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(6, 3, 6, 3), CornerRadius = new CornerRadius(6) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });   // fit labels in one column
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    if (i == quant.SelectedIndex) row.Background = Ui.B("AppAccentSoft");
                    var fitPill = Pill(t2, "\uE7F4", c2, tip2);
                    fitPill.VerticalAlignment = VerticalAlignment.Center;
                    row.Children.Add(fitPill);
                    var label = Ui.Text(vv.Quant + (vv.Quant.Contains(pref, StringComparison.OrdinalIgnoreCase) ? "  ★" : ""), 13, "AppText", i == quant.SelectedIndex);
                    label.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(label, 1);
                    row.Children.Add(label);
                    var size = Ui.Muted(Fmt.Bytes(vv.Size) + (vv.Files.Count > 1 ? $" · {vv.Files.Count} parts" : ""), 12);
                    size.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(size, 2);
                    row.Children.Add(size);
                    int idx = i;
                    var pick = new Button { Content = row, Padding = new Thickness(0), Background = null, BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                    pick.Click += (_, _) => quant.SelectedIndex = idx;
                    allQuants.Children.Add(pick);
                }
            }

            quant.SelectionChanged += (_, _) => Refresh();
            mm.SelectionChanged += (_, _) => Refresh();
            download.Click += async (_, _) =>
            {
                var v = Selected();
                var fit = FitOf(v);
                if (fit.Level == FitLevel.TooBig && !await Ui.ConfirmAsync(Loc.T("hub.fit.tooBig"), Loc.F("hub.fit.confirm", v.Quant, fit.NeedGB.ToString("0.#")), Loc.T("hub.download"), true)) return;
                HuggingFace.Enqueue(repo, v, Mmproj(), auto.IsChecked == true, nameBox.Text.Trim().Length > 0 ? nameBox.Text.Trim() : null);
                RenderDownloads();
                Notifier.Show(Loc.T("hub.started"), v.Repo + " · " + v.Quant, ToastKind.Info);
            };
            Refresh();

            // exact numbers from the GGUF header (layers, KV heads, experts, MTP) without downloading the model
            var first = variants[0].Files.OrderBy(f => f.Path).First();
            header = await HuggingFace.RemoteHeaderAsync(repo, first, variants[0].Size, cts.Token);
            if (cts.IsCancellationRequested) return;
            if (header != null)
            {
                caps = caps.With(header);
                capsHolder.Children.Clear();
                capsHolder.Children.Add(Ui.WrapPanel(6, CapRow(caps, null)));
                Refresh();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested) return;
            _detail.Children.Clear();
            _detail.Children.Add(Ui.Muted(Loc.T("hub.repoFailed") + " " + ex.Message));
            _detail.Children.Add(Ui.Btn(Loc.T("hub.openHf"), "", () => App.OpenUrl("https://huggingface.co/" + repo)));
        }
    }

    /// <summary>The model card is always shown for the opened repo; a short GGUF card is followed by its base model's card.</summary>
    async Task LoadCardAsync(string repo, CancellationToken ct)
    {
        _card.Children.Clear();
        _card.Children.Add(Ui.Row(10, new ProgressRing { IsActive = true, Width = 18, Height = 18 }, Ui.Muted(Loc.T("hub.cardLoading"))));
        try
        {
            var md = await HuggingFace.ModelCardAsync(repo, ct);
            var model = _models.GetValueOrDefault(repo) ?? await HuggingFace.InfoAsync(repo);
            string? baseMd = null;
            if (md.Length < 1500 && !string.IsNullOrEmpty(model?.BaseModel))
                baseMd = await HuggingFace.ModelCardAsync(model!.BaseModel!, ct);
            if (ct.IsCancellationRequested) return;
            _card.Children.Clear();
            _card.Children.Add(Ui.Row(8,
                Ui.Btn(Loc.T("hub.openCard"), "", () => App.OpenUrl("https://huggingface.co/" + repo)),
                Ui.Muted(repo, 12)));
            var content = new StackPanel { Spacing = 10 };
            if (md.Length > 0) content.Children.Add(Markdown.Render(md));
            else content.Children.Add(Ui.Muted(Loc.T("hub.noCard")));
            if (!string.IsNullOrEmpty(baseMd))
            {
                content.Children.Add(Ui.Divider());
                content.Children.Add(Ui.Text(Loc.F("hub.baseCard", model!.BaseModel), 15, "IcoViolet", true));
                content.Children.Add(Markdown.Render(baseMd));
            }
            _card.Children.Add(new ScrollViewer { Content = content, MaxHeight = 560, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 12, 0) });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            _card.Children.Clear();
            _card.Children.Add(Ui.Muted(Loc.T("hub.noCard") + " " + ex.Message));
            _card.Children.Add(Ui.Btn(Loc.T("hub.openCard"), "", () => App.OpenUrl("https://huggingface.co/" + repo)));
        }
    }

    // ------------------------------------------------------------------ downloads

    void RenderDownloads()
    {
        _downloads.Children.Clear();
        _dl.Clear();
        _chipState.Clear();
        List<HfDownload> all;
        lock (HuggingFace.Downloads) all = HuggingFace.Downloads.ToList();
        if (all.Count == 0) { _downloads.Children.Add(Ui.Muted(Loc.T("hub.noDownloads"))); return; }
        foreach (var d in all)
        {
            var bar = new ProgressBar { Maximum = 1, Value = d.Fraction };
            var text = Ui.Muted("", 12);
            var chip = Ui.StatusChip(d.State);
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.Children.Add(Ui.Text(d.Title, 13, "AppText", true, false));
            var chipHolder = new StackPanel { Children = { chip } };
            Grid.SetColumn(chipHolder, 1);
            head.Children.Add(chipHolder);
            var cancel = Ui.IconBtn("", Loc.T("common.cancel"), () => d.Cts.Cancel());
            Grid.SetColumn(cancel, 2);
            head.Children.Add(cancel);
            var holder = Ui.Col(6, head, bar, text);
            _downloads.Children.Add(holder);
            _dl[d.Id] = (bar, text, chip, chipHolder);
            Update(d);
        }
    }

    void OnProgress(HfDownload d) => DispatcherQueue.TryEnqueue(() =>
    {
        if (!_dl.ContainsKey(d.Id)) RenderDownloads();
        Update(d);
    });

    void Update(HfDownload d)
    {
        if (!_dl.TryGetValue(d.Id, out var r)) return;
        r.bar.Value = d.Fraction;
        r.bar.ShowError = d.State == "failed";
        r.text.Text = d.State switch
        {
            "downloading" => $"{d.Fraction:P0} · " + Loc.F("hub.progress", Fmt.Bytes(d.Done), Fmt.Bytes(d.Total), Fmt.Rate(d.Speed), d.Eta is TimeSpan e ? Fmt.Duration(e) : "—"),
            "failed" => d.Error ?? "",
            "done" => d.CreatedPreset != null ? Loc.F("hub.addedAs", d.CreatedPreset) : d.TargetDir,
            _ => Loc.T("status." + d.State, d.State),
        };
        if (_chipState.TryGetValue(d.Id, out var shown) && shown == d.State) return;
        _chipState[d.Id] = d.State;
        r.holder.Children.Clear();
        r.holder.Children.Add(Ui.StatusChip(d.State));
    }

    readonly Dictionary<string, string> _chipState = new();
}
