using System.Runtime.InteropServices;

namespace Ghostty.Helpers;

/// The taskbar button's progress (ITaskbarList3), for OSC 9;4 reports.
internal static unsafe partial class TaskbarProgress
{
    public enum State : int
    {
        None = 0,
        Indeterminate = 1,
        Normal = 2,
        Error = 4,
        Paused = 8,
    }

    private static readonly Guid CLSID_TaskbarList = new("56FDF344-FD6D-11d0-958A-006097C9A090");
    private static readonly Guid IID_ITaskbarList3 = new("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf");
    private static nint _taskbar;

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid clsid, nint outer, uint ctx, in Guid iid, out nint obj);

    private static nint Taskbar()
    {
        if (_taskbar != 0) return _taskbar;
        if (CoCreateInstance(CLSID_TaskbarList, 0, 1 /* CLSCTX_INPROC_SERVER */, IID_ITaskbarList3, out var p) < 0) return 0;
        // ITaskbarList::HrInit is vtable slot 3.
        var init = (delegate* unmanaged[Stdcall]<nint, int>)(*(void***)p)[3];
        if (init(p) < 0)
        {
            Marshal.Release(p);
            return 0;
        }
        _taskbar = p;
        return p;
    }

    /// Set the button state and, for Normal/Error/Paused, the value 0-100.
    public static void Set(nint hwnd, State state, int value)
    {
        var t = Taskbar();
        if (t == 0) return;
        var vtbl = *(void***)t;
        // ITaskbarList3: SetProgressValue is slot 9, SetProgressState slot 10
        // (IUnknown 3 + ITaskbarList 5 + ITaskbarList2 1).
        var setState = (delegate* unmanaged[Stdcall]<nint, nint, int, int>)vtbl[10];
        var setValue = (delegate* unmanaged[Stdcall]<nint, nint, ulong, ulong, int>)vtbl[9];
        setState(t, hwnd, (int)state);
        if ((state is State.Normal or State.Error or State.Paused) && value >= 0)
            setValue(t, hwnd, (ulong)Math.Clamp(value, 0, 100), 100);
    }
}
