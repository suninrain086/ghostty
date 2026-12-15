using Ghostty.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Ghostty.Features.Splits;

/// One terminal in a split tree: the surface plus what is drawn over it
/// (process-exited bar, link URL, and the dim shown while unfocused).
/// The leaf type of a tab's SplitTree.
internal sealed class TerminalPane : Grid
{
    public TerminalSurface Surface { get; }

    /// Set by prompt_surface_title; shown instead of the program's title.
    public string? TitleOverride { get; set; }

    /// The title to show for this pane.
    public string Title => TitleOverride ?? Surface.Title;

    private readonly InfoBar _exitBar;
    private readonly Border _linkBanner;
    private readonly TextBlock _linkText;
    private readonly Border _dim;

    public TerminalPane(TerminalSurface.Options? options = null)
    {
        Surface = new TerminalSurface(options);
        Surface.LinkHovered += OnLinkHovered;
        Surface.ChildExited += OnChildExited;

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

        // unfocused-split-opacity: a translucent fill over panes that are
        // not focused, only when the tab has splits.
        _dim = new Border { IsHitTestVisible = false, Visibility = Visibility.Collapsed };

        // Where a dragged pane would land: half the pane on the drop side.
        _dropZone = new Border
        {
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x4D, 0x0A, 0x84, 0xFF)),
        };

        // The grab handle at the top center: drag it onto another pane to
        // move this one there (the macOS host's SurfaceGrabHandle).
        Handle = new GrabHandle
        {
            Width = 80,
            Height = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Colors.Transparent),
            Visibility = Visibility.Collapsed,
        };
        var dots = new TextBlock
        {
            Text = "•••",
            FontSize = 9,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Foreground = new SolidColorBrush(Colors.White),
            Opacity = 0.3,
            IsHitTestVisible = false,
        };
        Handle.Children.Add(dots);
        Handle.PointerEntered += (_, _) => dots.Opacity = 0.8;
        Handle.PointerExited += (_, _) => dots.Opacity = 0.3;

        Children.Add(Surface);
        Children.Add(_dim);
        Children.Add(_exitBar);
        Children.Add(_linkBanner);
        Children.Add(_dropZone);
        Children.Add(Handle);

        Search = new SearchBar(Surface);
        Search.CloseRequested += () => Surface.PerformAction("end_search");
        Children.Add(Search);

        // OSC 9;4 progress: a thin bar at the top, as macOS
        // SurfaceProgressBar. The core sends no "done" after a crash, so a
        // report expires after 15 s without updates (as on macOS).
        _progress = new ProgressStrip();
        Children.Add(_progress);
        _progressTimer.Interval = TimeSpan.FromSeconds(15);
        _progressTimer.Tick += (_, _) => SetProgress(Native.PROGRESS_REMOVE, -1);
    }

    private readonly ProgressStrip _progress;
    private readonly DispatcherTimer _progressTimer = new();

    /// The last OSC 9;4 report: state and 0-100 (or -1 for none).
    public (int State, int Value) Progress { get; private set; } = (Native.PROGRESS_REMOVE, -1);

    /// Raised when the progress state changed (for the taskbar button).
    public event Action<TerminalPane>? ProgressChanged;

    public void SetProgress(int state, int value)
    {
        _progressTimer.Stop();
        Progress = (state, value);
        if (state == Native.PROGRESS_REMOVE)
        {
            _progress.Hide();
            ProgressChanged?.Invoke(this);
            return;
        }
        _progressTimer.Start();
        // Pause with no value shows full, as macOS.
        double shown = value >= 0 ? value : state == Native.PROGRESS_PAUSE ? 100 : -1;
        var color = state switch
        {
            Native.PROGRESS_ERROR => Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x45, 0x3A),
            Native.PROGRESS_PAUSE => Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x9F, 0x0A),
            _ => (Windows.UI.Color)Application.Current.Resources["SystemAccentColor"],
        };
        _progress.Show(shown, color);
        ProgressChanged?.Invoke(this);
    }

    /// The find bar for this pane.
    public SearchBar Search { get; }

    private readonly Border _dropZone;

    /// The drag handle; SplitDrag wires its pointer events.
    public Grid Handle { get; }

    /// A panel with the move cursor (ProtectedCursor is only settable
    /// from a subclass, and Border is sealed).
    private sealed class GrabHandle : Grid
    {
        public GrabHandle() =>
            ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.SizeAll);
    }

    public void SetHandleVisible(bool visible) =>
        Handle.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    /// Show the drop zone for a drag over this pane, or hide it (null).
    public void ShowDropZone(SplitTree<TerminalPane>.NewDirection? zone)
    {
        if (zone is not { } z)
        {
            _dropZone.Visibility = Visibility.Collapsed;
            return;
        }
        bool horizontal = z is SplitTree<TerminalPane>.NewDirection.Left or SplitTree<TerminalPane>.NewDirection.Right;
        _dropZone.Width = horizontal ? ActualWidth / 2 : double.NaN;
        _dropZone.Height = horizontal ? double.NaN : ActualHeight / 2;
        _dropZone.HorizontalAlignment = z switch
        {
            SplitTree<TerminalPane>.NewDirection.Left => HorizontalAlignment.Left,
            SplitTree<TerminalPane>.NewDirection.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Stretch,
        };
        _dropZone.VerticalAlignment = z switch
        {
            SplitTree<TerminalPane>.NewDirection.Up => VerticalAlignment.Top,
            SplitTree<TerminalPane>.NewDirection.Down => VerticalAlignment.Bottom,
            _ => VerticalAlignment.Stretch,
        };
        _dropZone.Visibility = Visibility.Visible;
    }

    /// Which side of the pane a point (in pane DIPs) is nearest, as the
    /// macOS TerminalSplitDropZone.calculate.
    public static SplitTree<TerminalPane>.NewDirection ZoneAt(double x, double y, double width, double height)
    {
        double rx = x / width, ry = y / height;
        double left = rx, right = 1 - rx, top = ry, bottom = 1 - ry;
        double min = Math.Min(Math.Min(left, right), Math.Min(top, bottom));
        if (min == left) return SplitTree<TerminalPane>.NewDirection.Left;
        if (min == right) return SplitTree<TerminalPane>.NewDirection.Right;
        if (min == top) return SplitTree<TerminalPane>.NewDirection.Up;
        return SplitTree<TerminalPane>.NewDirection.Down;
    }

    /// Dim the pane (or not). opacity is unfocused-split-opacity: 1 means
    /// no dimming.
    public void SetDimmed(bool dimmed, double opacity, Windows.UI.Color fill)
    {
        if (!dimmed || opacity >= 1)
        {
            _dim.Visibility = Visibility.Collapsed;
            return;
        }
        _dim.Background = new SolidColorBrush(fill) { Opacity = 1 - opacity };
        _dim.Visibility = Visibility.Visible;
    }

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
