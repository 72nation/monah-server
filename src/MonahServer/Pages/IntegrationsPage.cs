using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MonahServer.Controls;
using MonahServer.Core;
using MonahServer.Services;
using MonahServer.Services.Comfy;
using MonahServer.Services.Speech;

namespace MonahServer.Pages;

/// <summary>
/// ComfyUI (image, edit and 3D generation), speech-to-text and text-to-speech behind the same gateway and keys:
/// connection settings, the speech model manager (installed, catalog, Hugging Face search) and quick tests.
/// ComfyUI workflows themselves are managed on the Workflows page.
/// </summary>
public sealed class IntegrationsPage : UserControl
{
    readonly List<Action> _apply = new();
    readonly StackPanel _installed = new() { Spacing = 8 };
    readonly StackPanel _catalog = new() { Spacing = 8 };
    readonly Dictionary<string, TextBlock> _progress = new();
    string _catalogKind = "stt";
    readonly Action<HfDownload> _onProgress;
    readonly Action _onSpeech;

    public IntegrationsPage()
    {
        var (root, body, actions) = Ui.Page(Loc.T("nav.integrations"), Loc.T("integ.subtitle"));
        actions.Children.Add(Ui.Btn(Loc.T("nav.workflows"), "", () => App.Current.MainWindowRef?.Navigate("workflows")));
        actions.Children.Add(Ui.Btn(Loc.T("common.save"), "", Save, true));
        Content = root;
        var c = ConfigStore.Current.Integrations;

        var grid = Ui.Cards(400, 3);
        grid.EqualRowHeights = false;
        grid.Children.Add(ComfyCard(c.ImageGen));
        grid.Children.Add(SpeechCard("stt", c.Stt, ""));
        grid.Children.Add(SpeechCard("tts", c.Tts, ""));
        body.Children.Add(grid);
        body.Children.Add(SpeechModelsCard());
        body.Children.Add(TryCard());
        body.Children.Add(Ui.Card(Ui.Col(8, Ui.Label(Loc.T("integ.endpoints")), Ui.Muted(Loc.T("integ.endpointsBody"), 13),
            Ui.Text("POST /v1/images/generations · POST /v1/images/edits · POST /v1/3d/generations\nPOST /v1/audio/transcriptions · POST /v1/audio/translations · POST /v1/audio/speech · GET /v1/audio/voices", 13, "AppText", true))));

        _onProgress = d => DispatcherQueue.TryEnqueue(() =>
        {
            if (d.Kind != "speech") return;
            foreach (var (id, tb) in _progress)
                if (d.TargetDir.EndsWith(Path.DirectorySeparatorChar + id, StringComparison.OrdinalIgnoreCase))
                    tb.Text = d.State switch
                    {
                        "downloading" => $"{d.Fraction:P0} · {Fmt.Rate(d.Speed)}",
                        "failed" => Loc.T("hub.failed") + ": " + d.Error,
                        "done" => Loc.T("speech.installed"),
                        _ => Loc.T("hub.state." + d.State, d.State),
                    };
        });
        _onSpeech = () => DispatcherQueue.TryEnqueue(() => { RenderInstalled(); RenderCatalog(); });
        Loaded += (_, _) => { HuggingFace.Progress += _onProgress; SpeechService.Changed += _onSpeech; };
        Unloaded += (_, _) => { HuggingFace.Progress -= _onProgress; SpeechService.Changed -= _onSpeech; };
        RenderInstalled();
        RenderCatalog();
    }

    void Save()
    {
        foreach (var a in _apply) a();
        ConfigStore.Save();
        Notifier.Show(Loc.T("settings.saved"), "", ToastKind.Success);
    }

    static Grid Head(string glyph, string title, string desc)
    {
        var g = new Grid { ColumnSpacing = 12 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(10), Background = Ui.B(Ui.GlyphColor(glyph) + "Soft"), Child = Ui.Icon(glyph, 18) });
        var t = Ui.Col(2, Ui.Text(title, 16, "AppText", true), Ui.Muted(desc, 12));
        Grid.SetColumn(t, 1);
        g.Children.Add(t);
        return g;
    }

    // ------------------------------------------------------------------ ComfyUI

    Border ComfyCard(ImageGenConfig cfg)
    {
        var provider = Ui.Combo(new[] { ("comfyui", "ComfyUI"), ("openai", Loc.T("integ.customOpenai")), ("off", Loc.T("common.off")) }, cfg.Provider);
        var status = Ui.Muted(Loc.T("dash.testing"), 12);
        var autoDetect = new ToggleSwitch { IsOn = cfg.AutoDetect };
        var autoLaunch = new ToggleSwitch { IsOn = cfg.AutoLaunch };
        var autoDl = new ToggleSwitch { IsOn = cfg.AutoDownloadModels };
        var url = new TextBox { Text = cfg.ComfyUrl };
        var (exeRow, exe) = Ui.PathBox(cfg.DesktopExe, false, ".exe");
        var timeout = Ui.Number(cfg.JobTimeoutMinutes, 1, 600);
        var dlWait = Ui.Number(cfg.DownloadWaitMinutes, 1, 600);
        ComboBox Def(string task, string current)
        {
            var items = new List<(string, string)> { ("", Loc.T("integ.firstAvailable")) };
            items.AddRange(cfg.Workflows.Where(w => w.Task == task).Select(w => (w.Id, $"{w.Title} ({w.Id})")));
            return Ui.Combo(items, current);
        }
        var defImage = Def("image", cfg.DefaultImageModel);
        var defEdit = Def("edit", cfg.DefaultEditModel);
        var def3d = Def("3d", cfg.Default3dModel);
        var customUrl = new TextBox { Text = cfg.CustomUrl, PlaceholderText = "https://api.example.com/v1" };
        var customKey = new PasswordBox { PlaceholderText = cfg.CustomKey.HasValue ? Loc.T("integ.keyStored") : Loc.T("integ.keyHint") };

        var comfyPanel = Ui.Col(10,
            Ui.SettingRow(Loc.T("integ.autoDetect"), Loc.T("integ.autoDetectDesc"), autoDetect),
            Ui.SettingRow(Loc.T("integ.autoLaunch"), Loc.T("integ.autoLaunchDesc"), autoLaunch),
            Ui.SettingRow(Loc.T("integ.autoDownload"), Loc.T("integ.autoDownloadDesc"), autoDl),
            Ui.Field(Loc.T("integ.comfyUrl"), url, Loc.T("integ.comfyUrlHelp")),
            Ui.Field(Loc.T("integ.desktopExe"), exeRow, Loc.T("integ.desktopExeHelp")),
            Ui.Field(Loc.T("integ.defImage"), defImage), Ui.Field(Loc.T("integ.defEdit"), defEdit), Ui.Field(Loc.T("integ.def3d"), def3d),
            Ui.Field(Loc.T("integ.jobTimeout"), timeout), Ui.Field(Loc.T("integ.downloadWait"), dlWait, Loc.T("integ.downloadWaitHelp")));
        var customPanel = Ui.Col(10, Ui.Field(Loc.T("integ.customUrl"), customUrl), Ui.Field(Loc.T("integ.customKey"), customKey));
        void Vis()
        {
            var p = Ui.ComboValue(provider);
            comfyPanel.Visibility = p == "comfyui" ? Visibility.Visible : Visibility.Collapsed;
            customPanel.Visibility = p == "openai" ? Visibility.Visible : Visibility.Collapsed;
        }
        provider.SelectionChanged += (_, _) => Vis();
        Vis();
        _apply.Add(() =>
        {
            cfg.Provider = Ui.ComboValue(provider);
            cfg.AutoDetect = autoDetect.IsOn;
            cfg.AutoLaunch = autoLaunch.IsOn;
            cfg.AutoDownloadModels = autoDl.IsOn;
            cfg.ComfyUrl = url.Text.Trim();
            cfg.DesktopExe = exe.Text.Trim();
            cfg.JobTimeoutMinutes = (int)timeout.Value;
            cfg.DownloadWaitMinutes = (int)dlWait.Value;
            cfg.DefaultImageModel = Ui.ComboValue(defImage);
            cfg.DefaultEditModel = Ui.ComboValue(defEdit);
            cfg.Default3dModel = Ui.ComboValue(def3d);
            cfg.CustomUrl = customUrl.Text.Trim();
            if (customKey.Password.Length > 0) cfg.CustomKey.Value = customKey.Password;
        });

        async Task Refresh() { status.Text = Loc.T("dash.testing"); status.Text = await Integrations.TestAsync("image"); }
        var start = Ui.Btn(Loc.T("comfy.start"), "", async () =>
        {
            Save();
            status.Text = Loc.T("comfy.starting");
            try { await ComfyService.EnsureRunningAsync(CancellationToken.None); } catch (Exception ex) { status.Text = ex.Message; return; }
            await Refresh();
        });
        var open = Ui.Btn(Loc.T("comfy.open"), "", () => App.OpenUrl(ComfyService.BaseUrl));
        var test = Ui.Btn(Loc.T("integ.test"), "", async () => { Save(); await Refresh(); });
        _ = Refresh();
        return Ui.Card(Ui.Col(12, Head("", Loc.T("integ.image"), Loc.T("integ.imageDesc")), status,
            new VariableWrap { Spacing = 8, Children = { test, start, open } },
            Ui.Field(Loc.T("integ.provider"), provider), comfyPanel, customPanel));
    }

    // ------------------------------------------------------------------ speech settings

    Border SpeechCard(string which, SpeechConfig cfg, string glyph)
    {
        var items = new List<(string, string)> { ("local", Loc.T("speech.local")) };
        if (which == "stt") items.Add(("whisper", "whisper.cpp server"));
        items.Add(("openai", Loc.T("integ.openaiCompat")));
        items.Add(("off", Loc.T("common.off")));
        var provider = Ui.Combo(items, cfg.Provider);
        var models = new List<(string, string)> { ("", Loc.T("integ.firstAvailable")) };
        models.AddRange(SpeechService.Installed.Where(m => m.Kind == which).Select(m => (m.Id, m.Title.Length > 0 ? m.Title : m.Id)));
        var localModel = Ui.Combo(models, cfg.Provider == "local" ? cfg.Model : "");
        var url = new TextBox { Text = cfg.Url, PlaceholderText = which == "stt" ? "http://127.0.0.1:8080" : "http://127.0.0.1:8880/v1" };
        var extModel = new TextBox { Text = cfg.Provider == "local" ? "" : cfg.Model };
        var voice = new ComboBox { IsEditable = true, Text = cfg.Voice, HorizontalAlignment = HorizontalAlignment.Stretch };
        var lang = new TextBox { Text = cfg.Language, PlaceholderText = "auto, en, he, …" };
        var key = new PasswordBox { PlaceholderText = cfg.Key.HasValue ? Loc.T("integ.keyStored") : Loc.T("integ.keyOptional") };
        var status = Ui.Muted("", 12);

        async void FillVoices()
        {
            voice.Items.Clear();
            var id = Ui.ComboValue(localModel);
            var m = SpeechService.Resolve(id, "tts");
            if (m == null) return;
            foreach (var v in m.VoiceNames.Length > 0 ? m.VoiceNames.ToList() : new List<string> { "0" }) voice.Items.Add(v);
            await Task.CompletedTask;
        }
        if (which == "tts") { localModel.SelectionChanged += (_, _) => FillVoices(); FillVoices(); }

        var localPanel = Ui.Col(10, Ui.Field(Loc.T("speech.defaultModel"), localModel, Loc.T("speech.defaultModelHelp")));
        var extPanel = Ui.Col(10, Ui.Field(Loc.T("integ.url"), url, Loc.T("integ." + which + "UrlHelp")), Ui.Field(Loc.T("integ.model"), extModel), Ui.Field(Loc.T("integ.key"), key));
        void Vis()
        {
            var p = Ui.ComboValue(provider);
            localPanel.Visibility = p == "local" ? Visibility.Visible : Visibility.Collapsed;
            extPanel.Visibility = p is "whisper" or "openai" ? Visibility.Visible : Visibility.Collapsed;
        }
        provider.SelectionChanged += (_, _) => Vis();
        Vis();
        _apply.Add(() =>
        {
            cfg.Provider = Ui.ComboValue(provider);
            cfg.Url = url.Text.Trim();
            cfg.Model = cfg.Provider == "local" ? Ui.ComboValue(localModel) : extModel.Text.Trim();
            cfg.Voice = (voice.Text ?? "").Trim();
            cfg.Language = lang.Text.Trim();
            if (key.Password.Length > 0) cfg.Key.Value = key.Password;
        });
        var col = Ui.Col(12, Head(glyph, Loc.T("integ." + which), Loc.T("integ." + which + "Desc")), Ui.Field(Loc.T("integ.provider"), provider), localPanel, extPanel);
        col.Children.Add(which == "tts" ? Ui.Field(Loc.T("integ.voice"), voice, Loc.T("speech.voiceHelp")) : Ui.Field(Loc.T("integ.language"), lang, Loc.T("speech.languageHelp")));
        col.Children.Add(Ui.Btn(Loc.T("integ.test"), "", async () => { Save(); status.Text = Loc.T("dash.testing"); status.Text = await Integrations.TestAsync(which); }));
        col.Children.Add(status);
        return Ui.Card(col);
    }

    // ------------------------------------------------------------------ speech models

    Border SpeechModelsCard()
    {
        var s = ConfigStore.Current.Integrations.Speech;
        var (dirRow, dir) = Ui.PathBox(s.ModelsDir, true);
        dir.PlaceholderText = SpeechService.ModelsDir;
        var threads = Ui.Number(s.Threads, 1, Environment.ProcessorCount);
        var conc = Ui.Number(s.MaxConcurrent, 1, 16);
        var idle = Ui.Number(s.IdleUnloadSeconds, 0, 86400, 60);
        var maxMin = Ui.Number(s.MaxAudioMinutes, 1, 600);
        _apply.Add(() =>
        {
            s.ModelsDir = dir.Text.Trim();
            s.Threads = (int)threads.Value;
            s.MaxConcurrent = (int)conc.Value;
            s.IdleUnloadSeconds = (int)idle.Value;
            s.MaxAudioMinutes = (int)maxMin.Value;
        });
        var settings = Ui.Cards(220, 5, 12);
        settings.Children.Add(Ui.Field(Loc.T("speech.folder"), dirRow));
        settings.Children.Add(Ui.Field(Loc.T("speech.threads"), threads, Loc.T("speech.threadsHelp")));
        settings.Children.Add(Ui.Field(Loc.T("speech.concurrent"), conc, Loc.T("speech.concurrentHelp")));
        settings.Children.Add(Ui.Field(Loc.T("speech.idleUnload"), idle, Loc.T("speech.idleUnloadHelp")));
        settings.Children.Add(Ui.Field(Loc.T("speech.maxMinutes"), maxMin));

        var kind = Ui.Combo(new[] { ("stt", Loc.T("integ.stt")), ("tts", Loc.T("integ.tts")) }, _catalogKind);
        kind.SelectionChanged += (_, _) => { _catalogKind = Ui.ComboValue(kind); RenderCatalog(); };
        var repo = new TextBox { PlaceholderText = Loc.T("speech.repoHint"), MinWidth = 220 };
        var search = Ui.Btn(Loc.T("speech.searchHub"), "", async () => await SearchAsync(repo.Text));
        var add = Ui.Btn(Loc.T("speech.downloadRepo"), "", async () =>
        {
            if (!repo.Text.Contains('/')) { Notifier.Show(Loc.T("speech.repoHint"), "", ToastKind.Warning); return; }
            await InstallAsync(SpeechService.CustomEntry(repo.Text));
        });
        var ffmpeg = Audio.Ffmpeg == null ? Ui.Text(Loc.T("speech.needFfmpeg"), 12, "AppWarning") : Ui.Muted(Loc.F("speech.ffmpegFound", Audio.Ffmpeg), 12);
        return Ui.Card(Ui.Col(12,
            Head("", Loc.T("speech.title"), Loc.T("speech.desc")), ffmpeg, settings, Ui.Divider(),
            Ui.Label(Loc.T("speech.installedTitle")), _installed, Ui.Divider(),
            new VariableWrap { Spacing = 8, Children = { Ui.Label(Loc.T("speech.catalog")), kind } },
            _catalog,
            new VariableWrap { Spacing = 8, Children = { repo, search, add } }));
    }

    void RenderInstalled()
    {
        _installed.Children.Clear();
        var list = SpeechService.Installed;
        if (list.Count == 0) { _installed.Children.Add(Ui.Muted(Loc.T("speech.noneInstalled"), 13)); return; }
        var loaded = SpeechService.LoadedIds;
        var grid = Ui.Cards(320, 3, 10);
        grid.EqualRowHeights = false;
        foreach (var m in list)
        {
            var chips = new VariableWrap { Spacing = 6, Children = { Ui.Chip(m.Kind == "stt" ? Loc.T("integ.stt") : Loc.T("integ.tts")), Ui.Chip(m.Family, "AppTextMuted", "AppSurfaceAlt"), Ui.Chip(Fmt.Bytes(m.Bytes), "AppTextMuted", "AppSurfaceAlt") } };
            if (loaded.Contains(m.Id)) chips.Children.Add(Ui.Chip(Loc.T("status.loaded"), "AppSuccess", "AppSuccessSoft"));
            var actions = new VariableWrap { Spacing = 6 };
            if (loaded.Contains(m.Id)) actions.Children.Add(Ui.Btn(Loc.T("models.unload"), "", () => SpeechService.Unload(m.Id)));
            actions.Children.Add(Ui.Btn(Loc.T("common.delete"), "", async () =>
            {
                if (!await Ui.ConfirmAsync(Loc.T("speech.removeTitle"), Loc.F("speech.removeBody", m.Id), Loc.T("common.delete"), true)) return;
                try { SpeechService.Remove(m); } catch (Exception ex) { Notifier.Show(Loc.T("common.error"), ex.Message, ToastKind.Error); }
            }));
            grid.Children.Add(Ui.Card(Ui.Col(6, Ui.Text(m.Title.Length > 0 ? m.Title : m.Id, 14, "AppText", true), Ui.Text(m.Id, 12, "AppTextMuted"),
                m.Languages.Length > 0 ? Ui.Muted(m.Languages, 12) : new TextBlock(), chips, actions), 12, "AppSurfaceAlt"));
        }
        _installed.Children.Add(grid);
    }

    void RenderCatalog()
    {
        _catalog.Children.Clear();
        _progress.Clear();
        var have = SpeechService.Installed.Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var grid = Ui.Cards(300, 3, 10);
        grid.EqualRowHeights = false;
        foreach (var e in SpeechCatalog.Entries.Where(e => e.Kind == _catalogKind))
            grid.Children.Add(CatalogCard(e, have.Contains(e.Id)));
        _catalog.Children.Add(grid);
    }

    Border CatalogCard(SpeechCatalogEntry e, bool installed)
    {
        var prog = Ui.Muted("", 12);
        _progress[e.Id] = prog;
        HfDownload? running;
        lock (HuggingFace.Downloads) running = HuggingFace.Downloads.FirstOrDefault(d => d.Kind == "speech" && d.Repo == e.Repo && d.State is "queued" or "downloading" or "configuring");
        if (running != null) prog.Text = $"{running.Fraction:P0}";
        FrameworkElement action = installed
            ? Ui.Chip(Loc.T("speech.installed"), "AppSuccess", "AppSuccessSoft", "")
            : Ui.Btn(Loc.T("hub.download"), "", async () => await InstallAsync(e), true);
        return Ui.Card(Ui.Col(6, Ui.Text(e.Title, 14, "AppText", true), Ui.Muted(e.Languages, 12), Ui.Muted(e.Notes, 12),
            new VariableWrap { Spacing = 6, Children = { Ui.Chip(Fmt.Bytes(e.Size), "AppTextMuted", "AppSurfaceAlt"), Ui.Chip(e.Repo.Split('/')[0], "AppTextMuted", "AppSurfaceAlt") } },
            new VariableWrap { Spacing = 8, Children = { action, prog } }), 12, "AppSurfaceAlt");
    }

    async Task InstallAsync(SpeechCatalogEntry e)
    {
        try
        {
            Save();
            if (!_progress.ContainsKey(e.Id)) { var tb = Ui.Muted("", 12); _progress[e.Id] = tb; _catalog.Children.Add(Ui.Row(8, Ui.Text(e.Repo, 12), tb)); }
            _progress[e.Id].Text = Loc.T("hub.state.queued");
            await SpeechService.InstallAsync(e);
            Notifier.Show(Loc.T("speech.downloading"), e.Title, ToastKind.Info);
        }
        catch (Exception ex) { Notifier.Show(Loc.T("hub.failed"), ex.Message, ToastKind.Error); }
    }

    async Task SearchAsync(string q)
    {
        _catalog.Children.Clear();
        _catalog.Children.Add(Ui.Muted(Loc.T("hub.searching"), 13));
        try
        {
            var res = await SpeechCatalog.SearchAsync(q, _catalogKind);
            _catalog.Children.Clear();
            if (res.Count == 0) { _catalog.Children.Add(Ui.Muted(Loc.T("hub.noResults"), 13)); return; }
            var have = SpeechService.Installed.Select(m => m.Repo).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var grid = Ui.Cards(300, 3, 10);
            grid.EqualRowHeights = false;
            foreach (var r in res.Take(60))
            {
                var e = SpeechService.CustomEntry(r.Id) with { Kind = _catalogKind, Title = r.Id.Split('/').Last(), Notes = Loc.F("speech.downloads", Fmt.Num(r.Downloads)) };
                grid.Children.Add(CatalogCard(e, have.Contains(r.Id)));
            }
            _catalog.Children.Add(grid);
            _catalog.Children.Add(Ui.Btn(Loc.T("speech.backToCatalog"), "", RenderCatalog));
        }
        catch (Exception ex) { _catalog.Children.Clear(); _catalog.Children.Add(Ui.Muted(ex.Message, 13)); }
    }

    // ------------------------------------------------------------------ try it

    Border TryCard()
    {
        var grid = Ui.Cards(380, 2);
        grid.EqualRowHeights = false;

        // speech to text
        var sttModel = Ui.Combo(SpeechService.Installed.Where(m => m.Kind == "stt").Select(m => (m.Id, m.Title.Length > 0 ? m.Title : m.Id)), SpeechService.Resolve(null, "stt")?.Id ?? "");
        var sttLang = new TextBox { PlaceholderText = "auto", Text = "" };
        var translate = new CheckBox { Content = Loc.T("speech.translate") };
        var sttOut = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MinHeight = 90, FlowDirection = FlowDirection.LeftToRight };
        var sttStatus = Ui.Muted("", 12);
        var pick = Ui.Btn(Loc.T("speech.pickAudio"), "", async () =>
        {
            var f = await Ui.PickFileAsync(".wav", ".mp3", ".m4a", ".ogg", ".opus", ".flac", ".webm", ".mp4", ".aac");
            if (f == null) return;
            var m = SpeechService.Resolve(Ui.ComboValue(sttModel), "stt");
            if (m == null) { sttStatus.Text = Loc.T("speech.noneInstalled"); return; }
            sttStatus.Text = Loc.T("speech.transcribing");
            sttOut.Text = "";
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var lease = await ResourceManager.AcquireSpeechAsync(m.Id, CancellationToken.None);
                var t = await SpeechService.TranscribeAsync(m, await File.ReadAllBytesAsync(f), sttLang.Text, translate.IsChecked == true, CancellationToken.None);
                sttOut.Text = t.Text;
                sttOut.FlowDirection = t.Text.Any(ch => ch >= 0x0590 && ch <= 0x06FF) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
                sttStatus.Text = Loc.F("speech.transcribed", Fmt.Duration(TimeSpan.FromSeconds(t.Duration)), Fmt.Ms(sw.ElapsedMilliseconds));
            }
            catch (Exception ex) { sttStatus.Text = ex.Message; }
        }, true);
        grid.Children.Add(Ui.Card(Ui.Col(10, Head("", Loc.T("speech.trySTT"), Loc.T("speech.trySTTDesc")), Ui.Field(Loc.T("integ.model"), sttModel),
            Ui.Field(Loc.T("integ.language"), sttLang), translate, pick, sttStatus, sttOut)));

        // text to speech
        var ttsModel = Ui.Combo(SpeechService.Installed.Where(m => m.Kind == "tts").Select(m => (m.Id, m.Title.Length > 0 ? m.Title : m.Id)), SpeechService.Resolve(null, "tts")?.Id ?? "");
        var ttsVoice = new ComboBox { IsEditable = true, HorizontalAlignment = HorizontalAlignment.Stretch };
        void Voices()
        {
            ttsVoice.Items.Clear();
            var m = SpeechService.Resolve(Ui.ComboValue(ttsModel), "tts");
            if (m == null) return;
            foreach (var v in m.VoiceNames.Length > 0 ? m.VoiceNames : new[] { "0" }) ttsVoice.Items.Add(v);
            ttsVoice.SelectedIndex = 0;
        }
        ttsModel.SelectionChanged += (_, _) => Voices();
        Voices();
        var speed = new Slider { Minimum = 0.5, Maximum = 2, StepFrequency = 0.05, Value = 1, Header = Loc.T("speech.speed") };
        var text = new TextBox { Text = Loc.T("speech.sample"), TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MinHeight = 70 };
        var ttsStatus = Ui.Muted("", 12);
        var player = new Windows.Media.Playback.MediaPlayer();
        byte[]? lastWav = null;
        var speak = Ui.Btn(Loc.T("speech.speak"), "", async () =>
        {
            var m = SpeechService.Resolve(Ui.ComboValue(ttsModel), "tts");
            if (m == null) { ttsStatus.Text = Loc.T("speech.noneInstalled"); return; }
            ttsStatus.Text = Loc.T("speech.synthesizing");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var lease = await ResourceManager.AcquireSpeechAsync(m.Id, CancellationToken.None);
                var (samples, rate) = await SpeechService.SynthesizeAsync(m, text.Text, (ttsVoice.SelectedItem as string) ?? ttsVoice.Text, speed.Value, CancellationToken.None);
                lastWav = Audio.Wav(samples, rate);
                var ms = new MemoryStream(lastWav);
                player.Source = Windows.Media.Core.MediaSource.CreateFromStream(ms.AsRandomAccessStream(), "audio/wav");
                player.Play();
                ttsStatus.Text = Loc.F("speech.synthesized", Fmt.Duration(TimeSpan.FromSeconds(samples.Length / (double)rate)), Fmt.Ms(sw.ElapsedMilliseconds));
            }
            catch (Exception ex) { ttsStatus.Text = ex.Message; }
        }, true);
        var save = Ui.Btn(Loc.T("speech.saveWav"), "", async () =>
        {
            if (lastWav == null) return;
            var f = await Ui.SaveFileAsync("speech", "WAV", ".wav");
            if (f != null) await File.WriteAllBytesAsync(f, lastWav);
        });
        Unloaded += (_, _) => player.Dispose();
        grid.Children.Add(Ui.Card(Ui.Col(10, Head("", Loc.T("speech.tryTTS"), Loc.T("speech.tryTTSDesc")), Ui.Field(Loc.T("integ.model"), ttsModel),
            Ui.Field(Loc.T("integ.voice"), ttsVoice), speed, text, new VariableWrap { Spacing = 8, Children = { speak, save } }, ttsStatus)));
        return Ui.Card(Ui.Col(12, Ui.H2(Loc.T("speech.tryTitle")), Ui.Muted(Loc.T("speech.tryDesc"), 13), grid), 18);
    }
}
