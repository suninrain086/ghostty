using Ghostty.Core;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Ghostty.Features.Terminal;

/// Fullscreen, maximize, window decorations and background
/// transparency/blur.
internal sealed partial class TerminalWindow
{
    //---------------------------------------------------------------
    // Fullscreen and maximize

    public bool IsFullscreen => AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;

    /// toggle_fullscreen. Windows has one kind of fullscreen, so the macOS
    /// non-native variants all map to it.
    public void ToggleFullscreen()
    {
        if (IsFullscreen)
        {
            AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
        }
        else
        {
            AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }
        UpdateTitleBar();
        ApplyBackground();
    }

    public void ToggleMaximize()
    {
        if (AppWindow.Presenter is not OverlappedPresenter p) return;
        if (p.State == OverlappedPresenterState.Maximized) p.Restore();
        else p.Maximize();
    }

    /// Startup options: fullscreen and maximize.
    public void ApplyInitialState()
    {
        var config = GhosttyApp.Current?.Config;
        if (config is null) return;
        if (config.Fullscreen) ToggleFullscreen();
        else if (config.Maximize && AppWindow.Presenter is OverlappedPresenter p) p.Maximize();
    }

    //---------------------------------------------------------------
    // Quick terminal

    /// True for the quick terminal window.
    public bool IsQuick { get; private set; }

    /// Raised when the window stops being the active window.
    public event Action? Deactivated;

    internal void RaiseDeactivated() => Deactivated?.Invoke();

    /// Turn this into the quick terminal window: no title bar or border,
    /// always on top, not in the taskbar or Alt+Tab, never closed by undo.
    public void MakeQuick()
    {
        IsQuick = true;
        _discardOnClose = true;
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.SetBorderAndTitleBar(false, false);
            p.IsAlwaysOnTop = true;
            p.IsResizable = false;
            p.IsMaximizable = false;
            p.IsMinimizable = false;
        }
        AppWindow.IsShownInSwitchers = false;
        _decorationsHidden = true;
        UpdateTitleBar();
    }

    //---------------------------------------------------------------
    // Taskbar progress

    /// The taskbar button shows the selected tab's progress: the focused
    /// pane's report, else any pane's.
    public void UpdateTaskbarProgress()
    {
        if (_closed) return;
        var tab = SelectedTab;
        (int State, int Value) none = (Native.PROGRESS_REMOVE, -1);
        var report = tab is null ? none
            : tab.FocusedPane.Progress.State != Native.PROGRESS_REMOVE ? tab.FocusedPane.Progress
            : tab.Panes.Select(p => p.Progress).FirstOrDefault(p => p.State != Native.PROGRESS_REMOVE, none);
        var state = report.State switch
        {
            Native.PROGRESS_SET => report.Value >= 0 ? Helpers.TaskbarProgress.State.Normal : Helpers.TaskbarProgress.State.Indeterminate,
            Native.PROGRESS_ERROR => Helpers.TaskbarProgress.State.Error,
            Native.PROGRESS_PAUSE => Helpers.TaskbarProgress.State.Paused,
            Native.PROGRESS_INDETERMINATE => Helpers.TaskbarProgress.State.Indeterminate,
            _ => Helpers.TaskbarProgress.State.None,
        };
        int value = report.Value >= 0 ? report.Value : 100;
        Helpers.TaskbarProgress.Set(_hwnd, state, value);
    }

    //---------------------------------------------------------------
    // Decorations

    private bool _decorationsHidden;

    /// toggle_window_decorations: hide or show the title bar and border.
    public void ToggleDecorations()
    {
        _decorationsHidden = !_decorationsHidden;
        ApplyDecorations();
    }

    /// window-decoration = none starts without decorations.
    private void ApplyDecorations()
    {
        if (AppWindow.Presenter is not OverlappedPresenter p) return;
        bool show = !_decorationsHidden;
        p.SetBorderAndTitleBar(show, show);
        UpdateTitleBar();
    }

    private void ApplyInitialDecorations()
    {
        _decorationsHidden = (GhosttyApp.Current?.Config.WindowDecoration ?? "auto") == "none";
        if (_decorationsHidden) ApplyDecorations();
    }

    /// Whether the strip or plain title row is shown at all.
    private bool TitleRowVisible => !_decorationsHidden && !IsFullscreen;

    //---------------------------------------------------------------
    // Background

    private bool _transparent;

    /// background-opacity below 1 makes the area behind the terminal show
    /// the desktop: the swap chain already carries alpha, so the host just
    /// stops painting an opaque background. background-blur adds an
    /// acrylic backdrop; without it the backdrop is cleared.
    public void ApplyBackground()
    {
        if (_closed) return;
        var config = GhosttyApp.Current?.Config;
        double opacity = config?.BackgroundOpacity ?? 1;
        bool blur = config?.BackgroundBlur ?? false;
        var bg = config?.Background ?? Windows.UI.Color.FromArgb(0xFF, 0, 0, 0);

        // Unlike macOS (where native fullscreen forces opaque), the window
        // stays translucent in fullscreen, as on Linux.
        _transparent = opacity < 1;
        if (_transparent)
        {
            _host.Background = new SolidColorBrush(Colors.Transparent);
            SystemBackdrop = blur ? new DesktopAcrylicBackdrop() : new TransparentBackdrop();
        }
        else
        {
            _host.Background = new SolidColorBrush(bg);
            SystemBackdrop = new MicaBackdrop();
        }
    }

    /// toggle_background_opacity: switch between the configured opacity
    /// and fully opaque.
    private bool _opaqueOverride;

    public void ToggleBackgroundOpacity()
    {
        var config = GhosttyApp.Current?.Config;
        if (config is null || config.BackgroundOpacity >= 1) return;
        // The swap chain keeps its alpha; an opaque background color under
        // it makes the window look opaque, as macOS does by turning window
        // transparency off.
        _opaqueOverride = !_opaqueOverride;

        // The renderer bakes background-opacity into each frame, so the
        // surfaces need a config that says opaque (or the normal one back).
        using (var c = _opaqueOverride
                   ? GhosttyConfig.LoadWithOverrides("background-opacity = 1\n")
                   : null)
        {
            nint handle = c?.Handle ?? config.Handle;
            foreach (var tab in Tabs)
                foreach (var pane in tab.Panes)
                    if (pane.Surface.Handle != 0) Native.ghostty_surface_update_config(pane.Surface.Handle, handle);
        }

        if (_opaqueOverride)
        {
            _host.Background = new SolidColorBrush(config.Background);
            SystemBackdrop = new MicaBackdrop();
        }
        else
        {
            ApplyBackground();
        }
    }

    /// A backdrop that draws nothing, so the desktop shows through.
    private sealed class TransparentBackdrop : SystemBackdrop
    {
        private DesktopAcrylicController? _controller;

        protected override void OnTargetConnected(Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop target, XamlRoot root)
        {
            base.OnTargetConnected(target, root);
            // A fully clear acrylic: no tint, no luminosity, no blur
            // noticeable, just transparency.
            _controller = new DesktopAcrylicController
            {
                TintColor = Colors.Transparent,
                TintOpacity = 0,
                LuminosityOpacity = 0,
                FallbackColor = Colors.Transparent,
            };
            _controller.AddSystemBackdropTarget(target);
            _controller.SetSystemBackdropConfiguration(GetDefaultSystemBackdropConfiguration(target, root));
        }

        protected override void OnTargetDisconnected(Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop target)
        {
            base.OnTargetDisconnected(target);
            _controller?.RemoveSystemBackdropTarget(target);
            _controller?.Dispose();
            _controller = null;
        }
    }
}
