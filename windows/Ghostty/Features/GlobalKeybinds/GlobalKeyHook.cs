using System.Runtime.InteropServices;
using Ghostty.Core;
using Ghostty.Helpers;

namespace Ghostty.Features.GlobalKeybinds;

/// global: keybinds, as the macOS host's GlobalEventTap: a low-level
/// keyboard hook (WH_KEYBOARD_LL) hands key presses to ghostty_app_key
/// while Ghostty is not the foreground app. When Ghostty is focused the
/// surfaces see the keys themselves. The hook is only installed while
/// the config has global keybinds.
///
/// RegisterHotKey would be simpler but needs each trigger turned back into
/// a VK plus modifiers and cannot express every Ghostty trigger; the hook
/// uses the same key path as typing.
internal static unsafe partial class GlobalKeyHook
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int LLKHF_EXTENDED = 0x01;

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode, scanCode, flags, time;
        public nint dwExtraInfo;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint SetWindowsHookExW(int id, delegate* unmanaged<int, nint, nint, nint> proc, nint module, uint thread);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWindowsHookEx(nint hook);

    [LibraryImport("user32.dll")]
    private static partial nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? name);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    private static nint _hook;

    /// Install or remove the hook to match the config.
    public static void Sync()
    {
        var app = GhosttyApp.Current;
        bool want = app is not null && app.Handle != 0 && Native.ghostty_app_has_global_keybinds(app.Handle);
        if (want && _hook == 0)
        {
            _hook = SetWindowsHookExW(WH_KEYBOARD_LL, &Proc, GetModuleHandleW(null), 0);
            Log.Info(_hook != 0 ? "global keybinds: hook installed" : $"global keybinds: hook failed ({Marshal.GetLastWin32Error()})");
        }
        else if (!want && _hook != 0)
        {
            UnhookWindowsHookEx(_hook);
            _hook = 0;
            Log.Info("global keybinds: hook removed");
        }
    }

    public static void Remove()
    {
        if (_hook == 0) return;
        UnhookWindowsHookEx(_hook);
        _hook = 0;
    }

    private static bool GhosttyIsForeground()
    {
        GetWindowThreadProcessId(Win32.GetForegroundWindow(), out uint pid);
        return pid == (uint)Environment.ProcessId;
    }

    /// Runs on the UI thread (the thread that installed the hook) for
    /// every key in the system, so it must return quickly.
    [UnmanagedCallersOnly]
    private static nint Proc(int code, nint wParam, nint lParam)
    {
        try
        {
            if (code >= 0 && (wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN) && !GhosttyIsForeground())
            {
                var k = (KBDLLHOOKSTRUCT*)lParam;
                {
                    var app = GhosttyApp.Current;
                    if (app is not null && app.Handle != 0)
                    {
                        uint sc = k->scanCode & 0xFF;
                        if ((k->flags & LLKHF_EXTENDED) != 0) sc |= 0xE000;
                        var ev = new Native.InputKey
                        {
                            Action = Native.INPUT_PRESS,
                            Mods = TerminalSurface.CurrentModsForHook(),
                            Keycode = sc,
                        };
                        string? unshifted = TerminalSurface.UnshiftedText(k->vkCode, k->scanCode);
                        if (unshifted is { Length: 1 }) ev.UnshiftedCodepoint = unshifted[0];
                        // Swallow the key when a global binding consumed it.
                        if (Native.ghostty_app_key(app.Handle, ev)) return 1;
                    }
                }
            }
        }
        catch (Exception e)
        {
            Log.Info($"global key hook: {e.Message}");
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }
}
