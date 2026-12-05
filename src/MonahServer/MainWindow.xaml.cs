using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using MonahServer.Controls;
using MonahServer.Core;
using MonahServer.Gateway;
using MonahServer.Pages;
using MonahServer.Services;
using Windows.Graphics;
using Microsoft.UI.Dispatching;

namespace MonahServer;

/// <summary>
/// Shell: custom title bar (status, notifications, quick theme/language), adaptive NavigationView
/// (left pane → compact → minimal as the window narrows), page host and the side toast stack.
/// </summary>
public sealed partial class MainWindow : Window
{
    bool _reallyClose;
    readonly Grid _titleBar = new() { Height = 48 };
    readonly NavigationView _nav = new();
    readonly ZoomHost _zoom = new();
    readonly ColumnDefinition _captionCol = new() { Width = GridLength.Auto };
    readonly StackPanel _captions = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Stretch };
    readonly FontIcon _maxIcon = new() { Glyph = "", FontSize = 10 };
    StackPanel? _titleActions;
    readonly ContentControl _host = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    readonly StackPanel _toasts = new() { Spacing = 10, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 20, 20), MaxWidth = 380 };
    readonly Ellipse _dot = new() { Width = 8, Height = 8 };
    readonly TextBlock _statusText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _titleText = new() { Text = "Monah Server", FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    readonly InfoBadge _badge = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 0), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Right, IsHitTestVisible = false };
    string _current = "dash";

    public static readonly (string Tag, string Key)[] PageList =
    {
        ("dash", "nav.dashboard"), ("models", "nav.models"), ("hub", "nav.hub"), ("users", "nav.users"), ("usage", "nav.usage"),
        ("playground", "nav.playground"), ("agents", "nav.agents"), ("integrations", "nav.integrations"), ("workflows", "nav.workflows"),
        ("resources", "nav.resources"), ("logs", "nav.logs"), ("settings", "nav.settings"), ("help", "nav.help"),
    };

    /// <summary>Pages shown in the footer of the menu.</summary>
    static readonly HashSet<string> Footer = new() { "settings", "help" };

    /// <summary>Glyphs of the Workflows sub items (one per task type).</summary>
    static readonly Dictionary<string, string> TaskGlyphs = new()
    {
        ["image"] = "", ["edit"] = "", ["3d"] = "", ["video"] = "", ["audio"] = "",
    };

    /// <summary>Icon colour of each page (Ico* brushes from ThemeService.IconPalette), so pages are recognisable at a glance.</summary>
    internal static readonly Dictionary<string, string> NavColors = new()
    {
        ["dash"] = "IcoBlue", ["models"] = "IcoViolet", ["hub"] = "IcoAmber", ["users"] = "IcoGreen", ["usage"] = "IcoCyan",
        ["playground"] = "IcoPink", ["agents"] = "IcoIndigo", ["integrations"] = "IcoTeal", ["logs"] = "IcoSlate", ["settings"] = "IcoSlate",
        ["workflows"] = "IcoOrange", ["resources"] = "IcoLime", ["help"] = "IcoBlue",
    };

    static readonly Dictionary<string, string> TaskColors = new()
    {
        ["image"] = "IcoPink", ["edit"] = "IcoViolet", ["3d"] = "IcoTeal", ["video"] = "IcoRed", ["audio"] = "IcoCyan",
    };

    static readonly Dictionary<string, string> Glyphs = new()
    {
        ["dash"] = "", ["models"] = "", ["hub"] = "", ["users"] = "", ["usage"] = "",
        ["playground"] = "", ["agents"] = "", ["integrations"] = "", ["logs"] = "", ["settings"] = "",
        ["workflows"] = "", ["resources"] = "", ["help"] = "",
    };

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        // Caption buttons are drawn by the app (inside ZoomHost) so they scale with the interface size;
        // the system ones are removed, the resize border stays.
        if (AppWindow.Presenter is OverlappedPresenter p0) p0.SetBorderAndTitleBar(true, false);
        AppWindow.SetIcon(App.IconPath);
        AppWindow.Title = "Monah Server";
        if (AppWindow.Presenter is OverlappedPresenter op) { op.PreferredMinimumWidth = 440; op.PreferredMinimumHeight = 520; }
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        AppWindow.Resize(new SizeInt32(Math.Min(1360, (int)(area.Width * 0.85)), Math.Min(880, (int)(area.Height * 0.88))));
        AppWindow.Move(new PointInt32(area.X + (area.Width - AppWindow.Size.Width) / 2, area.Y + (area.Height - AppWindow.Size.Height) / 2));

        BuildShell();
        SetTitleBar(_titleBar);
        ApplyAppearance();

        AppWindow.Closing += (s, e) =>
        {
            if (_reallyClose) return;
            if (!ConfigStore.Current.General.CloseToTray) { e.Cancel = true; _ = ConfirmExitAsync(); return; }
            e.Cancel = true;
            AppWindow.Hide();
            App.Current.OnWindowHidden();
        };

        App.Current.Server.StateChanged += () => DispatcherQueue.TryEnqueue(UpdateStatus);
        GatewayHost.StateChanged += () => DispatcherQueue.TryEnqueue(UpdateStatus);
        Notifier.Toast += n => DispatcherQueue.TryEnqueue(() => ShowToast(n));
        Notifier.HistoryChanged += () => DispatcherQueue.TryEnqueue(UpdateBadge);
        Loc.Changed += () => DispatcherQueue.TryEnqueue(() => { BuildNavItems(); ApplyFlow(); UpdateStatus(); Navigate(_current, force: true); });
        ThemeService.Changed += () => DispatcherQueue.TryEnqueue(UpdateStatus);
        UpdateStatus();
        Navigate("dash");
    }

    async Task ConfirmExitAsync()
    {
        await App.Current.ExitAppAsync();
    }

    void BuildShell()
    {
        // title bar
        var icon = new Image { Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "monah-48.png"))), Width = 20, Height = 20 };
        var pill = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 3, 10, 3), VerticalAlignment = VerticalAlignment.Center, Child = Ui.Row(6, _dot, _statusText) };
        pill.Background = Ui.B("AppSurfaceAlt");
        _dot.VerticalAlignment = VerticalAlignment.Center;
        var left = Ui.Row(10, icon, _titleText, pill);
        left.VerticalAlignment = VerticalAlignment.Center;
        left.Margin = new Thickness(16, 0, 0, 0);
        _titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _titleBar.ColumnDefinitions.Add(_captionCol);
        _titleBar.Children.Add(left);
        BuildCaptionButtons();

        var bell = Ui.IconBtn("", Loc.T("notify.center"), () => { }, "IcoAmber");
        bell.Flyout = BuildNotificationFlyout();
        var bellGrid = new Grid();
        bellGrid.Children.Add(bell);
        bellGrid.Children.Add(_badge);
        var themeBtn = Ui.IconBtn("", Loc.T("settings.theme"), () => { }, "IcoPink");
        themeBtn.Flyout = BuildThemeFlyout();
        var langBtn = Ui.IconBtn("", Loc.T("settings.language"), () => { }, "IcoCyan");
        langBtn.Flyout = BuildLanguageFlyout();
        var right = Ui.Row(2, BuildDownloadsButton(), BuildUpdatesButton(), langBtn, themeBtn, bellGrid);
        right.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(right, 1);
        _titleBar.Children.Add(right);
        _titleActions = right;
        _titleBar.SizeChanged += (_, _) => UpdateDragRegions();
        _titleBar.LayoutUpdated += (_, _) => { if (_dragDirty) { _dragDirty = false; UpdateDragRegions(); } };

        // navigation
        _nav.IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed;
        _nav.IsSettingsVisible = false;
        _nav.PaneDisplayMode = NavigationViewPaneDisplayMode.Auto;
        _nav.CompactModeThresholdWidth = 640;
        _nav.ExpandedModeThresholdWidth = 1100;
        _nav.OpenPaneLength = 230;
        _nav.IsTitleBarAutoPaddingEnabled = false;
        _nav.Content = _host;
        // In minimal mode the menu button floats over the content: push pages below it.
        _nav.DisplayModeChanged += (_, e) => _host.Margin = new Thickness(0, e.DisplayMode == NavigationViewDisplayMode.Minimal ? 40 : 0, 0, 0);
        _nav.SelectionChanged += (_, e) =>
        {
            if (e.SelectedItem is NavigationViewItem { Tag: string tag } && tag != _current) Navigate(tag);
        };
        BuildNavItems();

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(_titleBar);
        Grid.SetRow(_nav, 1);
        root.Children.Add(_nav);
        Grid.SetRowSpan(_toasts, 2);
        root.Children.Add(_toasts);
        var overlay = BuildUpdateOverlay();
        Grid.SetRowSpan((FrameworkElement)overlay, 2);
        root.Children.Add(overlay);
        _zoom.Child = root;
        Root.Children.Add(_zoom);
        AddZoomShortcuts();
        Root.Background = Ui.B("AppBackground");
        ApplyFlow();
    }

    void BuildNavItems()
    {
        _nav.MenuItems.Clear();
        _nav.FooterMenuItems.Clear();
        foreach (var (tag, key) in PageList)
        {
            var item = new NavigationViewItem { Content = Loc.T(key), Tag = tag, Icon = new FontIcon { Glyph = Glyphs[tag], Foreground = Ui.B(NavColors.GetValueOrDefault(tag, "AppText")) } };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, Loc.T(key));
            if (tag == "workflows")
            {
                // one sub item per task type, so ComfyUI workflows show in the menu by what they make
                foreach (var t in Pages.WorkflowsPage.Tasks.Skip(1))
                {
                    var sub = new NavigationViewItem { Content = Loc.T("wf.task." + t), Tag = "workflows:" + t, Icon = new FontIcon { Glyph = TaskGlyphs[t], Foreground = Ui.B(TaskColors.GetValueOrDefault(t, "AppText")) } };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(sub, Loc.T("wf.task." + t));
                    item.MenuItems.Add(sub);
                }
            }
            if (Footer.Contains(tag)) _nav.FooterMenuItems.Add(item); else _nav.MenuItems.Add(item);
        }
        SelectNavItem(_current);
        _titleText.Text = "Monah Server";
    }

    void SelectNavItem(string tag)
    {
        var all = _nav.MenuItems.Concat(_nav.FooterMenuItems).OfType<NavigationViewItem>().ToList();
        all.AddRange(all.SelectMany(i => i.MenuItems.OfType<NavigationViewItem>()).ToList());
        var item = all.FirstOrDefault(i => (string)i.Tag == tag);
        if (item != null && tag.StartsWith("workflows:"))
            all.First(i => (string)i.Tag == "workflows").IsExpanded = true;
        if (item != null && !ReferenceEquals(_nav.SelectedItem, item)) _nav.SelectedItem = item;
    }

    void ApplyFlow()
    {
        Root.FlowDirection = Loc.Flow;
        _toasts.HorizontalAlignment = HorizontalAlignment.Right; // mirrored automatically in RTL
    }

    /// <summary>Applies Appearance.UiScale to the whole window (Ctrl + plus / minus / 0 change it too).</summary>
    public void ApplyZoom()
    {
        var z = Math.Clamp(ConfigStore.Current.Appearance.UiScale, 0.6, 1.5);
        _zoom.Zoom = z;
        _dragDirty = true;
    }

    bool _dragDirty = true;

    void BuildCaptionButtons()
    {
        Button Cap(string glyph, string nameKey, Action click, bool close = false)
        {
            var icon = glyph == "max" ? _maxIcon : new FontIcon { Glyph = glyph, FontSize = 10 };
            var b = new Button
            {
                Content = icon, Width = 46, VerticalAlignment = VerticalAlignment.Stretch, CornerRadius = new CornerRadius(0),
                BorderThickness = new Thickness(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Padding = new Thickness(0),
            };
            b.Resources["ButtonBackgroundPointerOver"] = close ? Ui.B("AppDanger") : Ui.B("AppSurfaceAlt");
            b.Resources["ButtonBackgroundPressed"] = close ? Ui.B("AppDanger") : Ui.B("AppBorder");
            if (close) { b.Resources["ButtonForegroundPointerOver"] = new SolidColorBrush(Microsoft.UI.Colors.White); b.Resources["ButtonForegroundPressed"] = new SolidColorBrush(Microsoft.UI.Colors.White); }
            b.Foreground = Ui.B("AppText");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, Loc.T(nameKey));
            ToolTipService.SetToolTip(b, Loc.T(nameKey));
            b.Click += (_, _) => click();
            return b;
        }
        OverlappedPresenter? P() => AppWindow.Presenter as OverlappedPresenter;
        _captions.Children.Add(Cap("", "caption.minimize", () => P()?.Minimize()));
        _captions.Children.Add(Cap("max", "caption.maximize", () =>
        {
            if (P() is { } p) { if (p.State == OverlappedPresenterState.Maximized) p.Restore(); else p.Maximize(); }
        }));
        // close behaves like Alt+F4: to the tray, or exit with the confirmation
        _captions.Children.Add(Cap("", "caption.close", () =>
        {
            if (!ConfigStore.Current.General.CloseToTray) _ = ConfirmExitAsync();
            else { AppWindow.Hide(); App.Current.OnWindowHidden(); }
        }, true));
        Grid.SetColumn(_captions, 2);
        _titleBar.Children.Add(_captions);
        AppWindow.Changed += (_, e) =>
        {
            if (!e.DidPresenterChange && !e.DidSizeChange) return;
            bool max = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
            _maxIcon.Glyph = max ? "" : "";
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_captions.Children[1], Loc.T(max ? "caption.restore" : "caption.maximize"));
            ToolTipService.SetToolTip(_captions.Children[1], Loc.T(max ? "caption.restore" : "caption.maximize"));
            _dragDirty = true;
        };
    }

    /// <summary>Lets clicks reach the title bar's buttons: their areas are pass-through, the rest drags the window.</summary>
    void UpdateDragRegions()
    {
        if (Root.XamlRoot == null) return;
        try
        {
            double s = Root.XamlRoot.RasterizationScale;
            var rects = new List<RectInt32>();
            foreach (var fe in new FrameworkElement?[] { _titleActions, _captions })
            {
                if (fe == null || fe.ActualWidth <= 0) continue;
                var r = fe.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, fe.ActualWidth, fe.ActualHeight));
                rects.Add(new RectInt32((int)Math.Floor(r.X * s), (int)Math.Floor(r.Y * s), (int)Math.Ceiling(r.Width * s), (int)Math.Ceiling(r.Height * s)));
            }
            Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(AppWindow.Id).SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough, rects.ToArray());
        }
        catch (Exception ex) { AppLog.Debug("ui", "drag regions: " + ex.Message); }
    }

    void AddZoomShortcuts()
    {
        void Add(Windows.System.VirtualKey key, double delta)
        {
            var acc = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = key, Modifiers = Windows.System.VirtualKeyModifiers.Control };
            acc.Invoked += (_, e) =>
            {
                var a = ConfigStore.Current.Appearance;
                a.UiScale = delta == 0 ? 0.9 : Math.Round(Math.Clamp(a.UiScale + delta, 0.6, 1.5), 2);
                ConfigStore.Save();
                ApplyZoom();
                Notifier.Show(Loc.F("settings.zoomNow", Math.Round(a.UiScale * 100)), "", ToastKind.Info);
                e.Handled = true;
            };
            Root.KeyboardAccelerators.Add(acc);
        }
        Add((Windows.System.VirtualKey)187, 0.05);           // Ctrl + '='/'+'
        Add(Windows.System.VirtualKey.Add, 0.05);            // Ctrl + numpad +
        Add((Windows.System.VirtualKey)189, -0.05);          // Ctrl + '-'
        Add(Windows.System.VirtualKey.Subtract, -0.05);      // Ctrl + numpad -
        Add(Windows.System.VirtualKey.Number0, 0);           // Ctrl + 0 = default
        Root.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
    }

    public void ApplyAppearance()
    {
        var a = ConfigStore.Current.Appearance;
        ApplyZoom();
        ThemeService.Apply(a.Theme, Root);
        var t = ThemeService.Current;
        if (t.Mica && a.UseMica)
        {
            if (SystemBackdrop is not MicaBackdrop) SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
        }
        else SystemBackdrop = null;
        var tb = AppWindow.TitleBar;
        tb.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        tb.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        tb.ButtonForegroundColor = Ui.B("AppText").Color;
        tb.ButtonHoverBackgroundColor = Fmt.WithAlpha(Ui.B("AppText").Color, 0x18);
    }

    public void Navigate(string tag, bool force = false)
    {
        if (!force && tag == _current && _host.Content != null) return;
        _current = tag;
        UIElement page = tag switch
        {
            "models" => new ModelsPage(),
            "hub" => new HubPage(),
            "users" => new UsersPage(),
            "usage" => new UsagePage(null),
            "playground" => new PlaygroundPage(),
            "agents" => new AgentsPage(),
            "integrations" => new IntegrationsPage(),
            "workflows" => new WorkflowsPage(),
            _ when tag.StartsWith("workflows:") => new WorkflowsPage(tag[10..]),
            "resources" => new ResourcesPage(),
            "help" => new HelpPage(),
            "logs" => new LogsPage(),
            "settings" => new SettingsPage(),
            _ => new DashboardPage(),
        };
        Show(page);
        SelectNavItem(tag);
    }

    /// <summary>Shows a page that is not in the menu (e.g. one user's statistics).</summary>
    public void Show(UIElement page)
    {
        if (page is FrameworkElement fe)
        {
            fe.Transitions = new TransitionCollection { new EntranceThemeTransition { FromVerticalOffset = 24 } };
        }
        _host.Content = page;
    }

    void UpdateStatus()
    {
        var s = App.Current.Server.State;
        _dot.Fill = Ui.B(s switch { ServerState.Running => "AppSuccess", ServerState.Starting or ServerState.Stopping => "AppWarning", ServerState.Crashed => "AppDanger", _ => "AppTextMuted" });
        var gw = GatewayHost.Running ? "" : " · " + Loc.T("gateway.down");
        _statusText.Text = App.Current.StatusText + gw;
        _statusText.Foreground = Ui.B("AppText");
        _titleText.Foreground = Ui.B("AppText");
    }

    // ---------------- notification center

    Flyout BuildNotificationFlyout()
    {
        var list = new StackPanel { Spacing = 8 };
        var f = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(Ui.H2(Loc.T("notify.center")));
        var actions = Ui.Row(4,
            Ui.IconBtn("", Loc.T("notify.markRead"), () => Notifier.MarkAllRead()),
            Ui.IconBtn("", Loc.T("notify.clear"), () => { Notifier.ClearHistory(); f.Hide(); }),
            Ui.IconBtn("", Loc.T("nav.settings"), () => { f.Hide(); Navigate("settings"); }));
        Grid.SetColumn(actions, 1);
        header.Children.Add(actions);
        var sv = new ScrollViewer { Content = list, MaxHeight = 460 };
        f.Content = new StackPanel { Width = 360, Spacing = 10, Children = { header, sv } };
        f.Opening += (_, _) =>
        {
            list.Children.Clear();
            var items = Notifier.Snapshot();
            if (items.Count == 0) list.Children.Add(Ui.Muted(Loc.T("notify.empty")));
            foreach (var n in items.Take(80))
            {
                var (glyph, brush) = KindStyle(n.Kind);
                var row = new Grid { ColumnSpacing = 10 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(Ui.Icon(glyph, 16, brush));
                var t = Ui.Col(2, Ui.Text(n.Title, 13, "AppText", !n.Read), Ui.Muted(n.Message, 12), Ui.Muted(Fmt.Ago(n.Time), 11));
                Grid.SetColumn(t, 1);
                row.Children.Add(t);
                list.Children.Add(row);
            }
        };
        f.Closed += (_, _) => Notifier.MarkAllRead();
        return f;
    }

    void UpdateBadge()
    {
        int n = Notifier.Unread;
        _badge.Value = n;
        _badge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    MenuFlyout BuildThemeFlyout()
    {
        var m = new MenuFlyout();
        m.Opening += (_, _) =>
        {
            m.Items.Clear();
            foreach (var t in ThemeService.Themes)
            {
                var it = new RadioMenuFlyoutItem { Text = Loc.T("theme." + t.Id, t.Name), GroupName = "theme", IsChecked = ConfigStore.Current.Appearance.Theme == t.Id };
                var id = t.Id;
                it.Click += (_, _) => { ConfigStore.Current.Appearance.Theme = id; ConfigStore.Save(); ApplyAppearance(); };
                m.Items.Add(it);
            }
        };
        return m;
    }

    MenuFlyout BuildLanguageFlyout()
    {
        var m = new MenuFlyout();
        m.Opening += (_, _) =>
        {
            m.Items.Clear();
            foreach (var l in Loc.Languages)
            {
                var it = new RadioMenuFlyoutItem { Text = l.NativeName, GroupName = "lang", IsChecked = Loc.Code == l.Code };
                var code = l.Code;
                it.Click += (_, _) => { ConfigStore.Current.Appearance.Language = code; ConfigStore.Save(); Loc.Load(code); };
                m.Items.Add(it);
            }
        };
        return m;
    }

    // ---------------- toasts

    static (string glyph, string brush) KindStyle(ToastKind k) => k switch
    {
        ToastKind.Success => ("", "AppSuccess"),
        ToastKind.Warning => ("", "AppWarning"),
        ToastKind.Error => ("", "AppDanger"),
        _ => ("", "AppInfo"),
    };

    void ShowToast(AppNotice n)
    {
        if (!AppWindow.IsVisible) return;
        var (glyph, brush) = KindStyle(n.Kind);
        var bar = new Border { Width = 4, CornerRadius = new CornerRadius(2), Background = Ui.B(brush) };
        var g = new Grid { ColumnSpacing = 12 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(bar);
        var ic = Ui.Icon(glyph, 18, brush);
        ic.VerticalAlignment = VerticalAlignment.Top;
        ic.Margin = new Thickness(0, 2, 0, 0);
        Grid.SetColumn(ic, 1);
        g.Children.Add(ic);
        var txt = Ui.Col(2, Ui.Text(n.Title, 14, "AppText", true));
        if (!string.IsNullOrWhiteSpace(n.Message)) txt.Children.Add(Ui.Muted(n.Message, 12));
        Grid.SetColumn(txt, 2);
        g.Children.Add(txt);
        Border? card = null;
        Grid? holder = null;
        DispatcherQueueTimer? timer = null;
        var close = Ui.IconBtn("", Loc.T("common.close"), () => Remove());
        close.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(close, 3);
        g.Children.Add(close);
        card = new Border
        {
            Background = Ui.B("AppSurfaceAlt"),
            BorderBrush = Ui.B("AppBorder"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 12, 6, 12),
            Child = g,
            Shadow = new ThemeShadow(),
            Translation = new System.Numerics.Vector3(0, 0, 24),
            Transitions = new TransitionCollection { new EntranceThemeTransition { FromHorizontalOffset = Loc.IsRtl ? -60 : 60 } },
        };
        // solid backing so toasts are readable over any theme
        var solid = new Border { CornerRadius = new CornerRadius(12), Background = Ui.B(ThemeService.Current.Mica ? "AppText" : "AppBackground"), Opacity = ThemeService.Current.Mica ? 0.0 : 1 };
        holder = new Grid { Children = { solid, card } };
        if (ThemeService.Current.Mica) card.Background = (Brush)Application.Current.Resources["AcrylicInAppFillColorDefaultBrush"];
        _toasts.Children.Add(holder);
        while (_toasts.Children.Count > 4) _toasts.Children.RemoveAt(0);
        timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(Math.Max(2, ConfigStore.Current.Notifications.ToastSeconds) + (n.Kind == ToastKind.Error ? 4 : 0));
        timer.IsRepeating = false;
        timer.Tick += (_, _) => Remove();
        timer.Start();
        void Remove() { timer?.Stop(); if (holder != null) _toasts.Children.Remove(holder); }
    }

    // ---------------- window

    public void ShowAndActivate()
    {
        AppWindow.Show();
        Activate();
        if (AppWindow.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Minimized) p.Restore();
    }

    public void CloseForReal()
    {
        _reallyClose = true;
        Close();
    }
}
