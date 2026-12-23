using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

public class CannedCycleTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    /// <summary>The moves of one line as "R x,y,z" / "F x,y,z" (rapid / feed end points).</summary>
    private static string[] Path(Toolpath tp, int line) => tp.Moves.Where(m => m.Line == line)
        .Select(m => FormattableString.Invariant($"{(m.IsRapid ? 'R' : 'F')} {m.End.X:0.###},{m.End.Y:0.###},{m.End.Z:0.###}"))
        .ToArray();

    [Fact]
    public void G81_with_G98_returns_to_the_initial_level()
    {
        var tp = Run("G90 G0 X0 Y0 Z50", "G98 G81 X10 Y10 Z-5 R2 F100", "X20", "G80");

        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
        Assert.Equal(new[] { "R 10,10,50", "R 10,10,2", "F 10,10,-5", "R 10,10,50" }, Path(tp, 1));
        Assert.Equal(new[] { "R 20,10,50", "R 20,10,2", "F 20,10,-5", "R 20,10,50" }, Path(tp, 2));
    }

    [Fact]
    public void G99_returns_to_the_R_level_between_holes()
    {
        var tp = Run("G90 G0 X0 Y0 Z50", "G99 G81 X10 Y10 Z-5 R2 F100", "X20", "G80");

        Assert.Equal(new[] { "R 10,10,50", "R 10,10,2", "F 10,10,-5", "R 10,10,2" }, Path(tp, 1));
        Assert.Equal(new[] { "R 20,10,2", "F 20,10,-5", "R 20,10,2" }, Path(tp, 2));
    }

    [Fact]
    public void G83_pecks_back_to_R_and_rapids_down_near_the_last_depth()
    {
        var tp = Run("G90 G0 X0 Y0 Z10", "G98 G83 X5 Y5 Z-5 R2 Q2 F100", "G80");

        Assert.Equal(new[]
        {
            "R 5,5,10", "R 5,5,2",
            "F 5,5,0", "R 5,5,2",
            "R 5,5,0.5", "F 5,5,-2", "R 5,5,2",
            "R 5,5,-1.5", "F 5,5,-4", "R 5,5,2",
            "R 5,5,-3.5", "F 5,5,-5", "R 5,5,10",
        }, Path(tp, 1));
    }

    [Fact]
    public void G73_retracts_a_little_after_each_peck()
    {
        var tp = Run("G90 G0 X0 Y0 Z10", "G99 G73 X5 Y5 Z-3 R2 Q2 F100", "G80");

        Assert.Equal(new[]
        {
            "R 5,5,10", "R 5,5,2",
            "F 5,5,0", "R 5,5,0.5",
            "F 5,5,-2", "R 5,5,-1.5",
            "F 5,5,-3", "R 5,5,2",
        }, Path(tp, 1));
    }

    [Fact]
    public void Tapping_comes_out_at_feed()
    {
        var tp = Run("G90 G0 X0 Y0 Z10", "G98 G84 X5 Y5 Z-8 R3 F125", "G80");

        Assert.Equal(new[] { "R 5,5,10", "R 5,5,3", "F 5,5,-8", "F 5,5,3", "R 5,5,10" }, Path(tp, 1));
    }

    [Fact]
    public void Incremental_R_and_Z_count_from_the_initial_and_R_levels()
    {
        // From Z50: R-48 → R level 2; Z-7 → bottom -5.
        var tp = Run("G90 G0 X0 Y0 Z50", "G91 G98 G81 X10 Z-7 R-48 F100", "G90 G80");

        Assert.Equal(new[] { "R 10,0,50", "R 10,0,2", "F 10,0,-5", "R 10,0,50" }, Path(tp, 1));
    }

    [Fact]
    public void K_repeats_the_hole_stepping_in_G91()
    {
        var tp = Run("G90 G0 X0 Y0 Z50", "G91 G99 G81 X10 Z-7 R-48 K3 F100", "G90 G80");

        var bottoms = tp.Moves.Where(m => m.Line == 1 && !m.IsRapid).Select(m => m.End.X).ToArray();
        Assert.Equal(new double[] { 10, 20, 30 }, bottoms);
    }

    [Fact]
    public void Cycle_without_depth_or_with_the_bottom_above_R_is_an_error()
    {
        var noDepth = Run("G0 Z10", "G81 X5 R2 F100");
        Assert.Contains(noDepth.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("depth"));

        var upsideDown = Run("G0 Z10", "G81 X5 Z5 R2 F100");
        Assert.Contains(upsideDown.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("not below"));
    }

    [Fact]
    public void Peck_cycle_without_Q_is_an_error_and_drills_in_one_go()
    {
        var tp = Run("G90 G0 X0 Y0 Z10", "G83 X5 Y5 Z-5 R2 F100", "G80");
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Q"));
        Assert.Single(tp.Moves, m => m.Line == 1 && !m.IsRapid);
    }

    [Fact]
    public void G80_ends_the_cycle_and_later_moves_are_normal()
    {
        var tp = Run("G90 G0 X0 Y0 Z10", "G81 X5 Y5 Z-5 R2 F100", "G80", "G0 X0 Y0", "Z50");
        var last = tp.Moves[^1];
        Assert.True(last.End.ApproximatelyEquals(new Vec3(0, 0, 50)));
        Assert.Equal(4, last.Line);
    }
}
