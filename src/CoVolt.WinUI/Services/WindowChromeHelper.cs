using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace CoVolt.WinUI.Services;

/// <summary>Win32 窗口消息钩子与 Win11 窗口装饰辅助（窗口消息旁路、最小尺寸、圆角/深色边框、工具窗口样式）。</summary>
public sealed class WindowMessageHook : IDisposable
{
    private const uint WM_GETMINMAXINFO = 0x0024;
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_APPWINDOW = 0x00040000L;
    private const uint DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const uint DWMWA_WINDOW_CORNER_PREFERENCE = 33;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr SUBCLASSPROC(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, IntPtr dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SUBCLASSPROC pfnSubclass, UIntPtr uIdSubclass, IntPtr dwRefData);
    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(IntPtr hWnd, SUBCLASSPROC pfnSubclass, UIntPtr uIdSubclass);
    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hWnd);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, uint attr, ref int value, int size);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)] private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private readonly IntPtr _hwnd;
    private readonly Action<IntPtr, uint, IntPtr, IntPtr>? _onMessage;
    private readonly Func<IntPtr, uint, IntPtr, IntPtr, bool>? _onMessageHandled;
    private readonly SUBCLASSPROC _proc;
    private readonly UIntPtr _id;
    private readonly int _minWidthDip;
    private readonly int _minHeightDip;
    private bool _disposed;

    private static long _nextId = 0x60;

    /// <summary>给窗口安装消息子类；minWidthDip/minHeightDip 大于 0 时限制最小尺寸；onMessageHandled 返回 true 时吞掉该消息。</summary>
    public WindowMessageHook(Window window, Action<IntPtr, uint, IntPtr, IntPtr>? onMessage = null, int minWidthDip = 0, int minHeightDip = 0,
        Func<IntPtr, uint, IntPtr, IntPtr, bool>? onMessageHandled = null)
    {
        _hwnd = WindowNative.GetWindowHandle(window);
        _onMessage = onMessage;
        _onMessageHandled = onMessageHandled;
        _minWidthDip = minWidthDip;
        _minHeightDip = minHeightDip;
        _proc = WndProc;
        _id = (UIntPtr)(ulong)Interlocked.Increment(ref _nextId);
        SetWindowSubclass(_hwnd, _proc, _id, IntPtr.Zero);
    }

    private IntPtr WndProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, IntPtr dwRefData)
    {
        try { if (_onMessageHandled is not null && _onMessageHandled(hWnd, uMsg, wParam, lParam)) return IntPtr.Zero; } catch { }
        if (uMsg == WM_GETMINMAXINFO && (_minWidthDip > 0 || _minHeightDip > 0) && lParam != IntPtr.Zero)
        {
            double scale = 1.0;
            try { uint dpi = GetDpiForWindow(hWnd); if (dpi > 0) scale = dpi / 96.0; } catch { }
            if (_minWidthDip > 0) Marshal.WriteInt32(lParam, 24, (int)Math.Round(_minWidthDip * scale));
            if (_minHeightDip > 0) Marshal.WriteInt32(lParam, 28, (int)Math.Round(_minHeightDip * scale));
        }
        try { _onMessage?.Invoke(hWnd, uMsg, wParam, lParam); } catch { }
        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    /// <summary>Win11 原生窗口装饰：DWM 圆角 + 当前主题的深色/浅色边框模式。</summary>
    public static void ApplyWin11Chrome(Window window)
    {
        try
        {
            IntPtr h = WindowNative.GetWindowHandle(window);
            int round = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(h, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
            int darkMode = ThemeService.IsDark ? 1 : 0;
            DwmSetWindowAttribute(h, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));
        }
        catch { }
    }

    /// <summary>将窗口标记为工具窗口（不出现在任务栏和 Alt-Tab）。</summary>
    public static void SetToolWindow(Window window)
    {
        try
        {
            IntPtr h = WindowNative.GetWindowHandle(window);
            long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
            ex = (ex | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
            SetWindowLongPtr(h, GWL_EXSTYLE, new IntPtr(ex));
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { RemoveWindowSubclass(_hwnd, _proc, _id); } catch { }
    }
}