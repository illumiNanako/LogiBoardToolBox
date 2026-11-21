using System.Runtime.InteropServices;

namespace LogiBoardToolBox.Services;

/// <summary>Minimal Shell_NotifyIcon wrapper backed by a hidden message window (WinUI 3 has no tray API).</summary>
public sealed class TrayIcon : IDisposable
{
    private const int WmApp = 0x8000, CallbackMessage = WmApp + 1, WmLButtonUp = 0x0202, WmRButtonUp = 0x0205, WmCommand = 0x0111;
    private const uint NimAdd = 0, NimDelete = 2, NimModify = 1, NifMessage = 1, NifIcon = 2, NifTip = 4;
    private const int CmdShow = 1, CmdToggle = 2, CmdExit = 3;
    private readonly WndProc proc;
    private readonly IntPtr window, icon;
    private readonly uint taskbarCreated;
    private bool visible;
    public event Action? ShowRequested;
    public event Action? ExitRequested;

    public TrayIcon(string iconPath)
    {
        proc = WindowProc;
        var cls = new WndClassEx { cbSize = (uint)Marshal.SizeOf<WndClassEx>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(proc), hInstance = GetModuleHandle(null), lpszClassName = "LogiBoardToolBoxTray" };
        RegisterClassEx(ref cls);
        window = CreateWindowEx(0, cls.lpszClassName, "LogiBoardToolBoxTray", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, cls.hInstance, IntPtr.Zero);
        icon = LoadImage(IntPtr.Zero, iconPath, 1 /* IMAGE_ICON */, 0, 0, 0x10 | 0x40 /* LR_LOADFROMFILE | LR_DEFAULTSIZE */);
        taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    }

    public void SetVisible(bool show)
    {
        if (show == visible) return;
        var data = Data();
        if (show) Shell_NotifyIcon(NimAdd, ref data); else Shell_NotifyIcon(NimDelete, ref data);
        visible = show;
    }

    public void Refresh() { if (!visible) return; var data = Data(); Shell_NotifyIcon(NimModify, ref data); }

    private NotifyIconData Data() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NotifyIconData>(), hWnd = window, uID = 1, uFlags = NifMessage | NifIcon | NifTip,
        uCallbackMessage = CallbackMessage, hIcon = icon,
        szTip = "LogiBoardToolBox · 自动切换" + (ForegroundProfileSwitcher.Instance.Enabled ? "开" : "关")
    };

    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == taskbarCreated && visible) { visible = false; SetVisible(true); }
        else if (msg == CallbackMessage)
        {
            var mouse = (int)(lParam.ToInt64() & 0xFFFF);
            if (mouse == WmLButtonUp) ShowRequested?.Invoke();
            else if (mouse == WmRButtonUp) ShowMenu();
        }
        else if (msg == WmCommand)
        {
            switch ((int)(wParam.ToInt64() & 0xFFFF))
            {
                case CmdShow: ShowRequested?.Invoke(); break;
                case CmdToggle: ForegroundProfileSwitcher.Instance.Enabled = !ForegroundProfileSwitcher.Instance.Enabled; break;
                case CmdExit: ExitRequested?.Invoke(); break;
            }
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        AppendMenu(menu, 0, CmdShow, "显示主窗口");
        AppendMenu(menu, ForegroundProfileSwitcher.Instance.Enabled ? 8u /* MF_CHECKED */ : 0u, CmdToggle, "前台应用自动切换");
        AppendMenu(menu, 0x800 /* MF_SEPARATOR */, 0, null);
        AppendMenu(menu, 0, CmdExit, "退出");
        GetCursorPos(out var point);
        SetForegroundWindow(window);
        TrackPopupMenu(menu, 0, point.X, point.Y, 0, window, IntPtr.Zero);
        DestroyMenu(menu);
    }

    public void Dispose()
    {
        SetVisible(false);
        if (icon != IntPtr.Zero) DestroyIcon(icon);
        if (window != IntPtr.Zero) DestroyWindow(window);
    }

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName; public string lpszClassName; public IntPtr hIconSm;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize; public IntPtr hWnd; public uint uID, uFlags, uCallbackMessage; public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags; public Guid guidItem; public IntPtr hBalloonIcon;
    }
    private struct Point { public int X, Y; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WndClassEx cls);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowEx(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadImage(IntPtr instance, string name, uint type, int cx, int cy, uint load);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(IntPtr menu, uint flags, int id, string? text);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern bool TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hwnd, IntPtr rect);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
}
