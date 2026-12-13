using Ghostty.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Ghostty.Features.Terminal;

/// One tab: its terminal surface (a split tree from M3 on) and the
/// overlays drawn over it. Plays the role of one tabbed NSWindow's
/// TerminalController in the macOS host. A tab is moved between windows
/// as a whole, and kept alive (detached) while its close can be undone.
internal sealed class TerminalTab
{
    public TerminalSurface Surface { get; }

    /// What the window shows for this tab: the surface plus overlays.
    public Grid Content { get; }

    /// The strip item. Its Tag points back here.
    public TabViewItem Item { get; }

    /// The window the tab is in, or null while detached.
    public TerminalWindow? Window { get; private set; }

    private readonly InfoBar _exitBar;
    private readonly Border _linkBanner;
    private readonly TextBlock _linkText;
    private readonly TextBlock _header;
    private readonly Ellipse _colorDot;

    private string? _titleOverride;
    private string? _surfaceTitleOverride;
    private TerminalTabColor _color;
    private bool _bellMarked;

    /// Raised when the title shown for the tab changed.
    public event Action<TerminalTab>? TitleChanged;

    public TerminalTab(TerminalSurface.Options? options = null)
    {
        Surface = new TerminalSurface(options);
        Surface.TitleChanged += _ =>
        {
            _bellMarked = false;
            UpdateTitle();
        };
        Surface.LinkHovered += OnLinkHovered;
        Surface.ChildExited += OnChildExited;
        Surface.BellRang += () => Window?.OnTabBell(this);
        Surface.CloseRequested += alive => Window?.OnTabCloseRequested(this, alive);
        Surface.HostAction = a => Window?.HandleTabAction(this, a) ?? false;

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

        Content = new Grid { Children = { Surface, _exitBar, _linkBanner } };

        _colorDot = new Ellipse
        {
            Width = 8,
            Height = 8,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        _header = new TextBlock
        {
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Item = new TabViewItem
        {
            Header = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { _colorDot, _header },
            },
            Tag = this,
            IsClosable = true,
        };

        // The tab's right-click menu. TabViewItem does not raise
        // ContextRequested in the title bar area, so use RightTapped. The
        // window the tab is in at the time fills and shows it.
        // A new flyout each time: a flyout stays tied to the XamlRoot of the
        // window it first opened in, and the tab may have moved since.
        Item.RightTapped += (_, e) =>
        {
            if (e.Handled || Window is null) return;
            e.Handled = true;
            var menu = new MenuFlyout();
            var window = Window;
            menu.Closed += (_, _) => window.OnTabMenuClosed();
            window.ShowTabMenu(this, menu, e.GetPosition(Item));
        };
        UpdateTitle();
    }

    //---------------------------------------------------------------
    // Title and color

    /// The title without the bell marker: the tab's override, else the
    /// surface's override, else what the program set.
    public string Title =>
        _titleOverride ??
        _surfaceTitleOverride ??
        (string.IsNullOrEmpty(Surface.Title) ? "Ghostty" : Surface.Title);

    /// The title with the bell marker, for the strip and the window.
    public string DisplayTitle => _bellMarked ? "🔔 " + Title : Title;

    public string? TitleOverride
    {
        get => _titleOverride;
        set
        {
            _titleOverride = string.IsNullOrEmpty(value) ? null : value;
            UpdateTitle();
        }
    }

    public string? SurfaceTitleOverride
    {
        get => _surfaceTitleOverride;
        set
        {
            _surfaceTitleOverride = string.IsNullOrEmpty(value) ? null : value;
            UpdateTitle();
        }
    }

    public TerminalTabColor Color
    {
        get => _color;
        set
        {
            _color = value;
            var c = value.DisplayColor();
            _colorDot.Visibility = c is null ? Visibility.Collapsed : Visibility.Visible;
            if (c is { } color) _colorDot.Fill = new SolidColorBrush(color);
        }
    }

    public bool BellMarked
    {
        get => _bellMarked;
        set
        {
            if (_bellMarked == value) return;
            _bellMarked = value;
            UpdateTitle();
        }
    }

    private void UpdateTitle()
    {
        _header.Text = DisplayTitle;
        ToolTipService.SetToolTip(Item, Title);
        TitleChanged?.Invoke(this);
    }

    //---------------------------------------------------------------
    // Window membership

    /// Called by the window when the tab is added to it.
    public void Attach(TerminalWindow window, nint hwnd)
    {
        Window = window;
        Surface.WindowHandle = hwnd;
    }

    /// Called by the window when the tab is removed from it.
    public void Detach() => Window = null;

    /// Show or hide the tab's content. Hidden tabs keep their terminal
    /// size (so they are not reflowed) and stop rendering.
    public void SetSelected(bool selected)
    {
        // Collapsed rather than transparent: a swap chain may not honor its
        // parent's opacity. A collapsed surface lays out at 0x0, and
        // TerminalSurface keeps the last real size for that case.
        Content.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        Surface.SetVisible(selected);
    }

    public bool NeedsConfirmQuit => Surface.NeedsConfirmQuit;

    /// Free the terminal for good.
    public void Close() => Surface.Close();

    //---------------------------------------------------------------
    // Overlays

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
