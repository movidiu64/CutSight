using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Setup;

namespace CutSight.Core.Tests;

public class FixtureFitTests
{
    private static readonly StockBox Stock = new(new Vec3(0, 0, -20), new Vec3(100, 60, 1));

    /// <summary>Two jaws, one in front and one behind, as CAM writes them.</summary>
    private static StlMesh Jaws() => new Vise(false, -6, 100, 25).Jaws(Stock) is var jaws ? new SimpleFixture(null, jaws).Mesh(null)! : null!;

    private static Bounds3 Piece(StlMesh mesh, int number)
    {
        var bounds = Bounds3.Empty;
        foreach (var (a, b, c) in mesh.Triangles.Where((_, i) => mesh.Pieces[i] == mesh.Pieces.Distinct().ElementAt(number)))
            bounds = bounds.Include(a).Include(b).Include(c);
        return bounds;
    }

    [Fact]
    public void A_jaw_goes_with_the_side_it_stands_at()
    {
        var wider = Stock with { Min = new Vec3(0, -14, -20) };
        Assert.Equal(14, FixtureFit.Overlap(Jaws(), wider), 6);

        var jaws = FixtureFit.Follow(Jaws(), Stock, wider);

        Assert.Equal((-39, -14), (Piece(jaws, 0).Min.Y, Piece(jaws, 0).Max.Y));
        Assert.Equal((60, 85), (Piece(jaws, 1).Min.Y, Piece(jaws, 1).Max.Y));
        Assert.Equal((0, 100), (jaws.Bounds.Min.X, jaws.Bounds.Max.X));
        Assert.Equal(0, FixtureFit.Overlap(jaws, wider), 6);
    }

    [Fact]
    public void The_whole_fixture_goes_with_a_stock_that_is_moved_and_with_its_bottom()
    {
        var by = new Vec3(5, -7, 3);
        var moved = FixtureFit.Follow(Jaws(), Stock, Stock with { Min = Stock.Min + by, Max = Stock.Max + by });
        Assert.Equal(Jaws().Bounds.Min + by, moved.Bounds.Min);

        var thicker = FixtureFit.Follow(Jaws(), Stock, Stock with { Min = new Vec3(0, 0, -30) });
        Assert.Equal((-30, -16), (thicker.Bounds.Min.Z, thicker.Bounds.Max.Z));
    }

    [Fact]
    public void Nothing_moves_with_a_higher_top_or_the_same_stock()
    {
        var jaws = Jaws();
        Assert.Same(jaws, FixtureFit.Follow(jaws, Stock, Stock));
        Assert.Same(jaws, FixtureFit.Follow(jaws, Stock, Stock with { Max = new Vec3(100, 60, 11) }));
    }

    [Fact]
    public void A_round_stock_is_only_in_what_reaches_into_its_circle()
    {
        var round = StockBox.Cylinder(0, 0, 50, -20, 0);
        StlMesh Block(double x, double y) => new SimpleFixture(null, [new StockBox(new Vec3(x, y, -20), new Vec3(x + 20, y + 20, -5))]).Mesh(null)!;
        Assert.Equal(0, FixtureFit.Overlap(Block(19, 19), round), 6); // in the corner of its square
        Assert.Equal(5, FixtureFit.Overlap(Block(20, -10), round), 6);
        Assert.Equal(0, FixtureFit.Overlap(Block(25, -10), round), 6);
    }

    [Fact]
    public void In_the_setup_a_vise_holds_as_much_and_a_block_goes_with_its_side()
    {
        var draft = SetupDraft.Of(StockSource.Block, Stock, new SimpleFixture(new Vise(false, -14, 100, 20), [new StockBox(new Vec3(-30, 20, -20), new Vec3(-2, 40, -5))]));

        var next = draft.WithStock(StockSource.Block, new StockBox(new Vec3(-10, 0, -30), new Vec3(100, 60, 1)));

        Assert.Equal(-24, next.Vise!.Top);
        Assert.Equal(new Vec3(-40, 20, -30), next.Clamps[0].Pieces[0].Min);
        Assert.Equal(new Vec3(-12, 40, -15), next.Clamps[0].Pieces[0].Max);
    }
}
