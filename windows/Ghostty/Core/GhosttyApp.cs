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
    private nint _app;
    private int _tickQueued;

    /// The current app-level config. Replaced on every config change;
    /// libghostty keeps its own clone, so this copy is the host's.
    public GhosttyConfig Config { get; private set; }

    /// Raised on the UI thread for app-level actions the host handles,
    /// with the surface the keybind ran in (or 0).
    public event Action<Native.ActionTag, nint>? AppAction;

    /// Raised on the UI thread after the app config changed (reload or
    /// conditional state change). Config holds the new value.
    public event Action? ConfigChanged;

    /// Raised on the UI thread when a config load produced diagnostics,
    /// at startup and on every reload.
    public event Action<IReadOnlyList<string>>? ConfigErrors;

    public nint Handle => _app;

    private GhosttyApp(DispatcherQueue dispatcher, GhosttyConfig config)
    {
        _dispatcher = dispatcher;
        Config = config;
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

        var app = new GhosttyApp(dispatcher, GhosttyConfig.Load());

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
        app._app = Native.ghostty_app_new(&rt, app.Config.Handle);
        if (app._app == 0)
            throw new InvalidOperationException("ghostty_app_new failed");

        _instance = app;
        Log.Info("ghostty app created");
        return app;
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

    /// True when quitting would kill a running program (per config).
    public bool NeedsConfirmQuit => _app != 0 && Native.ghostty_app_needs_confirm_quit(_app);

    public void Tick()
    {
        Volatile.Write(ref _tickQueued, 0);
        if (_app != 0) Native.ghostty_app_tick(_app);
    }

    /// Reload the config from disk and apply it to the app and every
    /// surface. A soft reload re-applies the current config, which
    /// libghostty uses after conditional state (light/dark) changes.
    public void ReloadConfig(bool soft = false)
    {
        if (_app == 0) return;
        if (soft)
        {
            Native.ghostty_app_update_config(_app, Config.Handle);
            return;
        }

        using var fresh = GhosttyConfig.Load();
        Log.Info($"config reloaded ({fresh.Diagnostics.Count} diagnostics)");
        // libghostty clones it; the CONFIG_CHANGE action that follows
        // gives us the applied value to keep.
        Native.ghostty_app_update_config(_app, fresh.Handle);
        if (fresh.Diagnostics.Count > 0) ConfigErrors?.Invoke(fresh.Diagnostics);
    }

    /// Reload the config for one surface only (surface-targeted
    /// reload_config action).
    public void ReloadConfig(nint surface, bool soft)
    {
        if (soft)
        {
            Native.ghostty_surface_update_config(surface, Config.Handle);
            return;
        }
        using var fresh = GhosttyConfig.Load();
        Native.ghostty_surface_update_config(surface, fresh.Handle);
    }

    /// Open the config file in the user's default editor for that file
    /// type, creating it from the template first if needed.
    public static void OpenConfig()
    {
        var path = GhosttyConfig.OpenPath();
        if (string.IsNullOrEmpty(path))
        {
            Log.Info("open config: no config path");
            return;
        }
        Shell.OpenFile(path);
    }

    /// Show diagnostics from the initial load, once the UI exists.
    public void ReportStartupDiagnostics()
    {
        if (Config.Diagnostics.Count > 0) ConfigErrors?.Invoke(Config.Diagnostics);
    }

    public void Dispose()
    {
        if (_app != 0)
        {
            Native.ghostty_app_free(_app);
            _app = 0;
        }
        Config.Dispose();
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

        // Config actions are handled here for both targets: they are
        // about the app's config, and the surface variant only differs
        // in which surface gets the update.
        switch (action.Tag)
        {
            case Native.ActionTag.ReloadConfig:
            {
                bool soft = action.Payload<Native.ActionReloadConfig>().Soft != 0;
                nint surface = target.Tag == Native.TARGET_SURFACE ? target.Surface : 0;
                // Reloading calls back into libghostty, so do it after the
                // current tick returns.
                self._dispatcher.TryEnqueue(() =>
                {
                    if (surface != 0) self.ReloadConfig(surface, soft);
                    else self.ReloadConfig(soft);
                });
                return true;
            }

            case Native.ActionTag.ConfigChange:
            {
                if (target.Tag != Native.TARGET_APP) return true;
                // The pointer is only valid during this callback; clone it.
                var config = GhosttyConfig.CloneOf(action.Payload<Native.ActionConfigChange>().Config);
                self._dispatcher.TryEnqueue(() =>
                {
                    var old = self.Config;
                    self.Config = config;
                    old.Dispose();
                    self.ConfigChanged?.Invoke();
                });
                return true;
            }

            case Native.ActionTag.OpenConfig:
                self._dispatcher.TryEnqueue(OpenConfig);
                return true;

            // App-wide window actions. libghostty targets the surface the
            // keybind ran in (so a new window can inherit its working
            // directory later), but the app owns the window list.
            case Native.ActionTag.Quit:
            case Native.ActionTag.NewWindow:
            case Native.ActionTag.CloseAllWindows:
            {
                nint from = target.Tag == Native.TARGET_SURFACE ? target.Surface : 0;
                self._dispatcher.TryEnqueue(() => self.AppAction?.Invoke(action.Tag, from));
                return true;
            }

            case Native.ActionTag.ToggleQuickTerminal:
                self._dispatcher.TryEnqueue(() => Features.QuickTerminal.QuickTerminal.Instance.Toggle());
                return true;

            case Native.ActionTag.NewTab when target.Tag == Native.TARGET_APP:
                self._dispatcher.TryEnqueue(() => self.AppAction?.Invoke(action.Tag, 0));
                return true;

            case Native.ActionTag.Undo when target.Tag == Native.TARGET_APP:
                return Features.Terminal.TerminalManager.Instance.Undo();

            case Native.ActionTag.Redo when target.Tag == Native.TARGET_APP:
                return Features.Terminal.TerminalManager.Instance.Redo();
        }

        if (target.Tag == Native.TARGET_SURFACE)
        {
            var surface = TerminalSurface.FromHandle(target.Surface);
            if (surface is null) return false;
            return surface.HandleAction(action);
        }

        return false;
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
        var surface = TerminalSurface.FromUserdata(userdata);
        var self = _instance;
        if (surface is null || self is null) return;

        // Copy what the dialog shows now; the pointers die after the call.
        var info = Features.ClipboardConfirmation.Request.From(confirm, request);
        self._dispatcher.TryEnqueue(() => _ = surface.ConfirmClipboardAsync(state, info));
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
