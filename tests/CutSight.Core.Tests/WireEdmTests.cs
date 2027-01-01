using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Sodick wire programs, from the examples in the LN2W training manual.</summary>
public class WireEdmTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    private static readonly string[] Header =
    [
        "(      ON OFF IP HRP MAO SV V SF C PIK CTRL WK WT WS WP);",
        "C000 = 005 014 2215 000 251 040 8 0039 0 000 0000 025 160 100 040;",
        "C001 = 012 016 2215 000 251 036 8 0039 0 000 0000 025 160 100 045;",
        "H000 = + 00000.00039 (Aprch.)                      ;",
        "H001 = + 00000.00863 ( 1ST )                      ;",
        "H002 = + 00000.00600 ( 2ND )                       ;",
        "TP 0.0000 (ENTER MAIN PROGRAM SURFACE);",
        "TN 0.5000 (ENTER OPPOSITE PROGRAM SURFACE HEIGHT);",
    ];

    [Fact]
    public void Header_gives_offsets_conditions_and_taper_heights()
    {
        var tp = Run([.. Header, "N0010 G90;", "G92 X0 Y0;", "M02;"]);
        var wire = Assert.IsType<WireSetup>(tp.Wire);
        Assert.Equal(0.00863, wire.Offsets[1].Value, 9);
        Assert.Equal("2ND", wire.Offsets[2].Comment);
        Assert.Equal(new[] { 0, 1 }, wire.Conditions);
        Assert.Equal(0, wire.TableToProgram);
        Assert.Equal(0.5, wire.TableToNext);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
    }

    [Fact]
    public void Wire_offset_comes_from_the_H_register()
    {
        var tp = Run([.. Header, "G92X0Y0", "G41H001", "G01X.1", "Y.1", "X0", "G40Y0", "M02"]);
        Assert.True(tp.HasCompensation);
        // Inside the corner at X.1 Y.1 the wire centre is H001 in from both sides.
        double inner = 0.1 - 0.00863;
        Assert.Contains(tp.Moves, m => m.End.ApproximatelyEquals(new Vec3(inner, inner, 0), 1e-6));
        Assert.All(tp.Moves.Where(m => m.Kind != MoveKind.Rapid), m => Assert.Equal(1, m.Tool));
        Assert.Equal(ToolShape.Wire, tp.Tools[1].Shape);
        Assert.Equal(2 * 0.00863, tp.Tools[1].Diameter, 9);
    }

    [Fact]
    public void Manual_example_without_header_is_recognised_and_runs_clean()
    {
        // NC PROGRAM EXAMPLE of the manual: a 0.5 square with 0.1 corners, two passes.
        var tp = Run("G54 G90", "G92 X0 Y0", "G29", "T91", "T84", "T94", "C001", "G42 H001",
            "G52 A0.5 G01 Y.25", "X.15", "G02 X.25 Y.15 I0 J-.1", "G01 Y-.15", "G02 X.15 Y-.25 I-.1 J0",
            "G01 X-.15", "G02 X-.25 Y-.15 I0 J.1", "G01 Y.15", "G02 X-.15 Y.25 I.1 J0", "G01 X-.1", "M00", "X0",
            "G50 G40 Y0", "T85", "C002", "G41 H002", "G51 A0.5 G01 Y.25", "X-.15", "G03 X-.25 Y.15 I0 J-.1",
            "G01 Y-.15", "G03 X-.15 Y-.25 I.1 J0", "G01 X.15", "G03 X.25 Y-.15 I0. J.1", "G01 Y.15",
            "G03 X.15 Y.25 I-.1 J0.", "G01 X0", "G50 G40 Y0", "M02");
        Assert.True(tp.IsWireEdm);
        // No header: H001 / H002 are unknown (warned), taper is warned; nothing else.
        Assert.All(tp.Diagnostics.Where(d => d.Severity != DiagnosticSeverity.Info),
            d => Assert.True(d.Message.Contains("H00") || d.Message.Contains("Taper"), d.Message));
        Assert.Equal(new[] { 1, 2 }, tp.Operations.Select(o => o.Tool).Where(t => t > 0).Distinct());
        Assert.True(tp.Moves[^1].End.ApproximatelyEquals(new Vec3(0, 0, 0)));
    }

    [Fact]
    public void M98_P_is_a_sequence_number()
    {
        var tp = Run([.. Header, "G92 X0 Y0", "N0000", "M98P1000 L3", "M02", ";", "N1000", "G91", "G01X.1", "Y.1", "X.1", "Y-.1", "M99"]);
        Assert.Equal(0.6, tp.Moves[^1].End.X, 9);
        Assert.Equal(12, tp.Moves.Count);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void R_on_a_line_rounds_the_corner()
    {
        var tp = Run([.. Header, "G92 X0 Y0", "G01 X1.0 R.05", "Y1.0", "M02"]);
        var arc = Assert.Single(tp.Moves, m => m.IsArc);
        Assert.Equal(MoveKind.ArcCounterClockwise, arc.Kind);
        Assert.True(arc.Start.ApproximatelyEquals(new Vec3(0.95, 0, 0)));
        Assert.True(arc.End.ApproximatelyEquals(new Vec3(1, 0.05, 0)));
        Assert.True(arc.Center.ApproximatelyEquals(new Vec3(0.95, 0.05, 0)));
        Assert.True(tp.Moves[0].End.ApproximatelyEquals(new Vec3(0.95, 0, 0)));
        Assert.True(tp.Moves[^1].Start.ApproximatelyEquals(new Vec3(1, 0.05, 0)));
    }

    [Fact]
    public void T_codes_are_machine_functions_not_tools()
    {
        var tp = Run([.. Header, "G92 X0 Y0", "T84", "T91", "G41 H001", "G01 X1", "G40 X2", "T85", "M02"]);
        Assert.DoesNotContain(tp.Moves, m => m.Tool == 84 || m.Tool == 91 || m.Tool == 85);
    }

    [Fact]
    public void Mill_programs_are_not_taken_for_wire()
    {
        var tp = Run("T1 M6 (D10)", "G90 G54 G0 X0 Y0 Z5", "G1 Z-1 F100", "M30");
        Assert.False(tp.IsWireEdm);
    }

    [Fact]
    public void Wire_cuts_through_also_when_the_program_plane_is_the_top()
    {
        var tp = Run([.. Header.Select(l => l.Replace("TP 0.0000", "TP 10.0").Replace("TN 0.5000", "TN 0.0").Replace("00000.00863", "00000.15000")),
            "G92 X0 Y0", "G41 H001", "G01 X5", "Y5", "X0", "G40 Y0", "M02"]);
        var stock = StockBox.Auto(tp)!;
        Assert.Equal(10, stock.Max.Z, 9);
        var map = MaterialSimulation.RunAll(tp, stock, 400).Result;
        Assert.Equal(0, map.HeightAt(4.85, 2.5)!.Value, 6);
        Assert.Equal(0, StockProbe.ForAll(tp, map).SurfaceAt(4.85, 2.5)!.Value, 6);
    }

    [Fact]
    public void Wire_cuts_through_the_plate()
    {
        var tp = Run([.. Header.Select(l => l.Replace("TN 0.5000", "TN 10.0").Replace("00000.00863", "00000.15000")),
            "G92 X0 Y0", "G41 H001", "G01 X5", "Y5", "X0", "G40 Y0", "M02"]);
        var stock = StockBox.Auto(tp)!;
        Assert.Equal(0, stock.Min.Z, 9);
        Assert.Equal(10, stock.Max.Z, 9);
        var map = MaterialSimulation.RunAll(tp, stock, 400).Result;
        Assert.Equal(0, map.HeightAt(4.85, 2.5)!.Value, 6);       // in the kerf (wire centre 0.15 inside): cut to the bottom
        Assert.Equal(10, map.HeightAt(2.5, 2.5)!.Value, 6);       // the slug inside stays
    }

    [Fact]
    public void Positioning_before_the_wire_is_threaded_does_not_cut()
    {
        // G00 to the start hole, then T91 threads the wire: only what follows is in the plate.
        var tp = Run("H000 = +000000.010000;", "TP 30.0;", "TN 5.0;", "G54 G00 X-20. Y30.;", "G92 X-20. Y30.;", "T84;", "T91;",
            "G01 X-12. Y30.;", "G01 Y36.;", "G01 X-20.;", "G01 Y30.;", "M02;");
        Assert.True(tp.Moves[0].NotCutting);
        Assert.False(tp.Moves[^1].NotCutting);
        var stock = StockBox.Auto(tp)!;
        var (_, collisions) = MaterialSimulation.RunAll(tp, stock, 400);
        Assert.DoesNotContain(collisions, c => c.Kind == CollisionKind.Rapid);
    }

    [Fact]
    public void Without_T91_the_wire_is_taken_as_threaded()
    {
        var tp = Run("H000 = +000000.010000;", "TP 30.0;", "TN 5.0;", "G92 X0 Y0;", "G01 X5.;", "M02;");
        Assert.All(tp.Moves, m => Assert.False(m.NotCutting));
    }

    [Fact]
    public void Taper_draws_the_path_on_the_other_face()
    {
        // TP 25 (program plane on top), TN 5: G51 A1 leans the wire left, so 20 mm lower the
        // path is 20·tan 1° = 0.349 to the right of the programmed one; this square is CCW, so
        // right is outside.
        var tp = Run("H000 = +000000.000000;", "TP 25.;", "TN 5.;", "G92 X0 Y0;", "G51 A0.;", "G01 X5.;", "A1.;",
            "G01 X15.;", "Y10.;", "X5.;", "Y0.;", "G50 A0.;", "G01 X0.;", "M02;");
        var taper = Assert.IsAssignableFrom<IReadOnlyList<Move>>(tp.TaperPath);
        double d = 20 * Math.Tan(Math.PI / 180);
        Assert.All(taper, m => Assert.Equal(5, m.End.Z, 9));
        Assert.Contains(taper, m => !m.IsArc && Math.Abs(m.Start.Y + d) < 1e-6 && Math.Abs(m.End.Y + d) < 1e-6 && m.End.X > 14);
        Assert.Contains(taper, m => !m.IsArc && Math.Abs(m.Start.X - (15 + d)) < 1e-6 && Math.Abs(m.End.X - (15 + d)) < 1e-6);
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Info && d.Message.StartsWith("Taper"));
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
    }

    [Fact]
    public void Without_taper_there_is_no_other_face()
    {
        var tp = Run("H000 = +000000.010000;", "TP 25.;", "TN 5.;", "G92 X0 Y0;", "G01 X5.;", "M02;");
        Assert.Null(tp.TaperPath);
    }

    [Fact]
    public void A_slug_cut_free_can_be_taken_out()
    {
        // A 10 × 10 square cut through a plate, from a start hole inside it.
        var tp = Run("H000 = +000000.100000;", "TP 20.;", "TN 0.;", "G92 X0 Y0;", "G41 H000;", "G01 X5.;",
            "Y5.;", "X-5.;", "Y-5.;", "X5.;", "Y0.;", "G40 H000;", "G01 X0.;", "M02;");
        var stock = new StockBox(new Vec3(-15, -15, 0), new Vec3(15, 15, 20));
        var (map, _) = MaterialSimulation.RunAll(tp, stock, 300);
        var corner = map.CellAt(-14, -14)!.Value;
        var uncut = new Heightmap(stock, 300);
        Assert.Equal(0, uncut.RemovePiece(corner.I, corner.J)); // nothing cut free yet: refused
        var frameOut = map.Clone();                              // a punch: the frame comes off
        Assert.True(frameOut.RemovePiece(corner.I, corner.J) > 0);
        Assert.NotNull(frameOut.HeightAt(2, 2));
        var centre = map.CellAt(2, 2)!.Value;
        int cells = map.RemovePiece(centre.I, centre.J);
        double area = cells * map.Cell * map.Cell;
        Assert.InRange(area, 85, 100);                     // the slug: 10 × 10 less the kerf and the lead-in slot
        Assert.True(map.IsOutside(centre.I, centre.J));
        Assert.Null(map.HeightAt(2, 2));
        Assert.NotNull(map.HeightAt(-14, -14));
    }

    [Fact]
    public void With_the_slug_out_a_tapered_wall_leans()
    {
        // 20 × 20 square, TP 20 on top, TN 0 below, G51 A5 with G41 (wire inside: the frame is the
        // part). The square runs CCW, the frame is on the right. G51 leans the top of the wire to
        // the left, so 20 mm lower it is 20·tan 5° = 1.75 to the right, into the frame: die relief.
        var tp = Run("H000 = +000000.100000;", "TP 20.;", "TN 0.;", "G92 X0 Y0;", "G41 H000;", "G51 A0.;", "G01 X10.;", "A5.;",
            "Y10.;", "X-10.;", "Y-10.;", "X10.;", "Y0.;", "G50 A0.;", "G40 H000;", "G01 X0.;", "M02;");
        var stock = new StockBox(new Vec3(-20, -20, 0), new Vec3(20, 20, 20));
        var (map, _) = MaterialSimulation.RunAll(tp, stock, 400);
        var centre = map.CellAt(2, 2)!.Value;
        Assert.True(map.RemovePiece(centre.I, centre.J) > 0);
        Assert.True(WireTaperCut.Apply(map, tp));
        Assert.True(map.HasFloor);

        // Wire centre at X -9.9 on the left side (offset 0.1 inside); 1 mm into the frame the
        // wall is reached 1 mm / tan 5° ≈ 11.4 mm below the top... measured from the kerf edge.
        double lean = 20 * Math.Tan(5 * Math.PI / 180);
        double r = tp.ToolFor(tp.Moves[^2]).Diameter / 2;
        double wallTop = -9.9 - r;                // edge of the kerf at the top, on the left side
        var probe = map.CellAt(wallTop - lean / 2, 0)!.Value; // halfway across the lean
        float floor = map.Floor(probe.I, probe.J);
        Assert.InRange(floor, 7, 13);              // about half the height: material only above it
        Assert.Equal(20, map[probe.I, probe.J], 3);
        var beyond = map.CellAt(wallTop - lean - 1, 0)!.Value;
        Assert.Equal(0, map.Floor(beyond.I, beyond.J), 3); // past the lean, the frame is whole

        // Again (the pieces are taken out again while simulating): the same walls.
        Assert.True(WireTaperCut.Apply(map, tp));
        Assert.Equal(floor, map.Floor(probe.I, probe.J), 3);
    }

    [Fact]
    public void Automatic_plate_takes_in_the_other_face_of_a_taper()
    {
        // ±10 square, TN 20 mm below TP, A30: on the other face it is 20·tan 30° = 11.5 bigger all round.
        var tp = Run("H000 = +000000.000000;", "TP 20.;", "TN 0.;", "G92 X0 Y0;", "G51 A0.;", "G01 X10.;", "A30.;",
            "Y10.;", "X-10.;", "Y-10.;", "X10.;", "Y0.;", "G50 A0.;", "G01 X0.;", "M02;");
        var stock = StockBox.Auto(tp)!;
        double lean = 20 * Math.Tan(30 * Math.PI / 180);
        Assert.True(stock.Max.X >= 10 + lean && stock.Min.X <= -10 - lean, $"stock X {stock.Min.X}..{stock.Max.X}");
        Assert.True(stock.Max.Y >= 10 + lean && stock.Min.Y <= -10 - lean, $"stock Y {stock.Min.Y}..{stock.Max.Y}");
    }

    [Fact]
    public void G30_goes_back_to_the_G92_point()
    {
        // Sodick Wire EDM Training, LN1W / LN2W (2012), p. 58: G30 returns to the last G92 location.
        var tp = Run("H000 = + 00000.00039 (Aprch.) ;", "H001 = + 00000.00863 ( 1ST ) ;", "G90", "G92 X5. Y2.", "G01 X10. Y2.", "Y8.", "G30", "M02");
        Assert.DoesNotContain(tp.Diagnostics, d => d.Message.Contains("G30"));
        var start = tp.Moves.First(m => m.Line == 4).Start;
        var back = tp.Moves.Last(m => m.Line == 6);
        Assert.Equal(start.X, back.End.X, 9);
        Assert.Equal(start.Y, back.End.Y, 9);
        Assert.Equal(MoveKind.Rapid, back.Kind);
    }

    [Fact]
    public void FLAG7D_adds_to_every_offset()
    {
        // Training manual p. 63: FLAG7D.01250 under the header makes H000, H001 and H002 .0125 larger.
        string[] lines = ["H000 = + 00000.00000 (Approach.);", "H001 = + 00000.00843 (1ST OFFSET);",
            "H002 = + 00000.00587 (2ND OFFSET);", "FLAG7D.01250", "G92X0Y0", "M02"];
        var setup = WireEdmDialect.Read(lines, (_, message) => Assert.Fail(message.English));
        Assert.Equal(0.0125, setup.OffsetChanges[3], 9);
        setup = setup.WithOffsetsChanged(setup.OffsetChanges[3]);
        Assert.Equal(0.0125, setup.Offsets[0].Value, 9);
        Assert.Equal(0.02093, setup.Offsets[1].Value, 9);
        Assert.Equal(0.01837, setup.Offsets[2].Value, 9);
        Assert.DoesNotContain("FLAG", lines[3]);
    }

    /// <summary>The X at which a wall at X10 is cut, with H001 = 0.15, and FLAG7D at the line given.</summary>
    private static double WallWithFlag(int at, string flag = "FLAG7D 0.04")
    {
        List<string> lines = ["H001 = +0.15", "G90", "G92 X0 Y0", "G41 H001", "G01 X10.", "Y8.", "G40 X0", "M02"];
        lines.Insert(at, flag);
        var path = Run([.. lines]);
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return path.Moves.First(m => m.Start.X == m.End.X).Start.X;
    }

    [Fact]
    public void FLAG7D_counts_from_its_line_until_M02()
    {
        // Training manual p. 63: cancelled by M02 or OFF.
        Assert.Equal(9.81, WallWithFlag(1), 6);
        Assert.Equal(9.81, WallWithFlag(3), 6);
        Assert.Equal(9.85, WallWithFlag(8), 6); // after M02: nothing is cut with it
        Assert.Equal(9.83, WallWithFlag(1, "FLAG7D 0.04\nFLAG7D -0.02"), 6);
    }

    [Theory]
    [InlineData("G42 H001", false)]
    [InlineData("G41 H000", false)]
    [InlineData("", true)]
    public void R_needs_a_G41_or_G42(string code, bool warned)
    {
        var path = Run("H000 = +0.0", "H001 = +0.15", "G90", "G92 X0 Y0", code, "G01 X12. R2.", "Y9.", "M02");
        Assert.Single(path.Moves, m => m.IsArc);
        Assert.Equal(warned, path.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("without G41 or G42")));
    }

    [Fact]
    public void Flag_settings_with_a_space_and_upright_guides_are_no_errors()
    {
        // Seen in Sodick programs: FLAG7 with a space before D, G148–G749 machine
        // settings around the cut, U0 V0 (upper guide upright).
        var tp = Run(
            "C001   =   010 012 2010 000 240 +020.0 7.0 0050 0 000 0000 020 150 120 040 0000 00;",
            "H000   = +000000.000394;",
            "H001   = +000000.008701;",
            "QAIC(2,1,0.0040,000.2,0.0060,0.0020,002.0,0002,0008,10,030);",
            "SFCC4070010;",
            "TP1.08;",
            "TN0.;",
            "G90;",
            "G348;",
            "T94;",
            "G29;",
            "T84;",
            "G54 X0. Y.675;",
            "G0 X0. Y.675 U0. V0.;",
            "T91 (THREAD);",
            "FLAG7 D0.00000;",
            "G41 G01 Y.77417 H001 C001;",
            "X.1;",
            "Y.9;",
            "X-.1;",
            "Y.77417;",
            "X0.;",
            "G40 G01 Y.675;",
            "T90 (CUT);",
            "G149 G249 G348 G448 G548 G648 G748;",
            "G349 G449 G549 G649 G749;",
            "M02;");
        Assert.True(tp.IsWireEdm);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Message.Contains("Unknown") || d.Message.Contains("Axis U") || d.Message.Contains("Axis V"));
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("G348") && d.Severity == DiagnosticSeverity.Info);
        Assert.Equal(0.008701, tp.Wire!.Offsets[1].Value, 9); // FLAG7 D0 adds nothing
    }

    [Fact]
    public void M06_on_a_wire_machine_is_no_tool_change()
    {
        var tp = Run([.. Header, "G92 X0 Y0;", "G41 H001;", "G01 X5.;", "G01 M06 X10.;", "G01 X15.;", "G40 X20.;", "M02;"]);
        Assert.All(tp.ProgrammedMoves, m => Assert.Equal(1, m.Tool));
        // M06 switches the EDM power off for the moves of its block only (Mark 25 manual, M codes).
        var noPower = tp.ProgrammedMoves.Where(m => m.NotCutting).ToList();
        var single = Assert.Single(noPower);
        Assert.Equal(10, single.End.X, 9);
    }

    [Fact]
    public void G28_returns_to_the_G29_point_and_G81_G83_G104_do_not_move()
    {
        var tp = Run([.. Header, "G92 X0 Y0;", "G29;", "G01 X10.;", "G83 X005;", "G104 X5.0;", "G81 X1. Y1.;", "G105;", "G28;", "M02;"]);
        Assert.Equal(2, tp.Moves.Count);
        Assert.Equal(MoveKind.Rapid, tp.Moves[1].Kind);
        Assert.True(new Vec3(0, 0, tp.Moves[1].End.Z).ApproximatelyEquals(tp.Moves[1].End), $"end {tp.Moves[1].End}");
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void G11_skips_the_slash_blocks_and_G12_runs_them()
    {
        var tp = Run([.. Header, "G92 X0 Y0;", "G11;", "/G01 X10.;", "G01 Y5.;", "G12;", "/G01 X7.;", "M02;"]);
        Assert.Equal(2, tp.Moves.Count);
        Assert.Equal(0, tp.Moves[0].End.X, 9);
        Assert.Equal(7, tp.Moves[1].End.X, 9);
    }

    [Fact]
    public void FLAG3D_scales_the_program_but_not_the_offset()
    {
        var tp = Run([.. Header, "FLAG3D2000;", "G92 X0 Y0;", "G01 X10.;", "G01 Y4.;", "M02;"]);
        Assert.Equal(20, tp.Moves[0].End.X, 9);
        Assert.Equal(8, tp.Moves[1].End.Y, 9);
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("FLAG3D", StringComparison.Ordinal));
    }

    [Fact]
    public void Work_coordinate_screens_and_4_axis_offset_are_read()
    {
        var tp = Run([.. Header, "G154;", "G92 X0 Y0;", "G141 H001;", "G01 X10.;", "G140;", "G958;", "M02;"]);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Info && d.Message.Contains("screen 10", StringComparison.Ordinal));
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Info && d.Message.Contains("screen 94", StringComparison.Ordinal));
        // G141 without ':' in the block: the same shape on both faces, with the offset to the left.
        Assert.Equal(CutterCompensation.Left, tp.ProgrammedMoves.Single().Compensation);
    }

    [Fact]
    public void The_upper_guide_part_of_a_4_axis_block_is_left_out_with_a_warning()
    {
        var tp = Run([.. Header, "G92 X0 Y0;", "G01 X10. Y5. : G01 X11. Y6.;", "M02;"]);
        Assert.True(new Vec3(10, 5, tp.Moves[^1].End.Z).ApproximatelyEquals(tp.Moves[^1].End));
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("':'", StringComparison.Ordinal));
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void G82_goes_to_half_the_distance_to_the_origin_on_the_named_axes()
    {
        var tp = Run([.. Header, "G92 X0 Y0;", "G00 X10. Y4.;", "G82X;", "G80 X-;", "M02;"]);
        Assert.True(new Vec3(5, 4, tp.Moves[^1].End.Z).ApproximatelyEquals(tp.Moves[^1].End), $"end {tp.Moves[^1].End}");
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Sub_reference_points_and_G60_return_to_where_they_were_set()
    {
        var tp = Run([.. Header, "G92 X0 Y0;", "G29;", "G01 X3.;", "G129;", "G01 X8. Y2.;", "G128;", "G60;", "G84;", "G959;", "M02;"]);
        Assert.Equal(4, tp.Moves.Count);
        Assert.True(new Vec3(3, 0, tp.Moves[2].End.Z).ApproximatelyEquals(tp.Moves[2].End), $"G128 to {tp.Moves[2].End}");
        Assert.True(new Vec3(0, 0, tp.Moves[3].End.Z).ApproximatelyEquals(tp.Moves[3].End), $"G60 to {tp.Moves[3].End}");
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
    }

    [Fact]
    public void G83_puts_the_position_into_an_H_register_used_by_the_offset()
    {
        var tp = Run([.. Header, "G92 X0 Y0;", "G01 X.2;", "G83 X001;", "G41 H001;", "G01 Y5.;", "G40 X0;", "M02;"]);
        Assert.Contains(tp.ProgrammedMoves, m => Math.Abs(m.CompensationRadius - 0.2) < 1e-9);
    }

    [Fact]
    public void O_is_a_sequence_number_for_M98()
    {
        var tp = Run([.. Header, "G92 X0 Y0;", "M98 P100;", "M02;", "O100;", "G01 X5.;", "M99;"]);
        Assert.Equal(5, tp.Moves[^1].End.X, 9);
    }
}
