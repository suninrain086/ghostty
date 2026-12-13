using Ghostty.Core;
using Ghostty.Helpers;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinRT.Interop;

namespace Ghostty.Features.Terminal;

/// One top-level window holding a strip of tabs. Plays the role of a
/// macOS tab group (each macOS tab is its own NSWindow with a
/// TerminalController; here the tabs share one window).
///
/// The strip is a TabView used only for its tabs: every tab's content
/// lives in _host, and switching tabs just shows a different child, so
/// background terminals keep their surfaces and swap chains.
internal sealed partial class TerminalWindow : Window
{
    private readonly nint _hwnd;
    private readonly TabView _tabView;
    private readonly Grid _dragRegion;
    private readonly Grid _plainTitleBar;
    private readonly TextBlock _plainTitle;
    private readonly Grid _host;
    private bool _closed;
    private bool _closeConfirmed;
    private bool _confirmShowing;
    private string? _titleOverride;

    public nint Hwnd => _hwnd;
    public bool IsClosed => _closed;

    /// Raised before the window closes for good, after any confirmation.
    /// The tabs are still attached.
    public event Action<TerminalWindow>? Closing;

    public TerminalWindow()
    {
        Title = "Ghostty";
        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;

        _hwnd = WindowNative.GetWindowHandle(this);
        this.ResizeDips(960, 600);
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Ghostty.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);

        // Empty space after the tabs: the window's drag area.
        _dragRegion = new Grid { Background = new SolidColorBrush(Colors.Transparent) };

        _tabView = new TabView
        {
            VerticalAlignment = VerticalAlignment.Top,
            IsAddTabButtonVisible = true,
            CanReorderTabs = true,
            CanDragTabs = true,
            CanTearOutTabs = true,
            TabWidthMode = TabViewWidthMode.Equal,
            TabStripFooter = _dragRegion,
        };
        _tabView.AddTabButtonClick += (_, _) => NewTab(inheritFrom: SelectedTab);
        _tabView.TabCloseRequested += (s, e) =>
        {
            if (e.Tab.Tag is TerminalTab tab) _ = RequestCloseTabAsync(tab);
        };
        _tabView.SelectionChanged += (_, _) => OnSelectionChanged();
        _tabView.TabItemsChanged += (_, _) => OnTabsChanged();
        _tabView.TabTearOutWindowRequested += OnTearOutWindowRequested;
        _tabView.TabTearOutRequested += OnTearOutRequested;
        _tabView.ExternalTornOutTabsDropping += (_, e) => e.AllowDrop = true;
        _tabView.ExternalTornOutTabsDropped += OnExternalTabsDropped;
        // Clicking a tab moves keyboard focus to the strip; give it back
        // to the terminal so typing keeps working.
        _tabView.GotFocus += (_, e) =>
        {
            if (e.OriginalSource is TabViewItem && !_menuOpen) DispatcherQueue.TryEnqueue(() =>
            {
                if (!_menuOpen) FocusSelected();
            });
        };

        // Title bar used while the strip is hidden (window-show-tab-bar).
        _plainTitle = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 12,
        };
        _plainTitleBar = new Grid
        {
            Height = 32,
            Background = new SolidColorBrush(Colors.Transparent),
            Children = { _plainTitle },
        };

        _host = new Grid { Background = new SolidColorBrush(Colors.Black) };
        Grid.SetRow(_host, 1);

        var root = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
            Children = { _tabView, _plainTitleBar, _host },
        };
        Content = root;

        Activated += (_, e) =>
        {
            // WinUI can still deliver activation changes to a window that
            // has just closed, and touching its properties then throws.
            if (_closed) return;
            bool active = e.WindowActivationState != WindowActivationState.Deactivated;
            GhosttyApp.Current?.SetFocus(active);
            if (!active) return;
            TerminalManager.Instance.OnWindowActivated(this);
            // The bell marks the title; clear it once the user is back.
            if (SelectedTab is { } tab) tab.BellMarked = false;
        };
        AppWindow.Closing += OnAppWindowClosing;
        Closed += (_, _) =>
        {
            _closed = true;
            Log.Info("window closed");
            // Tabs still here at this point are gone for good. Tabs held
            // for undo were taken out of the window before it closed.
            foreach (var tab in Tabs.ToList())
            {
                RemoveTab(tab);
                tab.Close();
            }
        };
        root.ActualThemeChanged += (_, _) => UpdateTitleBar();
        // The drag area moves as tabs are added, removed or resized.
        _dragRegion.SizeChanged += (_, _) => UpdatePassthrough();
        _dragRegion.LayoutUpdated += (_, _) => UpdatePassthroughIfMoved();
        UpdateTitleBar();
    }

    //---------------------------------------------------------------
    // Tabs

    public IReadOnlyList<TerminalTab> Tabs =>
        _tabView.TabItems.OfType<TabViewItem>().Select(i => (TerminalTab)i.Tag).ToList();

    public TerminalTab? SelectedTab => (_tabView.SelectedItem as TabViewItem)?.Tag as TerminalTab;

    public int SelectedIndex => _tabView.SelectedIndex;

    /// Open a new tab after the current one (or at the end, per
    /// window-new-tab-position) and select it.
    public TerminalTab NewTab(TerminalTab? inheritFrom = null, string? workingDirectory = null)
    {
        var options = new TerminalSurface.Options
        {
            InheritFrom = inheritFrom?.Surface.Handle ?? 0,
            Context = Native.SURFACE_CONTEXT_TAB,
            WorkingDirectory = workingDirectory,
        };
        var tab = new TerminalTab(options);
        bool atEnd = GhosttyApp.Current?.Config.NewTabAtEnd ?? false;
        int index = atEnd || _tabView.SelectedIndex < 0 ? _tabView.TabItems.Count : _tabView.SelectedIndex + 1;
        AddTab(tab, index, select: true);
        return tab;
    }

    /// Put a tab (new, moved from another window, or brought back by undo)
    /// into this window at index.
    public void AddTab(TerminalTab tab, int index, bool select)
    {
        index = Math.Clamp(index, 0, _tabView.TabItems.Count);
        tab.Attach(this, _hwnd);
        if (_menus.Add(tab.Item)) AttachContextMenu(tab);
        tab.TitleChanged += OnTabTitleChanged;
        tab.SetSelected(false);
        if (tab.Content.Parent is Panel old) old.Children.Remove(tab.Content);
        _host.Children.Add(tab.Content);
        _tabView.TabItems.Insert(index, tab.Item);
        if (select || _tabView.SelectedIndex < 0) _tabView.SelectedItem = tab.Item;
        OnTabsChanged();
        // SelectionChanged does not fire while the strip is collapsed (one
        // tab with window-show-tab-bar = auto), so apply it here too.
        OnSelectionChanged();
    }

    /// Take a tab out of this window without closing its terminal.
    public void RemoveTab(TerminalTab tab)
    {
        int index = _tabView.TabItems.IndexOf(tab.Item);
        if (index < 0) return;
        if (ReferenceEquals(_tabView.SelectedItem, tab.Item) && _tabView.TabItems.Count > 1)
        {
            // window-close-tab-focus: the neighbor on the configured side,
            // or the only neighbor at the edge.
            bool left = GhosttyApp.Current?.Config.CloseTabFocusLeft ?? false;
            int next = left ? (index > 0 ? index - 1 : index + 1) : (index < _tabView.TabItems.Count - 1 ? index + 1 : index - 1);
            _tabView.SelectedIndex = next;
        }
        _tabView.TabItems.RemoveAt(index);
        _host.Children.Remove(tab.Content);
        tab.TitleChanged -= OnTabTitleChanged;
        tab.Detach();
        OnTabsChanged();
        OnSelectionChanged();
    }

    public void SelectTab(TerminalTab tab)
    {
        _tabView.SelectedItem = tab.Item;
        OnSelectionChanged();
    }

    private TerminalTab? _shown;

    /// Show the selected tab and hide the rest. Runs on SelectionChanged
    /// and after every change to the tab list; does nothing if the shown
    /// tab is already the selected one.
    private void OnSelectionChanged()
    {
        if (_closed) return;
        var selected = SelectedTab;
        if (selected == _shown && (selected is null || selected.Content.Visibility == Visibility.Visible)) return;
        _shown = selected;
        foreach (var tab in Tabs) tab.SetSelected(tab == selected);
        if (selected is not null)
        {
            if (IsForeground()) selected.BellMarked = false;
            FocusSelected();
        }
        UpdateWindowTitle();
    }

    private void OnTabsChanged()
    {
        if (_closed) return;
        UpdateTitleBar();
        UpdateWindowTitle();
    }

    private void FocusSelected()
    {
        if (_closed) return;
        SelectedTab?.Surface.Focus(FocusState.Programmatic);
    }

    private void OnTabTitleChanged(TerminalTab tab)
    {
        if (tab == SelectedTab) UpdateWindowTitle();
    }

    private void UpdateWindowTitle()
    {
        if (_closed) return;
        string title = _titleOverride ?? SelectedTab?.DisplayTitle ?? "Ghostty";
        Title = title;
        _plainTitle.Text = title;
    }

    public string? TitleOverride
    {
        get => _titleOverride;
        set
        {
            _titleOverride = string.IsNullOrEmpty(value) ? null : value;
            UpdateWindowTitle();
        }
    }

    //---------------------------------------------------------------
    // Title bar

    private bool StripVisible
    {
        get
        {
            string mode = GhosttyApp.Current?.Config.WindowShowTabBar ?? "auto";
            return mode switch
            {
                "always" => true,
                "never" => false,
                _ => _tabView.TabItems.Count > 1,
            };
        }
    }

    /// Show the tab strip or a plain title, and make the empty part of
    /// whichever is shown the window's drag area.
    public void UpdateTitleBar()
    {
        if (_closed) return;
        bool strip = StripVisible;
        _tabView.Visibility = strip ? Visibility.Visible : Visibility.Collapsed;
        _plainTitleBar.Visibility = strip ? Visibility.Collapsed : Visibility.Visible;
        AppWindow.TitleBar.PreferredHeightOption = strip ? TitleBarHeightOption.Tall : TitleBarHeightOption.Standard;

        // Keep the drag area clear of the caption buttons' width so a
        // full strip still leaves room to drag the window.
        double scale = Win32.ScaleFor(_hwnd);
        _dragRegion.MinWidth = AppWindow.TitleBar.RightInset / scale + 48;
        SetTitleBar(strip ? _dragRegion : _plainTitleBar);
        UpdatePassthrough();
    }

    private double _lastFooterX = -1;

    private void UpdatePassthroughIfMoved()
    {
        if (_closed || Content.XamlRoot is null || _dragRegion.ActualWidth <= 0) return;
        double x = _dragRegion.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0)).X;
        if (Math.Abs(x - _lastFooterX) < 0.5) return;
        _lastFooterX = x;
        UpdatePassthrough();
    }

    /// WinUI still treats the whole top band as caption, so clicks on tabs
    /// would go to the system menu or start a window drag. Mark everything
    /// in the strip before the drag area as passthrough.
    private void UpdatePassthrough()
    {
        if (_closed || Content.XamlRoot is null) return;
        var source = Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        if (_tabView.Visibility != Visibility.Visible || _dragRegion.ActualWidth <= 0)
        {
            source.ClearRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough);
            return;
        }
        double s = Content.XamlRoot.RasterizationScale;
        var footer = _dragRegion.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
        var rect = new Windows.Graphics.RectInt32(
            0, 0,
            (int)Math.Round(footer.X * s),
            (int)Math.Round(_tabView.ActualHeight * s));
        source.SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough, [rect]);

        // Caption buttons follow the strip's theme.
        bool dark = ((FrameworkElement)Content).ActualTheme == ElementTheme.Dark;
        var fg = dark ? Colors.White : Colors.Black;
        AppWindow.TitleBar.ButtonForegroundColor = fg;
        AppWindow.TitleBar.ButtonHoverForegroundColor = fg;
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
    }

    /// Background shown while a terminal has not drawn yet.
    public void SetTerminalBackground(Windows.UI.Color color) => _host.Background = new SolidColorBrush(color);

    //---------------------------------------------------------------
    // Tear-out and drop (TabView handles the drag itself)

    private void OnTearOutWindowRequested(TabView sender, TabViewTabTearOutWindowRequestedEventArgs args)
    {
        var window = TerminalManager.Instance.CreateWindow();
        args.NewWindowId = window.AppWindow.Id;
    }

    private void OnTearOutRequested(TabView sender, TabViewTabTearOutRequestedEventArgs args)
    {
        var target = TerminalManager.Instance.FindWindow(args.NewWindowId);
        if (target is null) return;
        foreach (var item in args.Items.OfType<TabViewItem>())
        {
            if (item.Tag is not TerminalTab tab) continue;
            tab.Window?.RemoveTab(tab);
            target.AddTab(tab, target.Tabs.Count, select: true);
        }
        CloseIfEmpty();
    }

    private void OnExternalTabsDropped(TabView sender, TabViewExternalTornOutTabsDroppedEventArgs args)
    {
        int index = args.DropIndex;
        foreach (var item in args.Items.OfType<TabViewItem>())
        {
            if (item.Tag is not TerminalTab tab) continue;
            var source = tab.Window;
            source?.RemoveTab(tab);
            AddTab(tab, index++, select: true);
            source?.CloseIfEmpty();
        }
        Activate();
    }

    /// A window whose tabs all moved elsewhere closes without asking.
    public void CloseIfEmpty()
    {
        if (_closed || _tabView.TabItems.Count > 0) return;
        _closeConfirmed = true;
        Close();
    }

    private bool IsForeground() => Win32.GetForegroundWindow() == _hwnd;
}
