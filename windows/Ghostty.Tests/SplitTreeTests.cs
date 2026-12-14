using Ghostty.Features.Splits;
using Xunit;

namespace Ghostty.Tests;

// Ported from macos/Tests/Splits/SplitTreeTests.swift.
public class SplitTreeTests
{
    public sealed class View;

    private static SplitTree<View>.Leaf L(View v) => new(v);

    private static (SplitTree<View>, View, View) Horizontal()
    {
        var a = new View();
        var b = new View();
        var tree = new SplitTree<View>(a).Inserting(b, a, SplitTree<View>.NewDirection.Right);
        return (tree, a, b);
    }

    private static (SplitTree<View>, View, View, View) Three()
    {
        var a = new View();
        var b = new View();
        var c = new View();
        var tree = new SplitTree<View>(a)
            .Inserting(b, a, SplitTree<View>.NewDirection.Right)
            .Inserting(c, b, SplitTree<View>.NewDirection.Right);
        return (tree, a, b, c);
    }

    [Fact]
    public void EmptyAndSplitState()
    {
        Assert.True(new SplitTree<View>().IsEmpty);
        var single = new SplitTree<View>(new View());
        Assert.False(single.IsEmpty);
        Assert.False(single.IsSplit);
        var (tree, _, _) = Horizontal();
        Assert.True(tree.IsSplit);
    }

    [Fact]
    public void ContainsAndFinds()
    {
        var (tree, a, b) = Horizontal();
        Assert.True(tree.Contains(a));
        Assert.True(tree.Contains(b));
        Assert.False(tree.Contains(new View()));
        Assert.Equal(L(a), tree.NodeOf(a));
        Assert.Null(tree.NodeOf(new View()));
    }

    [Fact]
    public void InsertingAtMissingViewThrows()
    {
        var tree = new SplitTree<View>(new View());
        Assert.Throws<SplitTree<View>.SplitException>(() =>
            tree.Inserting(new View(), new View(), SplitTree<View>.NewDirection.Right));
    }

    [Fact]
    public void InsertingPlacesNewViewOnTheRequestedSide()
    {
        var a = new View();
        var b = new View();
        var left = new SplitTree<View>(a).Inserting(b, a, SplitTree<View>.NewDirection.Left);
        var s = Assert.IsType<SplitTree<View>.Split>(left.Root);
        Assert.Equal(SplitTree<View>.Direction.Horizontal, s.Direction);
        Assert.Equal(L(b), s.Left);

        var down = new SplitTree<View>(a).Inserting(b, a, SplitTree<View>.NewDirection.Down);
        s = Assert.IsType<SplitTree<View>.Split>(down.Root);
        Assert.Equal(SplitTree<View>.Direction.Vertical, s.Direction);
        Assert.Equal(L(a), s.Left);
        Assert.Equal(0.5, s.Ratio);
    }

    [Fact]
    public void RemovingLeavesSibling()
    {
        var (tree, a, b) = Horizontal();
        var after = tree.Removing(L(a));
        Assert.False(after.Contains(a));
        Assert.Equal(L(b), after.Root);
    }

    [Fact]
    public void RemovingRootEmptiesTree()
    {
        var a = new View();
        Assert.True(new SplitTree<View>(a).Removing(L(a)).IsEmpty);
    }

    [Fact]
    public void RemovingNonexistentNodeLeavesTreeUnchanged()
    {
        var (tree, a, b) = Horizontal();
        var after = tree.Removing(L(new View()));
        Assert.True(after.Contains(a));
        Assert.True(after.Contains(b));
    }

    [Fact]
    public void ReplacingSwapsView()
    {
        var (tree, a, b) = Horizontal();
        var c = new View();
        var after = tree.Replacing(L(a), L(c));
        Assert.False(after.Contains(a));
        Assert.True(after.Contains(c));
        Assert.True(after.Contains(b));
        // Replacing with itself is fine.
        Assert.True(tree.Replacing(L(a), L(a)).Contains(a));
    }

    [Fact]
    public void FocusPreviousNextWrap()
    {
        var (tree, a, b) = Horizontal();
        Assert.Same(b, tree.FocusTarget(SplitTree<View>.FocusDirection.Next, L(a)));
        Assert.Same(a, tree.FocusTarget(SplitTree<View>.FocusDirection.Next, L(b)));
        Assert.Same(a, tree.FocusTarget(SplitTree<View>.FocusDirection.Previous, L(b)));
        Assert.Same(b, tree.FocusTarget(SplitTree<View>.FocusDirection.Previous, L(a)));

        var only = new View();
        Assert.Same(only, new SplitTree<View>(only).FocusTarget(SplitTree<View>.FocusDirection.Next, L(only)));
        Assert.Null(new SplitTree<View>().FocusTarget(SplitTree<View>.FocusDirection.Next, L(only)));
    }

    [Fact]
    public void FocusSpatial()
    {
        var (tree, a, b) = Horizontal();
        var toward = SplitTree<View>.FocusDirection.Toward;
        Assert.Same(a, tree.FocusTarget(toward(SplitTree<View>.SpatialDirection.Left), L(b)));
        Assert.Same(b, tree.FocusTarget(toward(SplitTree<View>.SpatialDirection.Right), L(a)));
        Assert.Null(tree.FocusTarget(toward(SplitTree<View>.SpatialDirection.Up), L(a)));
    }

    [Fact]
    public void FocusSpatialInGrid()
    {
        // a | b
        // --+--
        // c | d
        var a = new View();
        var b = new View();
        var c = new View();
        var d = new View();
        var tree = new SplitTree<View>(a)
            .Inserting(b, a, SplitTree<View>.NewDirection.Right)
            .Inserting(c, a, SplitTree<View>.NewDirection.Down)
            .Inserting(d, b, SplitTree<View>.NewDirection.Down);
        var toward = SplitTree<View>.FocusDirection.Toward;
        Assert.Same(c, tree.FocusTarget(toward(SplitTree<View>.SpatialDirection.Down), L(a)));
        Assert.Same(b, tree.FocusTarget(toward(SplitTree<View>.SpatialDirection.Right), L(a)));
        Assert.Same(c, tree.FocusTarget(toward(SplitTree<View>.SpatialDirection.Left), L(d)));
        Assert.Same(b, tree.FocusTarget(toward(SplitTree<View>.SpatialDirection.Up), L(d)));
    }

    [Fact]
    public void EqualizedUsesLeafCount()
    {
        var (tree, _, _, _) = Three();
        var before = Assert.IsType<SplitTree<View>.Split>(tree.Root);
        Assert.Equal(0.5, before.Ratio, 3);
        var after = Assert.IsType<SplitTree<View>.Split>(tree.Equalized().Root);
        Assert.Equal(1.0 / 3.0, after.Ratio, 3);
    }

    [Theory]
    [InlineData(SplitTree<View>.SpatialDirection.Right, SplitTree<View>.NewDirection.Right, 1000, 500, 100, 0.6)]
    [InlineData(SplitTree<View>.SpatialDirection.Left, SplitTree<View>.NewDirection.Right, 1000, 500, 50, 0.45)]
    [InlineData(SplitTree<View>.SpatialDirection.Down, SplitTree<View>.NewDirection.Down, 500, 1000, 200, 0.7)]
    [InlineData(SplitTree<View>.SpatialDirection.Up, SplitTree<View>.NewDirection.Down, 500, 1000, 50, 0.45)]
    public void ResizingAdjustsRatio(
        SplitTree<View>.SpatialDirection resize,
        SplitTree<View>.NewDirection insert,
        double width, double height, double pixels, double expected)
    {
        var a = new View();
        var b = new View();
        var tree = new SplitTree<View>(a).Inserting(b, a, insert);
        var resized = tree.Resizing(L(a), pixels, resize, new SplitTree<View>.Rect(0, 0, width, height));
        var s = Assert.IsType<SplitTree<View>.Split>(resized.Root);
        Assert.Equal(expected, s.Ratio, 3);
    }

    [Fact]
    public void ResizingClampsAndRejectsWrongDirection()
    {
        var (tree, a, _) = Horizontal();
        var bounds = new SplitTree<View>.Rect(0, 0, 100, 100);
        var s = Assert.IsType<SplitTree<View>.Split>(
            tree.Resizing(L(a), 1000, SplitTree<View>.SpatialDirection.Right, bounds).Root);
        Assert.Equal(0.9, s.Ratio, 3);
        Assert.Throws<SplitTree<View>.SplitException>(() =>
            tree.Resizing(L(a), 10, SplitTree<View>.SpatialDirection.Up, bounds));
    }

    [Fact]
    public void ZoomRules()
    {
        var v = new View();
        Assert.Null(new SplitTree<View>(L(v), L(v)).Zoomed);

        var (tree, a, b) = Horizontal();
        Assert.Null(new SplitTree<View>(tree.Root, L(new View())).Zoomed);

        var zoomed = tree.WithZoomed(L(b));
        Assert.True(zoomed.IsZoomed);
        // Removing the sibling leaves no split, so no zoom.
        Assert.False(zoomed.Removing(L(a)).IsZoomed);
        // Removing the zoomed node clears zoom.
        Assert.Null(zoomed.Removing(L(b)).Zoomed);
        // Inserting resets zoom.
        Assert.False(zoomed.Inserting(new View(), a, SplitTree<View>.NewDirection.Down).IsZoomed);
    }

    [Fact]
    public void RemovingSiblingPreservesZoomIfStillSplit()
    {
        var (tree, a, b, c) = Three();
        var zoomed = tree.WithZoomed(L(b));
        var remaining = zoomed.Removing(L(a));
        Assert.True(remaining.IsZoomed);
        Assert.False(remaining.Removing(L(c)).IsZoomed);
    }

    [Fact]
    public void ViewsInOrder()
    {
        var (tree, a, b, c) = Three();
        Assert.Equal([a, b, c], tree.Views);
        Assert.Empty(new SplitTree<View>().Views);
    }

    [Fact]
    public void SpatialBoundsFollowRatios()
    {
        var a = new View();
        var b = new View();
        var tree = new SplitTree<View>(a).Inserting(b, a, SplitTree<View>.NewDirection.Down);
        var split = Assert.IsType<SplitTree<View>.Split>(tree.Root);
        tree = tree.SettingRatio(split, 0.25);
        var slots = tree.Root!.Spatial(100, 200);
        var sa = slots.Single(s => s.Node.Equals(L(a)));
        var sb = slots.Single(s => s.Node.Equals(L(b)));
        Assert.Equal(new SplitTree<View>.Rect(0, 0, 100, 50), sa.Bounds);
        Assert.Equal(new SplitTree<View>.Rect(0, 50, 100, 150), sb.Bounds);
    }

    [Fact]
    public void DimensionsCountColumnsAndRows()
    {
        var a = new View();
        var b = new View();
        var c = new View();
        var tree = new SplitTree<View>(a)
            .Inserting(b, a, SplitTree<View>.NewDirection.Right)
            .Inserting(c, b, SplitTree<View>.NewDirection.Down);
        Assert.Equal((2, 2), tree.Root!.Dimensions());
    }
}
