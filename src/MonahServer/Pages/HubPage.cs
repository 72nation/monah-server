using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MonahServer.Controls;
using MonahServer.Core;
using MonahServer.Services;

namespace MonahServer.Pages;

/// <summary>Hugging Face: search GGUF repos, pick a quant (+ projector), download with resume, auto-add to models.</summary>
public sealed class HubPage : UserControl
{
    readonly AutoSuggestBox _search = new() { PlaceholderText = Loc.T("hub.searchHint"), QueryIcon = new SymbolIcon(Symbol.Find) };
    readonly ComboBox _sort = Ui.Combo(new[] { ("downloads", Loc.T("hub.sortDownloads")), ("likes", Loc.T("hub.sortLikes")), ("lastModified", Loc.T("hub.sortRecent")), ("trendingScore", Loc.T("hub.sortTrending")) }, "downloads");
    readonly ComboBox _kind = Ui.Combo(HuggingFace.SearchKinds.Select(k => (k.Id, Loc.T("hub.kind." + k.Id))), "all");
    readonly AdaptiveGrid _results = Ui.Cards(300, 4, 12);
    readonly StackPanel _detail = new() { Spacing = 12 };
    readonly StackPanel _downloads = new() { Spacing = 12 };
    readonly TextBlock _token = Ui.Muted("", 12);
    readonly ProgressRing _busy = new() { IsActive = false, Width = 20, Height = 20 };
    readonly Dictionary<string, (ProgressBar bar, TextBlock text, Border chip, StackPanel holder)> _dl = new();

    public HubPage()
    {
        var (root, body, actions) = Ui.Page(Loc.T("nav.hub"), Loc.T("hub.subtitle"));
        actions.Children.Add(Ui.Btn(Loc.T("hub.openFolder"), "", () => { Directory.CreateDirectory(ConfigStore.Current.HuggingFace.DownloadDir); App.OpenUrl(ConfigStore.Current.HuggingFace.DownloadDir); }));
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
        body.Children.Add(Ui.Card(Ui.Col(10, bar, filters, Ui.Muted(Loc.T("hub.supportedOnly"), 12), _token), 14));

        var layout = Ui.Cards(420, 2);
        var resCard = Ui.Card(Ui.Col(12, Ui.Label(Loc.T("hub.results")), _results));
        var right = Ui.Col(16, Ui.Card(Ui.Col(12, Ui.Label(Loc.T("hub.files")), _detail)), Ui.Card(Ui.Col(12, Ui.Label(Loc.T("hub.downloads")), _downloads)));
        layout.Children.Add(resCard);
        layout.Children.Add(right);
        layout.EqualRowHeights = false;
        body.Children.Add(layout);
        _detail.Children.Add(Ui.Muted(Loc.T("hub.pickRepo")));

        _search.QuerySubmitted += (s, e) => _ = SearchAsync(e.QueryText);
        _sort.SelectionChanged += (_, _) => _ = SearchAsync(_search.Text);
        _kind.SelectionChanged += (_, _) => _ = SearchAsync(_search.Text);
        HuggingFace.Progress += OnProgress;
        Unloaded += (_, _) => HuggingFace.Progress -= OnProgress;
        Loaded += async (_, _) =>
        {
            RenderDownloads();
            if (!ConfigStore.Current.HuggingFace.Token.HasValue) _token.Text = Loc.T("hub.noToken");
            else
            {
                var (ok, who) = await HuggingFace.WhoAmIAsync();
                _token.Text = ok ? Loc.F("hub.signedIn", who) : Loc.F("hub.tokenBad", who);
            }
            if (_results.Children.Count == 0) await SearchAsync("");
        };
    }

    async Task SearchAsync(string q)
    {
        _busy.IsActive = true;
        try
        {
            var kind = Ui.ComboValue(_kind);
            var list = await HuggingFace.SearchAsync(q.Trim(), Ui.ComboValue(_sort), 40, kind);
            _results.Children.Clear();
            if (list.Count == 0) _results.Children.Add(Ui.Muted(Loc.T("hub.noResults")));
            foreach (var m in list)
            {
                var author = m.Id.Contains('/') ? m.Id.Split('/')[0] : "";
                var name = m.Id.Contains('/') ? m.Id.Split('/')[1] : m.Id;
                var chips = new List<UIElement> { Ui.Chip("↓ " + Fmt.Num(m.Downloads), "AppAccent", "AppAccentSoft"), Ui.Chip("♥ " + Fmt.Num(m.Likes), "AppAccent2", "AppSurfaceAlt") };
                if (m.Gated) chips.Add(Ui.Chip(Loc.T("hub.gated"), "AppWarning", "AppWarningSoft"));
                if (m.PipelineTag != null) chips.Add(Ui.Chip(m.PipelineTag, "AppTextMuted", "AppSurfaceAlt"));
                var card = Ui.Card(Ui.Col(6, Ui.Text(name, 14, "AppText", true), Ui.Muted(author + " · " + Fmt.Ago(m.Modified), 12), Ui.WrapPanel(6, chips)), 14, "AppSurfaceAlt");
                var btn = new Button { Content = card, Padding = new Thickness(0), Background = null, BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                var id = m.Id;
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

    async Task OpenRepoAsync(string repo)
    {
        _detail.Children.Clear();
        _detail.Children.Add(Ui.Row(10, new ProgressRing { IsActive = true, Width = 18, Height = 18 }, Ui.Muted(Loc.F("hub.loadingRepo", repo))));
        try
        {
            var files = await HuggingFace.FilesAsync(repo);
            var (variants, mmprojs) = HuggingFace.Variants(repo, files);
            _detail.Children.Clear();
            var link = new HyperlinkButton { Content = repo, NavigateUri = new Uri("https://huggingface.co/" + repo), Padding = new Thickness(0) };
            _detail.Children.Add(link);
            if (variants.Count == 0) { _detail.Children.Add(Ui.Muted(Loc.T("hub.noGguf"))); return; }

            var mm = Ui.Combo(new[] { ("", Loc.T("hub.noMmproj")) }.Concat(mmprojs.Select(f => (f.Path, $"{Path.GetFileName(f.Path)} · {Fmt.Bytes(f.Size)}"))), mmprojs.FirstOrDefault(f => f.Path.Contains("F16") && !f.Path.Contains("BF16"))?.Path ?? mmprojs.FirstOrDefault()?.Path ?? "");
            var auto = new CheckBox { Content = Loc.T("hub.autoConfig"), IsChecked = true };
            var nameBox = new TextBox { PlaceholderText = Loc.T("hub.presetNameHint") };
            var opts = Ui.Cards(220, 3, 10);
            if (mmprojs.Count > 0) opts.Children.Add(Ui.Field(Loc.T("hub.projector"), mm, Loc.T("hub.projectorHelp")));
            opts.Children.Add(Ui.Field(Loc.T("hub.presetName"), nameBox));
            opts.Children.Add(Ui.Col(6, Ui.Text(Loc.T("hub.after"), 13, "AppText", true), auto));
            _detail.Children.Add(opts);

            var free = new DriveInfo(Path.GetPathRoot(ConfigStore.Current.HuggingFace.DownloadDir)!).AvailableFreeSpace;
            _detail.Children.Add(Ui.Muted(Loc.F("hub.freeSpace", ConfigStore.Current.HuggingFace.DownloadDir, Fmt.Bytes(free)), 12));
            var pref = ConfigStore.Current.HuggingFace.PreferredQuant;
            foreach (var v in variants)
            {
                var g = new Grid { ColumnSpacing = 10, Padding = new Thickness(0, 4, 0, 4) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var t = Ui.Col(2, Ui.Text(v.Quant + (v.Quant.Contains(pref, StringComparison.OrdinalIgnoreCase) ? "  ★" : ""), 14, "AppText", true), Ui.Muted(v.Label, 12));
                g.Children.Add(t);
                var vv = v;
                var b = Ui.Btn(Loc.T("hub.download"), "", () =>
                {
                    var mp = Ui.ComboValue(mm);
                    HuggingFace.Enqueue(repo, vv, mmprojs.FirstOrDefault(f => f.Path == mp), auto.IsChecked == true, nameBox.Text.Trim().Length > 0 ? nameBox.Text.Trim() : null);
                    RenderDownloads();
                    Notifier.Show(Loc.T("hub.started"), vv.Repo + " · " + vv.Quant, ToastKind.Info);
                }, v.Quant.Contains(pref, StringComparison.OrdinalIgnoreCase));
                b.IsEnabled = v.Size < free;
                Grid.SetColumn(b, 1);
                g.Children.Add(b);
                _detail.Children.Add(g);
            }
        }
        catch (Exception ex) { _detail.Children.Clear(); _detail.Children.Add(Ui.Muted(Loc.T("hub.repoFailed") + " " + ex.Message)); }
    }

    void RenderDownloads()
    {
        _downloads.Children.Clear();
        _dl.Clear();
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
            "downloading" => Loc.F("hub.progress", Fmt.Bytes(d.Done), Fmt.Bytes(d.Total), Fmt.Rate(d.Speed), d.Eta is TimeSpan e ? Fmt.Duration(e) : "—"),
            "failed" => d.Error ?? "",
            "done" => d.CreatedPreset != null ? Loc.F("hub.addedAs", d.CreatedPreset) : d.TargetDir,
            _ => Loc.T("status." + d.State, d.State),
        };
        r.holder.Children.Clear();
        r.holder.Children.Add(Ui.StatusChip(d.State));
    }
}
