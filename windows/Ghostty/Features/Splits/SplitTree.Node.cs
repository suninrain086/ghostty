namespace Ghostty.Features.Splits;

public sealed partial class SplitTree<T>
{
    public abstract partial record Node
    {
        /// The leaf holding view, or null.
        public Node? NodeOf(T view) => this switch
        {
            Leaf l => ReferenceEquals(l.View, view) ? this : null,
            Split s => s.Left.NodeOf(view) ?? s.Right.NodeOf(view),
            _ => null,
        };

        /// The left/right steps from this node to target, or null if it is
        /// not in this subtree.
        public List<PathComponent>? PathTo(Node target)
        {
            var components = new List<PathComponent>();
            bool Search(Node current)
            {
                if (current.Equals(target)) return true;
                if (current is not Split s) return false;
                components.Add(PathComponent.Left);
                if (Search(s.Left)) return true;
                components[^1] = PathComponent.Right;
                if (Search(s.Right)) return true;
                components.RemoveAt(components.Count - 1);
                return false;
            }
            return Search(this) ? components : null;
        }

        public Node? NodeAt(IReadOnlyList<PathComponent> path)
        {
            Node current = this;
            foreach (var c in path)
            {
                if (current is not Split s) return null;
                current = c == PathComponent.Left ? s.Left : s.Right;
            }
            return current;
        }

        public Node Inserting(T view, T at, NewDirection direction)
        {
            var path = PathTo(new Leaf(at)) ?? throw new SplitException("view not found");
            var (splitDirection, newOnLeft) = direction switch
            {
                NewDirection.Left => (Direction.Horizontal, true),
                NewDirection.Right => (Direction.Horizontal, false),
                NewDirection.Up => (Direction.Vertical, true),
                _ => (Direction.Vertical, false),
            };
            Node added = new Leaf(view), existing = new Leaf(at);
            var split = new Split(splitDirection, 0.5, newOnLeft ? added : existing, newOnLeft ? existing : added);
            return ReplacingNode(path, split);
        }

        public Node ReplacingNode(IReadOnlyList<PathComponent> path, Node with)
        {
            Node Replace(Node current, int offset)
            {
                if (offset >= path.Count) return with;
                if (current is not Split s) throw new SplitException("invalid path");
                return path[offset] == PathComponent.Left
                    ? s with { Left = Replace(s.Left, offset + 1) }
                    : s with { Right = Replace(s.Right, offset + 1) };
            }
            return Replace(this, 0);
        }

        /// This subtree without target, or null if nothing is left.
        public Node? Remove(Node target)
        {
            if (Equals(target)) return null;
            if (this is not Split s) return this;
            var left = s.Left.Remove(target);
            var right = s.Right.Remove(target);
            if (left is null) return right;
            if (right is null) return left;
            return s with { Left = left, Right = right };
        }

        public Node Equalize()
        {
            if (this is not Split s) return this;
            int lw = s.Left.Weight(s.Direction), rw = s.Right.Weight(s.Direction);
            return new Split(s.Direction, (double)lw / (lw + rw), s.Left.Equalize(), s.Right.Equalize());
        }

        /// Children split the same way add up; anything else counts as one.
        private int Weight(Direction direction) => this switch
        {
            Split s when s.Direction == direction => s.Left.Weight(direction) + s.Right.Weight(direction),
            _ => 1,
        };

        /// Grid size in columns and rows: each leaf is 1x1, horizontal
        /// splits add columns, vertical splits add rows.
        public (int Width, int Height) Dimensions()
        {
            if (this is not Split s) return (1, 1);
            var l = s.Left.Dimensions();
            var r = s.Right.Dimensions();
            return s.Direction == Direction.Horizontal
                ? (l.Width + r.Width, Math.Max(l.Height, r.Height))
                : (Math.Max(l.Width, r.Width), l.Height + r.Height);
        }

        /// Every node (splits too) with its bounds within width x height.
        /// Without a size, the grid dimensions are used.
        public List<Slot> Spatial(double? width = null, double? height = null)
        {
            var (w, h) = width is not null && height is not null ? (width.Value, height.Value) : Dimensions();
            var slots = new List<Slot>();
            Collect(new Rect(0, 0, w, h), slots);
            return slots;
        }

        private void Collect(Rect b, List<Slot> into)
        {
            into.Add(new Slot(this, b));
            if (this is not Split s) return;
            var (l, r) = Divide(s, b);
            s.Left.Collect(l, into);
            s.Right.Collect(r, into);
        }

        /// The two children's rectangles for a split laid out in b.
        public static (Rect Left, Rect Right) Divide(Split s, Rect b) => s.Direction == Direction.Horizontal
            ? (new Rect(b.X, b.Y, b.Width * s.Ratio, b.Height),
               new Rect(b.X + b.Width * s.Ratio, b.Y, b.Width * (1 - s.Ratio), b.Height))
            : (new Rect(b.X, b.Y, b.Width, b.Height * s.Ratio),
               new Rect(b.X, b.Y + b.Height * s.Ratio, b.Width, b.Height * (1 - s.Ratio)));
    }
}
