using System.Runtime.InteropServices;

namespace MonahServer.Services;

public sealed class TrayMenuItem
{
    public string Text { get; init; } = "";
    public Action? Click { get; init; }
    public bool Checked { get; init; }
    public bool Enabled { get; init; } = true;
    public bool Separator { get; init; }
    public bool Bold { get; init; }
    public List<TrayMenuItem>? Children { get; init; }
    public static TrayMenuItem Sep => new() { Separator = true };
}

/// <summary>
/// Notification-area icon built directly on Shell_NotifyIcon with a message-only window.
/// Left click opens the window; right click shows the native (Windows 11 styled) context menu.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    const string ClassName = "MonahServer.TrayWindow";
    const uint WM_TRAY = 0x8000 + 17;
    public const uint WM_SHOWAPP = 0x8000 + 18;
    const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_INFO = 0x10, NIF_SHOWTIP = 0x80;
    const uint WM_LBUTTONUP = 0x202, WM_RBUTTONUP = 0x205, WM_CONTEXTMENU = 0x7B, NIN_SELECT = 0x400, NIN_KEYSELECT = 0x401;

    readonly WndProcDelegate _proc;
    readonly IntPtr _hwnd;
    readonly IntPtr _icon;
    readonly Func<List<TrayMenuItem>> _menu;
    readonly Action _open;
    readonly uint _taskbarCreated;
    string _tip;
    readonly Dictionary<int, Action> _actions = new();

    public TrayIcon(string iconPath, string tip, Func<List<TrayMenuItem>> menu, Action open)
    {
        _menu = menu;
        _open = open;
        _tip = tip;
        _proc = WndProc;
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            hInstance = GetModuleHandle(null),
            lpszClassName = ClassName,
        };
        RegisterClassEx(ref wc);
        _hwnd = CreateWindowEx(0, ClassName, "Monah Server", 0, 0, 0, 0, 0, new IntPtr(-3) /* HWND_MESSAGE */, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        _icon = LoadImage(IntPtr.Zero, iconPath, 1 /* IMAGE_ICON */, GetSystemMetrics(49), GetSystemMetrics(50), 0x10 /* LR_LOADFROMFILE */);
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        Add();
    }

    /// <summary>Asks an already running instance to show its window.</summary>
    public static bool SignalExisting()
    {
        var h = FindWindowEx(new IntPtr(-3), IntPtr.Zero, ClassName, null);
        if (h == IntPtr.Zero) return false;
        PostMessage(h, WM_SHOWAPP, IntPtr.Zero, IntPtr.Zero);
        return true;
    }

    NOTIFYICONDATA Data(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _hwnd,
        uID = 1,
        uFlags = flags,
        uCallbackMessage = WM_TRAY,
        hIcon = _icon,
        szTip = _tip,
        szInfo = "",
        szInfoTitle = "",
    };

    void Add()
    {
        var d = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        Shell_NotifyIcon(NIM_ADD, ref d);
        d.uTimeoutOrVersion = 4;
        Shell_NotifyIcon(NIM_SETVERSION, ref d);
    }

    public void SetTooltip(string tip)
    {
        _tip = tip.Length > 127 ? tip[..127] : tip;
        var d = Data(NIF_TIP | NIF_SHOWTIP);
        Shell_NotifyIcon(NIM_MODIFY, ref d);
    }

    public void ShowBalloon(string title, string text)
    {
        var d = Data(NIF_INFO);
        d.szInfoTitle = title;
        d.szInfo = text;
        d.dwInfoFlags = 0x4 /* NIIF_USER */ | 0x20 /* NIIF_LARGE_ICON */;
        Shell_NotifyIcon(NIM_MODIFY, ref d);
    }

    IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_TRAY)
        {
            uint ev = (uint)(lParam.ToInt64() & 0xFFFF);
            if (ev == NIN_SELECT || ev == NIN_KEYSELECT || ev == WM_LBUTTONUP) _open();
            else if (ev == WM_CONTEXTMENU || ev == WM_RBUTTONUP) ShowMenu();
            return IntPtr.Zero;
        }
        if (msg == WM_SHOWAPP) { _open(); return IntPtr.Zero; }
        if (msg == _taskbarCreated) { Add(); return IntPtr.Zero; }
        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    void ShowMenu()
    {
        _actions.Clear();
        int nextId = 100;
        IntPtr Build(List<TrayMenuItem> items)
        {
            var h = CreatePopupMenu();
            foreach (var it in items)
            {
                if (it.Separator) { AppendMenu(h, 0x800 /* MF_SEPARATOR */, IntPtr.Zero, null); continue; }
                uint flags = 0;
                if (!it.Enabled) flags |= 0x1 /* MF_GRAYED */;
                if (it.Checked) flags |= 0x8 /* MF_CHECKED */;
                if (it.Children != null)
                {
                    AppendMenu(h, flags | 0x10 /* MF_POPUP */, Build(it.Children), it.Text);
                    continue;
                }
                int id = nextId++;
                if (it.Click != null) _actions[id] = it.Click;
                AppendMenu(h, flags, new IntPtr(id), it.Text);
                if (it.Bold) SetMenuDefaultItem(h, (uint)id, 0);
            }
            return h;
        }

        var menu = Build(_menu());
        GetCursorPos(out var pt);
        SetForegroundWindow(_hwnd);
        int cmd = TrackPopupMenuEx(menu, 0x100 /* TPM_RETURNCMD */ | 0x2 /* TPM_RIGHTBUTTON */ | 0x8 /* TPM_BOTTOMALIGN */, pt.X, pt.Y, _hwnd, IntPtr.Zero);
        PostMessage(_hwnd, 0, IntPtr.Zero, IntPtr.Zero);
        DestroyMenu(menu);
        if (cmd != 0 && _actions.TryGetValue(cmd, out var action)) action();
    }

    public void Dispose()
    {
        var d = Data(0);
        Shell_NotifyIcon(NIM_DELETE, ref d);
        DestroyWindow(_hwnd);
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
    }

    delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEX
    {
        public uint cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID, uFlags, uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }

    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIcon(uint msg, ref NOTIFYICONDATA data);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowEx(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32")] static extern IntPtr DefWindowProc(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32")] static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr LoadImage(IntPtr inst, string name, uint type, int cx, int cy, uint load);
    [DllImport("user32")] static extern bool DestroyIcon(IntPtr h);
    [DllImport("user32")] static extern int GetSystemMetrics(int i);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string s);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
    [DllImport("user32")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32")] static extern IntPtr CreatePopupMenu();
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool AppendMenu(IntPtr menu, uint flags, IntPtr id, string? text);
    [DllImport("user32")] static extern bool SetMenuDefaultItem(IntPtr menu, uint item, uint byPos);
    [DllImport("user32")] static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
    [DllImport("user32")] static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
}
