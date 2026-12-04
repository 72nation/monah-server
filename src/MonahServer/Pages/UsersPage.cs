using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MonahServer.Controls;
using MonahServer.Core;
using MonahServer.Gateway;

namespace MonahServer.Pages;

/// <summary>API users: create (generated or custom key), edit permissions and limits, rotate, disable, delete, open stats.</summary>
public sealed class UsersPage : UserControl
{
    readonly AdaptiveGrid _grid = Ui.Cards(360, 4);
    readonly TextBox _filter = new() { PlaceholderText = Loc.T("users.filter") };
    readonly ComboBox _kind = Ui.Combo(new[] { ("", Loc.T("users.allKinds")), ("person", Loc.T("kind.person")), ("agent", Loc.T("kind.agent")), ("service", Loc.T("kind.service")) }, "");
    readonly InfoBar _warn = new() { IsClosable = false };
    Dictionary<string, UserSummary> _month = new();

    public UsersPage()
    {
        var (root, body, actions) = Ui.Page(Loc.T("nav.users"), Loc.T("users.subtitle"));
        actions.Children.Add(Ui.Btn(Loc.T("users.new"), "", () => _ = CreateAsync(), true));
        actions.Children.Add(Ui.Btn(Loc.T("users.custom"), "", () => _ = CreateCustomAsync()));
        actions.Children.Add(Ui.Btn(Loc.T("nav.usage"), "", () => App.Current.MainWindowRef?.Navigate("usage")));
        Content = root;
        body.Children.Add(_warn);
        var bar = new Grid { ColumnSpacing = 10 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.Children.Add(_filter);
        _kind.MinWidth = 160;
        Grid.SetColumn(_kind, 1);
        bar.Children.Add(_kind);
        body.Children.Add(bar);
        body.Children.Add(_grid);
        _filter.TextChanged += (_, _) => Render();
        _kind.SelectionChanged += (_, _) => Render();
        Loaded += (_, _) => { UsersStore.Changed += OnChanged; Render(); };
        Unloaded += (_, _) => UsersStore.Changed -= OnChanged;
    }

    void OnChanged() => DispatcherQueue.TryEnqueue(Render);

    void Render()
    {
        var users = UsersStore.All;
        _warn.IsOpen = users.Count == 0 || !users.Any(u => u.IsAdmin && u.Enabled);
        _warn.Severity = InfoBarSeverity.Warning;
        _warn.Title = users.Count == 0 ? Loc.T("users.noneTitle") : Loc.T("users.noAdminTitle");
        _warn.Message = users.Count == 0 ? Loc.T("users.noneBody") : Loc.T("users.noAdminBody");
        try
        {
            var start = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
            _month = UsageDb.Summaries(start, DateTime.Now.AddMinutes(1)).ToDictionary(s => s.UserId);
        }
        catch { _month = new(); }
        _grid.Children.Clear();
        var f = _filter.Text.Trim();
        var k = Ui.ComboValue(_kind);
        foreach (var u in users.OrderByDescending(u => u.IsAdmin).ThenBy(u => u.Name))
        {
            if (f.Length > 0 && !u.Name.Contains(f, StringComparison.OrdinalIgnoreCase) && !u.Description.Contains(f, StringComparison.OrdinalIgnoreCase)) continue;
            if (k.Length > 0 && u.Kind != k) continue;
            _grid.Children.Add(Card(u));
        }
        if (_grid.Children.Count == 0 && users.Count > 0) _grid.Children.Add(Ui.Muted(Loc.T("users.noMatch")));
    }

    Border Card(ApiUser u)
    {
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Windows.UI.Color color;
        try { color = Fmt.Hex(u.Color); } catch { color = Fmt.Hex("#6366F1"); }
        var avatar = new Border
        {
            Width = 42, Height = 42, CornerRadius = new CornerRadius(21), Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(color),
            Child = new FontIcon { Glyph = u.Kind switch { "agent" => "", "service" => "", _ => "" }, FontSize = 18, Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White) },
        };
        head.Children.Add(avatar);
        var t = Ui.Col(2, Ui.Text(u.Name, 16, "AppText", true, false), Ui.Muted(u.Description.Length > 0 ? u.Description : Loc.T("kind." + u.Kind), 12));
        Grid.SetColumn(t, 1);
        head.Children.Add(t);
        var toggle = new ToggleSwitch { IsOn = u.Enabled, OnContent = "", OffContent = "", MinWidth = 0 };
        toggle.Toggled += (_, _) => { u.Enabled = toggle.IsOn; UsersStore.Update(u); Notifier.Show(toggle.IsOn ? Loc.F("users.enabled", u.Name) : Loc.F("users.disabled", u.Name)); };
        ToolTipService.SetToolTip(toggle, Loc.T("users.enabledTip"));
        Grid.SetColumn(toggle, 2);
        head.Children.Add(toggle);

        var chips = new List<UIElement>();
        chips.Add(u.IsAdmin ? Ui.Chip(Loc.T("role.admin"), "AppWarning", "AppWarningSoft", "") : Ui.Chip(Loc.T("role.user"), "AppAccent", "AppAccentSoft"));
        if (u.CustomKey) chips.Add(Ui.Chip(Loc.T("users.customKey"), "AppDanger", "AppDangerSoft", ""));
        if (!u.Enabled) chips.Add(Ui.StatusChip("disabled"));
        if (u.Expired) chips.Add(Ui.StatusChip("expired"));
        chips.Add(Ui.Chip(u.AllowedModels.Count == 0 ? Loc.T("users.allModels") : string.Join(", ", u.AllowedModels), "AppTextMuted", "AppSurfaceAlt", ""));
        if (u.RateLimitPerMinute > 0) chips.Add(Ui.Chip(Loc.F("users.rpm", u.RateLimitPerMinute), "AppTextMuted", "AppSurfaceAlt"));
        if (u.MaxConcurrent > 0) chips.Add(Ui.Chip(Loc.F("users.conc", u.MaxConcurrent), "AppTextMuted", "AppSurfaceAlt"));

        _month.TryGetValue(u.Id, out var s);
        long tokens = (s?.PromptTokens ?? 0) + (s?.CompletionTokens ?? 0);
        var stats = Ui.Cards(110, 3, 8);
        stats.Children.Add(Ui.Col(0, Ui.Label(Loc.T("users.monthReq")), Ui.Big(Fmt.Num(s?.Requests ?? 0), 20)));
        stats.Children.Add(Ui.Col(0, Ui.Label(Loc.T("users.monthTok")), Ui.Big(Fmt.Num(tokens), 20)));
        stats.Children.Add(Ui.Col(0, Ui.Label(Loc.T("users.lastUsed")), Ui.Text(Fmt.Ago(u.LastUsedAt), 14, "AppText", true, false)));
        var col = Ui.Col(12, head, Ui.WrapPanel(6, chips), stats);
        if (u.MonthlyTokenQuota > 0)
        {
            var m = new Meter();
            m.Set((double)tokens / u.MonthlyTokenQuota);
            col.Children.Add(Ui.Col(4, Ui.Muted(Loc.F("users.quotaUse", Fmt.Num(tokens), Fmt.Num(u.MonthlyTokenQuota)), 12), m));
        }
        col.Children.Add(Ui.Muted(Loc.F("users.keyLine", u.KeyPreview, u.CreatedAt.ToString("d"), u.ExpiresAt?.ToString("d") ?? Loc.T("common.never"), u.LastIp ?? "—"), 11));
        var buttons = new VariableWrap { Spacing = 8 };
        buttons.Children.Add(Ui.Btn(Loc.T("users.stats"), "", () => App.Current.MainWindowRef?.Show(new UsagePage(u.Id)), true));
        buttons.Children.Add(Ui.Btn(Loc.T("common.edit"), "", () => _ = EditAsync(u)));
        buttons.Children.Add(Ui.IconBtn("", Loc.T("users.rotate"), () => _ = RotateAsync(u)));
        buttons.Children.Add(Ui.IconBtn("", Loc.T("common.delete"), () => _ = DeleteAsync(u)));
        col.Children.Add(buttons);
        return Ui.Card(col);
    }

    async Task CreateAsync()
    {
        var u = new ApiUser();
        if (!await EditDialogAsync(u, Loc.T("users.newTitle"), null)) return;
        var key = UsersStore.Create(u);
        Notifier.Event("user.created", "API user created", u.Name);
        await Ui.ShowKeyOnceAsync(Loc.F("users.keyFor", u.Name), key, Loc.T("users.keyOnceBody"));
    }

    async Task CreateCustomAsync()
    {
        // 1) security warning popup
        var understand = new CheckBox { Content = Loc.T("custom.understand") };
        var warn = Ui.Col(12,
            new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Error, Title = Loc.T("custom.warnTitle"), Message = Loc.T("custom.warnLead") },
            Ui.Text(Loc.T("custom.risk1"), 13), Ui.Text(Loc.T("custom.risk2"), 13), Ui.Text(Loc.T("custom.risk3"), 13), Ui.Text(Loc.T("custom.risk4"), 13),
            Ui.Muted(Loc.T("custom.recommend"), 12), understand);
        var d1 = Ui.Dialog(Loc.T("custom.title"), new ScrollViewer { Content = warn, MaxHeight = 520 }, Loc.T("custom.continue"));
        d1.IsPrimaryButtonEnabled = false;
        understand.Checked += (_, _) => d1.IsPrimaryButtonEnabled = true;
        understand.Unchecked += (_, _) => d1.IsPrimaryButtonEnabled = false;
        if (await d1.ShowAsync() != ContentDialogResult.Primary) return;

        // 2) key + user details (full permissions)
        var u = new ApiUser { Role = UserRole.Admin, Kind = "service", Color = "#EF4444" };
        var keyBox = new PasswordBox { PlaceholderText = Loc.T("custom.keyHint"), PasswordRevealMode = PasswordRevealMode.Peek };
        var strength = Ui.Muted("", 12);
        var meter = new Meter { AutoColor = false, BrushKey = "AppDanger" };
        keyBox.PasswordChanged += (_, _) =>
        {
            var (score, label) = Strength(keyBox.Password);
            meter.BrushKey = score < 0.5 ? "AppDanger" : score < 0.8 ? "AppWarning" : "AppSuccess";
            meter.Set(score);
            strength.Text = label;
        };
        var extra = Ui.Col(8, Ui.Field(Loc.T("custom.key"), keyBox, Loc.T("custom.keyHelp")), meter, strength);
        if (!await EditDialogAsync(u, Loc.T("custom.detailsTitle"), extra, forceAdmin: true, validate: () =>
            keyBox.Password.Trim().Length < 16 ? Loc.T("custom.tooShort") : UsersStore.Authenticate(keyBox.Password) != null ? Loc.T("custom.inUse") : null)) return;
        try
        {
            UsersStore.CreateWithCustomKey(u, keyBox.Password);
            Notifier.Event("user.created", "API user created", u.Name + " (custom key)");
        }
        catch (Exception ex) { await Ui.InfoAsync(Loc.T("custom.failed"), ex.Message); }
    }

    static (double, string) Strength(string k)
    {
        k = k.Trim();
        if (k.Length == 0) return (0, "");
        int classes = (k.Any(char.IsLower) ? 1 : 0) + (k.Any(char.IsUpper) ? 1 : 0) + (k.Any(char.IsDigit) ? 1 : 0) + (k.Any(c => !char.IsLetterOrDigit(c)) ? 1 : 0);
        double bits = k.Length * Math.Log2(Math.Max(10, classes * 20));
        double score = Math.Clamp(bits / 200, 0, 1);
        return (score, Loc.F("custom.strength", (int)bits, k.Length));
    }

    async Task EditAsync(ApiUser u)
    {
        var copy = System.Text.Json.JsonSerializer.Deserialize<ApiUser>(System.Text.Json.JsonSerializer.Serialize(u))!;
        if (!await EditDialogAsync(copy, Loc.F("users.editTitle", u.Name), null, forceAdmin: u.CustomKey)) return;
        UsersStore.Update(copy);
        Notifier.Show(Loc.F("users.saved", copy.Name), "", ToastKind.Success);
    }

    async Task RotateAsync(ApiUser u)
    {
        if (!await Ui.ConfirmAsync(Loc.T("users.rotateTitle"), Loc.F("users.rotateBody", u.Name), Loc.T("users.rotate"), true)) return;
        var key = UsersStore.Rotate(u);
        await Ui.ShowKeyOnceAsync(Loc.F("users.keyFor", u.Name), key, Loc.T("users.keyOnceBody"));
    }

    async Task DeleteAsync(ApiUser u)
    {
        var alsoUsage = new CheckBox { Content = Loc.T("users.deleteUsage") };
        var d = Ui.Dialog(Loc.T("users.deleteTitle"), Ui.Col(12, Ui.Text(Loc.F("users.deleteBody", u.Name)), alsoUsage), Loc.T("common.delete"));
        if (await d.ShowAsync() != ContentDialogResult.Primary) return;
        UsersStore.Delete(u.Id);
        if (alsoUsage.IsChecked == true) UsageDb.DeleteUser(u.Id);
        Notifier.Show(Loc.F("users.deleted", u.Name), "", ToastKind.Success);
    }

    /// <summary>Shared create/edit form. Returns false when cancelled.</summary>
    static async Task<bool> EditDialogAsync(ApiUser u, string title, UIElement? extra, bool forceAdmin = false, Func<string?>? validate = null)
    {
        var name = new TextBox { Text = u.Name };
        var desc = new TextBox { Text = u.Description };
        var kind = Ui.Combo(new[] { ("person", Loc.T("kind.person")), ("agent", Loc.T("kind.agent")), ("service", Loc.T("kind.service")) }, u.Kind);
        var role = Ui.Combo(new[] { ("User", Loc.T("role.user")), ("Admin", Loc.T("role.admin")) }, u.Role.ToString());
        role.IsEnabled = !forceAdmin;
        if (forceAdmin) role.SelectedIndex = 1;
        var models = new StackPanel { Spacing = 2 };
        var all = new CheckBox { Content = Loc.T("users.allModels"), IsChecked = u.AllowedModels.Count == 0 };
        models.Children.Add(all);
        var boxes = new List<CheckBox>();
        foreach (var p in App.Current.Presets.Models)
        {
            var cb = new CheckBox { Content = p.Name, IsChecked = u.AllowedModels.Contains(p.Name, StringComparer.OrdinalIgnoreCase), IsEnabled = u.AllowedModels.Count > 0 };
            boxes.Add(cb);
            models.Children.Add(cb);
        }
        all.Checked += (_, _) => boxes.ForEach(b => b.IsEnabled = false);
        all.Unchecked += (_, _) => boxes.ForEach(b => b.IsEnabled = true);
        var rpm = Ui.Number(u.RateLimitPerMinute, 0, 100000);
        var conc = Ui.Number(u.MaxConcurrent, 0, 1000);
        var quota = Ui.Number(u.MonthlyTokenQuota, 0, 1e13, 100000);
        var expires = new CalendarDatePicker { Date = u.ExpiresAt, PlaceholderText = Loc.T("common.never"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var colors = new[] { "#6366F1", "#22D3EE", "#22C55E", "#F59E0B", "#EF4444", "#EC4899", "#8B5CF6", "#14B8A6" };
        var color = Ui.Combo(colors.Select(c => (c, c)), colors.Contains(u.Color) ? u.Color : colors[0]);
        var notes = new TextBox { Text = u.Notes, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60 };
        var err = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };

        var grid = Ui.Cards(240, 2, 14);
        grid.Children.Add(Ui.Field(Loc.T("users.name"), name));
        grid.Children.Add(Ui.Field(Loc.T("users.kind"), kind));
        var descF = Ui.Field(Loc.T("users.description"), desc);
        AdaptiveGrid.SetFullRow(descF, true);
        grid.Children.Add(descF);
        grid.Children.Add(Ui.Field(Loc.T("users.role"), role, forceAdmin ? Loc.T("users.roleCustom") : Loc.T("users.roleHelp")));
        grid.Children.Add(Ui.Field(Loc.T("users.expires"), expires));
        grid.Children.Add(Ui.Field(Loc.T("users.rpmLabel"), rpm, Loc.T("users.zeroNoLimit")));
        grid.Children.Add(Ui.Field(Loc.T("users.concLabel"), conc, Loc.T("users.zeroNoLimit")));
        grid.Children.Add(Ui.Field(Loc.T("users.quotaLabel"), quota, Loc.T("users.zeroNoLimit")));
        grid.Children.Add(Ui.Field(Loc.T("users.color"), color));
        var modelsF = Ui.Field(Loc.T("users.models"), models);
        AdaptiveGrid.SetFullRow(modelsF, true);
        grid.Children.Add(modelsF);
        var notesF = Ui.Field(Loc.T("users.notes"), notes);
        AdaptiveGrid.SetFullRow(notesF, true);
        grid.Children.Add(notesF);
        var content = Ui.Col(14, err);
        if (extra != null) content.Children.Add(extra);
        content.Children.Add(grid);
        var d = Ui.Dialog(title, new ScrollViewer { Content = content, MaxHeight = 620, Padding = new Thickness(0, 0, 12, 0) }, Loc.T("common.save"));
        d.PrimaryButtonClick += (_, e) =>
        {
            string? problem = name.Text.Trim().Length == 0 ? Loc.T("users.errName")
                : UsersStore.All.Any(x => x.Id != u.Id && x.Name.Equals(name.Text.Trim(), StringComparison.OrdinalIgnoreCase)) ? Loc.T("users.errDup")
                : validate?.Invoke();
            if (problem != null) { err.Message = problem; err.IsOpen = true; e.Cancel = true; }
        };
        if (await d.ShowAsync() != ContentDialogResult.Primary) return false;
        u.Name = name.Text.Trim();
        u.Description = desc.Text.Trim();
        u.Kind = Ui.ComboValue(kind);
        u.Role = forceAdmin || Ui.ComboValue(role) == "Admin" ? UserRole.Admin : UserRole.User;
        u.AllowedModels = all.IsChecked == true ? new() : boxes.Where(b => b.IsChecked == true).Select(b => (string)b.Content).ToList();
        u.RateLimitPerMinute = double.IsNaN(rpm.Value) ? 0 : (int)rpm.Value;
        u.MaxConcurrent = double.IsNaN(conc.Value) ? 0 : (int)conc.Value;
        u.MonthlyTokenQuota = double.IsNaN(quota.Value) ? 0 : (long)quota.Value;
        u.ExpiresAt = expires.Date?.DateTime.Date.AddDays(1).AddSeconds(-1);
        u.Color = Ui.ComboValue(color);
        u.Notes = notes.Text;
        return true;
    }
}
