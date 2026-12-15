using Ghostty.Features.Splits;
using Ghostty.Helpers;
using Microsoft.UI.Xaml;
using Tree = Ghostty.Features.Splits.SplitTree<Ghostty.Features.Splits.TerminalPane>;

namespace Ghostty.Features.Terminal;

/// Dragging a pane by its grab handle onto another pane, which splits
/// that pane on the side nearest the pointer and moves the dragged
/// terminal there. Works across tabs' panes in any Ghostty window, as the
/// macOS host's split drop zones do.
///
/// Done with pointer capture rather than XAML drag and drop: the drop
/// target is found by screen position, so it also works across windows
/// without a drag data format.
internal static class SplitDrag
{
    private static TerminalPane? _hover;
    private static Tree.NewDirection _zone;

    public static void Attach(TerminalPane pane, Func<TerminalTab> owner)
    {
        bool dragging = false;
        var h = pane.Handle;
        h.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(h).Properties.IsLeftButtonPressed) return;
            dragging = h.CapturePointer(e.Pointer);
            e.Handled = true;
        };
        h.PointerMoved += (_, e) =>
        {
            if (!dragging) return;
            e.Handled = true;
            Update(pane);
        };
        h.PointerReleased += (_, e) =>
        {
            if (!dragging) return;
            dragging = false;
            h.ReleasePointerCapture(e.Pointer);
            e.Handled = true;
            Drop(pane, owner());
        };
        h.PointerCaptureLost += (_, _) =>
        {
            dragging = false;
            Clear();
        };
    }

    /// Find the pane under the pointer (not the dragged one) and its zone.
    private static (TerminalPane Pane, TerminalTab Tab, Tree.NewDirection Zone)? Target(TerminalPane source)
    {
        Win32.GetCursorPos(out var pt);
        foreach (var window in TerminalManager.Instance.AllWindows)
        {
            if (window.IsClosed || window.SelectedTab is not { } tab) continue;
            foreach (var pane in tab.Panes)
            {
                if (pane == source || pane.Visibility != Visibility.Visible || pane.XamlRoot is null) continue;
                double s = pane.XamlRoot.RasterizationScale;
                var origin = pane.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
                var client = new Win32.POINT();
                Win32.ClientToScreen(window.Hwnd, ref client);
                double x = (pt.x - client.x) / s - origin.X;
                double y = (pt.y - client.y) / s - origin.Y;
                if (x < 0 || y < 0 || x >= pane.ActualWidth || y >= pane.ActualHeight) continue;
                return (pane, tab, TerminalPane.ZoneAt(x, y, pane.ActualWidth, pane.ActualHeight));
            }
        }
        return null;
    }

    private static void Update(TerminalPane source)
    {
        var t = Target(source);
        if (t is null)
        {
            Clear();
            return;
        }
        if (_hover != t.Value.Pane) _hover?.ShowDropZone(null);
        _hover = t.Value.Pane;
        _zone = t.Value.Zone;
        _hover.ShowDropZone(_zone);
    }

    private static void Clear()
    {
        _hover?.ShowDropZone(null);
        _hover = null;
    }

    private static void Drop(TerminalPane source, TerminalTab from)
    {
        var t = Target(source);
        Clear();
        if (t is not { } target) return;
        target.Tab.MovePaneHere(source, from, target.Pane, target.Zone);
    }

}
