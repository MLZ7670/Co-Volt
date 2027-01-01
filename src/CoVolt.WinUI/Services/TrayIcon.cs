using System.Runtime.InteropServices;
using CoVolt.Core.Interop;

namespace CoVolt.WinUI.Services;

/// <summary>Win32 托盘图标（Shell_NotifyIcon + 气泡通知），右键菜单由 TrayMenuWindow 在点击位置弹出。</summary>
public sealed class TrayIcon : IDisposable
{
    private const int WM_APP = 0x8000;
    private const int WM_TRAY = WM_APP + 0x101;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_INFO = 0x10;
    private const uint NIIF_INFO = 0x1;
    private const uint IMAGE_ICON = 1, LR_LOADFROMFILE = 0x10;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion; // union: uTimeout
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr SUBCLASSPROC(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, IntPtr dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SUBCLASSPROC pfnSubclass, UIntPtr uIdSubclass, IntPtr dwRefData);
    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(IntPtr hWnd, SUBCLASSPROC pfnSubclass, UIntPtr uIdSubclass);
    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr hIcon);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT pt);

    private readonly IntPtr _hwnd;
    private readonly Action _show;
    private readonly Action<int, int> _showMenu;
    private readonly Action _exit;
    private readonly SUBCLASSPROC _proc;
    private IntPtr _hIcon;
    private bool _added;
    private System.Threading.Timer? _retryTimer;

    public TrayIcon(IntPtr hwnd, string iconPath, Action show, Action<int, int> showMenu, Action exit)
    {
        _hwnd = hwnd;
        _show = show;
        _showMenu = showMenu;
        _exit = exit;
        _proc = WndProc;
        try
        {
            _hIcon = LoadImageW(IntPtr.Zero, iconPath, IMAGE_ICON, 32, 32, LR_LOADFROMFILE);
            if (_hIcon == IntPtr.Zero) _hIcon = LoadImageW(IntPtr.Zero, iconPath, IMAGE_ICON, 16, 16, LR_LOADFROMFILE);
        }
        catch { }
        SetWindowSubclass(hwnd, _proc, (UIntPtr)0x51, IntPtr.Zero);
        var data = CreateData(NIF_MESSAGE | NIF_ICON | NIF_TIP);
        data.uCallbackMessage = WM_TRAY;
        data.hIcon = _hIcon;
        data.szTip = "Co-Volt · Intel MSR 调校面板";
        _added = Shell_NotifyIconW(NIM_ADD, ref data);
        if (_added) AppLog.Write("tray added");
        else StartAddRetry();
    }

    /// <summary>
    /// Explorer 托盘区未就绪时（尤其开机自启、登录瞬间）NIM_ADD 会失败且不会自动重试，
    /// 导致进程活着却没有托盘图标。这里每 2 秒重试一次，直到成功；成功即写入日志便于排查。
    /// </summary>
    private void StartAddRetry()
    {
        AppLog.Write("tray add failed, retrying");
        _retryTimer = new System.Threading.Timer(_ =>
        {
            try
            {
                if (_added) return;
                var d = CreateData(NIF_MESSAGE | NIF_ICON | NIF_TIP);
                d.uCallbackMessage = WM_TRAY;
                d.hIcon = _hIcon;
                d.szTip = "Co-Volt · Intel MSR 调校面板";
                if (Shell_NotifyIconW(NIM_ADD, ref d))
                {
                    _added = true;
                    AppLog.Write("tray added on retry");
                    try { _retryTimer?.Dispose(); } catch { }
                    _retryTimer = null;
                }
            }
            catch { }
        }, null, 2000, 2000);
    }

    private NOTIFYICONDATAW CreateData(uint flags) => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _hwnd,
        uID = 1,
        uFlags = flags,
        hIcon = _hIcon,
        szTip = "",
        szInfo = "",
        szInfoTitle = "",
    };

    /// <summary>
    /// 注册 AppUserModelID 的显示名与图标：Win11 托盘气泡顶部的应用名/图标取自该注册表项，
    /// 未注册时会直接显示 "CoVolt.MSR.Panel"。随语言切换同步更新以本地化标题并附带 logo。
    /// </summary>
    public static void RegisterAppIdentity(string displayName)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                @"Software\Classes\AppUserModelId\" + SingleInstance.AppId);
            if (key is null) return;
            key.SetValue("DisplayName", displayName);
            string icon = Path.Combine(AppContext.BaseDirectory, "resources", "CoVolt.png");
            if (File.Exists(icon)) key.SetValue("IconUri", new Uri(icon).AbsoluteUri);
        }
        catch { }
    }

    /// <summary>显示托盘气泡通知（与 WPF 版 ShowBalloonTip 一致的 4 秒提示）。</summary>
    public void ShowBalloon(string title, string text, int timeoutMs = 4000)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            var data = CreateData(NIF_INFO);
            data.szInfo = text.Length > 255 ? text[..255] : text;
            data.szInfoTitle = string.IsNullOrEmpty(title) ? "Co-Volt" : (title.Length > 63 ? title[..63] : title);
            data.uVersion = (uint)Math.Clamp(timeoutMs, 1000, 30000);
            data.dwInfoFlags = NIIF_INFO;
            if (!Shell_NotifyIconW(NIM_MODIFY, ref data))
            {
                // 若初次 NIM_ADD 因 Explorer 未就绪失败，这里再补注册并重试气泡
                var add = CreateData(NIF_MESSAGE | NIF_ICON | NIF_TIP);
                add.uCallbackMessage = WM_TRAY;
                add.szTip = "Co-Volt · Intel MSR 调校面板";
                if (Shell_NotifyIconW(NIM_ADD, ref add))
                {
                    _added = true;
                    Shell_NotifyIconW(NIM_MODIFY, ref data);
                }
            }
        }
        catch { }
    }

    private IntPtr WndProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, IntPtr dwRefData)
    {
        if (uMsg == WM_TRAY)
        {
            int mouse = (int)lParam;
            if (mouse is WM_LBUTTONUP or WM_LBUTTONDBLCLK)
            {
                _show();
                return IntPtr.Zero;
            }
            if (mouse == WM_RBUTTONUP)
            {
                GetCursorPos(out var pt);
                _showMenu(pt.X, pt.Y);
                return IntPtr.Zero;
            }
        }
        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    public void Dispose()
    {
        try { _retryTimer?.Dispose(); } catch { }
        _retryTimer = null;
        try
        {
            if (_added)
            {
                var data = new NOTIFYICONDATAW
                {
                    cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
                    hWnd = _hwnd,
                    uID = 1,
                    szTip = "",
                    szInfo = "",
                    szInfoTitle = "",
                };
                Shell_NotifyIconW(NIM_DELETE, ref data);
            }
            RemoveWindowSubclass(_hwnd, _proc, (UIntPtr)0x51);
            if (_hIcon != IntPtr.Zero) DestroyIcon(_hIcon);
        }
        catch { }
    }
}