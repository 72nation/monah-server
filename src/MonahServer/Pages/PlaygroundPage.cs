using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MonahServer.Controls;
using MonahServer.Core;
using MonahServer.Services;

namespace MonahServer.Pages;

/// <summary>
/// Chat with any model straight on the router (no API key needed, not counted as user usage):
/// streaming, reasoning effort, thinking panel, image attachments and live tokens/s.
/// </summary>
public sealed class PlaygroundPage : UserControl
{
    readonly App _app = App.Current;
    readonly ComboBox _model = new() { MinWidth = 180 };
    readonly ComboBox _effort = Ui.Combo(new[] { ("", Loc.T("play.effortDefault")), ("off", "off"), ("low", "low"), ("high", "high"), ("xhigh", "xhigh") }, "");
    readonly TextBox _system = new() { PlaceholderText = Loc.T("play.systemHint"), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 120 };
    readonly TextBox _input = new() { PlaceholderText = Loc.T("play.inputHint"), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64, MaxHeight = 220 };
    readonly StackPanel _messages = new() { Spacing = 14 };

    /// <summary>Placeholder shown in the empty conversation, centred in the chat area.</summary>
    static UIElement EmptyState()
    {
        var icon = Ui.Icon("", 32, "IcoPink");
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        var text = Ui.Muted(Loc.T("play.empty"), 13);
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.TextAlignment = TextAlignment.Center;
        return new StackPanel { Tag = "empty", Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 90, 0, 0), Children = { icon, text } };
    }
    readonly ScrollViewer _scroll = new();
    readonly TextBlock _stats = Ui.Muted("", 12);
    readonly StackPanel _attachments = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    readonly NumberBox _maxTokens = new() { Value = 4096, Minimum = 16, Maximum = 262144, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly Button _send, _stop;
    readonly List<JsonObject> _history = new();
    readonly List<(string name, string dataUrl)> _images = new();
    CancellationTokenSource? _cts;

    public PlaygroundPage() : this(null) { }

    public PlaygroundPage(string? model)
    {
        var (root, body, actions) = Ui.Page(Loc.T("nav.playground"), Loc.T("play.subtitle"));
        actions.Children.Add(Ui.Btn(Loc.T("play.clear"), "", () => { _history.Clear(); _messages.Children.Clear(); _messages.Children.Add(EmptyState()); _stats.Text = ""; }));
        Content = root;

        var settings = Ui.Cards(200, 4, 12);
        settings.Children.Add(Ui.Field(Loc.T("play.model"), _model));
        settings.Children.Add(Ui.Field(Loc.T("play.effort"), _effort));
        settings.Children.Add(Ui.Field(Loc.T("play.maxTokens"), _maxTokens));
        var sys = Ui.Field(Loc.T("play.system"), _system);
        AdaptiveGrid.SetFullRow(sys, true);
        settings.Children.Add(sys);
        body.Children.Add(Ui.Card(settings, 14));

        _scroll.Content = _messages;
        _scroll.MinHeight = 260;
        _scroll.MaxHeight = 640;
        body.Children.Add(Ui.Card(_scroll, 16));

        _send = Ui.Btn(Loc.T("play.send"), "", () => _ = SendAsync(), true);
        _stop = Ui.Btn(Loc.T("play.stop"), "", () => _cts?.Cancel());
        _stop.IsEnabled = false;
        var attach = Ui.IconBtn("", Loc.T("play.attach"), () => _ = AttachAsync());
        var inputRow = new Grid { ColumnSpacing = 8 };
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inputRow.Children.Add(attach);
        Grid.SetColumn(_input, 1);
        inputRow.Children.Add(_input);
        var btns = Ui.Col(6, _send, _stop);
        Grid.SetColumn(btns, 2);
        inputRow.Children.Add(btns);
        body.Children.Add(Ui.Card(Ui.Col(8, _attachments, inputRow, _stats), 12));

        _input.KeyDown += (_, e) =>
        {
            var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (e.Key == Windows.System.VirtualKey.Enter && ctrl) { e.Handled = true; _ = SendAsync(); }
        };
        Loaded += (_, _) =>
        {
            _model.Items.Clear();
            foreach (var p in _app.Presets.Models) _model.Items.Add(p.Name);
            var pick = model ?? _app.LastModels.FirstOrDefault(m => m.Status == "loaded")?.Id ?? _app.Presets.Models.FirstOrDefault()?.Name;
            _model.SelectedItem = pick;
            if (_messages.Children.Count == 0) _messages.Children.Add(EmptyState());
        };
    }

    async Task AttachAsync()
    {
        var path = await Ui.PickFileAsync(".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp");
        if (path == null) return;
        var ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        var mime = ext switch { "jpg" or "jpeg" => "image/jpeg", "webp" => "image/webp", "gif" => "image/gif", "bmp" => "image/bmp", _ => "image/png" };
        var url = $"data:{mime};base64,{Convert.ToBase64String(await File.ReadAllBytesAsync(path))}";
        _images.Add((Path.GetFileName(path), url));
        RenderAttachments();
    }

    void RenderAttachments()
    {
        _attachments.Children.Clear();
        foreach (var im in _images.ToList())
        {
            var chip = Ui.Chip(im.name, "AppAccent", "AppAccentSoft", "");
            var b = new Button { Content = chip, Padding = new Thickness(0), Background = null, BorderThickness = new Thickness(0) };
            ToolTipService.SetToolTip(b, Loc.T("play.removeAttachment"));
            b.Click += (_, _) => { _images.Remove(im); RenderAttachments(); };
            _attachments.Children.Add(b);
        }
    }

    (Border bubble, TextBlock text, Expander thinking, TextBlock thinkText) Bubble(string role, string text)
    {
        bool user = role == "user";
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Foreground = Ui.B(user ? "AppOnAccent" : "AppText"), FontSize = 14 };
        var thinkText = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Foreground = Ui.B("AppTextMuted"), FontSize = 12 };
        var thinking = new Expander { Header = Loc.T("play.thinking"), Content = new ScrollViewer { Content = thinkText, MaxHeight = 260 }, Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var inner = Ui.Col(8, Ui.Label(user ? Loc.T("play.you") : (_model.SelectedItem as string ?? "model")), thinking, t);
        var b = new Border
        {
            Background = user ? Ui.B("AppAccent") : Ui.B("AppSurfaceAlt"),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 10, 14, 12),
            HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
            MaxWidth = user ? 760 : double.PositiveInfinity,
            Child = inner,
        };
        if (user) ((TextBlock)inner.Children[0]).Foreground = Ui.B("AppOnAccent");
        return (b, t, thinking, thinkText);
    }

    async Task SendAsync()
    {
        var text = _input.Text.Trim();
        var model = _model.SelectedItem as string;
        if ((text.Length == 0 && _images.Count == 0) || model == null || _cts != null) return;
        if (_app.Server.State != ServerState.Running) { Notifier.Show(Loc.T("models.serverOff"), Loc.T("models.serverOffBody"), ToastKind.Warning); return; }
        if (_history.Count == 0) _messages.Children.Clear();

        JsonNode content = text;
        if (_images.Count > 0)
        {
            var arr = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } };
            foreach (var im in _images) arr.Add(new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = im.dataUrl } });
            content = arr;
        }
        _history.Add(new JsonObject { ["role"] = "user", ["content"] = content });
        var (ub, _, _, _) = Bubble("user", text + (_images.Count > 0 ? $"\n📎 {string.Join(", ", _images.Select(i => i.name))}" : ""));
        foreach (var ph in _messages.Children.OfType<FrameworkElement>().Where(c => c.Tag as string == "empty").ToList()) _messages.Children.Remove(ph);
        _messages.Children.Add(ub);
        _input.Text = "";
        _images.Clear();
        RenderAttachments();

        var (ab, at, thinking, thinkText) = Bubble("assistant", "…");
        _messages.Children.Add(ab);
        Scroll();

        var msgs = new JsonArray();
        if (_system.Text.Trim().Length > 0) msgs.Add(new JsonObject { ["role"] = "system", ["content"] = _system.Text.Trim() });
        foreach (var h in _history) msgs.Add(h.DeepClone());
        var req = new JsonObject { ["model"] = model, ["messages"] = msgs, ["stream"] = true, ["max_tokens"] = (int)_maxTokens.Value, ["stream_options"] = new JsonObject { ["include_usage"] = true } };
        if (Ui.ComboValue(_effort) is { Length: > 0 } eff) req["reasoning_effort"] = eff;

        _cts = new CancellationTokenSource();
        _send.IsEnabled = false;
        _stop.IsEnabled = true;
        var answer = new StringBuilder();
        var reasoning = new StringBuilder();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long firstMs = -1;
        int chunks = 0;
        string? timings = null;
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan };
            using var msg = new HttpRequestMessage(HttpMethod.Post, _app.Server.InternalBase + "/v1/chat/completions") { Content = new StringContent(req.ToJsonString(), Encoding.UTF8, "application/json") };
            msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _app.Server.InternalKey);
            at.Text = Loc.T("play.waiting");
            using var resp = await http.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, _cts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                at.Text = $"HTTP {(int)resp.StatusCode}: {await resp.Content.ReadAsStringAsync()}";
                at.Foreground = Ui.B("AppDanger");
                _history.RemoveAt(_history.Count - 1);
                return;
            }
            using var reader = new StreamReader(await resp.Content.ReadAsStreamAsync(_cts.Token));
            var lastUi = DateTime.MinValue;
            while (await reader.ReadLineAsync(_cts.Token) is { } line)
            {
                if (!line.StartsWith("data:")) continue;
                var data = line[5..].Trim();
                if (data == "[DONE]") break;
                JsonNode? n;
                try { n = JsonNode.Parse(data); } catch { continue; }
                var delta = n?["choices"]?[0]?["delta"];
                if (delta?["reasoning_content"]?.ToString() is { Length: > 0 } r) { reasoning.Append(r); chunks++; }
                if (delta?["content"]?.ToString() is { Length: > 0 } c) { answer.Append(c); chunks++; }
                if (firstMs < 0 && chunks > 0) firstMs = sw.ElapsedMilliseconds;
                if (n?["timings"] is JsonNode t)
                    timings = Loc.F("play.timings", t["prompt_n"], Fmt.Inv1(t["prompt_per_second"]?.GetValue<double>() ?? 0), t["predicted_n"], Fmt.Inv1(t["predicted_per_second"]?.GetValue<double>() ?? 0));
                if ((DateTime.Now - lastUi).TotalMilliseconds > 60)
                {
                    lastUi = DateTime.Now;
                    Render();
                }
            }
            Render();
            _history.Add(new JsonObject { ["role"] = "assistant", ["content"] = answer.ToString() });
        }
        catch (OperationCanceledException) { at.Text = answer + "\n\n" + Loc.T("play.stopped"); _history.Add(new JsonObject { ["role"] = "assistant", ["content"] = answer.ToString() }); }
        catch (Exception ex) { at.Text = ex.Message; at.Foreground = Ui.B("AppDanger"); }
        finally
        {
            _cts = null;
            _send.IsEnabled = true;
            _stop.IsEnabled = false;
            sw.Stop();
            _stats.Text = (timings ?? Loc.F("play.chunks", chunks)) + "  ·  " + Loc.F("play.ttft", Fmt.Ms(Math.Max(0, firstMs)), Fmt.Ms(sw.ElapsedMilliseconds));
        }

        void Render()
        {
            at.Text = answer.Length > 0 ? answer.ToString() : reasoning.Length > 0 ? Loc.T("play.thinkingNow") : "…";
            if (reasoning.Length > 0)
            {
                thinking.Visibility = Visibility.Visible;
                thinkText.Text = reasoning.ToString();
                thinking.Header = Loc.F("play.thoughtFor", reasoning.Length);
            }
            var ms = sw.ElapsedMilliseconds - Math.Max(0, firstMs);
            if (firstMs >= 0 && ms > 300) _stats.Text = Loc.F("play.live", Fmt.Inv1(chunks / (ms / 1000.0)), chunks);
            Scroll();
        }
    }

    void Scroll() => DispatcherQueue.TryEnqueue(() => _scroll.ChangeView(null, _scroll.ScrollableHeight, null, true));
}
