using Ghostty.Core;
using Ghostty.Features.Splits;
using Tree = Ghostty.Features.Splits.SplitTree<Ghostty.Features.Splits.TerminalPane>;

namespace Ghostty.Features.Terminal;

/// Split actions, as in the macOS host's BaseTerminalController.
internal sealed partial class TerminalTab
{
    /// Actions from one of this tab's surfaces. Split actions are handled
    /// here; the rest go to the window. Called inside ghostty_app_tick:
    /// answer now, defer the UI work.
    private bool HandlePaneAction(TerminalPane pane, Native.ActionValue action)
    {
        if (Window is null) return false;
        switch (action.Tag)
        {
            case Native.ActionTag.NewSplit:
            {
                var direction = action.Payload<int>() switch
                {
                    Native.SPLIT_LEFT => Tree.NewDirection.Left,
                    Native.SPLIT_DOWN => Tree.NewDirection.Down,
                    Native.SPLIT_UP => Tree.NewDirection.Up,
                    _ => Tree.NewDirection.Right,
                };
                Defer(() => NewSplit(pane, direction));
                return true;
            }

            case Native.ActionTag.GotoSplit:
            {
                // Like macOS: only performed (so a performable keybind is
                // consumed) when there is somewhere to go.
                if (!_tree.IsSplit || _tree.NodeOf(pane) is not { } node) return false;
                var dir = action.Payload<int>() switch
                {
                    Native.GOTO_SPLIT_PREVIOUS => Tree.FocusDirection.Previous,
                    Native.GOTO_SPLIT_NEXT => Tree.FocusDirection.Next,
                    Native.GOTO_SPLIT_UP => Tree.FocusDirection.Toward(Tree.SpatialDirection.Up),
                    Native.GOTO_SPLIT_LEFT => Tree.FocusDirection.Toward(Tree.SpatialDirection.Left),
                    Native.GOTO_SPLIT_DOWN => Tree.FocusDirection.Toward(Tree.SpatialDirection.Down),
                    _ => Tree.FocusDirection.Toward(Tree.SpatialDirection.Right),
                };
                if (_tree.FocusTarget(dir, node) is not { } target) return false;
                Defer(() => GotoPane(target));
                return true;
            }

            case Native.ActionTag.ResizeSplit:
            {
                if (!_tree.IsSplit) return false;
                var p = action.Payload<Native.ActionResizeSplit>();
                var dir = p.Direction switch
                {
                    Native.RESIZE_SPLIT_UP => Tree.SpatialDirection.Up,
                    Native.RESIZE_SPLIT_DOWN => Tree.SpatialDirection.Down,
                    Native.RESIZE_SPLIT_LEFT => Tree.SpatialDirection.Left,
                    _ => Tree.SpatialDirection.Right,
                };
                Defer(() => ResizeSplit(pane, p.Amount, dir));
                return true;
            }

            case Native.ActionTag.EqualizeSplits:
                if (!_tree.IsSplit) return false;
                Defer(() => SetTree(_tree.Equalized()));
                return true;

            case Native.ActionTag.ToggleSplitZoom:
                if (!_tree.IsSplit) return false;
                Defer(() => ToggleZoom(pane));
                return true;

            case Native.ActionTag.StartSearch:
            {
                var needle = Native.SearchNeedleOf(action);
                Defer(() => pane.Search.Open(needle));
                return true;
            }

            case Native.ActionTag.EndSearch:
                Defer(() =>
                {
                    bool had = pane.Search.IsOpen;
                    pane.Search.Hide();
                    if (had) FocusPane(pane);
                });
                return true;

            case Native.ActionTag.SearchTotal:
            {
                long total = action.Payload<Native.ActionSearchCount>().Value;
                Defer(() => pane.Search.SetTotal(total));
                return true;
            }

            case Native.ActionTag.SearchSelected:
            {
                long selected = action.Payload<Native.ActionSearchCount>().Value;
                Defer(() => pane.Search.SetSelected(selected));
                return true;
            }

            default:
                return Window.HandleTabAction(this, action);
        }
    }

    private void Defer(Action fn) => Content.DispatcherQueue.TryEnqueue(() =>
    {
        if (Window is not null) fn();
    });

    /// Split pane, putting a new terminal on the given side and focusing it.
    public void NewSplit(TerminalPane at, Tree.NewDirection direction)
    {
        if (!_tree.Contains(at)) return;
        var pane = CreatePane(new TerminalSurface.Options
        {
            InheritFrom = at.Surface.Handle,
            Context = Native.SURFACE_CONTEXT_SPLIT,
        });
        Tree next;
        try
        {
            next = _tree.Inserting(pane, at, direction);
        }
        catch (Tree.SplitException e)
        {
            Helpers.Log.Info($"new split failed: {e.Message}");
            return;
        }
        ReplaceTree(next, focus: pane, from: at, undoName: "New Split");
    }

    /// A pane dragged onto one of ours: split target on the given side and
    /// put the pane there. The source may be this tab or another one (in
    /// any window); a tab left empty closes, and its window with it.
    public void MovePaneHere(TerminalPane pane, TerminalTab from, TerminalPane target, Tree.NewDirection side)
    {
        if (!_tree.Contains(target) || pane == target) return;
        if (from == this)
        {
            if (_tree.NodeOf(pane) is not { } node) return;
            try
            {
                var moved = _tree.Removing(node).Inserting(pane, target, side);
                ReplaceTree(moved, focus: pane, from: _focused, undoName: "Move Split");
            }
            catch (Tree.SplitException e)
            {
                Helpers.Log.Info($"move split failed: {e.Message}");
            }
            return;
        }

        // From another tab: take it out there first. Not undoable (the
        // move spans two trees).
        if (!from.Release(pane)) return;
        pane.Surface.WindowHandle = _hwnd;
        try
        {
            SetTree(_tree.Inserting(pane, target, side), focus: pane);
            ApplyVisibility();
        }
        catch (Tree.SplitException e)
        {
            Helpers.Log.Info($"move split failed: {e.Message}");
        }
        Window?.Activate();
    }

    /// Take a pane out of this tab without closing its terminal (it is
    /// moving to another tab). If it was the last pane, the tab is removed
    /// from its window (and the window closes if now empty).
    private bool Release(TerminalPane pane)
    {
        if (_tree.NodeOf(pane) is not { } node) return false;
        if (!_tree.IsSplit)
        {
            var window = Window;
            SetTree(_tree.Removing(node));
            Content.Children.Clear();
            window?.RemoveTab(this);
            window?.CloseIfEmpty();
            return true;
        }
        if (pane == _focused)
            _focused = _tree.FocusTarget(Tree.FocusDirection.Previous, node) ?? _focused;
        SetTree(_tree.Removing(node));
        ApplyVisibility();
        return true;
    }

    private void GotoPane(TerminalPane target)
    {
        if (_tree.Zoomed is not null)
        {
            // split-preserve-zoom = navigation moves the zoom along;
            // otherwise navigating unzooms.
            bool keep = GhosttyApp.Current?.Config.SplitPreserveZoomOnNavigation ?? false;
            SetTree(_tree.WithZoomed(keep ? _tree.NodeOf(target) : null));
            ApplyVisibility();
        }
        _focused = target;
        UpdateDimming();
        UpdateTitle();
        FocusPane(target);
    }

    private void ResizeSplit(TerminalPane pane, ushort amount, Tree.SpatialDirection dir)
    {
        if (_tree.NodeOf(pane) is not { } node) return;
        // Pixels are the surface's device pixels; the layout is in DIPs.
        double scale = Content.XamlRoot?.RasterizationScale ?? 1;
        var bounds = new Tree.Rect(0, 0, Content.ActualWidth * scale, Content.ActualHeight * scale);
        try
        {
            SetTree(_tree.Resizing(node, amount, dir, bounds));
            ApplyVisibility();
        }
        catch (Tree.SplitException)
        {
            // No split in that direction: nothing to resize.
        }
    }

    private void ToggleZoom(TerminalPane pane)
    {
        if (_tree.NodeOf(pane) is not { } node) return;
        bool zoomed = _tree.Zoomed is { } z && z.Equals(node);
        SetTree(_tree.WithZoomed(zoomed ? null : node));
        ApplyVisibility();
        FocusPane(pane);
    }

    /// Panes hidden by zoom stop rendering; the others draw.
    private void ApplyVisibility()
    {
        foreach (var p in Panes) p.Surface.SetVisible(_selected && IsShown(p));
    }

    //---------------------------------------------------------------
    // Closing panes

    /// A surface asked to close (process exited or close_surface).
    private void OnPaneCloseRequested(TerminalPane pane, bool processAlive)
    {
        if (Window is null || !_tree.Contains(pane)) return;
        // The tab's last pane closes the tab.
        if (!_tree.IsSplit)
        {
            Window.OnTabCloseRequested(this, processAlive);
            return;
        }
        if (processAlive)
        {
            _ = ConfirmThenClosePaneAsync(pane);
            return;
        }
        ClosePane(pane, undoable: !pane.Surface.ProcessExited);
    }

    private async Task ConfirmThenClosePaneAsync(TerminalPane pane)
    {
        if (Window is null) return;
        if (!await Window.ConfirmAsync("Close Terminal?",
                "The terminal still has a running process. If you close the terminal the process will be killed.",
                "Close"))
            return;
        ClosePane(pane, undoable: true);
    }

    /// Remove a pane from the tree. Focus moves to the previous pane (or
    /// the next, for the leftmost), as on macOS.
    private void ClosePane(TerminalPane pane, bool undoable)
    {
        if (_tree.NodeOf(pane) is not { } node || _tree.Root is null) return;
        TerminalPane? next = null;
        if (pane == _focused)
        {
            next = ReferenceEquals(_tree.Root.LeftmostLeaf(), pane)
                ? _tree.FocusTarget(Tree.FocusDirection.Next, node)
                : _tree.FocusTarget(Tree.FocusDirection.Previous, node);
        }
        var removed = _tree.Removing(node);
        if (!undoable)
        {
            SetTree(removed, focus: next);
            ApplyVisibility();
            pane.Surface.Close();
            return;
        }
        ReplaceTree(removed, focus: next, from: pane, undoName: "Close Terminal", released: [pane]);
    }

    /// Set a new tree with undo: undoing restores the old tree (and focus
    /// to from), redoing reapplies the new one. released are panes the new
    /// tree drops; they are freed when the undo expires.
    private void ReplaceTree(Tree next, TerminalPane? focus, TerminalPane? from, string undoName, List<TerminalPane>? released = null)
    {
        var old = _tree;
        SetTree(next, focus: focus);
        ApplyVisibility();
        TerminalManager.Instance.RegisterUndo(undoName,
            undo: () =>
            {
                if (Window is null) return null;
                SetTree(old, focus: from);
                ApplyVisibility();
                Window.SelectTab(this);
                return () => ReplaceTree(next, focus, from, undoName, released);
            },
            expire: () =>
            {
                // Only free panes still out of the tree (an undo may have
                // brought them back, then the tab itself owns them).
                if (released is null) return;
                foreach (var p in released)
                    if (!_tree.Contains(p)) p.Surface.Close();
            });
    }
}
