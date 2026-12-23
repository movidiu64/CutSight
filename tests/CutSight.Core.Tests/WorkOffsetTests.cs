using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

public class WorkOffsetTests
{
    private static Toolpath Run(InterpreterOptions? options, params string[] lines) =>
        Interpreter.Run(string.Join("\n", lines), options);

    private static readonly InterpreterOptions TwoVises = new()
    {
        WorkOffsets = new Dictionary<int, Vec3>
        {
            [54] = new(-400, -200, -300),
            [55] = new(-250, -200, -300),
        },
    };

    [Fact]
    public void Second_work_offset_is_drawn_beside_the_first()
    {
        var tp = Run(TwoVises, "G90 G54 G0 X0 Y0 Z5", "G1 X10 F100", "G55 G0 X0 Y0", "G1 X10");
        Assert.True(tp.Moves[1].End.ApproximatelyEquals(new Vec3(10, 0, 5)));
        Assert.True(tp.Moves[2].Start.ApproximatelyEquals(new Vec3(10, 0, 5)));     // no gap at the switch
        Assert.True(tp.Moves[2].End.ApproximatelyEquals(new Vec3(150, 0, 5)));     // G55 X0 is 150 to the right
        Assert.True(tp.Moves[3].End.ApproximatelyEquals(new Vec3(160, 0, 5)));
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
    }

    [Fact]
    public void Offsets_set_in_the_program_with_G10_L2()
    {
        var tp = Run(null, "G90 G10 L2 P1 X-400 Y-200 Z-300", "G10 L2 P2 X-250 Y-200 Z-300",
            "G54 G0 X0 Y0 Z5", "G55 G0 X0 Y0");
        Assert.True(tp.Moves[^1].End.ApproximatelyEquals(new Vec3(150, 0, 5)));
    }

    [Fact]
    public void Unknown_offset_is_drawn_on_top_with_a_warning()
    {
        var tp = Run(null, "G54 G0 X0 Y0", "G56 G0 X5 Y0");
        Assert.True(tp.Moves[^1].End.ApproximatelyEquals(new Vec3(5, 0, 0)));
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.StartsWith("G56"));
    }

    [Fact]
    public void Incremental_move_after_a_switch_starts_where_the_tool_is()
    {
        var tp = Run(TwoVises, "G90 G54 G0 X0 Y0 Z5", "G55", "G91 G0 X10", "G90");
        Assert.True(tp.Moves[^1].Start.ApproximatelyEquals(new Vec3(0, 0, 5)));
        Assert.True(tp.Moves[^1].End.ApproximatelyEquals(new Vec3(10, 0, 5)));
    }

    [Fact]
    public void G52_shifts_and_cancels()
    {
        var tp = Run(null, "G90 G0 X5 Y0", "G52 X100 Y50", "G0 X0 Y0", "G0 X10", "G52 X0 Y0", "G0 X0 Y0");
        Assert.Equal(new[] { 5.0, 100, 110, 0 }, tp.Moves.Select(m => m.End.X));
        Assert.Equal(50, tp.Moves[1].End.Y, 9);
    }

    [Fact]
    public void G92_gives_the_current_position_new_coordinates()
    {
        var tp = Run(null, "G90 G0 X50 Y20", "G92 X0 Y0", "G0 X10", "G92.1", "G0 X10");
        Assert.True(tp.Moves[1].End.ApproximatelyEquals(new Vec3(60, 20, 0)));
        Assert.True(tp.Moves[2].End.ApproximatelyEquals(new Vec3(10, 20, 0)));
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning);
    }

    [Fact]
    public void Arc_centre_moves_with_the_offset()
    {
        var tp = Run(TwoVises, "G90 G55 G0 X10 Y0", "G2 X-10 Y0 I-10 J0 F100");
        var arc = tp.Moves[^1];
        Assert.True(arc.Center.ApproximatelyEquals(new Vec3(150, 0, 0)));
        Assert.True(arc.End.ApproximatelyEquals(new Vec3(140, 0, 0)));
    }
}
