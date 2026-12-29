using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Measure;
using CutSight.Core.Parts;

namespace CutSight.Core.Tests;

/// <summary>What is measured on the cut stock: the face that a ray meets, its edges, and the sizes that a click gives. The sizes come from the drawing.</summary>
public class StockFaceTests
{
    private sealed class Part
    {
        public Heightmap Map { get; }
        public StockProbe Probe { get; }
        public StockFaces Faces { get; }

        public Part(string program, StockBox? stock = null, int cells = 400) : this(Interpreter.Run(program), stock, cells)
        {
        }

        public Part(Toolpaths.Toolpath path, StockBox? stock = null, int cells = 400)
        {
            Map = MaterialSimulation.RunAll(path, stock ?? path.Settings!.Stock!, cells).Result;
            Probe = StockProbe.ForAll(path, Map);
            Faces = new StockFaces(Probe);
        }

        public StockFace Look(Vec3 from, Vec3 way) => Faces.Refined(Faces.At(from, way)!);

        public PathMeasureResult Click(Vec3 from, Vec3 way) => StockFaceMeasure.Of(Pick(from, way), Probe);

        public StockPick Pick(Vec3 from, Vec3 way) => Look(from, way) is var f ? new StockPick(f.Point, f) : null!;

        public IReadOnlyList<StockEdge> Edges(StockFace face) => StockEdges.Of(face, Map.Cell);
    }

    private static double Value(PathMeasureResult result, string label) => result.Values.Single(v => v.Label == label).Value;

    private static readonly Vec3 Down = new(0, 0, -1);

    private static readonly Lazy<Part> Plate = new(() => new Part(string.Join('\n',
        "(CUTSIGHT STOCK X0 Y0 Z-20 X100 Y60 Z0)", "(CUTSIGHT T1 D10 FL30)", "(CUTSIGHT T2 D8 FL40 DRILL)", "(CUTSIGHT T3 D10 BALL FL30)", "(CUTSIGHT T4 D10 R2 FL30)",
        "G90 G17 G40 G49 G80", "T1 M6", "S1000 M3",
        // A pocket X20 to X60, Y20 to Y40, 5 deep, its corners R5.
        "G0 X25 Y25 Z5", "G1 Z-5 F100", "X55", "Y35", "X25", "Y30", "X55", "Y25", "X25", "Y35", "G0 Z5",
        // Drilled through at X80 Y45, and 10 deep to the end of the full diameter's point at X80 Y15.
        "T2 M6", "S1000 M3", "G0 X80 Y45 Z5", "G1 Z-25 F100", "G0 Z5", "G0 X80 Y15", "G1 Z-10", "G0 Z5",
        // A groove of the ball mill along Y0's side.
        "T3 M6", "S1000 M3", "G0 X20 Y8 Z5", "G1 Z-4 F100", "X60", "G0 Z5",
        "M30")));

    [Fact]
    public void A_floor_has_the_sizes_and_the_depth_of_its_pocket()
    {
        var floor = Plate.Value.Click(new(40, 30, 50), Down);
        Assert.Equal("Floor", floor.Title.English);
        Assert.Equal(40, Value(floor, "Along X"), 3);
        Assert.Equal(20, Value(floor, "Along Y"), 3);
        Assert.Equal(5, Value(floor, "Depth from the top"), 3);
        Assert.Equal(15, Value(floor, "Material under it"), 3);
        Assert.Contains(floor.Dimensions, d => d.Kind == DimensionKind.Linear && Math.Abs(d.Value - 40) < 1e-3);
    }

    [Fact]
    public void A_wall_has_its_sizes_the_gap_and_the_material_behind_it()
    {
        var wall = Plate.Value.Click(new(40, 30, -2), new(1, 0, 0));
        Assert.Equal("Wall", wall.Title.English);
        Assert.Equal(60, Value(wall, "X"), 3);
        Assert.Equal(10, Value(wall, "Along Y"), 3); // between its two rounded corners
        Assert.Equal(5, Value(wall, "Height"), 3);
        Assert.Equal(40, Value(wall, "Gap in front"), 3);
    }

    [Fact]
    public void A_rounded_corner_has_its_radius_and_centre()
    {
        var corner = Plate.Value.Click(new(40, 30, -2), new Vec3(18.5, 8.5, 0).Unit());
        Assert.Equal("Inside radius", corner.Title.English);
        Assert.Equal(5, Value(corner, "R"), 3);
        Assert.Equal((55, 35), (Math.Round(Value(corner, "Centre X"), 3), Math.Round(Value(corner, "Centre Y"), 3)));
        Assert.Equal(90, Value(corner, "Arc angle"), 1);
        Assert.Equal(5, Value(corner, "Length along its axis"), 3);
        Assert.DoesNotContain(corner.Values, v => v.Label == "Deviation" || v.Label == "Radius sure to ±");
        Assert.Contains(corner.Dimensions, d => d.Kind == DimensionKind.Radius && Math.Abs(d.Value - 5) < 1e-3);
    }

    [Fact]
    public void A_drilled_hole_has_its_diameter_and_length_and_a_cone_at_its_bottom()
    {
        var through = Plate.Value.Click(new(80, 45, -8), new(1, 0.3, 0));
        Assert.Equal("Hole", through.Title.English);
        Assert.Equal(8, Value(through, "Ø"), 3);
        Assert.Equal(20, Value(through, "Length along its axis"), 3);
        Assert.DoesNotContain(through.Values, v => v.Label == "Arc angle");

        double point = 4 / Math.Tan(59 * Math.PI / 180);
        Assert.Equal(10 - point, Value(Plate.Value.Click(new(80, 15, -2), new(1, 0.3, 0)), "Length along its axis"), 2);
        var cone = Plate.Value.Click(new(81, 16, 5), Down);
        Assert.Equal("Inside cone", cone.Title.English);
        Assert.Equal(118, Value(cone, "Angle between its sides"), 2);
        Assert.Equal(8, Value(cone, "Largest Ø"), 2);
    }

    [Fact]
    public void A_groove_of_a_ball_mill_lies_on_its_side()
    {
        var groove = Plate.Value.Look(new(40, 8.5, 5), Down);
        Assert.Equal(FaceShape.Cylinder, groove.Shape);
        Assert.Equal(1, Math.Abs(groove.Model.Axis.X), 6);
        Assert.Equal(5, groove.Model.Radius, 3);
        Assert.Equal(40, groove.Length, 2);
        Assert.True(groove.Hollow);
        var end = Plate.Value.Look(new(61.5, 8, 5), Down);
        Assert.Equal((FaceShape.Sphere, 5.0), (end.Shape, Math.Round(end.Model.Radius, 3)));
    }

    [Fact]
    public void Edges_and_corners_are_exact()
    {
        var part = Plate.Value;
        var top = part.Edges(part.Look(new(5, 30, 5), Down));
        Assert.Contains(top, e => e.IsCorner && e.A.ApproximatelyEquals(new(0, 0, 0), 1e-3));
        Assert.Contains(top, e => e.IsCorner && e.A.ApproximatelyEquals(new(100, 60, 0), 1e-3));
        Assert.Contains(top, e => e.IsCircle && Math.Abs(e.Radius - 4) < 1e-3 && e.Centre.ApproximatelyEquals(new(80, 45, 0), 1e-3));
        Assert.Equal(4, top.Count(e => e.IsRound && Math.Abs(e.Radius - 5) < 2e-3 && Math.Abs(e.Turn - 90) < 1)); // the corners of the pocket
        Assert.Contains(top, e => !e.IsCorner && !e.IsRound && Math.Abs(e.Length - 30) < 0.02); // between two of them
        // Where a side of the pocket goes over into a round there is no corner, but its end.
        var ends = top.Where(e => e.IsCorner && e.A.X is > 10 and < 70 && e.A.Y > 15).ToList();
        Assert.Equal(8, ends.Count);
        Assert.All(ends, e => Assert.True(e.IsSmooth));
        Assert.Contains(ends, e => e.A.ApproximatelyEquals(new(25, 40, 0), 2e-3));

        var circle = top.First(e => e.IsCircle);
        var result = StockFaceMeasure.Of(new StockPick(circle.Nearest(new(84, 45, 0)), part.Look(new(5, 30, 5), Down), circle), part.Probe);
        Assert.Equal(("Circle edge", 8.0), (result.Title.English, Math.Round(Value(result, "Ø"), 3)));
    }

    [Fact]
    public void Between_two_picks_goes_what_lies_between_them()
    {
        var part = Plate.Value;
        StockPick left = part.Pick(new(40, 30, -2), new(-1, 0, 0)), right = part.Pick(new(40, 31, -3), new(1, 0, 0)), front = part.Pick(new(40, 30, -2), new(0, -1, 0)),
            hole = part.Pick(new(80, 45, -8), new(1, 0.3, 0)), other = part.Pick(new(80, 15, -2), new(1, 0.3, 0)), corner = part.Pick(new(40, 30, -2), new(18.5, 8.5, 0));

        var walls = StockFaceMeasure.Between(left, right);
        Assert.Equal("Between parallel planes", walls.Title.English);
        Assert.Equal(40, Value(walls, "Distance"), 3);
        var square = StockFaceMeasure.Between(left, front);
        Assert.Equal("Angle between planes", square.Title.English);
        Assert.Equal(90, Value(square, "Angle"), 3);
        var holes = StockFaceMeasure.Between(hole, other);
        Assert.Equal("Between two axes", holes.Title.English);
        Assert.Equal(30, Value(holes, "Between axes"), 3);
        Assert.Equal(22, Value(holes, "Gap between the circles"), 3);
        var fromWall = StockFaceMeasure.Between(right, hole);
        Assert.Equal("Axis and plane", fromWall.Title.English);
        Assert.Equal(20, Value(fromWall, "Axis to plane"), 3);
        Assert.Equal(16, Value(fromWall, "To the near side"), 3);
        Assert.Equal(35, Value(StockFaceMeasure.Between(left, corner), "Axis to plane"), 3);

        // Two corners of the block, and one to a hole.
        var top = part.Look(new(5, 30, 5), Down);
        StockPick At(Vec3 p) => new(p, top, part.Edges(top).Single(e => e.IsCorner && e.A.ApproximatelyEquals(p, 1e-3)));
        var across = StockFaceMeasure.Between(At(new(0, 0, 0)), At(new(100, 60, 0)));
        Assert.Equal(Math.Sqrt(100 * 100 + 60 * 60), Value(across, "Distance"), 3);
        Assert.Equal((100, 60), (Math.Round(Value(across, "ΔX"), 3), Math.Round(Value(across, "ΔY"), 3)));
        Assert.Equal(25, Value(StockFaceMeasure.Between(At(new(100, 60, 0)), hole), "To the centre"), 3); // 20, 15
    }

    /// <summary>The part of the samples, laid on its long side in its third clamping: what the first one cut stands upright now.</summary>
    private static Part Third(int cells)
    {
        string file = Path.Combine(AppContext.BaseDirectory, "samples", "three-clampings", "OP3.nc");
        var programs = new EarlierPrograms((_, _) => new(new InterpreterOptions(), ProgramReading.Own));
        return new Part(Interpreter.Run(File.ReadAllText(file), new InterpreterOptions { PartSource = programs.For(file, default) }), cells: cells);
    }

    /// <summary>Where a side goes over into a round it ends at the same place however fine the grid is, and beside that place only one of the two is found.</summary>
    [Theory]
    [InlineData(300)]
    [InlineData(450)]
    [InlineData(600)]
    public void A_side_ends_where_its_round_begins(int cells)
    {
        var part = Third(cells);
        Assert.Equal(46, Value(part.Click(new(40, 2, -70), new(0, 0, 1)), "Along X"), 3); // between two rounds of R12
        Assert.Equal(26, Value(part.Click(new(-10, 2, -30), new(1, 0, 0)), "Height"), 3);
        for (double x = 16.8; x <= 17.1; x += 0.02)
        {
            var model = part.Faces.At(new(x, 3.03, -70), new(0, 0, 1))!.Model;
            Assert.True(model.Shape == FaceShape.Plane || Math.Abs(model.Radius - 12) < 0.02, $"{x}: {model}");
        }
    }

    [Fact]
    public void What_an_earlier_clamping_cut_is_measured_lying_on_its_side()
    {
        var part = Third(400);

        // The pocket, 42 x 26 and 8 deep under the milled top, from the front.
        var floor = part.Click(new(40, -50, -30), new(0, 1, 0));
        Assert.Equal("Wall", floor.Title.English);
        Assert.Equal(42, Value(floor, "Along X"), 3);
        Assert.Equal(26, Value(floor, "Height"), 3);
        Assert.Equal(8, Value(floor, "Y"), 3);
        // Its corner, and that of the outline.
        var inside = part.Click(new(42, 4, -30), new(20, 0, 12));
        Assert.Equal(("Inside radius", 5.0), (inside.Title.English, Math.Round(Value(inside, "R"), 3)));
        Assert.Equal(8, Value(inside, "Length along its axis"), 3);
        var outside = part.Click(new(63 + 40, 10, -17 + 40), new(-1, 0, -1));
        Assert.Equal(("Outside radius", 12.0), (outside.Title.English, Math.Round(Value(outside, "R"), 3)));
        Assert.Equal((63, -17), (Math.Round(Value(outside, "Centre X"), 3), Math.Round(Value(outside, "Centre Z"), 3)));
        Assert.Equal(90, Value(outside, "Arc angle"), 1);
        // The hole of the clamping before, from below.
        Assert.Equal(("Hole", 8.0), part.Click(new(55, 16, -52), new(1, 0.2, 0)) is var hole ? (hole.Title.English, Math.Round(Value(hole, "Ø"), 3)) : default);
    }

    [Fact]
    public void A_short_piece_of_an_arc_tells_how_sure_its_radius_is()
    {
        // The end of the block milled hollow: 20 mm of an arc of R200, written as lines that are up to 0.01 off it.
        var lines = new List<string> { "(CUTSIGHT STOCK X-10 Y-20 Z-10 X10 Y5 Z0)", "(CUTSIGHT T1 D6 FL20)", "G90 G17", "T1 M6", "S1000 M3" };
        for (int k = 0; k <= 8; k++)
        {
            double x = -16 + 4 * k, y = 200 - Math.Sqrt(197.0 * 197 - x * x);
            lines.Add(FormattableString.Invariant($"{(k == 0 ? "G0" : "G1")} X{x:0.0000} Y{y:0.0000}{(k == 0 ? "\nG1 Z-12 F100" : "")}"));
        }
        var side = new Part(string.Join('\n', lines)).Click(new(0.7, 30, -5), new(0, -1, 0));
        Assert.Equal("Inside radius", side.Title.English);
        double off = Math.Abs(Value(side, "R") - 200);
        Assert.InRange(Value(side, "Radius sure to ±"), Math.Max(off, 0.01), 10);
    }
}
