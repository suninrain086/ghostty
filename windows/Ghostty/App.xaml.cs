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
    private readonly List<TerminalWindow> _windows = [];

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

        NewWindow();
        ghostty.ReportStartupDiagnostics();
    }

    private readonly Windows.UI.ViewManagement.UISettings _uiSettings = new();

    /// Windows has no "is dark" query; a light foreground means dark mode.
    private bool SystemIsDark()
    {
        var fg = _uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Foreground);
        return fg.R + fg.G + fg.B > 3 * 128;
    }

    private void OnAppAction(Native.ActionTag tag)
    {
        switch (tag)
        {
            case Native.ActionTag.NewWindow:
                NewWindow();
                break;
            case Native.ActionTag.Quit:
            case Native.ActionTag.CloseAllWindows:
                foreach (var w in _windows.ToArray()) w.Close();
                break;
        }
    }

    private void NewWindow()
    {
        var window = new TerminalWindow();
        _windows.Add(window);
        window.Closed += (_, _) =>
        {
            _windows.Remove(window);
            if (_windows.Count == 0)
            {
                Log.Info("last window closed, exiting");
                GhosttyApp.Current?.Dispose();
                Exit();
            }
        };
        window.Activate();
    }
}
