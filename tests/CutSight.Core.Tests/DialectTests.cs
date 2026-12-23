using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Heidenhain ISO, MAHO / Philips 432 and Sodick header variants.</summary>
public class DialectTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    private static void Near(Vec3 expected, Vec3 actual) =>
        Assert.True(expected.ApproximatelyEquals(actual, 1e-6), $"expected {expected}, got {actual}");

    private static void NoProblems(Toolpath tp) =>
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);

    /// <summary>Plunges (feed moves going down) of a tool, by where they end.</summary>
    private static List<Vec3> Plunges(Toolpath tp, int tool) => tp.Moves
        .Where(m => m.Kind == MoveKind.Linear && m.Tool == tool && m.End.Z < m.Start.Z - 1e-9 && Math.Abs(m.End.X - m.Start.X) < 1e-9 && Math.Abs(m.End.Y - m.Start.Y) < 1e-9)
        .Select(m => m.End).ToList();

    private static readonly string[] Heidenhain =
    [
        "%PART G71",
        "; T3 CENTER D:12.0",
        "; T1 MILL D:12.0 R:0",
        "N10 G30 G17 X-100 Y-100 Z-20",
        "N20 G31 G90 X100 Y100 Z0",
        "N30 G90 G40 G00 Z+180",
        "N40 G17 T3",
        "N50 S800 M03",
        "N60 G00 X10 Y0 M08",
        "N70 G00 Z150",
        "N80 Z2",
        "N90 G200 Q200=2 Q201=-1 Q206=45 Q202=1 Q210=0 Q203=0 Q204=40 Q211=0",
        "N100 G00 X10 Y0 M89",
        "N110 G00 X-10",
        "N120 G00 X0 Y10 M99",
        "N130 X0 Y10",
        "N140 G17 T1",
        "N150 G00 Z150",
        "N160 X-30 Y0",
        "N170 Z1",
        "N180 G01 Z-1 F500",
        "N190 G01 G41 X-20 Y0",
        "N200 G02 X20 Y0 I0 J0",
        "N210 G02 X-20 Y0 I0 J0",
        "N220 G01 G40 X-30 Y0",
        "N230 G00 Z150",
        "N240 M30",
        "N99999999 %PART G71",
    ];

    [Fact]
    public void Heidenhain_iso_is_recognised_and_runs_its_cycle_at_M89_and_M99()
    {
        var tp = Run(Heidenhain);
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("Heidenhain ISO"));
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("Blank (G30 / G31): 200 × 200 × 20"));
        NoProblems(tp);

        var holes = Plunges(tp, 3);
        Assert.Equal(3, holes.Count);
        Near(new Vec3(10, 0, -1), holes[0]);
        Near(new Vec3(-10, 0, -1), holes[1]);
        Near(new Vec3(0, 10, -1), holes[2]);
        // After each hole up to the 2nd set-up clearance (Q203 + Q204), and the next hole from there.
        var afterFirst = tp.Moves.First(m => m.Start.ApproximatelyEquals(holes[0]));
        Assert.Equal(40, afterFirst.End.Z, 6);
        Assert.Equal(new[] { 3, 1 }, tp.Operations.Where(o => o.Tool != 0).Select(o => o.Tool));
    }

    [Fact]
    public void Heidenhain_arc_centres_are_absolute()
    {
        var tp = Run(Heidenhain);
        var arcs = tp.ProgrammedMoves.Where(m => m.Kind is MoveKind.ArcClockwise or MoveKind.ArcCounterClockwise).ToList();
        Assert.Equal(2, arcs.Count);
        Assert.All(arcs, a => Assert.True(Math.Abs(a.Center.X) < 1e-9 && Math.Abs(a.Center.Y) < 1e-9, $"centre {a.Center}"));
        Assert.DoesNotContain(tp.Diagnostics, d => d.Message.Contains("radius", StringComparison.OrdinalIgnoreCase) && d.Severity != DiagnosticSeverity.Info);
    }

    private static readonly string[] Philips =
    [
        "%PM",
        "N9001",
        "N1( T3 CENTER D:12.0 )",
        "N2( T1 MILL D:12.0 R:0 )",
        "N7 G71",
        "N8 G52",
        "N11 T3 M6",
        "N12 S800 M3",
        "N13 G0 X10. Y0 Z150. M8",
        "N14 G81 Y2. Z-1. F45",
        "N15 G79 Y0 Z0.",
        "N16 G79 X-10.",
        "N17 G79 X0. Y10.",
        "N18 G0 Z150.",
        "N37 T1 M6",
        "N38 S1500 M3",
        "N39 G0 X-30. Y0 Z150. M8",
        "N40 Z1.",
        "N41 G1 Z-1. F700",
        "N42 G17",
        "N43 G43 X-20. Y0",
        "N44 G41",
        "N45 G2 X20. Y0 I0 J0.",
        "N46 G2 X-20. Y0 I0 J0.",
        "N47 G40",
        "N48 G1 X-30. Y0",
        "N49 G1 Z150. F6000",
        "N50 M30",
    ];

    [Fact]
    public void Philips_G79_calls_the_drilling_cycle_at_each_hole()
    {
        var tp = Run(Philips);
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("Philips"));
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Message.Contains("Unknown"));

        var holes = Plunges(tp, 3);
        Assert.Equal(3, holes.Count);
        Near(new Vec3(10, 0, -1), holes[0]);
        Near(new Vec3(-10, 0, -1), holes[1]);
        Near(new Vec3(0, 10, -1), holes[2]);
        var afterFirst = tp.Moves.First(m => m.Start.ApproximatelyEquals(holes[0]));
        Assert.Equal(2, afterFirst.End.Z, 6); // back to the set-up clearance
        Assert.Equal(12, tp.Tools[3].Diameter, 6); // from the numbered comment line
    }

    [Fact]
    public void Philips_G43_approach_becomes_the_lead_in_of_the_compensation()
    {
        var tp = Run(Philips);
        var approach = tp.ProgrammedMoves.Single(m => m.Line == 20);
        Assert.Equal(CutterCompensation.Left, approach.Compensation);
        Assert.Equal(6, approach.CompensationRadius, 9);
        // The approach is the start-up block: it ends 6 mm left of where the arc starts (the arc
        // goes clockwise over the top, so left is outside), at (-26, 0).
        var firstArc = tp.Moves.First(m => m.Kind == MoveKind.ArcClockwise);
        Near(new Vec3(-26, 0, -1), firstArc.Start);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Message.Contains("must start on a straight move"));
    }

    [Fact]
    public void Philips_arc_centres_are_absolute()
    {
        var tp = Run(Philips);
        var arcs = tp.ProgrammedMoves.Where(m => m.Kind is MoveKind.ArcClockwise or MoveKind.ArcCounterClockwise).ToList();
        Assert.Equal(2, arcs.Count);
        Assert.All(arcs, a => Assert.True(Math.Abs(a.Center.X) < 1e-9 && Math.Abs(a.Center.Y) < 1e-9, $"centre {a.Center}"));
    }

    [Fact]
    public void Philips_G83_pecks()
    {
        var tp = Run("%PM", "N1 T4 M6", "N2 G0 X0 Y0 Z50.", "N3 G83 Y2. Z-5. K1. F30", "N4 G79 X0 Y0 Z0.", "N5 G0 Z50.", "N6 M30");
        Assert.Equal(5, Plunges(tp, 4).Count); // pecks of 1 from the surface (Z0) down to Z-5
        Near(new Vec3(0, 0, -5), Plunges(tp, 4)[^1]);
    }

    [Fact]
    public void Plain_iso_stays_generic()
    {
        Assert.Same(Dialect.Generic, Dialect.Detect(["%", "O0001", "G0 G90 X0 Y0", "G81 X1 Y1 Z-1 R2 F100", "G80", "M30", "%"]));
        Assert.Same(Dialect.HeidenhainIso, Dialect.Detect(Heidenhain));
        Assert.Same(Dialect.Philips432, Dialect.Detect(Philips));
    }

    [Fact]
    public void Sodick_header_with_signed_columns_and_machine_functions()
    {
        var tp = Run(
            "( C    =   ON  OFF  IP  HRP MAO   SV    V   SF  C PIK CTRL WK  WT  WS  WP   PC  SK );",
            "C000   =   010 012 2010 000 240 +040.0 7.0 8010 0 000 0000 020 150 120 040 0000 00;",
            "H000   = +000000.010000;",
            "H001   = +000000.175000;",
            "G90;",
            "G54 G00 X0. Y0.;",
            "G92 X0. Y0.;",
            "G29;",
            "TP 30.0;",
            "TN 5.0;",
            "T94;",
            "T84;",
            "QAIC(2,1,0.1000,005.0,0.1500,0.0500,020.0,0002,0008,10,030);",
            "BSA0.;",
            "T91;",
            "C000;",
            "G52 A0.;",
            "G42 H000;",
            "G01 X10. Y0.;",
            "CRT( CONTOUR 1 BEGIN );",
            "H001;",
            "G02 X10. Y0. I-10. J0.;",
            "M00;",
            "CRT( CONTOUR 1 END );",
            "G50 A0.;",
            "G40 H000;",
            "G01 X0.;",
            "T85;",
            "G149G249;",
            "M02;");
        Assert.True(tp.IsWireEdm);
        NoProblems(tp);
        Assert.Equal(0.175, tp.Wire!.Offsets[1].Value, 9);
        Assert.Equal(new[] { 0 }, tp.Wire.Conditions);
        Assert.Contains(tp.Diagnostics, d => d.Message.StartsWith("CRT"));
        Assert.Contains(tp.Diagnostics, d => d.Message.StartsWith("BSA"));
        Assert.Contains(tp.Diagnostics, d => d.Message.StartsWith("QAIC"));
    }

    [Fact]
    public void Sodick_taper_angle_on_its_own_line_is_noticed()
    {
        var tp = Run("H000 = +000000.010000;", "TP 30.0;", "TN 5.0;", "G92 X0 Y0;", "G52 A0.;", "G42 H000;", "G01 X10.;", "A0.5;", "Y10.;", "G50 A0.;", "G40 H000;", "G01 X0 Y0;", "M02;");
        Assert.Contains(tp.Diagnostics, d => d.Message.StartsWith("Taper"));
        Assert.DoesNotContain(tp.Diagnostics, d => d.Message.Contains("Axis A"));
    }
}
