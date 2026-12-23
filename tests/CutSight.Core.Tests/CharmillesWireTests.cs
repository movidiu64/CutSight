using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// Charmilles Robofil wire programs, ISO (manual 4 939 420/F): invented parts in the layout of
/// the programs the machine ran (origin, offset, G38 D, contour, M01, back to the origin, G40 G39).
/// </summary>
public class CharmillesWireTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    /// <summary>Read as Charmilles (a short program without G38 / G39 is not found as one).</summary>
    private static Toolpath RunCharmilles(params string[] lines) =>
        Interpreter.Run(string.Join("\n", lines), new InterpreterOptions { Dialect = Dialect.CharmillesRobofil });

    // A small part with a fillet, written with decimal points; the file ends in NUL padding.
    private static readonly string[] Part =
    [
        "% (MEM:TEST01.ISO)",
        "(TEST PART)",
        "G92X0.000Y0.000",
        "G42",
        "G38D0",
        "G01X0.000Y5.000",
        "G01X3.000Y5.000",
        "G03X4.000Y6.000I3.000J6.000",
        "G01X4.000Y9.000",
        "M01",
        "G00X0.000Y5.000",
        "G00X0.000Y0.000",
        "G40G39",
        "M02\0\0\0\0\0\0\0\0",
    ];

    // The same part without points: 3 decimals understood.
    private static readonly string[] PartWithoutPoints =
    [
        "%(TEST02)",
        "N0G92X0Y0",
        "N0G42",
        "N0G38D0",
        "N0G01X0Y5000",
        "N0X3000Y5000",
        "N0G03X4000Y6000I3000J6000",
        "N0G01X4000Y9000",
        "N0G00X0Y5000",
        "N0X0Y0",
        "N0G40",
        "N0G39",
        "N0M02",
    ];

    [Fact]
    public void A_Charmilles_program_is_found_and_read_as_wire()
    {
        Assert.Same(Dialect.CharmillesRobofil, Dialect.Detect(Part));
        Assert.Same(Dialect.CharmillesRobofil, Dialect.Detect(PartWithoutPoints));
        var tp = Run(Part);
        Assert.True(tp.IsWireEdm);
        Assert.True(tp.Dialect.CharmillesWire);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Arc_centres_are_absolute()
    {
        var arc = Assert.Single(Run(Part).ProgrammedMoves, m => m.IsArc);
        Assert.True(new Vec3(3, 6, 0).ApproximatelyEquals(arc.Center), $"centre {arc.Center}");
        Assert.Equal(Math.PI / 2, arc.Length, 9); // a quarter of radius 1
    }

    [Fact]
    public void Numbers_without_a_point_are_thousandths()
    {
        var withPoints = Run(Part).ProgrammedMoves;
        var without = Run(PartWithoutPoints).ProgrammedMoves;
        Assert.Equal(withPoints.Count, without.Count);
        for (int i = 0; i < withPoints.Count; i++)
        {
            Assert.True(withPoints[i].End.ApproximatelyEquals(without[i].End), $"move {i}: {withPoints[i].End} / {without[i].End}");
            Assert.Equal(withPoints[i].Kind, without[i].Kind);
        }
    }

    [Theory]
    [InlineData("G92X0.000Y0.000", "G01X5Y0", 5)]          // origin with points: numbers as written
    [InlineData("G92X0Y0", "G01X5000Y0", 5)]               // origin without: 3 decimals understood
    [InlineData("G92X0Y0", "G01X5.Y0", 5)]                 // a point is read as written in both
    [InlineData("G92X0.000Y0.000", "G01X5.000Y0", 5)]
    public void The_origin_line_sets_the_number_format(string origin, string move, double x)
    {
        var tp = RunCharmilles(origin, move, "M02");
        Assert.Equal(x, tp.Moves[^1].End.X, 9);
    }

    [Fact]
    public void A_missing_centre_keeps_the_last_one_and_starts_at_zero()
    {
        var tp = RunCharmilles("G92X0Y0", "G38D0", "G01X10.Y0", "G03X0Y10.", "X-10.Y0", "G02X-5.Y-5.I-5.J0", "X0Y0", "M02");
        var arcs = tp.ProgrammedMoves.Where(m => m.IsArc).ToList();
        Assert.Equal(4, arcs.Count);
        Assert.True(Vec3.Zero.ApproximatelyEquals(arcs[0].Center), $"first arc centre {arcs[0].Center}"); // I / J are 0 at the start
        Assert.True(Vec3.Zero.ApproximatelyEquals(arcs[1].Center), $"second arc centre {arcs[1].Center}");
        Assert.True(new Vec3(-5, 0, 0).ApproximatelyEquals(arcs[2].Center), $"third arc centre {arcs[2].Center}");
        Assert.True(new Vec3(-5, 0, 0).ApproximatelyEquals(arcs[3].Center), $"fourth arc centre {arcs[3].Center}");
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void The_offset_is_half_a_0_25_wire_unless_a_comment_or_the_setup_says_otherwise()
    {
        // G42 on the fillet (a counter-clockwise arc of radius 1): the wire runs outside it.
        static double FilletRadius(Toolpath tp)
        {
            var arc = Assert.Single(tp.Moves, m => m.IsArc && m.Source == MoveSource.Compensated);
            return Math.Sqrt(Math.Pow(arc.End.X - arc.Center.X, 2) + Math.Pow(arc.End.Y - arc.Center.Y, 2));
        }

        var tp = Run(Part);
        Assert.Equal(1.125, FilletRadius(tp), 9);
        Assert.Equal(0.25, tp.Tools[0].Diameter, 9);
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Info && d.Message.Contains("0.125", StringComparison.Ordinal));

        var thicker = Run([.. Part.Take(2), "(D0.30)", .. Part.Skip(2)]);
        Assert.Equal(1.15, FilletRadius(thicker), 9);
        Assert.Equal(0.3, thicker.Tools[0].Diameter, 9);

        var setup = Interpreter.Run(string.Join("\n", Part), new InterpreterOptions { WireDiameter = 0.2, WireGap = 0.02 });
        Assert.Equal(1.12, FilletRadius(setup), 9);
    }

    [Fact]
    public void H_is_the_part_height_not_an_offset_and_W_the_reference_plane()
    {
        var tp = RunCharmilles("G92X0Y0H25.000", "G01X10.Y0", "G01X10.Y10.", "M02");
        Assert.Equal(0, tp.Wire!.TableToProgram!.Value, 9);
        Assert.Equal(25, tp.Wire.TableToNext!.Value, 9);
        var stock = StockBox.Auto(tp)!;
        Assert.Equal(0, stock.Min.Z, 9);
        Assert.Equal(25, stock.Max.Z, 9);
        Assert.All(tp.Moves, m => Assert.Equal(0, m.Tool));

        var top = RunCharmilles("G92X0Y0W20000H20000", "G01X10.Y0", "M02"); // the reference plane on the upper face
        Assert.Equal(20, top.Wire!.TableToProgram!.Value, 9);
        Assert.Equal(0, top.Wire.TableToNext!.Value, 9);
    }

    [Fact]
    public void Positive_A_puts_the_upper_guide_to_the_right()
    {
        // Along +Y with the size held on the lower face: the upper face (H) lies to the right, at +X.
        var tp = RunCharmilles("G92X0Y0H20.", "G29", "G01X20.Y0", "G01X20.Y10.A2.", "M02");
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var other = Assert.IsAssignableFrom<IReadOnlyList<Move>>(tp.TaperPath);
        double shift = 20 * Math.Tan(2 * Math.PI / 180);
        Assert.Contains(other, m => Math.Abs(m.End.X - (20 + shift)) < 1e-6 && Math.Abs(m.End.Y - 10) < 1e-6);
    }

    [Fact]
    public void A_before_a_taper_mode_is_refused()
    {
        var tp = RunCharmilles("G92X0Y0H20.", "G01X20.Y0A2.", "M02");
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("G28 / G29 / G30", StringComparison.Ordinal));
        Assert.All(tp.Moves, m => Assert.Equal(0, m.Taper));
    }

    [Fact]
    public void Z_moves_the_upper_guide_not_the_wire_and_G04_waits_F_seconds()
    {
        var plain = RunCharmilles("G92X0Y0", "G00X10.Y0", "M02");
        var tp = RunCharmilles("G92X0Y0", "G00Z30.000", "G04F2.5", "G04F1500", "G00X10.Y0", "M02");
        Assert.Single(tp.Moves);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
        Assert.Equal(4, (tp.Statistics.EstimatedTime - plain.Statistics.EstimatedTime).TotalSeconds, 6);
    }

    [Fact]
    public void Moves_before_threading_do_not_cut_and_M_codes_are_machine_functions()
    {
        var tp = RunCharmilles("G92X0Y0", "G00X5.Y0", "M06", "M20", "G01X10.Y0", "M12", "G00X0Y0", "M02");
        Assert.Equal(3, tp.Moves.Count);
        Assert.True(tp.Moves[0].NotCutting);
        Assert.False(tp.Moves[1].NotCutting);
        Assert.True(tp.Moves[2].NotCutting);
        Assert.All(tp.Moves, m => Assert.Equal(tp.Moves[0].Tool, m.Tool)); // M06 is no tool change
    }

    [Fact]
    public void Colon_numbers_are_block_numbers()
    {
        var tp = RunCharmilles("G92X0Y0", ":10 G38D0", ":20 G01X5.Y0", ":30 M02");
        Assert.Single(tp.Moves);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Colon_is_the_program_number_on_a_mill()
    {
        var tp = Run(":1234", "G0 X10 Y0", "M30");
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(10, tp.Moves[^1].End.X, 9);
    }

    [Fact]
    public void A_program_without_G38_is_found_from_the_planes_on_its_G92_line()
    {
        string[] program =
        [
            "%(TEST03)",
            "G92G71G60X0.Y0.W0.H20.R20.",
            "M20",
            "G41D1E1",
            "G29",
            "G1X0.Y5.",
            "G1X10.Y5.",
            "G3X15.Y10.I10.J10.",
            "G1X15.Y20.",
            "G40",
            "/M12",
            "M2",
        ];
        Assert.Same(Dialect.CharmillesRobofil, Dialect.Detect(program));
        var tp = Run(program);
        Assert.True(tp.IsWireEdm);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(20, tp.Wire!.TableToNext!.Value, 9);
        var arc = Assert.Single(tp.ProgrammedMoves, m => m.IsArc);
        Assert.True(new Vec3(10, 10, 0).ApproximatelyEquals(arc.Center), $"centre {arc.Center}");
    }

    [Theory]
    [InlineData("O1000\nT1 M6\nS1000 M3\nG92 X0 Y0\nG0 X10 Y0\nG41 D1 G1 X20\nG39 X30 Y10\nG40 X40\nM30")] // Fanuc: G39 corner arc
    [InlineData("H000 = + 00000.10000;\nG92 X0 Y0\nG41 H000\nG38\nG1 X10\nM02")] // a Sodick header
    public void Mill_and_Sodick_programs_are_not_Charmilles(string program)
    {
        Assert.False(Dialect.Detect(program.Split('\n')).CharmillesWire);
    }

    [Fact]
    public void Sodick_chosen_for_the_file_is_not_read_as_Charmilles()
    {
        var tp = Interpreter.Run(string.Join("\n", Part), new InterpreterOptions { Machine = MachineKind.WireEdm });
        Assert.True(tp.IsWireEdm);
        Assert.False(tp.Dialect.CharmillesWire);

        var chosen = Interpreter.Run(string.Join("\n", PartWithoutPoints), new InterpreterOptions { Dialect = Dialect.CharmillesRobofil, Machine = MachineKind.WireEdm });
        Assert.True(chosen.Dialect.CharmillesWire);
        Assert.Equal(9, chosen.ProgrammedMoves.Max(m => m.End.Y), 9);
    }

    [Fact]
    public void The_tips_come_from_the_Charmilles_page()
    {
        var table = CodeReference.For(Dialect.CharmillesRobofil, wire: true);
        Assert.Contains("offset", table["G38"].English, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("thread", table["M6"].English, StringComparison.OrdinalIgnoreCase);
    }
}
