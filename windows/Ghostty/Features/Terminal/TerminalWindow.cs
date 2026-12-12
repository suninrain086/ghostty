using Ghostty.Core;
using Ghostty.Helpers;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinRT.Interop;

namespace Ghostty.Features.Terminal;

/// One top-level window with one terminal surface. M2 turns this into
/// the tabbed TerminalController equivalent.
internal sealed class TerminalWindow : Window
{
    private readonly TerminalSurface _surface;
    private readonly nint _hwnd;
    private readonly InfoBar _exitBar;
    private readonly Border _linkBanner;
    private readonly TextBlock _linkText;
    private string _title = "Ghostty";
    private bool _closeConfirmed;
    private bool _confirmShowing;
    private bool _closed;
    private bool _bellMarked;

    public TerminalWindow()
    {
        Title = _title;
        SystemBackdrop = new MicaBackdrop();

        _hwnd = WindowNative.GetWindowHandle(this);
        this.ResizeDips(960, 600);
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Ghostty.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);

        _surface = new TerminalSurface { WindowHandle = _hwnd };
        _surface.TitleChanged += t =>
        {
            if (_closed) return;
            _title = string.IsNullOrEmpty(t) ? "Ghostty" : t;
            _bellMarked = false;
            Title = _title;
        };
        _surface.CloseRequested += OnSurfaceCloseRequested;
        _surface.BellRang += OnBell;
        _surface.ChildExited += OnChildExited;
        _surface.LinkHovered += OnLinkHovered;

        // Shown when the process exits but the surface stays open, as the
        // macOS host's ChildExitedMessageBar does.
        _exitBar = new InfoBar
        {
            IsOpen = false,
            IsClosable = false,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8),
        };

        // Link URL shown at the bottom left while hovering a link.
        _linkText = new TextBlock
        {
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = new SolidColorBrush(Colors.White),
        };
        _linkBanner = new Border
        {
            Child = _linkText,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xE0, 0x20, 0x20, 0x20)),
            CornerRadius = new CornerRadius(0, 4, 0, 0),
            Padding = new Thickness(8, 3, 8, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            MaxWidth = 700,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };

        Content = new Grid
        {
            Background = new SolidColorBrush(Colors.Black),
            Children = { _surface, _exitBar, _linkBanner },
        };

        Activated += (_, e) =>
        {
            // WinUI can still deliver activation changes to a window that
            // has just closed, and touching its properties then throws.
            if (_closed) return;
            bool active = e.WindowActivationState != WindowActivationState.Deactivated;
            GhosttyApp.Current?.SetFocus(active);
            // The bell marks the title; clear it once the user is back.
            if (active && _bellMarked)
            {
                _bellMarked = false;
                Title = _title;
            }
        };
        AppWindow.Closing += OnClosing;
        Closed += (_, _) =>
        {
            _closed = true;
            Log.Info("window closed");
            _surface.Close();
        };
    }

    //---------------------------------------------------------------
    // Closing

    /// The title bar X, Alt+F4 and Close() all come through here. Ask
    /// first when a program is still running (confirm-close-surface).
    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closeConfirmed || !_surface.NeedsConfirmQuit) return;
        args.Cancel = true;
        if (await ConfirmCloseAsync())
        {
            _closeConfirmed = true;
            Close();
        }
    }

    /// libghostty asks to close the surface: the shell exited, or a close
    /// keybind ran. processAlive means a program would be killed, so
    /// libghostty wants the user asked first.
    private async void OnSurfaceCloseRequested(bool processAlive)
    {
        if (processAlive && !_closeConfirmed)
        {
            if (!await ConfirmCloseAsync()) return;
        }
        _closeConfirmed = true;
        Close();
    }

    private async Task<bool> ConfirmCloseAsync()
    {
        if (_confirmShowing || Content.XamlRoot is null) return false;
        _confirmShowing = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                Title = "Close Terminal?",
                Content = "The terminal still has a running process. If you close the terminal the process will be killed.",
                PrimaryButtonText = "Close",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally
        {
            _confirmShowing = false;
        }
    }

    //---------------------------------------------------------------
    // Surface notifications

    private void OnBell()
    {
        var features = GhosttyApp.Current?.Config.Bell ?? GhosttyConfig.BellFeatures.Attention;

        // attention: flash the taskbar button until the window is active.
        if (features.HasFlag(GhosttyConfig.BellFeatures.Attention))
            Win32.FlashUntilForeground(_hwnd);

        // title: mark the title so a background window shows it rang.
        if (features.HasFlag(GhosttyConfig.BellFeatures.Title) && !IsForeground())
        {
            _bellMarked = true;
            Title = "🔔 " + _title;
        }

        // system / audio: Ghostty has no bundled sound on Windows yet, so
        // both use the system's default beep.
        if (features.HasFlag(GhosttyConfig.BellFeatures.System) ||
            features.HasFlag(GhosttyConfig.BellFeatures.Audio))
            Win32.MessageBeep(Win32.MB_OK);
    }

    private bool IsForeground() => Win32.GetForegroundWindow() == _hwnd;

    private void OnChildExited(Native.ChildExited info)
    {
        var threshold = GhosttyApp.Current?.Config.AbnormalExitRuntime ?? TimeSpan.FromMilliseconds(250);
        bool abnormal = info.ExitCode != 0 || TimeSpan.FromMilliseconds(info.RuntimeMs) <= threshold;

        _exitBar.Severity = abnormal ? InfoBarSeverity.Error : InfoBarSeverity.Success;
        _exitBar.Title = info.ExitCode == 0 ? "Process exited" : $"Process exited with code {info.ExitCode}";
        _exitBar.Message = TimeSpan.FromMilliseconds(info.RuntimeMs) <= threshold
            ? $"after {FormatRuntime(info.RuntimeMs)}. Press any key to close the terminal."
            : "Press any key to close the terminal.";
        _exitBar.IsOpen = true;
    }

    private static string FormatRuntime(ulong ms) =>
        ms < 1000 ? $"{ms} ms" : $"{ms / 1000.0:0.#} s";

    private void OnLinkHovered(string? url)
    {
        if (string.IsNullOrEmpty(url))
        {
            _linkBanner.Visibility = Visibility.Collapsed;
            return;
        }
        _linkText.Text = url;
        _linkBanner.Visibility = Visibility.Visible;
    }
}
