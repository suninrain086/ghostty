using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Tree = Ghostty.Features.Splits.SplitTree<Ghostty.Features.Splits.TerminalPane>;

namespace Ghostty.Features.Splits;

/// Lays out a tab's split tree: each pane at its rectangle, a divider
/// between the two sides of every split. The macOS host's
/// TerminalSplitTreeView and SplitView.
///
/// Panes are added once and only moved and resized afterwards, so their
/// surfaces (and swap chains) are not recreated when the layout changes.
internal sealed class SplitTreeView : Canvas
{
    /// Visible divider thickness and the wider invisible grab area, in DIPs
    /// (the macOS values).
    private const double DividerVisible = 1;
    private const double DividerGrab = 6;
    private const double MinPaneSize = 10;

    private Tree _tree = new();
    private readonly List<Divider> _dividers = [];

    /// Raised when the user drags a divider (new ratio) or double-clicks
    /// one (equalize). The owner applies it to its tree and calls SetTree.
    public event Action<Tree.Split, double>? RatioChanged;
    public event Action? EqualizeRequested;

    /// Raised when a divider drag or double-click ends, so the owner can
    /// hand keyboard focus back to its terminal.
    public event Action? DividerReleased;

    public Tree Tree => _tree;

    public SplitTreeView()
    {
        SizeChanged += (_, _) => Layout();
    }

    /// Show a new tree. Panes not in it are removed from the view (their
    /// surfaces stay alive; the owner decides when to close them).
    public void SetTree(Tree tree)
    {
        _tree = tree;
        var views = new HashSet<TerminalPane>(tree.Views);
        for (int i = Children.Count - 1; i >= 0; i--)
            if (Children[i] is TerminalPane p && !views.Contains(p)) Children.RemoveAt(i);
        foreach (var pane in tree.Views)
        {
            // Check Children, not Parent: Parent reads null until the view
            // is in a loaded tree, and inserting twice throws.
            if (Children.Contains(pane)) continue;
            if (pane.Parent is Panel old) old.Children.Remove(pane);
            Children.Insert(0, pane);
        }
        Layout();
    }

    private void Layout()
    {
        // Dividers are reused in order (a drag holds pointer capture on
        // one, and replacing it mid-drag would end the drag); extras are
        // removed after.
        _nextDivider = 0;
        if (_tree.Root is null || ActualWidth <= 0 || ActualHeight <= 0)
        {
            TrimDividers();
            return;
        }
        LayoutTree();
        TrimDividers();
    }

    private int _nextDivider;

    private void TrimDividers()
    {
        for (int i = _dividers.Count - 1; i >= _nextDivider; i--)
        {
            Children.Remove(_dividers[i]);
            _dividers.RemoveAt(i);
        }
    }

    private void LayoutTree()
    {
        if (_tree.Root is null) return;

        var full = new Tree.Rect(0, 0, ActualWidth, ActualHeight);
        if (_tree.Zoomed is { } zoomed)
        {
            // Zoomed: that node fills the view, the rest are hidden.
            var shown = new HashSet<TerminalPane>(zoomed.Leaves());
            foreach (var pane in _tree.Views)
                pane.Visibility = shown.Contains(pane) ? Visibility.Visible : Visibility.Collapsed;
            Place(zoomed, full);
            return;
        }
        foreach (var pane in _tree.Views) pane.Visibility = Visibility.Visible;
        Place(_tree.Root, full);
    }

    private void Place(Tree.Node node, Tree.Rect b)
    {
        if (node is Tree.Leaf leaf)
        {
            // Snap to whole pixels so neighbouring panes don't overlap or
            // leave a gap at fractional scales.
            double s = XamlRoot?.RasterizationScale ?? 1;
            double x0 = Math.Round(b.X * s) / s, y0 = Math.Round(b.Y * s) / s;
            double x1 = Math.Round(b.MaxX * s) / s, y1 = Math.Round(b.MaxY * s) / s;
            SetLeft(leaf.View, x0);
            SetTop(leaf.View, y0);
            leaf.View.Width = Math.Max(1, x1 - x0);
            leaf.View.Height = Math.Max(1, y1 - y0);
            return;
        }
        var split = (Tree.Split)node;
        var (l, r) = Tree.Node.Divide(split, b);
        // The visible divider takes half its width from each side.
        double half = DividerVisible / 2;
        if (split.Direction == Tree.Direction.Horizontal)
        {
            Place(split.Left, l with { Width = l.Width - half });
            Place(split.Right, r with { X = r.X + half, Width = r.Width - half });
        }
        else
        {
            Place(split.Left, l with { Height = l.Height - half });
            Place(split.Right, r with { Y = r.Y + half, Height = r.Height - half });
        }
        AddDivider(split, b);
    }

    private void AddDivider(Tree.Split split, Tree.Rect bounds)
    {
        if (_nextDivider < _dividers.Count)
        {
            _dividers[_nextDivider++].Update(split, bounds);
            return;
        }
        var d = new Divider(this);
        d.Update(split, bounds);
        _dividers.Add(d);
        Children.Add(d);
        _nextDivider++;
    }

    private Brush DividerBrush()
    {
        var c = Core.GhosttyApp.Current?.Config.SplitDividerColor;
        if (c is { } color) return new SolidColorBrush(color);
        // Default: a neutral line that reads on dark and light themes.
        return new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x50, 0x50, 0x50));
    }

    /// A divider: a transparent grab strip with a 1 DIP line in the middle.
    private sealed class Divider : Grid
    {
        private readonly SplitTreeView _owner;
        private readonly Rectangle _line;
        private Tree.Split _split = null!;
        private Tree.Rect _bounds;
        private bool _dragging;

        public Divider(SplitTreeView owner)
        {
            _owner = owner;
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            _line = new Rectangle { IsHitTestVisible = false };
            Children.Add(_line);

            PointerPressed += OnPressed;
            PointerMoved += OnMoved;
            PointerReleased += OnReleased;
            PointerCaptureLost += (_, _) => _dragging = false;
        }

        /// Point this divider at a split laid out in bounds.
        public void Update(Tree.Split split, Tree.Rect bounds)
        {
            _split = split;
            _bounds = bounds;
            bool horizontal = split.Direction == Tree.Direction.Horizontal;

            _line.Fill = _owner.DividerBrush();
            _line.Width = horizontal ? DividerVisible : double.NaN;
            _line.Height = horizontal ? double.NaN : DividerVisible;
            _line.HorizontalAlignment = horizontal ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            _line.VerticalAlignment = horizontal ? VerticalAlignment.Stretch : VerticalAlignment.Center;

            double grab = DividerVisible + DividerGrab;
            if (horizontal)
            {
                double x = bounds.X + bounds.Width * split.Ratio;
                SetLeft(this, x - grab / 2);
                SetTop(this, bounds.Y);
                Width = grab;
                Height = bounds.Height;
            }
            else
            {
                double y = bounds.Y + bounds.Height * split.Ratio;
                SetLeft(this, bounds.X);
                SetTop(this, y - grab / 2);
                Width = bounds.Width;
                Height = grab;
            }
            ProtectedCursor = InputSystemCursor.Create(horizontal
                ? InputSystemCursorShape.SizeWestEast
                : InputSystemCursorShape.SizeNorthSouth);
        }

        /// Time of the last press, to spot a double click. DoubleTapped does
        /// not fire here because the press is handled for the drag.
        private ulong _lastPress;

        private void OnPressed(object sender, PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(this);
            if (!point.Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            ulong now = point.Timestamp; // microseconds
            bool doubleClick = _lastPress != 0 && now - _lastPress <= Helpers.Win32.GetDoubleClickTime() * 1000UL;
            _lastPress = doubleClick ? 0 : now;
            if (doubleClick)
            {
                _owner.EqualizeRequested?.Invoke();
                _owner.DividerReleased?.Invoke();
                return;
            }
            _dragging = CapturePointer(e.Pointer);
        }

        private void OnMoved(object sender, PointerRoutedEventArgs e)
        {
            if (!_dragging) return;
            var p = e.GetCurrentPoint(_owner).Position;
            double ratio = _split.Direction == Tree.Direction.Horizontal
                ? (Math.Clamp(p.X - _bounds.X, MinPaneSize, _bounds.Width - MinPaneSize)) / _bounds.Width
                : (Math.Clamp(p.Y - _bounds.Y, MinPaneSize, _bounds.Height - MinPaneSize)) / _bounds.Height;
            if (double.IsFinite(ratio)) _owner.RatioChanged?.Invoke(_split, ratio);
            e.Handled = true;
        }

        private void OnReleased(object sender, PointerRoutedEventArgs e)
        {
            _dragging = false;
            ReleasePointerCapture(e.Pointer);
            e.Handled = true;
            _owner.DividerReleased?.Invoke();
        }
    }
}
