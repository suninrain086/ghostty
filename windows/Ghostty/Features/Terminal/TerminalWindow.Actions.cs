using Ghostty.Core;
using Ghostty.Helpers;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Ghostty.Features.Terminal;

internal sealed partial class TerminalWindow
{
    //---------------------------------------------------------------
    // Actions from libghostty, targeted at one of our tabs' surfaces.
    // Called inside ghostty_app_tick: decide whether the action applies
    // now, and defer the UI work.

    public bool HandleTabAction(TerminalTab tab, Native.ActionValue action)
    {
        if (_closed) return false;
        switch (action.Tag)
        {
            case Native.ActionTag.NewTab:
                Defer(() => NewTab(inheritFrom: tab));
                return true;

            case Native.ActionTag.CloseTab:
            {
                int mode = action.Payload<int>();
                Defer(() => _ = mode switch
                {
                    Native.CLOSE_TAB_OTHER => CloseOtherTabsAsync(tab),
                    Native.CLOSE_TAB_RIGHT => CloseTabsToTheRightAsync(tab),
                    _ => RequestCloseTabAsync(tab),
                });
                return true;
            }

            case Native.ActionTag.CloseWindow:
                Defer(() => _ = RequestCloseAsync());
                return true;

            case Native.ActionTag.GotoTab:
            {
                // Like macOS, a lone tab does not perform the action, so a
                // performable keybind falls through to the terminal.
                if (_tabView.TabItems.Count <= 1) return false;
                int value = action.Payload<int>();
                Defer(() => GotoTab(value));
                return true;
            }

            case Native.ActionTag.MoveTab:
            {
                if (_tabView.TabItems.Count <= 1) return false;
                long amount = action.Payload<Native.ActionMoveTab>().Amount;
                Defer(() => MoveTab(tab, amount));
                return true;
            }

            case Native.ActionTag.MoveTabToNewWindow:
                if (_tabView.TabItems.Count <= 1) return false;
                Defer(() => TerminalManager.Instance.MoveTabToNewWindow(tab));
                return true;

            case Native.ActionTag.ToggleTabOverview:
                // No overview on Windows; the tab strip's overflow menu
                // lists the tabs.
                return false;

            case Native.ActionTag.SetTabTitle:
            {
                var title = Native.TitleOf(action);
                Defer(() => tab.TitleOverride = title);
                return true;
            }

            case Native.ActionTag.SetWindowTitle:
            {
                var title = Native.TitleOf(action);
                Defer(() => TitleOverride = title);
                return true;
            }

            case Native.ActionTag.PromptTitle:
            {
                int which = action.Payload<int>();
                Defer(() => _ = which switch
                {
                    Native.PROMPT_TITLE_SURFACE => PromptSurfaceTitleAsync(tab),
                    Native.PROMPT_TITLE_WINDOW => PromptWindowTitleAsync(),
                    _ => PromptTabTitleAsync(tab),
                });
                return true;
            }

            case Native.ActionTag.GotoWindow:
            {
                int dir = action.Payload<int>();
                return TerminalManager.Instance.GotoWindow(this, dir == Native.GOTO_WINDOW_NEXT ? 1 : -1);
            }

            case Native.ActionTag.Undo:
                return TerminalManager.Instance.Undo();

            case Native.ActionTag.Redo:
                return TerminalManager.Instance.Redo();

            case Native.ActionTag.ToggleMaximize:
                Defer(ToggleMaximize);
                return true;

            case Native.ActionTag.ToggleCommandPalette:
                Defer(() => ToggleCommandPalette(tab));
                return true;

            case Native.ActionTag.ToggleFullscreen:
                Defer(ToggleFullscreen);
                return true;

            case Native.ActionTag.ToggleWindowDecorations:
                Defer(ToggleDecorations);
                return true;

            case Native.ActionTag.ToggleBackgroundOpacity:
                // Only meaningful with a translucent background; otherwise
                // let the keybind fall through.
                if ((GhosttyApp.Current?.Config.BackgroundOpacity ?? 1) >= 1) return false;
                Defer(ToggleBackgroundOpacity);
                return true;

            default:
                return false;
        }
    }

    private void Defer(Action fn) => DispatcherQueue.TryEnqueue(() =>
    {
        if (!_closed) fn();
    });

    /// goto_tab: a 1-based index (past the end means the last tab), or
    /// previous/next (wrapping) or last.
    public void GotoTab(int value)
    {
        int count = _tabView.TabItems.Count;
        if (count == 0) return;
        int current = Math.Max(0, _tabView.SelectedIndex);
        int index = value switch
        {
            Native.GOTO_TAB_PREVIOUS => current == 0 ? count - 1 : current - 1,
            Native.GOTO_TAB_NEXT => current == count - 1 ? 0 : current + 1,
            Native.GOTO_TAB_LAST => count - 1,
            >= 1 => Math.Min(value - 1, count - 1),
            _ => -1,
        };
        if (index >= 0) _tabView.SelectedIndex = index;
    }

    /// move_tab: move by amount, clamped to the ends (no wrapping).
    public void MoveTab(TerminalTab tab, long amount)
    {
        int index = _tabView.TabItems.IndexOf(tab.Item);
        if (index < 0 || amount == 0) return;
        int count = _tabView.TabItems.Count;
        int target = (int)Math.Clamp(index + amount, 0, count - 1);
        if (target == index) return;
        _tabView.TabItems.RemoveAt(index);
        _tabView.TabItems.Insert(target, tab.Item);
        _tabView.SelectedItem = tab.Item;
    }

    //---------------------------------------------------------------
    // Closing tabs

    /// The surface asked to close: its process exited, or a close keybind
    /// ran. processAlive means libghostty wants the user asked first.
    public void OnTabCloseRequested(TerminalTab tab, bool processAlive)
    {
        if (_closed) return;
        if (processAlive)
        {
            _ = ConfirmThenCloseTabAsync(tab);
            return;
        }
        // An exited process is not worth undoing.
        CloseTab(tab, undoable: !tab.AllProcessesExited);
    }

    private async Task ConfirmThenCloseTabAsync(TerminalTab tab)
    {
        if (!await ConfirmAsync("Close Terminal?",
                "The terminal still has a running process. If you close the terminal the process will be killed.",
                "Close"))
            return;
        CloseTab(tab, undoable: true);
    }

    /// The strip's close button, or close_tab.
    public async Task RequestCloseTabAsync(TerminalTab tab)
    {
        if (tab.NeedsConfirmQuit &&
            !await ConfirmAsync("Close Tab?",
                "The terminal still has a running process. If you close the tab the process will be killed.",
                "Close"))
            return;
        CloseTab(tab, undoable: true);
    }

    private async Task CloseOtherTabsAsync(TerminalTab keep)
    {
        var others = Tabs.Where(t => t != keep).ToList();
        if (others.Count == 0) return;
        if (others.Any(t => t.NeedsConfirmQuit) &&
            !await ConfirmAsync("Close Other Tabs?",
                "At least one other tab still has a running process. If you close the tab the process will be killed.",
                "Close"))
            return;
        CloseTabs(others, "Close Other Tabs");
    }

    private async Task CloseTabsToTheRightAsync(TerminalTab from)
    {
        int index = _tabView.TabItems.IndexOf(from.Item);
        var right = Tabs.Skip(index + 1).ToList();
        if (right.Count == 0) return;
        if (right.Any(t => t.NeedsConfirmQuit) &&
            !await ConfirmAsync("Close Tabs on the Right?",
                "At least one tab to the right still has a running process. If you close the tab the process will be killed.",
                "Close"))
            return;
        CloseTabs(right, "Close Tabs to the Right");
    }

    /// Close one tab. With undoable, the terminal is kept running, out of
    /// the window, until the undo times out.
    public void CloseTab(TerminalTab tab, bool undoable)
    {
        if (!Tabs.Contains(tab)) return;
        if (_tabView.TabItems.Count == 1)
        {
            // The last tab closes the window; undo brings back the window.
            if (!undoable) _discardOnClose = true;
            _ = RequestCloseAsync(confirmed: true);
            return;
        }

        int index = _tabView.TabItems.IndexOf(tab.Item);
        RemoveTab(tab);
        if (!undoable)
        {
            tab.Close();
            return;
        }
        TerminalManager.Instance.RegisterUndoTabClose(this, tab, index);
    }

    private void CloseTabs(List<TerminalTab> tabs, string name)
    {
        var indexes = tabs.Select(t => _tabView.TabItems.IndexOf(t.Item)).ToList();
        foreach (var t in tabs) RemoveTab(t);
        TerminalManager.Instance.RegisterUndoTabsClose(this, tabs, indexes, name);
    }

    //---------------------------------------------------------------
    // Closing the window

    /// Set when the window closes because its only tab's process exited:
    /// there is nothing to bring back, so the close is not undoable.
    private bool _discardOnClose;

    /// The title bar X and the system Alt+F4. Window.Close() from code
    /// does not come through here, so every other close calls
    /// RequestCloseAsync directly.
    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closeConfirmed) return;
        args.Cancel = true;
        _ = RequestCloseAsync();
    }

    /// Close the window: confirm if a terminal is busy, hand the tabs to
    /// undo, then close. confirmed skips the question.
    public async Task RequestCloseAsync(bool confirmed = false)
    {
        if (_closed || _closeConfirmed) return;
        if (!confirmed && Tabs.Any(t => t.NeedsConfirmQuit))
        {
            bool one = Tabs.Count == 1;
            if (!await ConfirmAsync(
                    one ? "Close Terminal?" : "Close Window?",
                    one
                        ? "The terminal still has a running process. If you close the terminal the process will be killed."
                        : "All terminal sessions in this window will be terminated.",
                    "Close"))
                return;
        }
        if (_closed || _closeConfirmed) return;
        FinishClose();
        _closeConfirmed = true;
        Close();
    }

    /// The close is going ahead. Unless the app is quitting, hand the tabs
    /// to the undo manager so the window can be reopened.
    private void FinishClose()
    {
        Closing?.Invoke(this);
        if (_discardOnClose || TerminalManager.Instance.Quitting) return;
        // Closing the last window exits the app, and with no window left
        // nothing could undo it; save the layout instead if configured.
        if (TerminalManager.Instance.IsLastOpenWindow(this))
        {
            if (SessionStore.ShouldSaveOnLastWindowClose()) SessionStore.Save([this]);
            return;
        }
        var tabs = Tabs.ToList();
        if (tabs.Count == 0) return;
        int selected = Math.Max(0, _tabView.SelectedIndex);
        var bounds = TerminalManager.CaptureBounds(this);
        foreach (var t in tabs) RemoveTab(t);
        TerminalManager.Instance.RegisterUndoWindowClose(tabs, selected, bounds, _titleOverride);
    }

    /// Close without asking (app quit after its own confirmation).
    public void CloseNow()
    {
        if (_closed) return;
        _closeConfirmed = true;
        Close();
    }

    public bool NeedsConfirmQuit => Tabs.Any(t => t.NeedsConfirmQuit);

    //---------------------------------------------------------------
    // Dialogs

    public async Task<bool> ConfirmAsync(string title, string message, string confirm)
    {
        if (_confirmShowing || _closed || Content.XamlRoot is null) return false;
        _confirmShowing = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                Title = title,
                Content = message,
                PrimaryButtonText = confirm,
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally
        {
            _confirmShowing = false;
            FocusSelected();
        }
    }

    /// Ask for a title. Returns null when cancelled, "" to restore the
    /// default.
    private async Task<string?> PromptAsync(string title, string current)
    {
        if (_confirmShowing || _closed || Content.XamlRoot is null) return null;
        _confirmShowing = true;
        try
        {
            var box = new TextBox { Text = current, MinWidth = 280 };
            box.Loaded += (_, _) =>
            {
                box.Focus(FocusState.Programmatic);
                box.SelectAll();
            };
            var dialog = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                Title = title,
                Content = new StackPanel
                {
                    Spacing = 8,
                    Children =
                    {
                        new TextBlock { Text = "Leave blank to restore the default." },
                        box,
                    },
                },
                PrimaryButtonText = "OK",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary ? box.Text : null;
        }
        finally
        {
            _confirmShowing = false;
            FocusSelected();
        }
    }

    public async Task PromptTabTitleAsync(TerminalTab tab)
    {
        var title = await PromptAsync("Change Tab Title", tab.TitleOverride ?? tab.Title);
        if (title is not null) tab.TitleOverride = title;
    }

    private async Task PromptSurfaceTitleAsync(TerminalTab tab)
    {
        var title = await PromptAsync("Change Terminal Title", tab.SurfaceTitleOverride ?? tab.Surface.Title);
        if (title is not null) tab.SurfaceTitleOverride = title;
    }

    private async Task PromptWindowTitleAsync()
    {
        var title = await PromptAsync("Change Window Title", _titleOverride ?? Title);
        if (title is not null) TitleOverride = title;
    }

    //---------------------------------------------------------------
    // Bell

    public void OnTabBell(TerminalTab tab)
    {
        if (_closed) return;
        var features = GhosttyApp.Current?.Config.Bell ?? GhosttyConfig.BellFeatures.Attention;

        // attention: flash the taskbar button until the window is active.
        if (features.HasFlag(GhosttyConfig.BellFeatures.Attention))
            Win32.FlashUntilForeground(_hwnd);

        // title: mark the tab (and the window title, if it is the selected
        // tab) unless the user is looking at it.
        if (features.HasFlag(GhosttyConfig.BellFeatures.Title) &&
            (!IsForeground() || tab != SelectedTab))
            tab.BellMarked = true;

        // system / audio: Ghostty has no bundled sound on Windows yet, so
        // both use the system's default beep.
        if (features.HasFlag(GhosttyConfig.BellFeatures.System) ||
            features.HasFlag(GhosttyConfig.BellFeatures.Audio))
            Win32.MessageBeep(Win32.MB_OK);
    }

    //---------------------------------------------------------------
    // Tab context menu

    /// The right-click menu on a tab, matching the macOS tab menu: close
    /// variants, move to a new window, title and color.
    /// Called by TerminalTab on a right click. The menu is built fresh each
    /// time (an empty MenuFlyout never opens, so filling it in Opening is
    /// too late), and by the window the tab is in now.
    public void ShowTabMenu(TerminalTab tab, MenuFlyout menu, Windows.Foundation.Point at)
    {
        FillContextMenu(menu, tab);
        _menuOpen = true;
        menu.ShowAt(tab.Item, at);
    }

    public void OnTabMenuClosed()
    {
        _menuOpen = false;
        FocusSelected();
    }

    /// True while a tab menu is open: clicking a tab focuses it, and
    /// handing focus back to the terminal then would close the menu.
    private bool _menuOpen;

    private void FillContextMenu(MenuFlyout menu, TerminalTab tab)
    {
        menu.Items.Clear();
        var window = tab.Window;
        if (window is null) return;
        int index = window.Tabs.ToList().IndexOf(tab);
        int count = window.Tabs.Count;

        MenuFlyoutItem Item(string text, Action onClick, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
            item.Click += (_, _) => onClick();
            return item;
        }

        menu.Items.Add(Item("Close Tab", () => _ = window.RequestCloseTabAsync(tab)));
        menu.Items.Add(Item("Close Other Tabs", () => _ = window.CloseOtherTabsAsync(tab), count > 1));
        menu.Items.Add(Item("Close Tabs to the Right", () => _ = window.CloseTabsToTheRightAsync(tab), index < count - 1));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Move Tab to New Window", () => TerminalManager.Instance.MoveTabToNewWindow(tab), count > 1));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Change Tab Title...", () => _ = window.PromptTabTitleAsync(tab)));

        var colors = new MenuFlyoutSubItem { Text = "Tab Color" };
        foreach (var c in Enum.GetValues<TerminalTabColor>())
        {
            var item = new ToggleMenuFlyoutItem { Text = c.DisplayName(), IsChecked = tab.Color == c };
            if (c.DisplayColor() is { } color)
                item.Icon = new FontIcon { Glyph = "●", Foreground = new SolidColorBrush(color) };
            var value = c;
            item.Click += (_, _) => tab.Color = value;
            colors.Items.Add(item);
        }
        menu.Items.Add(colors);

        if (TerminalManager.Instance.CanUndo)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Item($"Undo {TerminalManager.Instance.UndoName}", () => TerminalManager.Instance.Undo()));
        }
    }
}
