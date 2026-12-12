using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Ghostty.Helpers;
using Microsoft.UI.Dispatching;
using Windows.ApplicationModel.DataTransfer;

namespace Ghostty.Core;

/// Owns the process-wide libghostty app and routes runtime callbacks.
/// Plays the role of Ghostty.App in the macOS host.
///
/// libghostty calls the runtime callbacks from arbitrary threads (wakeup)
/// or from inside ghostty_app_tick on the UI thread (actions, clipboard).
/// Everything that touches UI is marshalled onto the UI dispatcher.
internal sealed unsafe partial class GhosttyApp : IDisposable
{
    private static GhosttyApp? _instance;

    public static GhosttyApp Instance =>
        _instance ?? throw new InvalidOperationException("GhosttyApp not initialized");

    /// The app, or null before Create and after Dispose. Use this from
    /// window events that can still fire during shutdown.
    public static GhosttyApp? Current => _instance;

    private readonly DispatcherQueue _dispatcher;
    private nint _config;
    private nint _app;
    private int _tickQueued;

    /// Raised on the UI thread for app-targeted actions the host handles.
    public event Action<Native.ActionTag>? AppAction;

    public nint Handle => _app;

    private GhosttyApp(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
    }

    /// Initialize libghostty and create the app. Must be called on the UI
    /// thread before any surface is created.
    public static GhosttyApp Create(DispatcherQueue dispatcher)
    {
        if (_instance is not null) return _instance;

        // On Windows libghostty reads the command line from the PEB and
        // ignores argv, but the signature still wants one.
        byte* arg0 = (byte*)Marshal.StringToCoTaskMemUTF8("ghostty");
        byte** argv = stackalloc byte*[2] { arg0, null };
        int rc = Native.ghostty_init(1, argv);
        Marshal.FreeCoTaskMem((nint)arg0);
        if (rc != Native.GHOSTTY_SUCCESS)
            throw new InvalidOperationException($"ghostty_init failed ({rc})");

        var app = new GhosttyApp(dispatcher);
        app._config = LoadConfig();

        var rt = new Native.RuntimeConfig
        {
            Userdata = 0,
            SupportsSelectionClipboard = 0,
            WakeupCb = &OnWakeup,
            ActionCb = &OnAction,
            ReadClipboardCb = &OnReadClipboard,
            ConfirmReadClipboardCb = &OnConfirmReadClipboard,
            WriteClipboardCb = &OnWriteClipboard,
            CloseSurfaceCb = &OnCloseSurface,
        };
        app._app = Native.ghostty_app_new(&rt, app._config);
        if (app._app == 0)
            throw new InvalidOperationException("ghostty_app_new failed");

        _instance = app;
        Log.Info("ghostty app created");
        return app;
    }

    private static nint LoadConfig()
    {
        nint config = Native.ghostty_config_new();
        if (config == 0) throw new InvalidOperationException("ghostty_config_new failed");
        Native.ghostty_config_load_default_files(config);
        Native.ghostty_config_load_recursive_files(config);
        Native.ghostty_config_finalize(config);

        uint n = Native.ghostty_config_diagnostics_count(config);
        for (uint i = 0; i < n; i++)
        {
            var d = Native.ghostty_config_get_diagnostic(config, i);
            Log.Info($"config: {Native.Utf8(d.Message)}");
        }
        return config;
    }

    public void SetFocus(bool focused)
    {
        if (_app != 0) Native.ghostty_app_set_focus(_app, focused);
    }

    public void SetColorScheme(bool dark)
    {
        if (_app != 0)
            Native.ghostty_app_set_color_scheme(_app, dark ? Native.COLOR_SCHEME_DARK : Native.COLOR_SCHEME_LIGHT);
    }

    public void Tick()
    {
        Volatile.Write(ref _tickQueued, 0);
        if (_app != 0) Native.ghostty_app_tick(_app);
    }

    public void Dispose()
    {
        if (_app != 0)
        {
            Native.ghostty_app_free(_app);
            _app = 0;
        }
        if (_config != 0)
        {
            Native.ghostty_config_free(_config);
            _config = 0;
        }
        _instance = null;
    }

    //---------------------------------------------------------------
    // Runtime callbacks

    [UnmanagedCallersOnly]
    private static void OnWakeup(nint userdata)
    {
        var self = _instance;
        if (self is null) return;
        // Coalesce: one queued tick is enough no matter how many wakeups.
        if (Interlocked.Exchange(ref self._tickQueued, 1) == 1) return;
        self._dispatcher.TryEnqueue(self.Tick);
    }

    [UnmanagedCallersOnly]
    private static byte OnAction(nint app, Native.Target target, Native.ActionValue action)
    {
        try
        {
            return HandleAction(target, action) ? (byte)1 : (byte)0;
        }
        catch (Exception e)
        {
            Log.Info($"action {action.Tag} threw: {e}");
            return 0;
        }
    }

    private static bool HandleAction(Native.Target target, Native.ActionValue action)
    {
        var self = _instance;
        if (self is null) return false;

        if (target.Tag == Native.TARGET_SURFACE)
        {
            var surface = TerminalSurface.FromHandle(target.Surface);
            if (surface is null) return false;
            return surface.HandleAction(action);
        }

        switch (action.Tag)
        {
            case Native.ActionTag.Quit:
            case Native.ActionTag.NewWindow:
            case Native.ActionTag.CloseAllWindows:
                self._dispatcher.TryEnqueue(() => self.AppAction?.Invoke(action.Tag));
                return true;
            default:
                return false;
        }
    }

    [UnmanagedCallersOnly]
    private static int OnReadClipboard(nint userdata, int location, nint state, byte** mimes, nuint mimesLen, byte list)
    {
        if (location != Native.CLIPBOARD_STANDARD) return Native.CLIPBOARD_READ_UNSUPPORTED;
        var surface = TerminalSurface.FromUserdata(userdata);
        var self = _instance;
        if (surface is null || self is null) return Native.CLIPBOARD_READ_UNAVAILABLE;

        self._dispatcher.TryEnqueue(() => _ = ReadClipboardAsync(surface, state));
        return Native.CLIPBOARD_READ_STARTED;
    }


    [UnmanagedCallersOnly]
    private static void OnConfirmReadClipboard(nint userdata, Native.ClipboardConfirm* confirm, nint state, int request)
    {
        // M0: no confirmation UI yet (M1 adds a dialog). Deny, which is
        // the safe choice for unsafe pastes and OSC 52 reads.
        var surface = TerminalSurface.FromUserdata(userdata);
        Log.Info($"clipboard confirmation requested (request={request}); denied, no UI yet");
        surface?.DenyClipboardRequest(state);
    }

    [UnmanagedCallersOnly]
    private static void OnWriteClipboard(nint userdata, int location, Native.ClipboardContent* contents, nuint len, byte confirm)
    {
        if (location != Native.CLIPBOARD_STANDARD) return;
        var self = _instance;
        if (self is null) return;

        string? text = null;
        for (nuint i = 0; i < len; i++)
        {
            if (Native.Utf8(contents[i].Mime) != "text/plain") continue;
            text = Encoding.UTF8.GetString(contents[i].Data, checked((int)contents[i].Len));
            break;
        }
        if (text is null) return;

        self._dispatcher.TryEnqueue(() =>
        {
            try
            {
                var pkg = new DataPackage();
                pkg.SetText(text);
                Clipboard.SetContent(pkg);
            }
            catch (Exception e)
            {
                Log.Info($"clipboard write failed: {e.Message}");
            }
        });
    }

    [UnmanagedCallersOnly]
    private static void OnCloseSurface(nint userdata, byte processAlive)
    {
        var surface = TerminalSurface.FromUserdata(userdata);
        var self = _instance;
        if (surface is null || self is null) return;
        self._dispatcher.TryEnqueue(() => surface.RaiseCloseRequested(processAlive != 0));
    }
}
