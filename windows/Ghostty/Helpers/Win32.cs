using System.Runtime.InteropServices;

namespace Ghostty.Helpers;

/// Win32 calls the WinUI layer does not cover.
internal static unsafe partial class Win32
{
    public const int VK_SHIFT = 0x10;
    public const int VK_CONTROL = 0x11;
    public const int VK_MENU = 0x12;
    public const int VK_CAPITAL = 0x14;
    public const int VK_LWIN = 0x5B;
    public const int VK_RWIN = 0x5C;
    public const int VK_NUMLOCK = 0x90;
    public const int VK_RSHIFT = 0xA1;
    public const int VK_RCONTROL = 0xA3;
    public const int VK_RMENU = 0xA5;
    public const int VK_PROCESSKEY = 0xE5;
    public const int VK_PACKET = 0xE7;

    public const uint MAPVK_VK_TO_CHAR = 2;
    public const uint MAPVK_VK_TO_VSC_EX = 4;

    /// With a null handler, add=false clears the process's "ignore Ctrl+C"
    /// flag, which children inherit.
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetConsoleCtrlHandler(nint handler, [MarshalAs(UnmanagedType.Bool)] bool add);

    [LibraryImport("user32.dll")]
    public static partial short GetKeyState(int vk);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetKeyboardState(byte* state);

    [LibraryImport("user32.dll", EntryPoint = "MapVirtualKeyW")]
    public static partial uint MapVirtualKey(uint code, uint mapType);

    [LibraryImport("user32.dll")]
    public static partial nint GetKeyboardLayout(uint threadId);

    [LibraryImport("user32.dll")]
    public static partial int ToUnicodeEx(uint vk, uint scanCode, byte* keyState, char* buf, int bufLen, uint flags, nint hkl);

    [LibraryImport("user32.dll")]
    public static partial uint GetDpiForWindow(nint hwnd);

    /// The window's scale factor (1.0 at 96 DPI).
    public static double ScaleFor(nint hwnd)
    {
        uint dpi = GetDpiForWindow(hwnd);
        return dpi == 0 ? 1.0 : dpi / 96.0;
    }

    public const uint MB_OK = 0x00000000;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool MessageBeep(uint type);

    [LibraryImport("user32.dll")]
    public static partial nint GetForegroundWindow();

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        public uint cbSize;
        public nint hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    private const uint FLASHW_TRAY = 0x2;
    private const uint FLASHW_TIMERNOFG = 0xC;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FlashWindowEx(FLASHWINFO* info);

    /// Flash the taskbar button until the window comes to the foreground.
    /// Does nothing when it is already in front.
    public static void FlashUntilForeground(nint hwnd)
    {
        if (GetForegroundWindow() == hwnd) return;
        var info = new FLASHWINFO
        {
            cbSize = (uint)sizeof(FLASHWINFO),
            hwnd = hwnd,
            dwFlags = FLASHW_TRAY | FLASHW_TIMERNOFG,
            uCount = 0,
            dwTimeout = 0,
        };
        FlashWindowEx(&info);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int x, y; }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ClientToScreen(nint hwnd, ref POINT point);

    /// The system double-click interval in milliseconds.
    [LibraryImport("user32.dll")]
    public static partial uint GetDoubleClickTime();

    /// The pointer position in physical screen pixels (the app is
    /// per-monitor DPI aware).
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetCursorPos(out POINT point);

    [LibraryImport("user32.dll")]
    public static partial nint GetWindow(nint hwnd, uint cmd);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromPoint(POINT pt, uint flags);

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(nint monitor, int type, out uint dpiX, out uint dpiY);

    /// The scale factor of the monitor containing a screen point.
    public static double ScaleForPoint(int x, int y)
    {
        var mon = MonitorFromPoint(new POINT { x = x, y = y }, 2 /* MONITOR_DEFAULTTONEAREST */);
        return GetDpiForMonitor(mon, 0 /* MDT_EFFECTIVE_DPI */, out var dx, out _) == 0 ? dx / 96.0 : 1.0;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetForegroundWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ShowWindow(nint hwnd, int cmd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsIconic(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AllowSetForegroundWindow(int processId);

    public const int SW_RESTORE = 9;
    public const int SW_SHOW = 5;
    public const int SW_HIDE = 0;

    /// Bring a window to the front, restoring it if minimized. Windows
    /// only lets the foreground process do this, which holds for toast
    /// clicks, jump list items and hotkeys (they are user input to us).
    public static void ForceForeground(nint hwnd)
    {
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        if (SetForegroundWindow(hwnd) && GetForegroundWindow() == hwnd) return;

        // Windows refuses when another process is in front, even right after
        // the user pressed our global hotkey. Joining the foreground thread's
        // input queue for the call lets it through.
        nint fg = GetForegroundWindow();
        uint fgThread = GetWindowThreadProcessId(fg, out _);
        uint self = GetCurrentThreadId();
        bool attached = fgThread != 0 && fgThread != self && AttachThreadInput(self, fgThread, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached) AttachThreadInput(self, fgThread, false);
        }
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachThreadInput(uint from, uint to, [MarshalAs(UnmanagedType.Bool)] bool attach);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BringWindowToTop(nint hwnd);

    public static bool IsDown(int vk) => (GetKeyState(vk) & 0x8000) != 0;

    public static bool IsToggled(int vk) => (GetKeyState(vk) & 1) != 0;
}
