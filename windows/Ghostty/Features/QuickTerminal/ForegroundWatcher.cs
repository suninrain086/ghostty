using System.Runtime.InteropServices;

namespace Ghostty.Features.QuickTerminal;

/// Calls back on the UI thread whenever the system foreground window
/// changes (SetWinEventHook, EVENT_SYSTEM_FOREGROUND).
internal static unsafe partial class ForegroundWatcher
{
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;

    [LibraryImport("user32.dll")]
    private static partial nint SetWinEventHook(uint min, uint max, nint module,
        delegate* unmanaged<nint, uint, nint, int, int, uint, uint, void> proc, uint pid, uint tid, uint flags);

    private static nint _hook;
    private static Action<nint>? _callback;

    public static void Start(Action<nint> callback)
    {
        _callback = callback;
        if (_hook != 0) return;
        // Out of context: delivered to this (UI) thread's message loop.
        _hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, &Proc, 0, 0, WINEVENT_OUTOFCONTEXT);
    }

    [UnmanagedCallersOnly]
    private static void Proc(nint hook, uint ev, nint hwnd, int obj, int child, uint thread, uint time)
    {
        try
        {
            _callback?.Invoke(hwnd);
        }
        catch (Exception e)
        {
            Helpers.Log.Info($"foreground watcher: {e.Message}");
        }
    }
}
