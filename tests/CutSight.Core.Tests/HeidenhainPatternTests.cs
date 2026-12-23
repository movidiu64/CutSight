using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Klartext point patterns: PATTERN DEF, and point tables with SEL PATTERN, machined with CYCL CALL PAT.</summary>
public class HeidenhainPatternTests
{
    private static readonly string[] Drill =
    [
        "TOOL CALL 1 Z S2000 F200 ; D6 DRILL", "L Z+50 R0 FMAX M3",
        "CYCL DEF 200 DRILLING Q200=2 Q201=-10 Q206=150 Q202=20 Q210=0 Q203=+0 Q204=20 Q211=0",
    ];

    private static Toolpath Run(Func<string, (string Text, string Name)?>? files, string unit, params string[] lines) =>
        new Interpreter(new InterpreterOptions { NamedSubprogramSource = files }).Interpret($"0 BEGIN PGM TEST {unit}\n"
            + string.Join("\n", lines.Select((l, i) => $"{i + 1} {l}")) + $"\n{lines.Length + 1} END PGM TEST {unit}");

    private static Toolpath Pattern(params string[] lines) => Run(null, "MM", [.. Drill, .. lines, "CYCL CALL PAT FMAX", "L Z+50 R0 FMAX M30"]);

    /// <summary>Where the program drills: the bottom ends of its feed moves downwards.</summary>
    private static List<Vec3> Holes(Toolpath tp) =>
        tp.Moves.Where(m => m.Kind == MoveKind.Linear && m.End.Z < m.Start.Z - 1e-9).Select(m => m.End).ToList();

    private static void HolesAt(Toolpath tp, params (double X, double Y)[] expected)
    {
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);
        var holes = Holes(tp);
        Assert.Equal(expected.Length, holes.Count);
        foreach (var ((x, y), hole) in expected.Zip(holes))
        {
            Assert.Equal(x, hole.X, 6);
            Assert.Equal(y, hole.Y, 6);
        }
    }

    [Fact]
    public void Single_positions_absolute_and_incremental_over_several_lines()
    {
        var tp = Pattern("PATTERN DEF ~\n  POS1( X+10 Y+20 Z+0 ) ~\n  POS2( X+40 IY+5 Z+0 )");
        HolesAt(tp, (10, 20), (40, 25));
        Assert.All(Holes(tp), h => Assert.Equal(-10, h.Z, 6));
        Assert.All(tp.Moves.Where(m => m.Line == 7), m => Assert.Equal(1, m.Tool)); // on the line of the call
    }

    [Fact]
    public void A_row_turned_about_its_start() =>
        HolesAt(Pattern("PATTERN DEF ROW1 (X+10 Y+5 D+8 NUM3 ROT+90 Z+0)"), (10, 5), (10, 13), (10, 21));

    [Fact]
    public void A_grid_to_and_fro_and_the_frame_round_its_edge()
    {
        HolesAt(Pattern("PATTERN DEF PAT1 (X+0 Y+0 DX+10 DY+5 NUMX3 NUMY2 ROT+0 ROTX+0 ROTY+0 Z+0)"),
            (0, 0), (10, 0), (20, 0), (20, 5), (10, 5), (0, 5));
        HolesAt(Pattern("PATTERN DEF FRAME1 (X+0 Y+0 DX+10 DY+5 NUMX3 NUMY3 ROT+0 ROTX+0 ROTY+0 Z+0)"),
            (0, 0), (10, 0), (20, 0), (20, 5), (20, 10), (10, 10), (0, 10), (0, 5));
    }

    [Fact]
    public void Each_axis_of_a_grid_may_be_turned_on_its_own()
    {
        double c = Math.Cos(Math.PI / 6), s = Math.Sin(Math.PI / 6);
        HolesAt(Pattern("PATTERN DEF PAT1 (X+0 Y+0 DX+10 DY+10 NUMX2 NUMY2 ROT+0 ROTX+0 ROTY-30 Z+0)"),
            (0, 0), (10, 0), (10 + 10 * s, 10 * c), (10 * s, 10 * c));
    }

    [Fact]
    public void Full_circle_and_pitch_circle()
    {
        HolesAt(Pattern("PATTERN DEF CIRC1 (X+50 Y+40 D20 START+90 NUM4 Z+0)"), (50, 50), (40, 40), (50, 30), (60, 40));
        HolesAt(Pattern("PATTERN DEF PITCHCIRC1 (X+0 Y+0 D20 START+0 STEP-90 NUM3 Z+0)"), (10, 0), (0, -10), (-10, 0));
    }

    [Fact]
    public void The_height_of_a_pattern_adds_to_the_surface_and_the_tool_clears_both()
    {
        // The call at Z5 is lower than Q204: between the points the tool is Q204 over the surface.
        var tp = Run(null, "MM", [.. Drill, "Q5 = 12", "PATTERN DEF POS1 (X+Q5 Y+0 Z+0) POS2 (X+30 Y+0 Z+15)",
            "L Z+5 R0 FMAX", "CYCL CALL PAT F5000", "L X+60 Y+0 R0 FMAX M99", "L Z+50 R0 FMAX M30"]);
        var holes = Holes(tp);
        Assert.Equal([-10, 5, -10], holes.Select(h => Math.Round(h.Z, 6)));
        Assert.Equal(12, holes[0].X, 6);
        var across = tp.Moves.Where(m => m.Line == 7 && m.Start.X != m.End.X).ToList();
        Assert.Equal([20, 35], across.Select(m => Math.Round(m.End.Z, 6)));
        Assert.All(across, m => Assert.Equal((MoveKind.Linear, 5000.0), (m.Kind, m.Feed)));
    }

    private const string Table = "BEGIN HOLES.PNT MM\r\nNR    X          Y          Z          FADE\r\n0     +10        +20        +0\r\n1     +30        +20        +0         1\r\n2     +50                   -5\r\n[END]\r\n";

    [Fact]
    public void A_point_table_beside_the_program()
    {
        string? asked = null;
        var tp = Run(name =>
        {
            asked = name;
            return (Table, "holes.pnt");
        }, "MM", [.. Drill, "SEL PATTERN \"TNC:\\JOBS\\HOLES.PNT\"", "CYCL CALL PAT FMAX M8", "L Z+50 R0 FMAX M30"]);
        Assert.Equal("HOLES.PNT", asked);
        HolesAt(tp, (10, 20), (50, 0)); // the second is hidden; an empty cell is 0
        Assert.Equal([-10, -15], Holes(tp).Select(h => Math.Round(h.Z, 6)));
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("2 points read from holes.pnt; 1 hidden"));
    }

    [Fact]
    public void An_inch_table_in_a_program_in_mm_and_a_table_of_newer_software()
    {
        const string text = "BEGIN A.PNT INCH Version:'Update:0' Date:2026-12-22\n#STRUCTBEGIN\nX Num -9.9 9.9 3\n#STRUCTEND\nNR X Y Z\n0 +1 +2 +0\n1 -1 +0.5 +0\n[END]\n";
        HolesAt(Run(_ => (text, "A.PNT"), "MM", [.. Drill, "SEL PATTERN \"A\"", "CYCL CALL PAT FMAX", "L Z+50 R0 FMAX M30"]),
            (25.4, 50.8), (-25.4, 12.7));
    }

    [Fact]
    public void What_is_missing_is_named_and_nothing_is_machined()
    {
        foreach (var (lines, message) in new (string[], string)[]
        {
            (["CYCL CALL PAT FMAX"], "without points"),
            (["PATTERN DEF POS1 (X+1 Y+1 Z+0)", "SEL PATTERN \"NONE.PNT\"", "CYCL CALL PAT FMAX"], "NONE.PNT is not in the folder"),
            (["PATTERN DEF ROW1 (X+0 Y+0 D+5 NUM0 ROT+0 Z+0)", "CYCL CALL PAT FMAX"], "number of positions"),
        })
        {
            var tp = Run(null, "MM", [.. Drill, .. lines]);
            Assert.Contains(tp.Diagnostics, d => d.Message.Contains(message));
            Assert.Empty(Holes(tp));
        }
    }

    [Fact]
    public void An_SL_cycle_runs_at_each_point_as_a_datum_shift()
    {
        string[] Program(params string[] call) =>
        [
            "TOOL CALL 1 Z S2000 F200 ; D6 END MILL", "L Z+50 R0 FMAX M3", "CYCL DEF 14.0 CONTOUR", "CYCL DEF 14.1 CONTOUR LABEL 1",
            "CYCL DEF 20 CONTOUR DATA Q1=-4 Q2=+1 Q3=+0 Q4=+0 Q5=+0 Q6=2 Q7=+20 Q8=0 Q9=+1",
            "CYCL DEF 22 ROUGH-OUT Q10=-4 Q11=100 Q12=300 Q18=0 Q19=0", .. call, "L Z+50 R0 FMAX", "L X+0 Y+0 R0 FMAX M30",
            "LBL 1", "L X-10 Y-10 RR", "L Y+10", "L X+10", "L Y-10", "L X-10", "LBL 0",
        ];
        var once = Run(null, "MM", Program("CYCL CALL"));
        var tp = Run(null, "MM", Program("PATTERN DEF POS1 (X+20 Y+0 Z+0) POS2 (X+60 Y+30 Z-1)", "CYCL CALL PAT FMAX"));
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Bounds(once, _ => true, out var min, out var max);
        Bounds(tp, m => m.End.X < 40, out var firstMin, out var firstMax);
        Bounds(tp, m => m.End.X > 40, out var secondMin, out var secondMax);
        Assert.True(max.X - min.X > 5);
        Close(min + new Vec3(20, 0, 0), firstMin);
        Close(max + new Vec3(20, 0, 0), firstMax);
        Close(min + new Vec3(60, 30, -1), secondMin);
        Close(max + new Vec3(60, 30, -1), secondMax);
        Assert.Equal((0, 0, 50), (tp.Moves[^1].End.X, tp.Moves[^1].End.Y, tp.Moves[^1].End.Z)); // the datum is back

        static void Close(Vec3 a, Vec3 b) => Assert.True((a - b).Length < 1e-6, $"{a} {b}");
        static void Bounds(Toolpath path, Func<Move, bool> which, out Vec3 min, out Vec3 max)
        {
            var ends = path.Moves.Where(m => !m.IsRapid && which(m)).Select(m => m.End).ToList();
            min = new Vec3(ends.Min(e => e.X), ends.Min(e => e.Y), ends.Min(e => e.Z));
            max = new Vec3(ends.Max(e => e.X), ends.Max(e => e.Y), ends.Max(e => e.Z));
        }
    }
}
