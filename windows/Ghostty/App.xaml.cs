using Ghostty.Core;
using Ghostty.Features.Settings;
using Ghostty.Features.Terminal;
using Ghostty.Helpers;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Ghostty.App;

/// Application entry. Plays the role of AppDelegate in the macOS host.
public partial class GhosttyApplication : Application
{
    public GhosttyApplication()
    {
        InitializeComponent();
        UnhandledException += (_, e) => Log.Info($"unhandled: {e.Exception}");
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // A parent that ignores Ctrl+C (Git Bash, Start-Process, some
        // launchers) passes that flag down, and shells we spawn would
        // inherit it, so Ctrl+C would stop interrupting programs.
        Win32.SetConsoleCtrlHandler(0, false);

        GhosttyApp ghostty;
        try
        {
            ghostty = GhosttyApp.Create(DispatcherQueue.GetForCurrentThread());
        }
        catch (Exception e)
        {
            Log.Info($"startup failed: {e}");
            Environment.FailFast($"Ghostty failed to start: {e.Message}");
            return;
        }

        ghostty.AppAction += OnAppAction;
        ghostty.ConfigErrors += ConfigErrorsWindow.Show;
        ghostty.ConfigChanged += () =>
        {
            // A clean reload closes a stale error window.
            if (GhosttyApp.Current?.Config.Diagnostics.Count == 0) ConfigErrorsWindow.Dismiss();
        };

        // Follow the system light/dark setting (for conditional config
        // such as `theme = light:...,dark:...`).
        _uiSettings.ColorValuesChanged += (_, _) =>
            ghostty.SetColorScheme(SystemIsDark());
        ghostty.SetColorScheme(SystemIsDark());

        _manager = new TerminalManager(DispatcherQueue.GetForCurrentThread());
        var ui = DispatcherQueue.GetForCurrentThread();
        Notifications.Activated += id => ui.TryEnqueue(() => _manager.FocusPaneById(id));
        Notifications.Register();
        _manager.AllWindowsClosed += () =>
        {
            Notifications.Unregister();
            Features.GlobalKeybinds.GlobalKeyHook.Remove();
            GhosttyApp.Current?.Dispose();
            Exit();
        };

        Program.SetDispatcher(DispatcherQueue.GetForCurrentThread());
        Program.Redirected += OpenFromLaunch;

        // A launch asking for a directory (Explorer menu) opens that, not
        // the saved layout.
        var launch = ShellIntegration.Parse(Environment.GetCommandLineArgs().Skip(1).ToArray());
        if (launch.WorkingDirectory is not null) _manager.NewWindow(workingDirectory: launch.WorkingDirectory);
        else if (!SessionStore.Restore(_manager)) _manager.NewWindow();
        _ = ShellIntegration.SetJumpListAsync();

        // global: keybinds (for example toggle_quick_terminal), now and
        // after every config reload.
        Features.GlobalKeybinds.GlobalKeyHook.Sync();
        ghostty.ConfigChanged += Features.GlobalKeybinds.GlobalKeyHook.Sync;
        ghostty.ReportStartupDiagnostics();
    }

    private readonly Windows.UI.ViewManagement.UISettings _uiSettings = new();

    /// Windows has no "is dark" query; a light foreground means dark mode.
    private bool SystemIsDark()
    {
        var fg = _uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Foreground);
        return fg.R + fg.G + fg.B > 3 * 128;
    }

    private void OnAppAction(Native.ActionTag tag, nint surface)
    {
        var from = TerminalSurface.FromHandle(surface);
        var tab = _manager!.Windows.SelectMany(w => w.Tabs).FirstOrDefault(t => from is not null && t.Contains(from));
        switch (tag)
        {
            case Native.ActionTag.NewWindow:
                _manager.NewWindow(inheritFrom: tab);
                break;
            case Native.ActionTag.NewTab:
                // App-targeted (no surface focused): a tab in the main window.
                if (_manager.MainWindow is { } main) main.NewTab(inheritFrom: main.SelectedTab);
                else _manager.NewWindow();
                break;
            case Native.ActionTag.Quit:
                _manager.Quit();
                break;
            case Native.ActionTag.CloseAllWindows:
                _manager.Quit(closeAllOnly: true);
                break;
        }
    }

    private TerminalManager? _manager;

    /// Another launch (jump list, Explorer menu, running Ghostty again).
    private void OpenFromLaunch(string[] args)
    {
        if (_manager is null) return;
        var r = ShellIntegration.Parse(args);
        if (r.NewTab && _manager.MainWindow is { } main)
        {
            main.NewTab(inheritFrom: r.WorkingDirectory is null ? main.SelectedTab : null, workingDirectory: r.WorkingDirectory);
            Win32.ForceForeground(main.Hwnd);
            main.Activate();
            return;
        }
        var w = _manager.NewWindow(workingDirectory: r.WorkingDirectory);
        Win32.ForceForeground(w.Hwnd);
    }
}
