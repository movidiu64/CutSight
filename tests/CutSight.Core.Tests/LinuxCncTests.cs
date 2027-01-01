using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>LinuxCNC programs: O-codes, parameters and expressions, and the codes it reads in its own way.</summary>
public class LinuxCncTests
{
    private static Toolpath Run(string program, InterpreterOptions? options = null) =>
        Interpreter.Run(program, (options ?? new InterpreterOptions()) with { Dialect = Dialect.LinuxCncNgc });

    private static Toolpath Clean(string program, InterpreterOptions? options = null)
    {
        var path = Run(program, options);
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
        return path;
    }

    private static void At(double x, double y, double z, Vec3 point)
    {
        Assert.Equal(x, point.X, 4);
        Assert.Equal(y, point.Y, 4);
        Assert.Equal(z, point.Z, 4);
    }

    private static string Errors(string program) =>
        string.Join("\n", Run(program).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Message));

    /// <summary>The X a line "G0 X[…]" gives.</summary>
    private static double Value(string expression, string before = "") => Clean($"G0 X1000 Z5\n{before}\nG0 X[{expression}]").Moves[^1].End.X;

    [Theory]
    [InlineData("2 + 3 * 4", 14)]
    [InlineData("2 ** 3 ** 2", 64)] // from left to right
    [InlineData("-2 ** 2", 4)] // the sign belongs to the number
    [InlineData("10 - 4 - 3", 3)]
    [InlineData("1 + 2 GT 2", 1)]
    [InlineData("1 GT 0 AND 2 LT 1", 0)]
    [InlineData("4 AND 3", 1)] // logical, not bit by bit
    [InlineData("4 XOR 3", 0)]
    [InlineData("-7 MOD 3", 2)]
    [InlineData("FIX[-2.8]", -3)]
    [InlineData("FUP[-2.8]", -2)]
    [InlineData("ROUND[-2.5]", -3)]
    [InlineData("ATAN[-1]/[-1]", -135)]
    [InlineData("SQRT[3 ** 2 + 4 ** 2]", 5)]
    [InlineData("1.0000001 EQ 1", 1)]
    [InlineData("- [2 + 1] * 2", -6)]
    public void Expressions_follow_linuxcnc_rules(string expression, double expected) =>
        Assert.Equal(expected, Value(expression), 6);

    [Fact]
    public void Letters_case_and_blanks_do_not_matter()
    {
        var path = Clean("g 2 1 g 9 0\n g0 x 1 0 . 5 y - 3 z 5 (to the start) ; and on\n#<My Width> = 1 2\ng1 z-1 f 1 00\nx#<mywidth>");
        At(12, -3, -1, path.Moves[^1].End);
    }

    [Fact]
    public void Parameters_change_after_the_whole_line_is_read()
    {
        var path = Clean("#3=15 #3=6 G0 Z5\nG0 X0 Y0\n#3=20 G0 X#3\nG0 Y#3");
        At(6, 20, 5, path.Moves[^1].End);
    }

    [Fact]
    public void A_parameter_can_point_to_another_one() =>
        Assert.Equal(33, Value("##2", "#7 = 33\n#2 = 7"));

    [Fact]
    public void A_local_name_without_a_value_is_an_error_a_global_one_is_zero()
    {
        Assert.Contains("#<depth> has no value", Errors("G0 X#<depth>"));
        Assert.Equal(1, Value("#<_depth> + 1 - EXISTS[#<depth>]"));
        Assert.Equal(1, Value("EXISTS[#<depth>]", "#<depth> = 3"));
        Assert.Equal(1, Value("EXISTS[#7]")); // a number is there, with a value or not
        Assert.Equal(0, Value("EXISTS[#9999]"));
    }

    [Fact]
    public void Subroutine_gets_values_and_gives_one_back()
    {
        var path = Clean("""
            o<area> sub
              #<sum> = [#1 * #2]
            o<area> endsub [#<sum> + 1]
            #1 = 7
            o<area> call [4] [5]
            G0 X#<_value> Y#1 Z#<_value_returned>
            M2
            G0 X999
            """);
        At(21, 7, 1, path.Moves[^1].End);
    }

    [Fact]
    public void Values_that_are_not_given_are_those_of_the_caller()
    {
        var path = Clean("o100 sub\nG0 X#1 Y#2\no100 endsub\n#1=1 #2=2\nG0 Z5\no100 call [9]");
        At(9, 2, 5, path.Moves[^1].End);
    }

    [Fact]
    public void If_elseif_else()
    {
        const string sub = """
            o1 sub
            o10 if [#1 LT 0]
              G0 X-10
            o10 elseif [#1 EQ 0]
              G0 X20
            o10 else
              G0 X30
            o10 endif
            o1 endsub
            G0 Z5
            """;
        Assert.Equal(-10, Clean(sub + "\no1 call [-1]").Moves[^1].End.X);
        Assert.Equal(20, Clean(sub + "\no1 call [0]").Moves[^1].End.X);
        Assert.Equal(30, Clean(sub + "\no1 call [1]").Moves[^1].End.X);
    }

    [Theory]
    [InlineData("#1=0\no1 while [#1 LT 3]\n#1=[#1+1]\nG0 X#1\no1 endwhile", 3)]
    [InlineData("#1=5\no1 while [#1 LT 3]\nG0 X#1\no1 endwhile", 0)]
    [InlineData("#1=5\no1 do\nG0 X#1\n#1=[#1+1]\no1 while [#1 LT 3]", 1)] // at least once
    [InlineData("o1 repeat [4]\nG91 G0 X1\no1 endrepeat", 4)]
    [InlineData("o1 repeat [0]\nG91 G0 X1\no1 endrepeat", 0)]
    [InlineData("#1=0\no1 while [1]\n#1=[#1+1]\no2 if [#1 GT 4]\no1 break\no2 endif\nG0 X#1\no1 endwhile", 4)]
    [InlineData("#1=0\no1 repeat [5]\n#1=[#1+1]\no2 if [#1 EQ 2]\no1 continue\no2 endif\nG0 X#1\no1 endrepeat", 4)]
    [InlineData("o1 repeat [2]\no2 repeat [3]\nG91 G0 X1\no2 endrepeat\no1 endrepeat", 6)]
    public void Loops(string program, int moves) =>
        Assert.Equal(moves, Clean("G0 Z5\n" + program).Moves.Count(m => m.End.X != m.Start.X));

    [Fact]
    public void Subroutine_number_can_be_worked_out()
    {
        var path = Clean("o101 sub\nG0 X1\no101 endsub\no102 sub\nG0 X2\no102 endsub\n#5=2\nG0 Z5\no[#5 + 100] call");
        Assert.Equal(2, path.Moves[^1].End.X);
    }

    [Fact]
    public void Return_leaves_the_subroutine_early()
    {
        var path = Clean("o1 sub\nG0 X1\no2 if [#1 GT 0]\no1 return [5]\no2 endif\nG0 X2\no1 endsub\nG0 Z5\no1 call [1]\nG0 Y#<_value>");
        At(1, 5, 5, path.Moves[^1].End);
    }

    [Fact]
    public void Recursion_works_and_ten_levels_are_the_limit()
    {
        const string sub = "o1 sub\nG91 G0 X1\no2 if [#1 GT 1]\no1 call [#1 - 1]\no2 endif\no1 endsub\nG0 Z5\n";
        Assert.Equal(6, Clean(sub + "o1 call [6]").Moves[^1].End.X);
        Assert.Contains("more than 10 deep", Errors(sub + "o1 call [40]"));
    }

    [Fact]
    public void Subroutine_from_a_file()
    {
        var options = new InterpreterOptions
        {
            NamedSubprogramSource = name => name == "slot" ? ("o<slot> sub\nG0 X#1\nG0 Y#2\no<slot> endsub\nM2\n", "slot.ngc") : null,
        };
        var path = Clean("G0 Z5\no<Slot> call [3] [4]\no<slot> call [5] [6]\nG0 Z9", options);
        At(5, 6, 9, path.Moves[^1].End);
        Assert.Equal([1, 1, 2, 2], path.Moves.Where(m => m.Start.Z == m.End.Z).Select(m => m.Line)); // shown on the calling line
        Assert.Contains("missing.ngc", string.Join("\n", Run("o<missing> call", options).Diagnostics.Select(d => d.Message)));
    }

    [Fact]
    public void Fanuc_style_subprograms()
    {
        var path = Clean("O1 (main)\n#1=5\nG0 Z5\nG91\nM98 P100 L3\nM98 P100 L0\nG90 G0 Y#1\nM30\nO100\nG0 X10\n#1=[#1+1]\nM99");
        At(30, 8, 5, path.Moves[^1].End);
    }

    [Theory]
    [InlineData("o1 while [1]\nG0 X1", "is not closed")]
    [InlineData("o1 endif", "without its o1 if")]
    [InlineData("o1 break", "not in a loop")]
    [InlineData("o1 if [1] G0 X1", "end of the line")]
    [InlineData("o1 wend", "is expected after the O-word")]
    [InlineData("G0 X[1 + ]", "A value is expected")]
    [InlineData("G0 X1 (open", "not closed")]
    [InlineData("#1 = 2 + 3", "A letter is expected")]
    [InlineData("G0 X[1 / 0]", "Division by zero")]
    [InlineData("G68 X0 Y0 R30", "not a LinuxCNC code")]
    [InlineData("G0 G1 X5 F100", "same group")]
    [InlineData("X10", "without a motion code")]
    [InlineData("G80 X10", "G80 with X")]
    [InlineData("M72", "M72 without")]
    [InlineData("o5 return", "outside of a subroutine")]
    [InlineData("G4", "needs P")]
    public void Errors_that_linuxcnc_stops_at(string program, string message) => Assert.Contains(message, Errors(program));

    [Fact]
    public void Wrong_condition_does_not_loop_for_ever()
    {
        var path = Run("o1 while [#<no> LT 3]\nG0 X1\no1 endwhile\no2 do\nG0 X2\no2 while [#<no> LT 3]\nG0 X3");
        Assert.Equal(3, path.Moves[^1].End.X);
        Assert.Equal(2, path.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error));
    }

    [Fact]
    public void Blocks_that_cross_do_not_stop_the_simulation() =>
        Assert.Equal(1, Run("G0 Z5\no2 if [0]\no4 repeat [2]\no2 endif\nG0 X1\no4 endrepeat").Moves[^1].End.X);

    [Fact]
    public void Text_after_the_second_percent_is_not_read() =>
        Assert.Equal(10, Clean("%\nG21 G90\nG0 X10\n%\nwhat is this?\nG0 X20").Moves[^1].End.X);

    [Fact]
    public void Drilling_cycle_with_g91_repeats()
    {
        // R from the tool, Z from R: two holes from (1, 2), each 4 / 5 further.
        var path = Clean("G90 G0 X1 Y2 Z3\nF100\nG91 G81 G98 X4 Y5 Z-0.6 R1.8 L2\nG80");
        var holes = path.Moves.Where(m => !m.IsRapid).ToList();
        Assert.Equal(2, holes.Count);
        At(5, 7, 4.8, holes[0].Start);
        At(5, 7, 4.2, holes[0].End);
        At(9, 12, 4.2, holes[1].End);
        Assert.Equal(4.8, path.Moves[^1].End.Z, 4); // R is above the level the cycle began at
    }

    [Fact]
    public void Without_g98_or_g99_a_cycle_goes_back_to_r()
    {
        const string holes = "G0 X0 Y0 Z20\nF100\nG81 X10 Z-5 R2\nX20\nG80";
        var path = Clean(holes);
        Assert.Equal(2, path.Moves[^1].End.Z);
        Assert.Contains(path.Diagnostics, d => d.Line == 2 && d.Kind == DiagnosticKind.Assumption && d.Message.Contains("G99 is assumed"));
        var given = Clean("G98\n" + holes);
        Assert.Equal(20, given.Moves[^1].End.Z);
        Assert.DoesNotContain(given.Diagnostics, d => d.Message.Contains("G99 is assumed"));
    }

    [Fact]
    public void G98_after_g99_goes_up_on_the_way_to_the_next_hole()
    {
        var path = Clean("G0 X0 Y0 Z20\nF100\nG99 G81 X10 Z-5 R2\nG98 X30\nG80");
        var way = path.Moves.Where(m => m.Line == 3).ToList();
        At(30, 0, 20, way[0].End);
        At(30, 0, 2, way[1].End);
    }

    [Fact]
    public void With_g91_and_g99_r_counts_from_where_the_cycles_began()
    {
        var path = Clean("G90 G0 X0 Y0 Z10\nF100\nG91 G99 G81 X5 Z-3 R-8\nX5 Z-3 R-8\nG80");
        Assert.Equal([-1, -1], path.Moves.Where(m => !m.IsRapid).Select(m => m.End.Z)); // both from Z10
    }

    [Fact]
    public void Cycle_values_stay_until_another_code()
    {
        var path = Clean("G0 X0 Y0 Z20\nF100\nG99 G81 X10 Y0 Z-5 R2\nX20\nX30 Z-8\nG98 X40\nG80");
        Assert.Equal([-5, -5, -8, -8], path.Moves.Where(m => !m.IsRapid).Select(m => m.End.Z));
        Assert.Equal(20, path.Moves[^1].End.Z);
        Assert.Contains("needs Z", Errors("F100\nG0 Z20\nG81 X1 Z-5 R2\nG82 X2 R2 P1"));
    }

    [Fact]
    public void Peck_drilling_stops_a_quarter_millimetre_above_the_last_depth()
    {
        var path = Clean("G0 Z5\nF100\nG83 X0 Y0 Z-6 R1 Q4");
        Assert.Contains(path.Moves, m => m.IsRapid && Math.Abs(m.End.Z - (-3 + 0.254)) < 1e-9);
    }

    [Fact]
    public void Rigid_tapping_goes_in_and_out_with_the_pitch()
    {
        var path = Clean("S500 M3\nG0 X5 Y5 Z4\nG33.1 Z-10 K1.25\nG0 X0");
        var tap = path.Moves.Where(m => !m.IsRapid).ToList();
        Assert.Equal([-10, 4], tap.Select(m => m.End.Z));
        Assert.All(tap, m => Assert.Equal(625, m.Feed, 6));
        At(0, 5, 4, path.Moves[^1].End);
    }

    [Fact]
    public void Arc_with_turns()
    {
        var path = Clean("G0 X10 Y0 Z0\nG3 X-10 Y0 Z-5 I-10 J0 P3 F200");
        var arcs = path.Moves.Where(m => m.IsArc).ToList();
        Assert.Equal(3, arcs.Count); // two whole turns and a half
        Assert.Equal(5 * Math.PI, arcs.Sum(m => Math.Abs(ArcMath.Sweep(m))), 6);
        Assert.Equal(-2, arcs[0].End.Z, 6);
        At(-10, 0, -5, arcs[^1].End);
    }

    [Fact]
    public void Cubic_spline_and_the_one_that_goes_on_from_it()
    {
        var path = Clean("G0 X0 Y0 Z0\nG5 I0 J10 P0 Q-10 X20 Y20 F500\nG5 P0 Q10 X40 Y0");
        Assert.True(path.Moves.Count > 20);
        // Half way of a cubic: (start + 3 first + 3 second + end) / 8.
        Assert.Contains(path.Moves, m => Math.Abs(m.End.X - 10) < 1e-6 && Math.Abs(m.End.Y - 10) < 1e-6);
        Assert.Contains(path.Moves, m => Math.Abs(m.End.X - 30) < 1e-6 && Math.Abs(m.End.Y - 17.5) < 1e-6);
        At(40, 0, 0, path.Moves[^1].End);
        Assert.Contains("needs I and J", Errors("F100\nG0 X0\nG5 P1 Q1 X5 Y5"));
    }

    [Fact]
    public void Quadratic_spline()
    {
        var path = Clean("G0 X-2 Y4 Z0\nF500\nG5.1 X2 I2 J-8");
        // The parabola Y = X²
        Assert.All(path.Moves.Where(m => !m.IsRapid), m => Assert.Equal(m.End.X * m.End.X, m.End.Y, 6));
    }

    [Fact]
    public void Nurbs_quarter_circle()
    {
        double w = Math.Sqrt(0.5);
        var path = Clean(FormattableString.Invariant($"G0 X10 Y0 Z0\nF500\nG5.2 P1 L3\nX10 Y10 P{w:0.###############}\nX0 Y10 P1\nG5.3\nG1 X-5"));
        var curve = path.Moves.Where(m => !m.IsRapid).ToList();
        Assert.All(curve[..^1], m => Assert.Equal(10, Math.Sqrt(m.End.X * m.End.X + m.End.Y * m.End.Y), 5));
        At(-5, 10, 0, curve[^1].End);
    }

    [Fact]
    public void Polar_coordinates()
    {
        var path = Clean("G0 Z5\nG0 @10 ^30\nG1 ^90 F100\nG91 @5 ^90");
        At(0, 10, 5, path.Moves[^2].End);
        At(-15, 0, 5, path.Moves[^1].End);
    }

    [Fact]
    public void Polar_repeats_of_a_cycle_go_round_the_circle()
    {
        var path = Clean("G90 G0 X10 Y0 Z5\nF100\nG91 G98 G81 ^90 Z-3 R-3 L3\nG80");
        var holes = path.Moves.Where(m => !m.IsRapid).ToList();
        Assert.Equal(3, holes.Count);
        At(0, 10, -1, holes[0].End);
        At(-10, 0, -1, holes[1].End);
        At(0, -10, -1, holes[2].End);
    }

    [Fact]
    public void G92_and_what_cancels_it()
    {
        var path = Clean("G0 X10 Y10 Z5\nG92 X0 Y0\nG0 X5\nG92.2\nG0 Y20\nG92.3\nG0 Y0\nG92.1\nG0 X0 Y0\nG0 X#5211 Y[#5210 + 1]");
        Assert.Equal([15, 15, 15, 0], path.Moves.Skip(1).Take(4).Select(m => Math.Round(m.End.X, 6)));
        Assert.Equal([10, 20, 10, 0], path.Moves.Skip(1).Take(4).Select(m => Math.Round(m.End.Y, 6)));
        At(0, 1, 5, path.Moves[^1].End);
    }

    [Fact]
    public void Coordinate_systems_with_rotation()
    {
        var path = Clean("G10 L2 P2 X100 Y50 R90\nG0 X10 Y0 Z5\nG55 G0 X10 Y0\nG54");
        At(100, 60, 5, path.Moves[^1].End);
        var set = Clean("G10 L2 P9 X20\nG59.3 G0 X1 Z5\nG0 Y#5381\nG0 Y[#5220]");
        At(21, 9, 5, set.Moves[^1].End);
    }

    [Fact]
    public void G10_l20_puts_the_tool_at_the_coordinates_given()
    {
        var path = Clean("G10 L2 P2 X100 R90\nG55 G0 X10 Y0 Z5\nG10 L20 P0 X0 Y0\nG0 X5 Y0\nG0 Z#5241");
        // Turned by 90°: the tool was at (100, 10); 5 along the turned X from there.
        At(100, 15, 100, path.Moves[^1].End);
    }

    [Fact]
    public void G52_shifts_in_the_registers_of_g92()
    {
        var path = Clean("G0 X0 Y0 Z5\nG52 X10 Y20\nG0 X1 Y1\nG52 X0\nG0 X1\nG92.1\nG0 X1 Y1");
        At(11, 21, 5, path.Moves[^3].End);
        At(1, 21, 5, path.Moves[^2].End);
        At(1, 1, 5, path.Moves[^1].End);
    }

    [Fact]
    public void Tips_come_from_its_table()
    {
        var table = CodeReference.For(Dialect.LinuxCncNgc, wire: false);
        Assert.Contains("Cubic spline", table["G5"].English);
        Assert.Contains("Nine coordinate systems", table["G59.1"].English);
        Assert.Contains("inverse time", table["G93"].English);
        Assert.Contains("Keep and bring back", table["M72"].English);
    }

    [Fact]
    public void Stored_position_of_g28()
    {
        var path = Clean("G0 X50 Y60 Z70\nG28.1\nG0 X0 Y0 Z5\nG28 Z10\nG28");
        At(0, 0, 70, path.Moves[^2].End);
        At(50, 60, 70, path.Moves[^1].End);
    }

    [Fact]
    public void State_kept_and_brought_back()
    {
        var path = Clean("o1 sub\nM73\nG20 G91 G54\nG0 X1\no1 endsub\nG21 G90 G0 X10 Z5\no1 call\nG0 X5\nM70 G91\nG0 X5\nM72\nG0 X5");
        Assert.Equal([10, 35.4, 5, 10, 5], path.Moves.Select(m => m.End.X));
    }

    [Fact]
    public void Compensation_with_the_diameter_or_a_tool_of_the_table()
    {
        static double Y(string code) => Clean($"G10 L1 P3 R4\nG0 X-20 Y-20 Z0\n{code}\nG1 X0 Y0 F100\nX50\nG40 G1 Y30").Moves
            .Where(m => m.Start.Y == m.End.Y && !m.IsRapid).Select(m => m.Start.Y).First();
        Assert.Equal(3, Y("G41.1 D6"), 6);
        Assert.Equal(-3, Y("G42.1 D6"), 6);
        Assert.Equal(4, Y("G41 D3"), 6);
        Assert.Equal(4, Y("T3 M6\nG0 Z0\nG41"), 6);
        Assert.Contains("on already", Errors("G41.1 D6\nG42.1 D6"));
        Assert.Equal(-3, Y("G41.1 D-6"), 6); // below zero: the other side
        Assert.Equal(3, Y("G42.1 D-6"), 6);
    }

    /// <summary>The rest of LinuxCNC's compensation is in tests/programs/linuxcnc/compensation.ngc, checked with its own interpreter.</summary>
    [Fact]
    public void Entry_move_goes_to_its_own_side_and_has_to_be_longer_than_the_radius()
    {
        var path = Clean("G0 X-20 Y0 Z0\nG41.1 D6 G1 X0 Y0 F100\nX50\nG40 G0 Y30\nG0 X0 Y-20\nG41.1 D6 G1 X0 Y0\nX50");
        At(0, 3, 0, path.Moves.First(m => m.Line == 1).End);
        Assert.DoesNotContain(path.Moves, m => m.Line == 1 && m.IsArc);
        var round = Assert.Single(path.Moves, m => m.Source == MoveSource.CornerArc && m.Line == 5);
        At(-3, 0, 0, round.Start);
        At(0, 3, 0, round.End);
        Assert.Contains("entry move", Errors("G0 X-3 Y0 Z0\nG41.1 D6 G1 X0 Y0 F100\nX50"));
        Assert.DoesNotContain("entry move", Errors("G0 X-3.1 Y0 Z0\nG41.1 D6 G1 X0 Y0 F100\nX50"));
    }

    [Fact]
    public void Probing_does_not_cut_and_gives_the_end_point()
    {
        var path = Run("G0 X0 Y0 Z5\nG38.2 Z-20 F50\nG10 L20 P1 Z0\nG0 Z5\nG0 X#5063 Y#5070");
        Assert.True(path.Moves[1].NotCutting);
        At(-20, 1, -15, path.Moves[^1].End);
        var warning = Assert.Single(path.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
        Assert.Contains("#5063 is where the probe changed", warning.Message);
    }

    [Theory]
    [InlineData("G38.2", false)] // they stop the program when the probe does not touch: what follows has 1
    [InlineData("G38.4", false)]
    [InlineData("G38.3", true)]
    [InlineData("G38.5", true)]
    public void Whether_a_probing_move_worked_is_only_known_when_it_stops_the_program(string code, bool unknown)
    {
        var path = Run($"G0 X0 Y0 Z5\n{code} Z-20 F50\nG0 Z5\nG0 X#5070");
        Assert.Equal(1, path.Moves[^1].End.X, 6);
        Assert.Equal(unknown, path.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("both are possible")));
    }

    /// <summary>
    /// The M codes of the LinuxCNC 2.9 M-code page, written down here on their own: the program reads its table in docs/controls,
    /// and a code that is missing there was an error in a right program.
    /// </summary>
    [Theory]
    [InlineData("0 1 2 3 4 5 6 7 8 9 19 30 48 49 50 51 52 53 60 61 62 63 64 65 66 67 68 70 71 72 73 98 99 100 142 199")]
    public void Every_M_code_of_its_list_is_known(string codes)
    {
        foreach (string code in codes.Split(' '))
        {
            var path = Run($"G0 X0 Y0 Z5\nS500 T1\nM{code} P0 Q0\nG0 X1");
            Assert.DoesNotContain(path.Diagnostics, d => d.Message.Contains("does not exist"));
            var known = CodeReference.For(Dialect.LinuxCncNgc, wire: false);
            Assert.True(known.ContainsKey($"M{code}") || int.Parse(code) >= 100, $"M{code}");
        }
    }

    [Fact]
    public void Coolant_codes_are_no_errors() => Assert.Equal(3, Clean("G21 G90\nG0 X0 Y0 Z5\nM3 S900\nM7\nM8\nG0 X4\nM9\nM5\nG0 Z9").Moves.Count);

    [Fact]
    public void Dwell_is_in_seconds()
    {
        Assert.Equal(1.5, Clean("G0 X1 Y0 Z5\nF100\nG82 X1 Y0 Z-1 R1 P1.5").PauseBefore(3));
        Assert.Equal(2, Clean("G0 X1 Z5\nG4 P2").PauseBefore(1));
    }

    [Fact]
    public void Radius_differences_are_measured_against_the_radius()
    {
        Clean("G0 X100 Y0 Z0\nG3 X0 Y100.05 I-100 J0 F100"); // 0.05 of 100 mm: within 0.1 %
        Assert.Contains("not on the circle", Errors("G0 X10 Y0 Z0\nG3 X0 Y10.05 I-10 J0 F100"));
    }

    [Theory]
    [InlineData("o100 sub\no100 endsub")]
    [InlineData("N10 O<drill> call [5]")]
    [InlineData("  o[#1+2] while [#3 LT 4]")]
    [InlineData("#<depth> = -5")]
    [InlineData("G17 G64 P0.01")]
    [InlineData("G33.1 Z-5 K1")]
    [InlineData("G59.2")]
    public void Found_from_the_program(string program) =>
        Assert.Same(Dialect.LinuxCncNgc, Dialect.Detect(program.Split('\n')));

    [Theory]
    [InlineData("O100\nG0 X1\nM99")]
    [InlineData("(o100 call)\n#1=[#2+3]\nG64\nG59")]
    [InlineData("O1234 (DOWEL #<2>)")]
    [InlineData("O100 (WHILE)")]
    public void Not_found_in_other_programs(string program) =>
        Assert.NotSame(Dialect.LinuxCncNgc, Dialect.Detect(program.Split('\n')));
}
