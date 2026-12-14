namespace Ghostty.Features.Splits;

/// A tree of views that can be divided, ported from the macOS host's
/// SplitTree.swift. Immutable: every operation returns a new tree.
///
/// Leaves compare by reference (the same view object), splits by
/// structure and ratio. This file has no UI dependencies so it can be
/// unit tested on its own (windows/Ghostty.Tests).
public sealed partial class SplitTree<T> where T : class
{
    /// The root, or null for an empty tree.
    public Node? Root { get; }

    /// The node shown full size, or null. Only set when the tree has
    /// splits and the node is in it.
    public Node? Zoomed { get; }

    public SplitTree(Node? root, Node? zoomed)
    {
        Root = root;
        Zoomed = root is Split && zoomed is not null && root.PathTo(zoomed) is not null ? zoomed : null;
    }

    public SplitTree() : this(null, null) { }

    public SplitTree(T view) : this(new Leaf(view), null) { }

    //---------------------------------------------------------------
    // Types

    public enum Direction
    {
        /// Laid out left and right.
        Horizontal,
        /// Laid out top and bottom.
        Vertical,
    }

    /// Where a new split goes relative to an existing view.
    public enum NewDirection { Left, Right, Down, Up }

    /// Directions for spatial navigation and resizing.
    public enum SpatialDirection { Left, Right, Up, Down }

    public enum FocusKind { Previous, Next, Spatial }

    public readonly record struct FocusDirection(FocusKind Kind, SpatialDirection Spatial = default)
    {
        public static FocusDirection Previous => new(FocusKind.Previous);
        public static FocusDirection Next => new(FocusKind.Next);
        public static FocusDirection Toward(SpatialDirection d) => new(FocusKind.Spatial, d);
    }

    public enum PathComponent { Left, Right }

    /// A rectangle in the tree's own relative coordinates: (0,0) is the
    /// top left, x grows right, y grows down.
    public readonly record struct Rect(double X, double Y, double Width, double Height)
    {
        public double MaxX => X + Width;
        public double MaxY => Y + Height;
    }

    public readonly record struct Slot(Node Node, Rect Bounds);

    public sealed class SplitException(string message) : Exception(message);

    public abstract partial record Node
    {
        /// The leaves of this subtree, left to right (top to bottom).
        public abstract IReadOnlyList<T> Leaves();
        public abstract T LeftmostLeaf();
        public abstract T RightmostLeaf();
    }

    public sealed record Leaf(T View) : Node
    {
        public override IReadOnlyList<T> Leaves() => [View];
        public override T LeftmostLeaf() => View;
        public override T RightmostLeaf() => View;

        // Views compare by identity, whatever T.Equals does.
        public bool Equals(Leaf? other) => other is not null && ReferenceEquals(View, other.View);
        public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(View);
    }

    /// Left is the left or top child, Right the right or bottom one.
    /// Ratio is the share of the space the left/top child gets.
    public sealed record Split(Direction Direction, double Ratio, Node Left, Node Right) : Node
    {
        public override IReadOnlyList<T> Leaves() => [.. Left.Leaves(), .. Right.Leaves()];
        public override T LeftmostLeaf() => Left.LeftmostLeaf();
        public override T RightmostLeaf() => Right.RightmostLeaf();
    }

    //---------------------------------------------------------------
    // Queries

    public bool IsEmpty => Root is null;
    public bool IsSplit => Root is Split;
    public bool IsZoomed => IsSplit && Zoomed is not null;

    /// The views, in order.
    public IReadOnlyList<T> Views => Root?.Leaves() ?? [];

    public bool Contains(Node node) => Root?.PathTo(node) is not null;

    public bool Contains(T view) => Root?.NodeOf(view) is not null;

    /// The leaf node for a view, or null.
    public Node? NodeOf(T view) => Root?.NodeOf(view);

    //---------------------------------------------------------------
    // Edits

    /// Split the view at by putting view next to it. Resets zoom.
    public SplitTree<T> Inserting(T view, T at, NewDirection direction)
    {
        if (Root is null) throw new SplitException("view not found");
        return new SplitTree<T>(Root.Inserting(view, at, direction), null);
    }

    /// Remove a node; its sibling takes the parent split's place.
    public SplitTree<T> Removing(Node target)
    {
        if (Root is null) return this;
        if (Root.Equals(target)) return new SplitTree<T>();
        var newZoomed = Zoomed is not null && Zoomed.Equals(target) ? null : Zoomed;
        return new SplitTree<T>(Root.Remove(target), newZoomed);
    }

    public SplitTree<T> Replacing(Node node, Node with)
    {
        if (Root is null) throw new SplitException("view not found");
        var path = Root.PathTo(node) ?? throw new SplitException("view not found");
        var newZoomed = Zoomed is not null && Zoomed.Equals(node) ? with : Zoomed;
        return new SplitTree<T>(Root.ReplacingNode(path, with), newZoomed);
    }

    /// The tree with zoom set to node (or cleared with null).
    public SplitTree<T> WithZoomed(Node? node) => new(Root, node);

    /// Every split's ratio set from the relative weight of its children
    /// (leaves along the split's direction), so panes come out even.
    public SplitTree<T> Equalized() => Root is null ? this : new SplitTree<T>(Root.Equalize(), Zoomed);

    /// Move the nearest divider of the matching orientation by pixels,
    /// measured in bounds. Ratios are clamped to 0.1..0.9. Resets zoom.
    public SplitTree<T> Resizing(Node node, double pixels, SpatialDirection direction, Rect bounds)
    {
        if (Root is null) throw new SplitException("view not found");
        var path = Root.PathTo(node) ?? throw new SplitException("view not found");

        var want = direction is SpatialDirection.Up or SpatialDirection.Down ? Direction.Vertical : Direction.Horizontal;
        List<PathComponent>? splitPath = null;
        Split? split = null;
        for (int i = path.Count - 1; i >= 0; i--)
        {
            var parentPath = path.Take(i).ToList();
            if (Root.NodeAt(parentPath) is Split s && s.Direction == want)
            {
                splitPath = parentPath;
                split = s;
                break;
            }
        }
        if (split is null || splitPath is null) throw new SplitException("no split in that direction");

        var slot = Root.Spatial(bounds.Width, bounds.Height).FirstOrDefault(s => s.Node.Equals(split));
        if (slot.Node is null) throw new SplitException("view not found");

        double ratio = (split.Direction, direction) switch
        {
            (Direction.Horizontal, SpatialDirection.Left) => split.Ratio - pixels / slot.Bounds.Width,
            (Direction.Horizontal, SpatialDirection.Right) => split.Ratio + pixels / slot.Bounds.Width,
            (Direction.Vertical, SpatialDirection.Up) => split.Ratio - pixels / slot.Bounds.Height,
            (Direction.Vertical, SpatialDirection.Down) => split.Ratio + pixels / slot.Bounds.Height,
            _ => throw new SplitException("direction does not match split"),
        };
        ratio = Math.Clamp(ratio, 0.1, 0.9);
        return new SplitTree<T>(Root.ReplacingNode(splitPath, split with { Ratio = ratio }), null);
    }

    /// The tree with one split's ratio set (divider drag).
    public SplitTree<T> SettingRatio(Split split, double ratio)
    {
        if (Root is null) return this;
        var path = Root.PathTo(split);
        if (path is null) return this;
        return new SplitTree<T>(Root.ReplacingNode(path, split with { Ratio = ratio }), Zoomed);
    }

    //---------------------------------------------------------------
    // Focus

    /// The view to focus when moving from node in the given direction, or
    /// null if there is none. previous/next wrap around.
    public T? FocusTarget(FocusDirection direction, Node from)
    {
        if (Root is null) return null;
        switch (direction.Kind)
        {
            case FocusKind.Previous:
            {
                var leaves = Root.Leaves();
                int i = IndexOf(leaves, from.LeftmostLeaf());
                if (i < 0) return null;
                return leaves[(i - 1 + leaves.Count) % leaves.Count];
            }
            case FocusKind.Next:
            {
                var leaves = Root.Leaves();
                int i = IndexOf(leaves, from.RightmostLeaf());
                if (i < 0) return null;
                return leaves[(i + 1) % leaves.Count];
            }
            default:
            {
                var slots = SlotsToward(Root.Spatial(), direction.Spatial, from);
                if (slots.Count == 0) return null;
                var best = slots.FirstOrDefault(s => s.Node is Leaf);
                if (best.Node is null) best = slots[0];
                return best.Node switch
                {
                    Leaf l => l.View,
                    _ => direction.Spatial is SpatialDirection.Up or SpatialDirection.Left
                        ? best.Node.LeftmostLeaf()
                        : best.Node.RightmostLeaf(),
                };
            }
        }
    }

    private static int IndexOf(IReadOnlyList<T> list, T item)
    {
        for (int i = 0; i < list.Count; i++)
            if (ReferenceEquals(list[i], item)) return i;
        return -1;
    }

    /// Slots in a direction from the reference node, nearest first by the
    /// distance between top-left corners. Includes split nodes.
    public static List<Slot> SlotsToward(IReadOnlyList<Slot> slots, SpatialDirection direction, Node reference)
    {
        var refSlot = slots.FirstOrDefault(s => s.Node.Equals(reference));
        if (refSlot.Node is null) return [];
        var r = refSlot.Bounds;
        static double Distance(Rect a, Rect b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }
        Func<Rect, bool> inDirection = direction switch
        {
            SpatialDirection.Left => b => b.MaxX <= r.X,
            SpatialDirection.Right => b => b.X >= r.MaxX,
            SpatialDirection.Up => b => b.MaxY <= r.Y,
            _ => b => b.Y >= r.MaxY,
        };
        return slots
            .Where(s => !s.Node.Equals(reference) && inDirection(s.Bounds))
            .OrderBy(s => Distance(r, s.Bounds))
            .ToList();
    }
}
