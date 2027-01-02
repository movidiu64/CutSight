using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;

namespace CutSight.Core.Tests;

/// <summary>A model with a zero of its own, put where the program cuts it: by points, by itself, and in the next clamping.</summary>
public class ModelPlaceTests
{
    private static IEnumerable<(Vec3, Vec3, Vec3)> Box(double x0, double y0, double z0, double x1, double y1, double z1)
    {
        Vec3 P(int k) => new((k & 1) == 0 ? x0 : x1, (k & 2) == 0 ? y0 : y1, (k & 4) == 0 ? z0 : z1);
        foreach (var (a, b, c, d) in new[] { (0, 2, 3, 1), (4, 5, 7, 6), (0, 1, 5, 4), (2, 6, 7, 3), (0, 4, 6, 2), (1, 3, 7, 5) })
        {
            yield return (P(a), P(b), P(c));
            yield return (P(a), P(c), P(d));
        }
    }

    /// <summary>A plate of 70 × 50 × 20 with a boss of 30 × 20 × 8 on it, 10 from its left and 5 from its front side, as the program below leaves it.</summary>
    private static StlMesh Model(Affine3 to) => new StlMesh([.. Box(0, 0, 0, 70, 50, 20), .. Box(10, 5, 20, 40, 25, 28)]).Moved(to);

    /// <summary>Cuts it from a block, with the zero at the left front corner of the block and the model 5 inside it, 1 below its top.</summary>
    private const string Program = """
        (CUTSIGHT STOCK X0 Y0 Z-35 X80 Y60 Z0)
        (CUTSIGHT T1 D10 FL40)
        T1 M6
        S3000 M3
        G0 X-10 Y-10 Z5
        G1 Z-1 F500
        G1 X90 Y-1
        G1 X-10 Y7
        G1 X90
        G1 Y15
        G1 X-10
        G1 Y23
        G1 X90
        G1 Y31
        G1 X-10
        G1 Y39
        G1 X90
        G1 Y47
        G1 X-10
        G1 Y55
        G1 X90
        G1 Y63
        G1 X-10
        G0 Z5
        G0 X-10 Y5
        G1 Z-9
        G1 X50
        G1 Y35
        G1 X10
        G1 Y5
        G1 X2 Y0
        G1 Y60
        G1 X0
        G1 X80
        G1 Y0
        G1 X73
        G1 Y60
        G1 X65
        G1 Y0
        G1 X57
        G1 Y60
        G1 X50
        G1 Y40
        G1 X0
        G1 Y48
        G1 X80
        G1 Y56
        G1 X0
        G0 Z5
        G0 X-10 Y0
        G1 Z-29
        G1 X80
        G1 Y60
        G1 X0
        G1 Y0
        G0 Z50
        M30
        """;

    private static Heightmap Cut(string program = Program)
    {
        var path = Interpreter.Run(program);
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return MaterialSimulation.Run(path, path.Settings!.Stock!, 400).Result;
    }

    private static ComparisonSummary Compare(StlMesh model, PartPlace? place, Heightmap cut) => PartTop.Build(ModelPlace.Placed(model, place), cut).Compare(cut, 0.02);

    [Theory]
    [InlineData(25.4)]
    [InlineData(1000)]
    [InlineData(1e7)]
    public void A_model_in_another_unit_is_looked_for_nowhere(double factor)
    {
        var model = new StlMesh([.. Model(Affine3.Identity).Triangles.Select(t => (t.A * factor, t.B * factor, t.C * factor))]);
        Assert.Null(ModelFit.Find(model, Cut()));
    }

    [Fact]
    public void A_model_with_a_corner_nowhere_is_not_read()
    {
        string stl = "solid a\nfacet normal 0 0 1\nouter loop\nvertex 0 0 0\nvertex 1 0 0\nvertex 0 NaN 0\nendloop\nendfacet\nendsolid";
        Assert.Throws<FormatException>(() => StlMesh.Read(System.Text.Encoding.ASCII.GetBytes(stl)));
    }

    private static void IsMade(StlMesh model, PartPlace place, Heightmap cut)
    {
        var all = Compare(model, place, cut);
        Assert.True(all.Gouged == 0, $"{all} {place}");
        // All of the model is there; what is left is the rest of the block round it.
        Assert.True(all.InTolerance >= 70 * 50 / (80 * 60d) * all.Cells - 1, $"{all} {place}");
    }

    [Fact]
    public void By_points_a_model_with_another_zero_lies_where_it_is_cut()
    {
        var cut = Cut();
        var model = Model(Affine3.Identity with { T = new(-35, -25, 100) }); // its zero is somewhere else
        Assert.True(Compare(model, null, cut).InTolerance < 0.4 * cut.Nx * cut.Ny);

        // From its left front corner on top the zero is 5 to the left, 5 to the front and 1 above.
        IsMade(model, new("", PartFace.Top, 0, new(-1, -1, 1), new(-5, -5, 1)), cut);
        // The same from its middle at the bottom.
        IsMade(model, new("", PartFace.Top, 0, new(0, 0, -1), new(-40, -30, 29)), cut);
    }

    [Theory]
    [InlineData(PartFace.Top, 0)]
    [InlineData(PartFace.Top, 90)]
    [InlineData(PartFace.Bottom, 180)]
    [InlineData(PartFace.Front, 270)]
    [InlineData(PartFace.Back, 0)]
    [InlineData(PartFace.Left, 90)]
    [InlineData(PartFace.Right, 0)]
    public void It_finds_by_itself_how_a_model_lies(PartFace up, int turn)
    {
        var cut = Cut();
        // Drawn lying another way, with its zero 100, 37.3 and -12.7 beside.
        var back = new PartPlace("", up, turn).Rotation.Inverse();
        var model = Model(back with { T = new(100, 37.3, -12.7) });
        var fit = ModelFit.Find(model, cut);

        Assert.NotNull(fit);
        Assert.True(fit.IsOnlyOne);
        Assert.Equal((up, turn), (fit.Place.Up, fit.Place.Turn));
        Assert.Equal(new ZeroPoint(-1, -1, 1), fit.Place.Zero);
        Assert.Equal(-5, fit.Place.Shift.X, 6);
        Assert.Equal(-5, fit.Place.Shift.Y, 6);
        Assert.Equal(1, fit.Place.Shift.Z, 3);
        IsMade(model, fit.Place, cut);
    }

    [Fact]
    public void A_place_that_is_not_round_is_found_to_a_cell()
    {
        var cut = Cut();
        var model = Model(Affine3.Identity);
        var fit = ModelFit.Find(model, cut, unit: 25.4)!;
        // 5 mm is no round number of inches: any of those that fit alike will do.
        Assert.Equal(-5, fit.Place.Shift.X, cut.Cell);
        Assert.Equal(-5, fit.Place.Shift.Y, cut.Cell);
        IsMade(model, fit.Place, cut);
    }

    [Fact]
    public void A_model_that_fits_in_more_ways_stays_as_it_lies_and_that_is_said()
    {
        // A plain plate, cut out of the block all round.
        var cut = Cut("""
            (CUTSIGHT STOCK X-40 Y-30 Z-25 X40 Y30 Z0)
            (CUTSIGHT T1 D10 FL40)
            T1 M6
            S3000 M3
            G0 X-40 Y-30 Z5
            G1 Z-20 F500
            G1 X40
            G1 Y30
            G1 X-40
            G1 Y-30
            G0 Z50
            M30
            """);
        var model = new StlMesh([.. Box(200, 0, 0, 270, 50, 20)]);
        var fit = ModelFit.Find(model, cut, new PartPlace("", PartFace.Bottom, 180, ZeroPoint.Usual));
        Assert.NotNull(fit);
        Assert.False(fit.IsOnlyOne);
        Assert.Equal((PartFace.Bottom, 180), (fit.Place.Up, fit.Place.Turn));
        Assert.Equal(new ZeroPoint(0, 0, 1), fit.Place.Zero);
        Assert.Equal(default, fit.Place.Shift);
    }

    [Theory]
    [InlineData(PartFace.Bottom, 0)]
    [InlineData(PartFace.Back, 90)]
    [InlineData(null, 0)]
    public void Placed_once_it_goes_along_into_the_next_clamping(PartFace? up, int turn)
    {
        var cut = Cut();
        var model = Model(Affine3.Identity with { T = new(-35, -25, 100) });
        var place = new PartPlace("", PartFace.Top, 0, new(0, 0, 1), new(-40, -30, 1));
        var path = Interpreter.Run(Program);
        var first = new EarlierProgram("OP1.nc", path, path.Settings!.Stock, false);
        var next = up is null ? new PartPlace("OP1", Shift: new(3, 4, 5)) : new PartPlace("OP1", up, turn, new(1, -1, -1), new(3, 0, 0));

        var there = ModelPlace.Carried(model, place, next, first.Box!.Value);
        var to = next.From(first.Box.Value);
        var (one, other) = (ModelPlace.Placed(model, place).Moved(to), ModelPlace.Placed(model, there));
        for (int t = 0; t < one.Triangles.Count; t++)
            Assert.True((one.Triangles[t].A - other.Triangles[t].A).Length < 1e-3, $"{one.Triangles[t].A} {other.Triangles[t].A}");
    }

    [Fact]
    public void The_first_guess_has_the_zero_where_it_is_on_the_stock()
    {
        Assert.Equal(new ZeroPoint(-1, -1, 1), ModelPlace.Usual(new StockBox(new(0, 0, -30), new(80, 60, 0))).Zero);
        Assert.Equal(new ZeroPoint(0, 0, -1), ModelPlace.Usual(new StockBox(new(-40, -30, 0), new(40, 30, 20))).Zero);
        Assert.Equal(new ZeroPoint(0, 0, 1), ModelPlace.Usual(null, lathe: true).Zero);
        // A shaft drawn along X, Y or Z: the end of that direction is at the free end.
        Assert.Equal(PartFace.Right, ModelPlace.Usual(null, true, new(new(0, -20, -20), new(80, 20, 20))).Up);
        Assert.Equal(PartFace.Front, ModelPlace.Usual(null, true, new(new(-20, 0, -20), new(20, 80, 20))).Up);
        Assert.Equal(PartFace.Top, ModelPlace.Usual(null, true, new(new(-20, -20, 0), new(20, 20, 80))).Up);
    }

    [Theory]
    [InlineData(-5.013, 0.02, 1, -5)]
    [InlineData(12.46, 0.05, 1, 12.5)]
    [InlineData(12.463, 0.0025, 1, 12.465)]
    [InlineData(6.36, 0.05, 25.4, 6.35)]
    public void The_roundest_number_is_taken(double value, double free, double unit, double expected) => Assert.Equal(expected, ModelFit.Roundest(value, free, unit), 6);

    [Fact]
    public void Edges_of_a_box_are_its_twelve_lines()
    {
        var edges = MeshEdges.Of(new StlMesh([.. Box(1, 2, 3, 11, 22, 33)]));
        Assert.Equal(4 * (10 + 20 + 30), edges.Sum(e => (e.B - e.A).Length), 3);
    }
}
