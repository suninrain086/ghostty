using Ghostty.Core;
using Ghostty.Features.Splits;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Tree = Ghostty.Features.Splits.SplitTree<Ghostty.Features.Splits.TerminalPane>;

namespace Ghostty.Features.Terminal;

/// One tab: a tree of split terminals. Plays the role of one tabbed
/// NSWindow's TerminalController in the macOS host. A tab is moved
/// between windows as a whole, and kept alive (detached) while its close
/// can be undone.
internal sealed partial class TerminalTab
{
    /// What the window shows for this tab.
    public SplitTreeView Content { get; } = new();

    /// The strip item. Its Tag points back here.
    public TabViewItem Item { get; }

    /// The window the tab is in, or null while detached.
    public TerminalWindow? Window { get; private set; }

    private readonly TextBlock _header;
    private readonly Ellipse _colorDot;

    private Tree _tree;
    private TerminalPane _focused;
    private string? _titleOverride;
    private TerminalTabColor _color;
    private bool _bellMarked;
    private bool _selected;
    private nint _hwnd;

    /// Raised when the title shown for the tab changed.
    public event Action<TerminalTab>? TitleChanged;

    /// A tab rebuilt from a saved split layout: a new terminal per pane,
    /// started in the pane's saved directory.
    public static TerminalTab FromLayout(SessionStore.PaneNode root, int context)
    {
        var tab = new TerminalTab(new TerminalSurface.Options { Context = context, WorkingDirectory = SessionStore.PathFromPwd(FirstPwd(root)) });
        var first = tab._focused;
        bool used = false;
        Tree.Node Build(SessionStore.PaneNode n)
        {
            if (n.Split is null || n.Left is null || n.Right is null)
            {
                // The tab's own first pane takes the first leaf.
                var pane = !used ? first : tab.CreatePane(new TerminalSurface.Options
                {
                    Context = Native.SURFACE_CONTEXT_SPLIT,
                    WorkingDirectory = SessionStore.PathFromPwd(n.Pwd),
                });
                used = true;
                pane.TitleOverride = n.TitleOverride;
                return new Tree.Leaf(pane);
            }
            var dir = n.Split == "vertical" ? Tree.Direction.Vertical : Tree.Direction.Horizontal;
            var left = Build(n.Left);
            var right = Build(n.Right);
            return new Tree.Split(dir, Math.Clamp(n.Ratio, 0.1, 0.9), left, right);
        }
        tab.SetTree(new Tree(Build(root), null));
        return tab;
    }

    private static string? FirstPwd(SessionStore.PaneNode n) =>
        n.Split is null || n.Left is null ? n.Pwd : FirstPwd(n.Left);

    /// Focus the pane at index in leaf order (restored state).
    public void FocusPaneAt(int index)
    {
        if (index < 0 || index >= Panes.Count) return;
        _focused = Panes[index];
        UpdateDimming();
        UpdateTitle();
    }

    public TerminalTab(TerminalSurface.Options? options = null)
    {
        _focused = CreatePane(options);
        _tree = new Tree(_focused);
        Content.SetTree(_tree);
        Content.RatioChanged += (split, ratio) => SetTree(_tree.SettingRatio(split, ratio));
        Content.EqualizeRequested += () => SetTree(_tree.Equalized());
        Content.DividerReleased += FocusCurrent;
        UpdateDimming();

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
    // Panes

    public Tree Tree => _tree;

    public IReadOnlyList<TerminalPane> Panes => _tree.Views;

    /// The pane that has (or last had) keyboard focus in this tab.
    public TerminalPane FocusedPane => _focused;

    /// The focused pane's surface: what tab-level actions act on.
    public TerminalSurface Surface => _focused.Surface;

    public bool Contains(TerminalSurface surface) => Panes.Any(p => p.Surface == surface);

    private TerminalPane CreatePane(TerminalSurface.Options? options)
    {
        var pane = new TerminalPane(options);
        var s = pane.Surface;
        s.WindowHandle = _hwnd;
        s.TitleChanged += _ =>
        {
            if (pane != _focused) return;
            _bellMarked = false;
            UpdateTitle();
        };
        s.BellRang += () => Window?.OnTabBell(this);
        s.CloseRequested += alive => OnPaneCloseRequested(pane, alive);
        s.HostAction = a => HandlePaneAction(pane, a);
        SplitDrag.Attach(pane, () => this);
        pane.ProgressChanged += _ => Window?.UpdateTaskbarProgress();
        s.GotFocus += (_, _) => OnPaneFocused(pane);
        // focus-follows-mouse: the pointer entering a pane focuses it,
        // within a window that is already active.
        s.PointerEntered += (_, _) =>
        {
            if (pane == _focused || !_tree.IsSplit || !_selected) return;
            if (!(GhosttyApp.Current?.Config.FocusFollowsMouse ?? false)) return;
            if (Window is null || !Window.IsActive) return;
            GotoPane(pane);
        };
        s.Created += () =>
        {
            // A surface created in a hidden (background) tab must not draw.
            if (!_selected && Window is not null) s.SetVisible(false);
        };
        if (Window is null || !_selected) s.SetVisible(Window is not null && _selected);
        return pane;
    }

    /// Replace the tree and refresh the view, dimming and focus.
    private void SetTree(Tree tree, TerminalPane? focus = null)
    {
        _tree = tree;
        Content.SetTree(tree);
        if (focus is not null) _focused = focus;
        else if (!tree.Contains(_focused) && tree.Views.Count > 0) _focused = tree.Views[0];
        UpdateDimming();
        UpdateTitle();
        if (focus is not null) FocusPane(focus);
    }

    private void OnPaneFocused(TerminalPane pane)
    {
        if (!_tree.Contains(pane) || pane == _focused) return;
        _focused = pane;
        UpdateDimming();
        UpdateTitle();
    }

    public void FocusPane(TerminalPane pane)
    {
        // After the layout pass, so a pane just added can take focus.
        pane.DispatcherQueue.TryEnqueue(() =>
        {
            if (_tree.Contains(pane) && _selected) pane.Surface.Focus(FocusState.Programmatic);
        });
    }

    /// Focus the current pane (tab selected, window activated).
    public void FocusCurrent() => FocusPane(_focused);

    private void UpdateDimming()
    {
        var config = GhosttyApp.Current?.Config;
        double opacity = config?.UnfocusedSplitOpacity ?? 0.7;
        var fill = config?.UnfocusedSplitFill ?? Windows.UI.Color.FromArgb(0xFF, 0, 0, 0);
        bool split = _tree.IsSplit;
        foreach (var p in Panes) p.SetDimmed(split && p != _focused, opacity, fill);

        // drag-handle: always, never, or auto (shown; macOS hides it only
        // in fullscreen without splits, and there is no fullscreen yet).
        bool handle = (config?.DragHandle ?? "auto") != "never";
        foreach (var p in Panes) p.SetHandleVisible(handle);
    }

    //---------------------------------------------------------------
    // Title and color

    /// The title without the bell marker: the tab's override, else the
    /// focused pane's title.
    public string Title =>
        _titleOverride ??
        (string.IsNullOrEmpty(_focused.Title) ? "Ghostty" : _focused.Title);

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

    /// The focused pane's own title override (prompt_surface_title).
    public string? SurfaceTitleOverride
    {
        get => _focused.TitleOverride;
        set
        {
            _focused.TitleOverride = string.IsNullOrEmpty(value) ? null : value;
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
        _hwnd = hwnd;
        foreach (var p in Panes) p.Surface.WindowHandle = hwnd;
    }

    /// Called by the window when the tab is removed from it.
    public void Detach() => Window = null;

    /// Show or hide the tab's content. Hidden tabs keep their terminal
    /// sizes (so they are not reflowed) and stop rendering.
    public void SetSelected(bool selected)
    {
        _selected = selected;
        // Collapsed rather than transparent: a swap chain may not honor its
        // parent's opacity. A collapsed surface lays out at 0x0, and
        // TerminalSurface keeps the last real size for that case.
        Content.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        foreach (var p in Panes) p.Surface.SetVisible(selected && IsShown(p));
        if (selected) FocusCurrent();
    }

    /// Whether a pane is on screen within the tab (not hidden by zoom).
    private bool IsShown(TerminalPane pane) =>
        _tree.Zoomed is not { } z || z.Leaves().Contains(pane);

    public bool NeedsConfirmQuit => Panes.Any(p => p.Surface.NeedsConfirmQuit);

    public bool AllProcessesExited => Panes.All(p => p.Surface.ProcessExited);

    /// Free every terminal in the tab for good.
    public void Close()
    {
        foreach (var p in Panes) p.Surface.Close();
    }
}
