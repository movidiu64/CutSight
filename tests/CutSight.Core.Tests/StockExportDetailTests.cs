using System.Text;
using CutSight.Core.Export;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Measure;
using CutSight.Core.Solids;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>What is smaller than a cell of the simulation, and still has to be right in the file: low steps, thin walls, holes at an edge.</summary>
public class StockExportDetailTests
{
    private static readonly string[] Start =
        ["(CUTSIGHT STOCK X0 Y0 Z-15 X90 Y50 Z0)", "(CUTSIGHT T1 D12 FL30)", "(CUTSIGHT T2 D8 BALL FL30)", "G21 G90 G17 G40 G49 G80", "T1 M6", "S2000 M3"];

    private static string Down(double x, double y, double depth) => FormattableString.Invariant($"G0 X{x:F3} Y{y:F3} Z5\nG1 Z{-depth:F3} F100\nG0 Z5");

    private static StockProbe Part(params string[] program)
    {
        var path = Interpreter.Run(string.Join('\n', [.. Start, .. program, "M30"]));
        return StockProbe.ForAll(path, MaterialSimulation.RunAll(path, path.Settings!.Stock!, 700).Result);
    }

    private static byte[] Written(StockProbe part, StockFormat format, out StockExportResult result)
    {
        var file = new MemoryStream();
        result = StockExport.Write(file, format, part, "Part", null, default);
        return file.ToArray();
    }

    private static List<(Vec3 A, Vec3 B, Vec3 C)> Triangles(StockProbe part)
    {
        using var from = new BinaryReader(new MemoryStream(Written(part, StockFormat.Stl, out _)));
        from.ReadBytes(80);
        var found = new List<(Vec3, Vec3, Vec3)>(new (Vec3, Vec3, Vec3)[from.ReadUInt32()]);
        for (int k = 0; k < found.Count; k++)
        {
            Place();
            found[k] = (Place(), Place(), Place());
            from.ReadUInt16();
        }
        return found;

        Vec3 Place() => new(from.ReadSingle(), from.ReadSingle(), from.ReadSingle());
    }

    /// <summary>As a program sees it that knows only the places of an STL: each side is that of two triangles, and none is only a line.</summary>
    private static void IsSound(List<(Vec3 A, Vec3 B, Vec3 C)> triangles)
    {
        var sides = new Dictionary<(Vec3, Vec3), int>();
        foreach (var (a, b, c) in triangles)
        {
            Assert.True(Vec3.Cross(b - a, c - a).Length > 1e-9);
            foreach (var (p, q) in new[] { (a, b), (b, c), (c, a) })
                sides[(p, q)] = sides.GetValueOrDefault((p, q)) + 1;
        }
        Assert.All(sides, s => Assert.True(s.Value == 1 && sides.GetValueOrDefault((s.Key.Item2, s.Key.Item1)) == 1, $"{s.Key}"));
    }

    private static double VolumeOf(List<(Vec3 A, Vec3 B, Vec3 C)> triangles) => triangles.Sum(t => Vec3.Dot(t.A, Vec3.Cross(t.B, t.C))) / 6;

    private static SolidShape Solid(StockProbe part)
    {
        var stock = new StockFaces(part);
        var shape = SolidBuilder.Build(new SolidFaces(stock, null, default), stock, default);
        Assert.True(SolidCheck.IsClosed(shape));
        Assert.All(shape.Faces, f => Assert.True(f.Loops.Count > 0 || f.Model.Shape is FaceShape.Sphere or FaceShape.Torus));
        Assert.All(shape.Faces.Where(f => f.Loops.Sum(l => l.Count) > 3), f => Assert.Empty(SolidCheck.Crossings(f))); // not the small flat ones, which can be very slender
        return shape;
    }

    [Theory]
    [InlineData(0.015)]
    [InlineData(0.03)]
    [InlineData(0.1)]
    [InlineData(6)]
    public void A_recess_has_its_depth_and_its_diameter_however_shallow_it_is(double depth)
    {
        var part = Part(Down(40, 24, depth));
        var shape = Solid(part);
        Assert.Equal((8, 0), (shape.Faces.Count(), shape.Facets));
        var floor = Assert.Single(shape.Faces, f => f.Model.Shape == FaceShape.Plane && Math.Abs(f.Model.Centre.Z + depth) < 1e-4);
        Assert.Equal(6, Assert.IsType<SolidCircle>(Assert.Single(Assert.Single(floor.Loops)).Edge.Curve).Radius, 4);
        var triangles = Triangles(part);
        IsSound(triangles);
        Assert.Equal(90 * 50 * 15 - Math.PI * 36 * depth, VolumeOf(triangles), 0.5);

        // Measuring takes the same face.
        var faces = new StockFaces(part);
        var face = faces.Refined(faces.At(new Vec3(40, 24, 30), new Vec3(0, 0, -1))!);
        Assert.Equal(12, StockFaceMeasure.Of(new StockPick(face.Point, face), part).Values.Single(v => v.Label == "Along X").Value, 3);
    }

    [Theory]
    [InlineData(0.02)]
    [InlineData(0.05)]
    public void A_deeper_place_in_a_slot_leaves_the_rest_of_its_floor_where_it_was(double deeper)
    {
        var part = Part("G0 X20 Y25 Z5", "G1 Z-4 F100", "X70", "G0 Z5", "(CUTSIGHT T3 D7 FL30)", "T3 M6", "S2000 M3", Down(44, 25, 4 + deeper));
        var shape = Solid(part);
        Assert.Equal(0, shape.Facets);
        var floors = shape.Faces.Where(f => f.Model.Shape == FaceShape.Plane && Math.Abs(f.Model.Axis.Z) > 0.999).Select(f => f.Model.Centre.Z).Order().ToList();
        Assert.Equal([-15, -4 - deeper, -4, 0], floors, (a, b) => Math.Abs(a - b) < 1e-4);
        var triangles = Triangles(part);
        IsSound(triangles);
        foreach (var (x, z) in new[] { (25.0, -4.0), (44, -4 - deeper), (65, -4) })
            Assert.Contains(triangles, t => IsOver(t, x, 25.3) && new[] { t.A, t.B, t.C }.All(p => Math.Abs(p.Z - z) < 1e-4));

        static bool IsOver((Vec3 A, Vec3 B, Vec3 C) t, double x, double y)
        {
            return IsLeft(t.A, t.B) && IsLeft(t.B, t.C) && IsLeft(t.C, t.A);

            bool IsLeft(Vec3 a, Vec3 b) => (b.X - a.X) * (y - a.Y) - (b.Y - a.Y) * (x - a.X) >= 0;
        }
    }

    [Theory]
    [InlineData(5.9)]
    [InlineData(5.99)]
    [InlineData(6)]
    [InlineData(6.01)]
    [InlineData(6.05)]
    [InlineData(6.1)]
    [InlineData(6.6)]
    public void A_hole_at_the_edge_gives_faces_that_all_have_edges(double x)
    {
        var part = Part(Down(x, 25, 16));
        var shape = Solid(part);
        Assert.DoesNotContain("ADVANCED_FACE('',(),", Encoding.ASCII.GetString(Written(part, StockFormat.Step, out _)));
        Assert.Single(shape.Faces, f => f.Model.Shape == FaceShape.Cylinder);
        IsSound(Triangles(part));
    }

    [Theory]
    [InlineData(0.08)]
    [InlineData(0.15)]
    [InlineData(1)]
    public void A_thin_wall_between_two_holes_is_whole(double wall)
    {
        var part = Part(Down(30, 25, 16), Down(42 + wall, 25, 16));
        var shape = Solid(part);
        Assert.Equal((1, 8, 0), (shape.Bodies.Count, shape.Faces.Count(), shape.Facets));
        var triangles = Triangles(part);
        IsSound(triangles);
        Assert.Equal((90 * 50 - 2 * Math.PI * 36) * 15, VolumeOf(triangles), 20.0);
    }

    [Theory]
    [InlineData(StockFormat.Step, 0)]
    [InlineData(StockFormat.Step, 0.9)]
    [InlineData(StockFormat.Stl, 0.95)]
    [InlineData(StockFormat.ThreeMf, 0.95)]
    [InlineData(StockFormat.Obj, 0.95)]
    public void Stopped_late_it_is_stopped_too(StockFormat format, double from)
    {
        using var cancel = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => StockExport.Write(new MemoryStream(), format, Part(Down(40, 24, 5)), "Part",
            done => { if (done >= from) cancel.Cancel(); }, cancel.Token));
    }

    [Fact]
    public void How_far_it_is_is_told_in_steps()
    {
        // The window takes each of them in its own time: half a million of them kept it from answering for seconds.
        var told = new List<double>();
        StockExport.Write(new MemoryStream(), StockFormat.Step, Part(Down(40, 24, 5)), "Part", told.Add, default);
        Assert.InRange(told.Count, 3, 210);
        Assert.Equal(told.Order(), told);
    }

    [Theory]
    [InlineData(StockFormat.Step, 0.7)]
    [InlineData(StockFormat.Stl, 0.95)]
    public void Of_a_turned_part_as_well(StockFormat format, double from)
    {
        using var cancel = new CancellationTokenSource();
        var path = Turned();
        Assert.ThrowsAny<OperationCanceledException>(() => StockExport.Write(new MemoryStream(), format, path, StockBox.Automatic(path)!, path.Moves.Count, 0, "Part",
            done => { if (done >= from) cancel.Cancel(); }, cancel.Token));
    }

    private static Toolpath Turned() => Interpreter.Run(string.Join('\n',
        "(CUTSIGHT CONTROL FANUC TURN)", "(CUTSIGHT BAR D50 Z-60 Z1)", "(CUTSIGHT T1 R0.8 A95)", "G21 G18 G99", "T0101", "G97 S800 M3",
        "G0 X52 Z2", "G1 X40 F0.2", "Z-40", "X52", "G0 Z2", "X30", "G1 Z-20", "X52", "G0 Z5", "M30"));

    [Fact]
    public void In_the_middle_of_a_turning_program_it_is_cut_as_far_as_then()
    {
        var path = Turned();
        var bar = StockBox.Automatic(path)!;
        Assert.True(path.IsTurning);
        double last = double.PositiveInfinity;
        for (int move = 0; move <= path.Moves.Count; move++)
        {
            foreach (double fraction in move < path.Moves.Count ? new[] { 0, 0.5 } : [0])
            {
                var file = new MemoryStream();
                StockExport.Write(file, StockFormat.Step, path, bar, move, fraction, "Part", null, default);
                double volume = TurnedSolid.Triangles(TurnedOutline.Of(path, bar, move, fraction, default), 0.01).Volume;
                Assert.True(volume <= last + 1e-6);
                last = volume;
            }
        }
        Assert.True(last < 0.9 * Math.PI * 625 * 61);
    }

    [Fact]
    public void The_same_stock_gives_the_same_file_each_time()
    {
        // A wavy groove of a ball mill, where faces are looked for in vain.
        var wave = Enumerable.Range(0, 20).Select(k => FormattableString.Invariant($"X{12 + 3 * k} Y{14 + 0.6 * k:F3} Z{-2 - 1.4 * Math.Sin(0.5 * k):F3}"));
        var part = Part(["T2 M6", "S2000 M3", "G0 X12 Y14 Z5", "G1 Z-2 F100", .. wave, "G0 Z5"]);
        var (one, two) = (Written(part, StockFormat.Stl, out _), Written(part, StockFormat.Stl, out _));
        Assert.True(one.AsSpan().SequenceEqual(two));
        var (first, second) = (Solid(part), Solid(part));
        Assert.Equal(first.Faces.Select(f => f.Model), second.Faces.Select(f => f.Model));
        // No corner is outside of the block.
        Assert.All(first.Faces.SelectMany(f => f.Loops).SelectMany(l => l), e => Assert.InRange(e.Edge.A.At.Z, -15.001, 0.001));
    }

    [Fact]
    public void Milled_parts_at_random_are_closed_and_have_their_volume()
    {
        for (int seed = 0; seed < 12; seed++)
        {
            var random = new Random(seed);
            var program = new List<string>();
            for (int n = random.Next(2, 6); n > 0; n--)
            {
                double x = random.Next(0, 900) / 10.0, y = random.Next(0, 500) / 10.0;
                double depth = random.Next(4) switch { 0 => random.Next(1, 20) / 100.0, 1 => 16, _ => random.Next(10, 120) / 10.0 };
                if (random.Next(2) == 0)
                    program.Add(Down(x, y, depth));
                else
                    program.Add(FormattableString.Invariant($"G0 X{x} Y{y} Z5\nG1 Z{-depth} F100\nX{random.Next(0, 900) / 10.0} Y{(random.Next(2) == 0 ? y : random.Next(0, 500) / 10.0)}\nG0 Z5"));
            }
            var part = Part([.. program]);
            try
            {
                Solid(part);
                var triangles = Triangles(part);
                IsSound(triangles);
                double grid = new SolidFaces(new StockFaces(part), null, default).Mesh.Volume();
                Assert.Equal(1, VolumeOf(triangles) / grid, 0.002);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"seed {seed}: {string.Join(' ', program)}", ex);
            }
        }
    }

    [Fact]
    public void Two_parts_that_touch_along_a_line_share_no_side()
    {
        var points = new List<Vec3>();
        var triangles = new List<(int, int, int)>();
        Cube(0, 0);
        Cube(1, 1);
        // And a wall without any thickness, standing on the first one's side.
        var mesh = new SolidTriangles(points, [.. triangles, (0, 1, 4), (0, 4, 1)]).Tidy(default);
        Assert.True(mesh.IsClosed);
        IsSound([.. mesh.Triangles.Select(t => (mesh.Points[t.A], mesh.Points[t.B], mesh.Points[t.C]))]);
        Assert.Equal(2, mesh.Volume, 0.01);

        void Cube(int x, int y)
        {
            int n = points.Count;
            for (int k = 0; k < 8; k++)
                points.Add(new(x + (k & 1), y + (k >> 1 & 1), k >> 2));
            foreach (var (a, b, c, d) in new[] { (0, 2, 3, 1), (4, 5, 7, 6), (0, 1, 5, 4), (2, 6, 7, 3), (0, 4, 6, 2), (1, 3, 7, 5) })
                triangles.AddRange([(n + a, n + b, n + c), (n + a, n + c, n + d)]);
        }
    }
}
