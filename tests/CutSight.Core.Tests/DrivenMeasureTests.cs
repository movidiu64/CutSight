using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Measure;
using CutSight.Core.Toolpaths;
using Xunit;

namespace CutSight.Core.Tests;

/// <summary>What is measured on places that driven tools cut: as exact as the program, not as the grid. The geometry is invented.</summary>
public class DrivenMeasureTests
{
    private static readonly StockBox Bar = StockBox.Cylinder(0, 0, 60, -50, 0);

    // A square of 32 on the face with a groove of 10 round it, 4 holes on Ø50 at its corners, a keyway and two holes in the side.
    private const string Program = """
        (CUTSIGHT POLAR RADIUS)
        (CUTSIGHT T3 D10 AXIAL)
        (CUTSIGHT T5 D5 DRILL AXIAL)
        (CUTSIGHT T7 D8 RADIAL)
        T0303
        G98 G97 S1500
        G0 X80. Z-6. C0
        G12.1
        G1 X21. F200
        C21.
        X-21.
        C-21.
        X21.
        C0
        X40.
        G13.1
        G0 Z20.
        T0505
        G0 X50. Z5. C45.
        G83 Z-16. R-1. F100
        C135.
        C225.
        C315.
        G80
        G0 Z20.
        T0707
        G0 X70. Z-20. C0
        G1 X50. F100
        Z-34.
        G0 X70.
        Z-27. C90.
        G1 X44. F100
        G0 X70.
        C180.
        G1 X44. F100
        G0 X70.
        """;

    private static (TurnedStock Part, TurnedPicks Picks) Cut()
    {
        var path = Interpreter.Run(Program, new InterpreterOptions { Dialect = Dialect.FanucLathe });
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);
        var part = TurnedSimulation.Run(path, Bar).Result;
        return (part, new TurnedPicks(part, path));
    }

    private static PathPick Pick((TurnedStock Part, TurnedPicks Picks) cut, Vec3 from, Vec3 way)
    {
        var hit = TurnedSurface.Raycast(cut.Part, from, way, false);
        Assert.NotNull(hit);
        var pick = cut.Picks.Milled(hit.Value);
        Assert.True(pick is not null, $"{hit}");
        return pick;
    }

    private static double Value(PathMeasureResult measured, string name) => measured.Values.First(v => v.Label.English == name).Value;

    [Fact]
    public void Across_the_flats()
    {
        var cut = Cut();
        var (right, left) = (Pick(cut, new Vec3(40, 3, -3), new Vec3(-1, 0, 0)), Pick(cut, new Vec3(-22, -2, -3), new Vec3(1, 0, 0)));
        Assert.Equal((PickKind.Line, "Milled wall"), (right.Kind, TurnedPicks.Name(right).English));
        Assert.Equal(32, Value(PathMeasure.Between(right, left), "Distance XY"), 6);
        var up = Pick(cut, new Vec3(1, 22, -3), new Vec3(0, -1, 0));
        Assert.Equal(90, Value(PathMeasure.Between(right, up), "Angle"), 6);
    }

    [Fact]
    public void Holes_have_their_circle_and_their_angle()
    {
        var cut = Cut();
        Vec3 Over(double angle) => Lathe.Turned(new Vec3(25, 0, 10), angle);
        var (a, b) = (Pick(cut, Over(45), new Vec3(0, 0, -1)), Pick(cut, Over(135), new Vec3(0, 0, -1)));
        Assert.Equal(SnapKind.Hole, a.Snap);
        var one = PathMeasure.Of(a);
        Assert.Equal((50, 45), (Math.Round(Value(one, "On Ø"), 6), Math.Round(Value(one, "Angle C"), 6)));
        var two = PathMeasure.Between(a, b);
        Assert.Equal((90, 35.355339), (Math.Round(Value(two, "Between them about C"), 6), Math.Round(Value(two, "Axis spacing XY"), 6)));
    }

    [Fact]
    public void A_keyway_has_its_width_and_its_depth()
    {
        var cut = Cut();
        // On its walls, from inside the slot.
        var (one, other) = (Pick(cut, new Vec3(28, 0, -27), new Vec3(0, 1, 0)), Pick(cut, new Vec3(28, 0, -27), new Vec3(0, -1, 0)));
        Assert.Equal((PickKind.Line, PickKind.Line), (one.Kind, other.Kind));
        Assert.Equal(8, Value(PathMeasure.Between(one, other), "Distance"), 6);
        var floor = Pick(cut, new Vec3(50, 1, -27), new Vec3(-1, 0, 0));
        Assert.Equal(PickKind.Point, floor.Kind);
        Assert.Equal(25, floor.Position.X, 6);
    }

    [Fact]
    public void Holes_in_the_side_are_told_apart_by_C()
    {
        var cut = Cut();
        var (a, b) = (Pick(cut, new Vec3(0, 50, -27), new Vec3(0, -1, 0)), Pick(cut, new Vec3(-50, 0, -27), new Vec3(1, 0, 0)));
        Assert.Equal((SnapKind.Hole, SnapKind.Hole), (a.Snap, b.Snap));
        Assert.Equal((90, -27), (Math.Round(Value(PathMeasure.Of(a), "Angle C"), 6), Math.Round(Value(PathMeasure.Of(a), "Z"), 6)));
        Assert.Equal(90, Value(PathMeasure.Between(a, b), "Between them about C"), 6);
    }

    [Fact]
    public void What_was_turned_is_not_taken_for_milled()
    {
        var cut = Cut();
        Assert.Null(cut.Picks.Milled(TurnedSurface.Raycast(cut.Part, new Vec3(50, 0, -45), new Vec3(-1, 0, 0), false)!.Value));
        Assert.Null(cut.Picks.Milled(TurnedSurface.Raycast(cut.Part, new Vec3(3, 3, 10), new Vec3(0, 0, -1), false)!.Value));
    }

    [Fact]
    public void The_holes_of_a_program_are_those_along_Z()
    {
        var path = Interpreter.Run(Program, new InterpreterOptions { Dialect = Dialect.FanucLathe });
        Assert.Equal(4, GeometryMeasure.Holes(path).Count);
    }
}
