using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Where Fanuc and Haas read the same words differently, by the dialect chosen or found.</summary>
public class FanucHaasTests
{
    private static Toolpath Run(Dialect dialect, params string[] lines) =>
        Interpreter.Run(string.Join("\n", lines), new InterpreterOptions { Dialect = dialect, Machine = MachineKind.Mill });

    private static int HolesToBottom(Toolpath tp, double bottom) =>
        tp.Moves.Count(m => m.Kind == MoveKind.Linear && Math.Abs(m.End.Z - bottom) < 1e-9 && m.End.Z < m.Start.Z);

    private static int BackToR(Toolpath tp, int line) =>
        tp.Moves.Count(m => m.Line == line && m.Kind == MoveKind.Rapid && m.End.Z > m.Start.Z && Math.Abs(m.End.Z - 2) < 1e-9);

    private static readonly string[] G73
        = ["G90 G17 G21", "G0 X0 Y0 Z10", "G98 G73 X0 Y0 Z-12 R2 Q2 K6 F200", "G80", "M30"];

    [Fact]
    public void A_haas_code_makes_the_program_haas()
    {
        Assert.Same(Dialect.Haas, Dialect.Detect(["G90 G154 P3", "G0 X0 Y0", "M30"]));
        Assert.Same(Dialect.Haas, Dialect.Detect(["G0 X0 Y0", "M97 P100", "M30", "N100 G1 X1 F100", "M99"]));
        Assert.Same(Dialect.Generic, Dialect.Detect(["(G154 IN A COMMENT)", "G0 X0 Y0", "M30"]));
        var tp = Interpreter.Run("G187 P2\nG0 X0 Y0\nM30");
        Assert.Same(Dialect.Haas, tp.Dialect);
        Assert.Contains(tp.Diagnostics, d => d.Message == "Read as Haas.");
    }

    [Fact]
    public void G73_K_is_a_repeat_count_on_fanuc_and_the_full_retract_on_haas()
    {
        var fanuc = Run(Dialect.Fanuc, G73);
        Assert.Equal(6, HolesToBottom(fanuc, -12)); // K6: the same hole six times
        Assert.Equal(0, BackToR(fanuc, 2));

        var haas = Run(Dialect.Haas, G73);
        Assert.Equal(1, HolesToBottom(haas, -12));
        Assert.Equal(2, BackToR(haas, 2));

        // Found from the program: no Haas code here, so G90 decides (as before) with a message.
        var auto = Interpreter.Run(string.Join("\n", G73));
        Assert.Equal(1, HolesToBottom(auto, -12));
        Assert.Contains(auto.Diagnostics, d => d.Message.Contains("choose the control"));
    }

    [Fact]
    public void G04_P_with_a_point_is_an_alarm_on_fanuc_and_seconds_on_haas()
    {
        string[] program = ["G90 G21", "G0 X0 Y0 Z5", "G04 P1.5", "M30"];
        Assert.Contains(Run(Dialect.Fanuc, program).Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("PS0007"));
        var haas = Run(Dialect.Haas, program);
        Assert.DoesNotContain(haas.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(1.5, haas.Statistics.EstimatedTime.TotalSeconds - Run(Dialect.Haas, "G90 G21", "G0 X0 Y0 Z5", "M30").Statistics.EstimatedTime.TotalSeconds, 6);
    }

    [Fact]
    public void Haas_codes_stop_a_fanuc_and_M97_is_no_call_there()
    {
        var tp = Run(Dialect.Fanuc, "G90 G21", "G0 X0 Y0 Z5", "G154 P2 G0 X50", "M97 P100", "M30", "N100 G0 X70", "M99");
        Assert.Contains(tp.Diagnostics, d => d.Line == 2 && d.Severity == DiagnosticSeverity.Error && d.Message.Contains("PS0010"));
        Assert.DoesNotContain(tp.Moves, m => m.Line == 2); // the block is left out
        Assert.Contains(tp.Diagnostics, d => d.Line == 3 && d.Message.Contains("M97"));
        Assert.DoesNotContain(tp.Moves, m => m.Line == 5);

        var haas = Run(Dialect.Haas, "G90 G21", "G0 X0 Y0 Z5", "M97 P100", "M30", "N100 G0 X70", "M99");
        Assert.Contains(haas.Moves, m => m.Line == 4 && Math.Abs(m.End.X - 70) < 1e-9);
    }

    [Fact]
    public void Tips_follow_the_control()
    {
        Assert.Contains("Setting 22", CodeReference.For(Dialect.Haas, wire: false)["G73"].English);
        Assert.Contains("No. 5114", CodeReference.For(Dialect.Fanuc, wire: false)["G73"].English);
        Assert.False(CodeReference.For(Dialect.Fanuc, wire: false).ContainsKey("G154"));
        Assert.Contains("Pecking by Q", CodeReference.For(Dialect.FanucIncrementNumbers, wire: false)["G83"].English);
    }

    // Haas Mill Operator's Manual, NGC, 96-8210 rev. U (December 2024).

    [Fact]
    public void Haas_G92_sets_the_G52_shift_to_zero()
    {
        // p. 343: "All of the G52 values will be set to zero (0) by a G92", with Setting 33 FANUC or HAAS.
        string[] program = ["G90 G21", "G0 X0 Y0 Z5", "G52 X100", "G0 X10", "G92 X0", "G52 X0", "G0 X5", "M30"];
        var haas = Run(Dialect.Haas, program);
        Assert.Equal(110, haas.Moves.Single(m => m.Line == 3).End.X, 9);
        Assert.Equal(115, haas.Moves.Single(m => m.Line == 6).End.X, 9); // the later G52 X0 has nothing left to cancel
        Assert.Contains(haas.Diagnostics, d => d.Line == 4 && d.Message.Contains("G52 shift to zero"));

        // B-64604EN/01, 7.3: on Fanuc it cancels the local system of the axes that it names.
        var fanuc = Run(Dialect.Fanuc, program);
        Assert.Equal(115, fanuc.Moves.Single(m => m.Line == 6).End.X, 9);
    }

    [Fact]
    public void G60_ends_at_the_point_with_a_note()
    {
        // p. 344: positions from the positive direction, past the point by Setting 35; non-modal.
        var tp = Run(Dialect.Haas, "G90 G21", "G0 X0 Y0 Z5", "G60 G0 X20 Y10", "X30", "M30");
        Assert.DoesNotContain(tp.Diagnostics, d => d.Message.Contains("Unknown G-code"));
        Assert.Contains(tp.Diagnostics, d => d.Line == 2 && d.Severity == DiagnosticSeverity.Info && d.Message.Contains("G60"));
        Assert.True(tp.Moves.Single(m => m.Line == 2).End.ApproximatelyEquals(new Vec3(20, 10, 5)));
        Assert.Equal(30, tp.Moves.Single(m => m.Line == 3).End.X, 9);
    }

    [Fact]
    public void Haas_compensation_works_in_G17_only()
    {
        // p. 200: "Cutter compensation is limited to compensation in only the X-Y plane."
        string[] program = ["G90 G21", "G0 X0 Y0 Z5", "G10 L12 P1 R3", "G18", "G41 D1 G1 X10 Z0 F100", "G40 G1 X20", "G17", "M30"];
        Assert.Contains(Run(Dialect.Haas, program).Diagnostics,
            d => d.Line == 4 && d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("XY plane (G17) only"));
        Assert.DoesNotContain(Run(Dialect.Fanuc, program).Diagnostics, d => d.Message.Contains("XY plane (G17) only"));
    }

    [Fact]
    public void Haas_program_may_not_end_with_compensation_on()
    {
        // p. 200: "You may not end a program (M30, M00, M01, or M02) with cutter compensation active."
        string[] program = ["G90 G21", "G0 X-10 Y0 Z5", "G10 L12 P1 R3", "G41 D1 G1 X0 F100", "X20", "M30"];
        Assert.Contains(Run(Dialect.Haas, program).Diagnostics,
            d => d.Line == 5 && d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("cutter compensation on"));
        Assert.DoesNotContain(Run(Dialect.Fanuc, program).Diagnostics, d => d.Message.Contains("cutter compensation on"));

        string[] cancelled = ["G90 G21", "G0 X-10 Y0 Z5", "G10 L12 P1 R3", "G41 D1 G1 X0 F100", "X20", "G40 G0 X30 M30"];
        Assert.DoesNotContain(Run(Dialect.Haas, cancelled).Diagnostics, d => d.Message.Contains("cutter compensation on"));
    }

    [Fact]
    public void Haas_setting_40_reads_G10_L12_as_a_diameter_when_chosen()
    {
        // p. 199, 319, 455: with Setting 40 DIAMETER the offset is a diameter and the shift is half of it.
        string[] program = ["G90 G17 G21", "G0 X-20 Y-20 Z5", "G10 L12 P1 R10.", "G41 D1 G1 X0 Y0 F500", "Y30", "G40 G1 X-20 Y40", "M30"];
        static double SideX(Toolpath tp) => tp.Moves.First(m => m.Line == 4).End.X;

        Assert.Equal(-10, SideX(Run(Dialect.Haas, program)), 6); // radius (Setting 40 RADIUS), as before
        var diameter = Interpreter.Run(string.Join("\n", program),
            new InterpreterOptions { Dialect = Dialect.Haas, Machine = MachineKind.Mill, HaasDiameterOffsets = true });
        Assert.Equal(-5, SideX(diameter), 6);
        Assert.Contains(diameter.Diagnostics, d => d.Message.Contains("Setting 40 DIAMETER"));

        // Fanuc offsets are radii whatever is chosen for Haas.
        var fanuc = Interpreter.Run(string.Join("\n", program),
            new InterpreterOptions { Dialect = Dialect.Fanuc, Machine = MachineKind.Mill, HaasDiameterOffsets = true });
        Assert.Equal(-10, SideX(fanuc), 6);
    }

    [Fact]
    public void Units_switched_during_the_program_or_mixed_with_moves_get_a_warning()
    {
        // B-64604EN §8.2: G20 / G21 in a block of their own, never switched during a program.
        var clean = Interpreter.Run("G21 G17 G90\nG0 X10. Y0\nM30");
        Assert.DoesNotContain(clean.Diagnostics, d => d.Message.Contains("G20 / G21", StringComparison.Ordinal));

        var switched = Interpreter.Run("G21\nG0 X10. Y0\nG20\nG0 X1.\nM30");
        Assert.Contains(switched.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Line == 2 && d.Message.Contains("during the program", StringComparison.Ordinal));

        var mixed = Interpreter.Run("G21 G0 X10. Y0\nM30");
        Assert.Contains(mixed.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("block of their own", StringComparison.Ordinal));
    }

    [Fact]
    public void Numbers_without_a_point_follow_the_decimal_notation()
    {
        // B-64604EN §8.3: standard notation (DPI = 0) X1000 = 1 mm, calculator type 1000 mm; a point always counts.
        var standard = Interpreter.Run("G21\nG0 X1000 Y2.5\nM30", new InterpreterOptions { Dialect = Dialect.FanucIncrementNumbers });
        Assert.Equal(1, standard.Moves[^1].End.X, 9);
        Assert.Equal(2.5, standard.Moves[^1].End.Y, 9);
        var calculator = Interpreter.Run("G21\nG0 X1000 Y2.5\nM30", new InterpreterOptions { Dialect = Dialect.Fanuc });
        Assert.Equal(1000, calculator.Moves[^1].End.X, 9);
    }

    [Fact]
    public void G10_L2_adds_in_G91_and_G92_shifts_every_work_offset()
    {
        // B-64604EN §7.2: G10 L2 Pp, in G91 added to the offset; G92 shifts all workpiece coordinate systems.
        var tp = Interpreter.Run(string.Join("\n",
            "G21 G90",
            "G10 L2 P1 X0 Y0 Z0",
            "G10 L2 P2 X100. Y0 Z0",
            "G91 G10 L2 P2 X20.",
            "G90 G55 G0 X0 Y0",
            "G54 G0 X0 Y0",
            "G92 X10. Y0",
            "G0 X0 Y0",
            "G55 G0 X0 Y0",
            "M30"));
        Assert.Equal(120, tp.Moves.Single(m => m.Line == 4).End.X, 9);  // G55 = 100 + 20
        Assert.Equal(-10, tp.Moves.Single(m => m.Line == 7).End.X, 9);  // G92 X10 at X0: G54's zero moves to −10
        Assert.Equal(110, tp.Moves.Single(m => m.Line == 8).End.X, 9);  // and G55's by the same amount
    }

    [Fact]
    public void Macro_arguments_without_a_point_count_in_increments_in_standard_notation()
    {
        // B-64604EN §16: an argument without a point is in the least input increment of its address.
        string program = string.Join("\n", "G21", "G65 P9010 X25 D3", "M30", "O9010", "G0 X#24 Y#7", "M99");
        var standard = Interpreter.Run(program, new InterpreterOptions { Dialect = Dialect.FanucIncrementNumbers });
        Assert.Equal(0.025, standard.Moves[^1].End.X, 9);
        Assert.Equal(3, standard.Moves[^1].End.Y, 9); // D is whole (#7 = 3); a variable's value is in mm (§8.3, example 2)
        var calculator = Interpreter.Run(program, new InterpreterOptions { Dialect = Dialect.Fanuc });
        Assert.Equal(25, calculator.Moves[^1].End.X, 9);
    }
}
