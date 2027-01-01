using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Fanuc and Haas mills: what the offsets, the transformations and the cycles do when they come together.</summary>
public class MillOffsetAndCycleTests
{
    private static Toolpath Run(Dialect dialect, params string[] lines) =>
        Interpreter.Run(string.Join("\n", lines), new InterpreterOptions { Dialect = dialect });

    private static Toolpath Fanuc(params string[] lines) => Run(Dialect.Fanuc, lines);

    private static Toolpath Haas(params string[] lines) => Run(Dialect.Haas, lines);

    private static List<Diagnostic> Problems(Toolpath path) => path.Diagnostics.Where(d => d.Severity != DiagnosticSeverity.Info).ToList();

    private static bool Says(Toolpath path, DiagnosticSeverity severity, string text) =>
        path.Diagnostics.Any(d => d.Severity == severity && d.Message.Contains(text));

    private static void At(double x, double y, double z, Vec3 point)
    {
        Assert.Equal(x, point.X, 3);
        Assert.Equal(y, point.Y, 3);
        Assert.Equal(z, point.Z, 3);
    }

    /// <summary>The bottoms of the holes, in their order.</summary>
    private static List<Vec3> Holes(Toolpath path) =>
        path.Moves.Where(m => m.Kind == MoveKind.Linear && m.End.Z < m.Start.Z && m.End.Z < 0).Select(m => m.End).ToList();

    // ---------------------------------------------------------------- the angle of a work offset

    [Theory]
    [InlineData("G10 L2 P1 A0", "G10 L2 P1 A90", 90)]
    [InlineData("", "G10 L2 P1 A90", 90)]
    [InlineData("G10 L2 P1 A30", "G91 G10 L2 P1 A60", 60)]
    [InlineData("G10 L2 P0 A0", "G10 L2 P0 A90", 90)]
    [InlineData("", "G10 L2 P0 A90", 90)]
    [InlineData("G10 L2 P1 A15", "", 0)]
    public void A_new_angle_of_the_work_offset_turns_the_table_for_what_follows(string before, string after, double turned)
    {
        var path = Fanuc("(CUTSIGHT ROTARY Y0 Z0)", "G21 G90", before, "G54 G0 X0 Y0 Z50. A0.", "G1 Z20. F100", "G0 Z50.", after, "G90", "G0 X10. A0.", "G1 Z20.", "M30");
        Assert.Empty(Problems(path));
        Assert.Equal(0, path.Moves.First(m => !m.IsRapid).Rotary!.StartA, 6);
        var cut = path.Moves.Last(m => !m.IsRapid);
        Assert.Equal(turned, cut.Rotary!.EndA, 6);
        double a = turned * Math.PI / 180;
        At(10, 20 * Math.Sin(a), 20 * Math.Cos(a), cut.End with { Y = Math.Abs(cut.End.Y) });
    }

    [Fact]
    public void The_same_holds_for_C_on_a_mill_with_five_axes()
    {
        var path = Fanuc("(CUTSIGHT AXES A TABLE Y0 Z0 C TABLE X0 Y0)", "G21 G90", "G10 L2 P1 C0.", "G54 G0 X10. Y0 Z50. A0. C0.", "G1 Z20. F100", "G0 Z50.",
            "G10 L2 P1 C90.", "G0 X10. C0.", "G1 Z20.", "M30");
        Assert.Empty(Problems(path));
        At(10, 0, 20, path.Moves.First(m => !m.IsRapid).End);
        var end = path.Moves.Last(m => !m.IsRapid).End;
        At(0, 10, 20, end with { Y = Math.Abs(end.Y) });
    }

    [Fact]
    public void An_angle_that_comes_first_after_the_moves_says_what_is_assumed()
    {
        var path = Fanuc("(CUTSIGHT ROTARY Y0 Z0)", "G21 G90 G54 G0 X0 Y0 Z50. A0.", "G1 Z20. F100", "G10 L2 P1 A90.", "M30");
        Assert.True(Says(path, DiagnosticSeverity.Info, "G54 gets its angle here"));
    }

    [Fact]
    public void Home_of_the_table_is_counted_from_the_offsets_of_the_first_moves()
    {
        var path = Fanuc("(CUTSIGHT ROTARY Y0 Z0)", "G21 G90", "G10 L2 P1 A30.", "G10 L2 P0 A10.", "G54 G0 X0 Y0 Z50. A0.", "G10 L2 P1 A90.", "G91 G28 A0", "M30");
        Assert.Equal(-40, path.Moves[^1].Rotary!.EndA, 6);
    }

    // ---------------------------------------------------------------- repeats

    [Theory]
    [InlineData("K3")]
    [InlineData("L3")]
    public void Repeats_with_an_angle_in_G91_go_round_the_circle(string repeats)
    {
        var path = Fanuc("G21 G90", "G0 X0 Y0 Z10.", "G16", "G90 G81 X50. Y0. Z-5. R2. F100", $"G91 Y30. {repeats}", "Y30.", "G80 G15", "M30");
        var holes = Holes(path);
        Assert.Equal(5, holes.Count);
        for (int i = 0; i < 5; i++)
            At(50 * Math.Cos(i * Math.PI / 6), 50 * Math.Sin(i * Math.PI / 6), -5, holes[i]);
    }

    // ---------------------------------------------------------------- P in a block with G54

    [Theory]
    [InlineData("G54 G82 X10. Y10. Z-5. R2. P500 F100")]
    [InlineData("G54 G82 X10. Y10. Z-5. R2. P5 F100")]
    [InlineData("G82 X10. Y10. Z-5. R2. P5 F100 G54")]
    public void P_of_a_cycle_is_not_the_number_of_a_work_offset(string cycle)
    {
        foreach (var dialect in new[] { Dialect.Fanuc, Dialect.Haas, Dialect.Generic })
        {
            var path = Run(dialect, "G21 G90", "G10 L20 P5 X500. Y0 Z0", "G54 G0 X0 Y0 Z10.", cycle, "G54 X20. P5", "M30");
            Assert.Empty(Problems(path));
            At(10, 10, -5, Holes(path)[0]);
            At(20, 10, -5, Holes(path)[1]);
        }
    }

    [Theory]
    [InlineData("G90 G54 M98 P1000")]
    [InlineData("G54 G65 P1000")]
    [InlineData("G54 G10 L2 P1 X0.")]
    [InlineData("G54 G4 P500")]
    public void P_of_a_call_or_of_G10_is_not_either(string line)
    {
        var path = Fanuc("G21 G90", "G0 X0 Y0 Z10.", line, "G0 X5.", "M30", "O1000", "G0 X1.", "M99");
        Assert.Empty(Problems(path));
        At(5, 0, 10, path.Moves[^1].End);
    }

    [Fact]
    public void P_with_G54_alone_is_G54_1_on_Fanuc_and_nothing_on_Haas()
    {
        string[] lines = ["G21 G90", "G10 L20 P5 X500. Y0 Z0", "G54 P5 G0 X1. Y0 Z10.", "M30"];
        var path = Fanuc(lines);
        Assert.Empty(Problems(path));
        At(501, 0, 10, path.Moves[^1].End);
        path = Haas(lines);
        At(1, 0, 10, path.Moves[^1].End);
        Assert.True(Says(path, DiagnosticSeverity.Warning, "P in a block with G54"));
    }

    // ---------------------------------------------------------------- cycles

    [Fact]
    public void A_drilling_cycle_ignores_the_cutter_offset()
    {
        foreach (var dialect in new[] { Dialect.Fanuc, Dialect.Haas })
        {
            var path = Run(dialect, "G21 G90 G17", "G10 L12 P1 R5.", "G0 X0 Y0 Z10.", "G41 D1 G1 X20. Y20. F100", "G81 X20. Y20. Z-5. R2.", "X40.", "G80",
                "G1 X60. Y20.", "G1 X80.", "G40 G0 X90.", "M30");
            Assert.Equal(2, Holes(path).Count);
            At(20, 20, -5, Holes(path)[0]);
            At(40, 20, -5, Holes(path)[1]);
            At(80, 25, 10, path.Moves[^2].End);
            Assert.Empty(Problems(path));
            Assert.Equal(1, path.Diagnostics.Count(d => d.Message.Contains("the offset of G41 / G42")));
            Assert.Equal(dialect == Dialect.Haas, path.Diagnostics.Any(d => d.Message.Contains("assumed")));
            foreach (var (a, b) in path.Moves.Zip(path.Moves.Skip(1)))
                At(a.End.X, a.End.Y, a.End.Z, b.Start);
        }
    }

    [Theory]
    [InlineData("G82", "P2000", 2)]
    [InlineData("G89", "P2000", 2)]
    [InlineData("G88", "P2000", 2)]
    [InlineData("G76", "P2000 Q1.", 2)]
    [InlineData("G82", "P0", 0)]
    public void The_pause_of_a_cycle_is_in_the_time_of_each_hole(string cycle, string pause, double seconds)
    {
        double Time(string words) => Fanuc("G21 G90", "G0 X0 Y0 Z10.", $"{cycle} X10. Y0 Z-5. R2. F100 {words}", "X20.", "G80", "G81 X30. Z-5. R2.", "M30")
            .Statistics.EstimatedTime.TotalSeconds;
        Assert.Equal(Time(cycle == "G76" ? "Q1." : "") + 2 * seconds, Time(pause), 3);
    }

    [Fact]
    public void The_pause_of_a_cycle_has_the_units_of_G04()
    {
        double Time(string words) => Haas("G21 G90", "G0 X0 Y0 Z10.", $"G82 X10. Y0 Z-5. R2. F100 {words}", "M30").Statistics.EstimatedTime.TotalSeconds;
        Assert.Equal(Time("") + 1.5, Time("P1.5"), 3);
        Assert.Equal(Time("") + 1.5, Time("P1500"), 3);
    }

    // ---------------------------------------------------------------- increments, G92 and the way home

    [Fact]
    public void Numbers_of_a_tilted_plane_without_a_point_are_increments_too()
    {
        string[] Lines(string plane) => ["G21 G90", "G0 X0 Y0 Z100.", plane, "G0 X10. Y0 Z5.", "G1 Z-1. F100", "G69", "M30"];
        var dialect = ControlCatalog.All["fanuc-increments"].Dialect;
        var (given, points) = (Run(dialect, Lines("G68.2 X50000 Y0 Z0 I0 J45000 K0")), Run(dialect, Lines("G68.2 X50. Y0. Z0. I0. J45. K0.")));
        Assert.Equal(points.Moves.Count, given.Moves.Count);
        foreach (var (a, b) in points.Moves.Zip(given.Moves))
            At(a.End.X, a.End.Y, a.End.Z, b.End);
        Assert.Equal(50, given.Bounds.Max.X, 20.0);
    }

    [Fact]
    public void G92_ends_the_local_system_of_the_axes_it_names()
    {
        var path = Fanuc("G21 G90", "G0 X0 Y0 Z10.", "G52 X10. Y20.", "G92 X0", "G52 X0", "G0 X0", "G1 Z5. F100", "M30");
        Assert.Empty(Problems(path));
        At(0, 0, 5, path.Moves[^1].End);

        // Y was not named: its G52 is still there, and ends where it is told to.
        path = Fanuc("G21 G90", "G0 X0 Y0 Z10.", "G52 X10. Y20.", "G92 X0", "G0 X1. Y0", "M30");
        At(1, 20, 10, path.Moves[^1].End);
        path = Fanuc("G21 G90", "G0 X0 Y0 Z10.", "G52 X10. Y20.", "G92 X0", "G52 Y0", "G0 X1. Y0", "M30");
        At(1, 0, 10, path.Moves[^1].End);
    }

    [Theory]
    [InlineData("G51.1 Z0")]
    [InlineData("G51 X0 Y0 Z0 I1000 J1000 K3000")]
    public void The_way_home_in_Z_goes_up_under_a_mirror_or_a_scale_too(string frame)
    {
        foreach (string home in new[] { "G91 G28 Z0", "G53 G0 Z0", "G28 G91 Z0" })
        {
            var path = Fanuc("G21 G90", "G0 X0 Y0 Z10.", frame, home, "M30");
            Assert.Equal(35, path.Moves[^1].End.Z, 6);
            Assert.All(path.Moves, m => Assert.True(m.End.Z > 0));
        }
    }

    // ---------------------------------------------------------------- words that said too little or too much

    [Theory]
    [InlineData("G93 G1 X10. F2.", "X20.", 1)]
    [InlineData("G93 G1 X10. F2.", "G2 X20. I5.", 1)]
    [InlineData("G93 G1 X10. F2.", "G0 X20.", 0)]
    [InlineData("G93 G1 X10. F2.", "X20. F2.", 0)]
    [InlineData("G93 G1 X10. F2.", "G94 X20. F100", 0)]
    public void Inverse_time_needs_F_in_each_cutting_block(string first, string second, int errors)
    {
        foreach (var dialect in new[] { Dialect.Fanuc, Dialect.Haas })
        {
            var path = Run(dialect, "G21 G90", "G0 X0 Y0 Z10.", first, second, "M30");
            Assert.Equal(errors, path.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error && d.Line == 3 && d.Message.Contains("G93")));
            if (errors > 0)
                Assert.Equal(path.Moves[^1].Length * 2, path.Moves[^1].Feed, 3); // the feed of before is used for the time
        }
    }

    [Fact]
    public void I_and_J_with_G40_are_the_way_out_of_the_offset_and_not_an_arc()
    {
        var path = Fanuc("G21 G90 G17", "G10 L12 P1 R5.", "G0 X0 Y0 Z10.", "G41 D1 G1 X20. Y20. F100", "X40.", "G40 X60. Y40. I5. J5.", "M30");
        Assert.False(path.Diagnostics.Any(d => d.Message.Contains("G02")));
        Assert.True(Says(path, DiagnosticSeverity.Warning, "G40 with I, J"));
    }

    [Theory]
    [InlineData("G10 P1 R5.", true)]
    [InlineData("G10 L2 X10.", true)]
    [InlineData("G10 L12 R5.", true)]
    [InlineData("G10 L2 P9 X10.", true)]
    [InlineData("G10 L12 P1 R5.", false)]
    [InlineData("G10 L10 P1 R100.", false)]
    [InlineData("G10 L11 P1 R0.1", false)]
    [InlineData("G10 L2 P2 X10.", false)]
    public void A_form_of_G10_that_is_not_read_is_told(string line, bool told)
    {
        var path = Fanuc("G21 G90", line, "G0 X0 Y0 Z10.", "M30");
        Assert.Equal(told, Says(path, DiagnosticSeverity.Warning, "G10"));
    }

    [Theory]
    [InlineData("G93 G1 A90. F2.", 30)]
    [InlineData("G94 G1 A90. F90.", 60)]
    public void A_turn_of_the_table_with_the_tip_on_its_axis_takes_its_time(string turn, double seconds)
    {
        double Time(params string[] last) => Fanuc(["(CUTSIGHT ROTARY Y0 Z0)", "G21 G90", "G0 X0 Y0 Z50. A0.", "G1 Z0. F100", .. last, "M30"]).Statistics.EstimatedTime.TotalSeconds;
        Assert.Equal(Time() + seconds, Time(turn), 1);
    }

    [Fact]
    public void A_new_plane_in_the_block_that_ends_the_offset_leaves_no_gap_in_the_path()
    {
        var path = Fanuc("G21 G90 G17", "G10 L12 P1 R5.", "G0 X0 Y0 Z10.", "G41 D1 G1 X0. Y10. F100", "X10.", "G40 G18 X0.", "Z20.", "M30");
        foreach (var (a, b) in path.Moves.Zip(path.Moves.Skip(1)))
            At(a.End.X, a.End.Y, a.End.Z, b.Start);
    }
}
