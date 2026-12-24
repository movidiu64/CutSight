using CutSight.Core.GCode;
using CutSight.Core.Machining;
using CutSight.Core.Measure;
using CutSight.Core.Remote;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Measuring on a lathe: X is a diameter, and the plane is that of Z and X.</summary>
public class LatheMeasureTests
{
    // Ø30 up to a cone to Ø40, a radius of 3 and a face.
    private const string Program = """
        (T0101 VNMG160402)
        T0101
        G97 S1000 M3
        G0 X30. Z2.
        G1 Z-20. F0.1
        X40. Z-30.
        Z-40.
        G2 X46. Z-43. R3.
        G1 X54.
        G0 Z2.
        """;

    private static readonly Toolpath Path = Interpreter.Run(Program, new InterpreterOptions { Dialect = Dialect.FanucLathe });

    private static Move On(int line) => Path.ProgrammedMoves.Single(m => m.Line == line - 1);

    private static PathPick Pick(int line) => PathPick.Element(On(line), On(line).End);

    private static double Value(PathMeasureResult r, string label) => Assert.Single(r.Values, v => v.Label == label).Value;

    [Fact]
    public void A_cylinder_has_its_diameter_drawn_across_the_part()
    {
        var r = PathMeasure.Of(Pick(5));
        Assert.Equal(30, Value(r, "Ø"), 9);
        Assert.Equal(22, Value(r, "Length"), 9);
        var across = Assert.Single(r.Dimensions, d => d.Kind == DimensionKind.Diameter);
        Assert.Equal((-15, 15, -9), (across.A.X, across.B.X, across.A.Z));
        Assert.Contains(KeptDimension.Choices(r), c => c.Name == "Ø" && c.Dimension.Value == 30);
    }

    [Fact]
    public void A_cone_has_its_angles_and_diameters()
    {
        var r = PathMeasure.Of(Pick(6));
        Assert.Equal(10, Value(r, "ΔØ"), 9);
        Assert.Equal(-10, Value(r, "ΔZ"), 9);
        Assert.Equal(Math.Atan2(5, 10) * 180 / Math.PI, Value(r, "Angle to the axis"), 9);
        Assert.Equal(2 * Math.Atan2(5, 10) * 180 / Math.PI, Value(r, "Cone angle"), 9);
        Assert.Equal((30, 40), (Value(r, "Start Ø"), Value(r, "End Ø")));
        Assert.Equal(["Length", "ΔZ"], KeptDimension.Choices(r).Select(c => c.Name.English));
    }

    [Fact]
    public void An_arc_has_its_centre_as_a_diameter()
    {
        var r = PathMeasure.Of(Pick(8));
        Assert.Equal(3, Value(r, "R"), 9);
        Assert.Equal((46, -40), (Value(r, "Centre Ø"), Value(r, "Centre Z")));
        Assert.Equal(90, Value(r, "Sweep"), 9);
    }

    [Fact]
    public void Between_elements_the_plane_of_the_lathe_counts()
    {
        var steps = PathMeasure.Between(Pick(5), Pick(7));
        Assert.Equal(5, Value(steps, "Distance"), 9);
        Assert.Equal((30, 40), (Value(steps, "Ø1"), Value(steps, "Ø2")));

        var corner = PathMeasure.Between(Pick(5), Pick(6));
        Assert.Equal(180 - Math.Atan2(5, 10) * 180 / Math.PI, Value(corner, "Angle"), 9);
        Assert.Equal((-20, 30), (Value(corner, "Meet at Z"), Value(corner, "Meet at Ø")));
        Assert.Equal((15, 0, -20), (corner.Dimensions[0].A.X, corner.Dimensions[0].A.Y, corner.Dimensions[0].A.Z));

        var points = PathMeasure.Between(PathPick.Point(SnapKind.End, On(5).End, On(5)), PathPick.Point(SnapKind.End, On(6).End, On(6)));
        Assert.Equal((10, -10), (Value(points, "ΔØ"), Value(points, "ΔZ")));
        Assert.Equal(Math.Sqrt(125), Value(points, "Distance"), 9);
        Assert.DoesNotContain(points.Values.Concat(steps.Values).Concat(corner.Values), v => v.Label.English.Contains("XY"));
    }

    [Fact]
    public void The_nearest_point_and_a_crossing_are_found_in_that_plane()
    {
        var foot = PathMeasure.ClosestOnElement(On(5), Lathe.Point(-7, 20));
        Assert.True(foot.ApproximatelyEquals(Lathe.Point(-7, 15), 1e-9));
        var across = On(5) with { Start = Lathe.Point(-4, 0), End = Lathe.Point(-4, 30) };
        Assert.True(Assert.Single(PathMeasure.Intersections(On(5), across)).ApproximatelyEquals(Lathe.Point(-4, 15), 1e-9));
    }

    [Fact]
    public void Only_a_move_on_the_axis_makes_a_hole()
    {
        var path = Interpreter.Run("T0101\nG97 S800 M3\nG0 X20. Z2.\nG1 Z-10. F0.1\nG0 Z5.\nX0\nG1 Z-20.\nG0 Z5.\n", new InterpreterOptions { Dialect = Dialect.FanucLathe });
        var hole = Assert.Single(GeometryMeasure.Holes(path));
        Assert.Equal((0, -20), (hole.Position.X, hole.Position.Z));
    }

    [Fact]
    public void Programs_get_the_diameter_too()
    {
        var element = Measurements.Program(Path, 6)!["elements"]![0]!;
        Assert.Equal("""{"xDiameter":40,"z":-30}""", element["end"]!.ToJsonString());
        Assert.Equal(10, (double)element["values"]!["ΔØ"]!);
    }

    [Fact]
    public void Surfaces_of_the_part_are_measured_as_a_whole()
    {
        var part = TurnedSimulation.Run(Path, StockBox.Cylinder(0, 0, 50, -60, 0)).Result;
        var picks = new TurnedPicks(part, Path);

        var cylinder = picks.At(-5, 15)!;
        Assert.Equal("Cylinder", TurnedPicks.Name(cylinder));
        Assert.Equal(30, Value(PathMeasure.Of(cylinder), "Ø"), 0.002);
        Assert.Equal(19.8, Value(PathMeasure.Of(cylinder), "Length"), 0.05); // the nose of 0.2 turns off before the corner

        var cone = picks.At(-25, 17.6)!;
        Assert.Equal("Cone", TurnedPicks.Name(cone));
        Assert.Equal(Math.Atan2(5, 10) * 180 / Math.PI, Value(PathMeasure.Of(cone), "Angle to the axis"), 0.1);

        var face = picks.At(-43, 24)!;
        Assert.Equal("Face", TurnedPicks.Name(face));
        Assert.Equal(-43, Value(PathMeasure.Of(face), "Start Z"), 9);
        Assert.Equal(PickKind.Point, picks.At(-42.1, 20 + 3 - Math.Sqrt(9 - 2.1 * 2.1))!.Kind);
        Assert.Null(picks.At(-5, 8, reach: 1));

        // The step between two diameters, as a caliper has it.
        Assert.Equal(5, Value(PathMeasure.Between(cylinder, picks.At(-35, 20)!), "Distance"), 0.002);
        // It goes on to where the round begins.
        var second = PathMeasure.Of(picks.At(-35, 20)!);
        Assert.Equal((-40, 40), (Value(second, "Start Z"), Math.Round(Value(second, "Ø"), 2)));
    }

    [Fact]
    public void While_simulating_the_part_of_that_moment_is_measured()
    {
        var path = Interpreter.Run(File.ReadAllText(System.IO.Path.Combine(ExpectedMovesTests.Root, "samples", "turn-shaft-fanuc.nc")), new InterpreterOptions { Dialect = Dialect.FanucLathe });
        var simulation = new TurnedSimulation(path, StockBox.Cylinder(0, 0, 50, -110, 2));
        int finishing = path.Moves.First(m => m.Tool == 2 && !m.IsRapid).Index;

        simulation.AdvanceTo(finishing, 0);
        var roughed = new TurnedPicks(simulation.Current, path);
        Assert.True(roughed.AreOf(simulation.Current));
        Assert.Equal(40.4, Value(PathMeasure.Of(roughed.At(-66, 20.2)!), "Ø"), 0.01); // U0.4 left on the diameter

        simulation.AdvanceTo(path.Moves.Count - 1, 1);
        Assert.False(roughed.AreOf(simulation.Current)); // the same object, cut on
        Assert.Equal(40, Value(PathMeasure.Of(new TurnedPicks(simulation.Current, path).At(-66, 20)!), "Ø"), 0.01);

        simulation.AdvanceTo(finishing, 0);
        Assert.False(roughed.AreOf(simulation.Current));
        Assert.Equal(40.4, Value(PathMeasure.Of(new TurnedPicks(simulation.Current, path).At(-66, 20.2)!), "Ø"), 0.01);
    }

    [Fact]
    public void The_diameters_of_the_part_are_listed_from_its_free_end()
    {
        var part = TurnedSimulation.Run(Path, StockBox.Cylinder(0, 0, 50, -60, 0)).Result;
        var found = TurnedDiameter.Find(part);
        Assert.Equal([30, 40], found.Select(d => Math.Round(d.Diameter, 2)));
        Assert.All(found, d => Assert.False(d.Inside));
        Assert.Equal(10, found[1].Length, 0.1);
    }
}
