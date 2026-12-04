using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace MonahServer.Core;

public enum ToastKind { Info, Success, Warning, Error }

public sealed record AppNotice(DateTime Time, string EventKey, ToastKind Kind, string Title, string Message)
{
    public bool Read { get; set; }
}

/// <summary>
/// Routes app events to in-app toasts and/or Windows notifications, as set per event in
/// Settings → Notifications. Keeps a history for the notification center.
/// </summary>
public static class Notifier
{
    static readonly object Lock = new();
    static readonly List<AppNotice> History = new();
    static readonly Dictionary<string, DateTime> LastShown = new();
    static bool _registered;

    /// <summary>Raised for in-app toasts (on any thread; the UI marshals).</summary>
    public static event Action<AppNotice>? Toast;
    public static event Action? HistoryChanged;

    public static readonly string[] EventKeys =
    {
        "server.started", "server.stopped", "server.crashed", "model.loaded", "model.unloaded", "model.failed",
        "download.done", "download.failed", "gpu.hot", "vram.full", "auth.failed", "user.created", "quota.exceeded", "agent.configured",
        "comfy.started", "comfy.downloading", "model.evicted", "update.installed", "update.failed",
    };

    public static void Register()
    {
        try
        {
            AppNotificationManager.Default.NotificationInvoked += (_, _) => App.Current?.UI?.TryEnqueue(() => App.Current.ShowWindow());
            AppNotificationManager.Default.Register();
            _registered = true;
        }
        catch (Exception ex) { AppLog.Warn("notify", "Windows notifications are not available: " + ex.Message); }
    }

    public static void Unregister()
    {
        if (!_registered) return;
        try { AppNotificationManager.Default.Unregister(); } catch { }
    }

    static ToastKind KindFor(string key) => key switch
    {
        _ when key.EndsWith("crashed") || key.EndsWith("failed") => ToastKind.Error,
        "gpu.hot" or "vram.full" or "quota.exceeded" or "auth.failed" => ToastKind.Warning,
        "server.started" or "model.loaded" or "download.done" or "agent.configured" or "user.created" or "update.installed" => ToastKind.Success,
        _ => ToastKind.Info,
    };

    /// <summary>Raise a configured event. Identical events are throttled to one per minute.</summary>
    public static void Event(string key, string title, string message)
    {
        var cfg = ConfigStore.Current.Notifications;
        var mode = cfg.Events.TryGetValue(key, out var m) ? m : "app";
        var notice = new AppNotice(DateTime.Now, key, KindFor(key), Loc.T("notify." + key, title), message);
        lock (Lock)
        {
            var throttleKey = key + "|" + message;
            if (LastShown.TryGetValue(throttleKey, out var last) && (DateTime.Now - last).TotalSeconds < 60) return;
            LastShown[throttleKey] = DateTime.Now;
            History.Insert(0, notice);
            if (History.Count > 300) History.RemoveAt(History.Count - 1);
        }
        HistoryChanged?.Invoke();
        if (mode == "off") return;
        if (cfg.InApp && mode is "app" or "both") Toast?.Invoke(notice);
        if (cfg.Windows && mode is "windows" or "both") ShowWindows(notice.Title, message);
    }

    /// <summary>A plain in-app toast for UI feedback (saved, copied, ...). Not kept in history.</summary>
    public static void Show(string title, string message = "", ToastKind kind = ToastKind.Info)
    {
        if (!ConfigStore.Current.Notifications.InApp) return;
        Toast?.Invoke(new AppNotice(DateTime.Now, "ui", kind, title, message));
    }

    public static void ShowWindows(string title, string message)
    {
        if (!_registered) return;
        try
        {
            var b = new AppNotificationBuilder().AddText(title).AddText(message);
            if (!ConfigStore.Current.Notifications.Sounds) b.MuteAudio();
            AppNotificationManager.Default.Show(b.BuildNotification());
        }
        catch (Exception ex) { AppLog.Debug("notify", "Windows notification failed: " + ex.Message); }
    }

    public static List<AppNotice> Snapshot() { lock (Lock) return History.ToList(); }
    public static int Unread { get { lock (Lock) return History.Count(n => !n.Read); } }

    public static void MarkAllRead()
    {
        lock (Lock) foreach (var n in History) n.Read = true;
        HistoryChanged?.Invoke();
    }

    public static void ClearHistory()
    {
        lock (Lock) History.Clear();
        HistoryChanged?.Invoke();
    }
}
