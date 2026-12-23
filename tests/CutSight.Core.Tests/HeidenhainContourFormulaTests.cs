using CutSight.Core.GCode;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Heidenhain contours by formula (SEL CONTOUR, DECLARE CONTOUR, CONTOUR DEF), programs called from other files, and cycle 275.</summary>
public class HeidenhainContourFormulaTests
{
    private static readonly string[] Data = ["CYCL DEF 20 CONTOUR DATA ~", "Q1=-10 ~", "Q2=+1 ~", "Q3=+0 ~", "Q4=+0 ~", "Q5=+0 ~", "Q6=+2 ~", "Q7=+30 ~", "Q8=+0 ~", "Q9=+1"];
    private const string RoughOut = "CYCL DEF 22 ROUGH-OUT Q10=+5 Q11=100 Q12=500 Q18=0 Q19=0 Q208=0";
    private const string Sides = "CYCL DEF 24 SIDE FINISHING Q9=+1 Q10=+20 Q11=100 Q12=500 Q14=+0";

    /// <summary>Files beside the program: two squares that overlap from X30 to X50, and a circle placed by Q parameters.</summary>
    private static readonly Dictionary<string, string> Files = new(StringComparer.OrdinalIgnoreCase)
    {
        ["LEFT"] = "BEGIN PGM LEFT MM\nL X+10 Y+10 R0 FMAX\nL X+50\nL Y+70\nL X+10\nL Y+10\nEND PGM LEFT MM",
        ["RIGHT"] = "0 BEGIN PGM RIGHT MM\n1 L X+30 Y+20\n2 L X+90\n3 L Y+60\n4 L X+30\n5 L Y+20\n6 END PGM RIGHT MM",
        ["ROUND"] = "BEGIN PGM ROUND MM\nCC X+Q1 Y+Q2\nLP PR+Q3 PA+0\nCP IPA+360 DR+\nEND PGM ROUND MM",
        ["HOLE"] = "BEGIN PGM HOLE MM\nBLK FORM 0.1 Z X-500 Y+0 Z-1\nLBL 1\nL X+Q50 R0 FMAX\nL Z-3 F100\nLBL 0\nL Z+5 FMAX\nQ50 = Q50 + 10\nCALL LBL 1 REP 1\nL Z+5 FMAX\nEND PGM HOLE MM",
        ["ISO"] = "%ISO G71 *\nN10 G00 X+1 *",
    };

    private static Toolpath Run(string program, bool clean = true)
    {
        var tp = Interpreter.Run(program, new InterpreterOptions
        {
            NamedSubprogramSource = name => Files.TryGetValue(name, out string? text) ? (text, name + ".H") : null,
        });
        if (clean)
            Assert.DoesNotContain(tp.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);
        Assert.All(tp.Moves, m => Assert.InRange(m.Line, 0, tp.LineCount - 1));
        Assert.All(tp.Diagnostics, d => Assert.InRange(d.Line, 0, tp.LineCount - 1));
        return tp;
    }

    private static string Program(string contour, string[] cycles, params string[] subprograms) => string.Join("\n",
    [
        "BEGIN PGM T MM", "BLK FORM 0.1 Z X+0 Y+0 Z-20", "BLK FORM 0.2 X+100 Y+80 Z+0", contour, .. Data, "TOOL CALL \"D8 MILL FL40 SO60\" Z S2000",
        "L Z+50 R0 FMAX M3", .. cycles, "L Z+60 R0 FMAX M30", .. subprograms, "END PGM T MM",
    ]);

    private static Func<double, double, double> Cut(Toolpath tp)
    {
        var (map, collisions) = MaterialSimulation.RunAll(tp, StockBox.Automatic(tp)!, 500);
        Assert.Empty(collisions);
        return (x, y) => map[(int)(x / map.Cell), (int)(y / map.Cell)];
    }

    [Theory]
    [InlineData("QC1 | QC2", true, true, true)]
    [InlineData("QC1 & QC2", false, true, false)]
    [InlineData("QC1 \\ QC2", true, false, false)]
    [InlineData("(QC2 \\ QC1)", false, false, true)]
    [InlineData("QC1 ^ QC2", true, false, true)]
    [InlineData("( QC 1 | QC 2 ) \\ ( QC1 & QC2 )", true, false, true)]
    [InlineData("QC2", false, true, true)]
    public void A_formula_puts_contours_of_other_programs_together(string formula, bool left, bool common, bool right)
    {
        Files["MODEL"] = $"BEGIN PGM MODEL MM\nDECLARE CONTOUR QC1 = \"LEFT.H\"\nDECLARE CONTOUR QC2 = \"TNC:\\PARTS\\RIGHT.H\"\nQC10 = {formula}\nEND PGM MODEL MM";
        var z = Cut(Run(Program("SEL CONTOUR \"MODEL.H\"", [RoughOut, "CYCL CALL", Sides, "CYCL CALL"])));
        Assert.Equal(left ? -10 : 0, z(20, 40), 6);
        Assert.Equal(common ? -10 : 0, z(40, 40), 6);
        Assert.Equal(right ? -10 : 0, z(70, 40), 6);
        Assert.Equal(0, z(70, 15), 6);
    }

    [Fact]
    public void A_contour_is_read_with_the_Q_parameters_it_is_declared_with()
    {
        // The model sets Q1 – Q3, which are the depth, the overlap and the allowance of cycle 20 too: those stay.
        Files["CIRCLES"] = "BEGIN PGM CIRCLES MM\nQ1 = 25\nQ2 = 40\nQ3 = 15\nDECLARE CONTOUR QC1 = \"ROUND\"\nFN 0: Q1 = +75\nDECLARE CONTOUR QC2 = \"ROUND\"\n"
            + "FN 0: Q3 = +6\nDECLARE CONTOUR QC3 = \"ROUND\"\nQC10 = QC1 | QC2\nQC10 = QC10 \\ QC3\nEND PGM CIRCLES MM";
        var z = Cut(Run(Program("SEL CONTOUR \"CIRCLES\"", [RoughOut, "CYCL CALL", Sides, "CYCL CALL"])));
        Assert.Equal(-10, z(25, 40), 6);
        Assert.Equal(-10, z(25, 54), 6);
        Assert.Equal(0, z(50, 40), 6);
        Assert.Equal(-10, z(75, 54), 6);
        Assert.Equal(0, z(75, 40), 6);
    }

    [Fact]
    public void Subcontours_with_a_depth_of_their_own_are_machined_in_layers()
    {
        string[] shapes =
        [
            "LBL 1", "L X+10 Y+10", "L X+50", "L Y+70", "L X+10", "L Y+10", "LBL 0",
            "LBL \"SHALLOW\"", "L X+30 Y+20", "L X+90", "L Y+60", "L X+30", "L Y+20", "LBL 0",
            "LBL 3", "CC X+70 Y+40", "LP PR+5 PA+0", "CP IPA+360 DR+", "LBL 0",
            "LBL 4", "CC X+24 Y+40", "LP PR+4 PA+0", "CP IPA+360 DR+", "LBL 0",
        ];
        string[] cycles = [RoughOut, "CYCL CALL", "CYCL DEF 23 FLOOR Q11=100 Q12=500", "CYCL CALL", Sides, "CYCL CALL"];
        var z = Cut(Run(Program("CONTOUR DEF P1 = LBL 1 P2 = LBL \"SHALLOW\" DEPTH6 ~\n  I3 = LBL 3 DEPTH2.5 ~ ; its top is below the surface\n  I4 = LBL 4", cycles, shapes)));
        Assert.Equal(-10, z(40, 40), 6);
        Assert.Equal(-6, z(82, 40), 6);
        Assert.Equal(-2.5, z(70, 40), 6);
        Assert.Equal(0, z(24, 40), 6); // the island without a depth reaches up to the surface
        Assert.Equal(-10, z(12, 40), 6);
    }

    [Theory]
    [InlineData("SEL CONTOUR \"NOWHERE\"", "NOWHERE is not in the folder")]
    [InlineData("CONTOUR DEF P1 = \"ISO.I\"", "not a Klartext program")]
    [InlineData("CONTOUR DEF I1 = \"LEFT\"", "must begin with a pocket")]
    [InlineData("CONTOUR DEF P1 = \"LEFT\" V2 = \"RIGHT\"", "not read")]
    [InlineData("SEL CONTOUR \"LEFT\"", "declares no contour")]
    public void A_contour_that_is_not_there_says_so(string contour, string message)
    {
        var tp = Run(Program(contour, [RoughOut, "CYCL CALL"]), clean: false);
        Assert.Contains(tp.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning && d.Message.Contains(message));
    }

    [Theory]
    [InlineData("QC1 | QC7", "QC7 is not declared")]
    [InlineData("QC1 + QC2", "not simulated")]
    [InlineData("(QC1 | QC2", "not simulated")]
    [InlineData("QC1 | QC2 \\ QC1", "from left to right")]
    public void A_formula_that_is_not_clear_says_so(string formula, string message)
    {
        Files["BAD"] = $"BEGIN PGM BAD MM\nDECLARE CONTOUR QC1 = \"LEFT\"\nDECLARE CONTOUR QC2 = \"RIGHT\"\nQC10 = {formula}\nEND PGM BAD MM";
        var tp = Run(Program("SEL CONTOUR \"BAD\"", [RoughOut, "CYCL CALL"]), clean: false);
        var found = Assert.Single(tp.Diagnostics, d => d.Message.Contains(message));
        Assert.StartsWith("In BAD.H: ", found.Message);
        Assert.Equal(3, found.Line); // the line that names the program
    }

    [Fact]
    public void A_called_program_runs_with_the_callers_parameters()
    {
        var tp = Run("BEGIN PGM T MM\nTOOL CALL \"D8 MILL\" Z S2000\nQ50 = 20\nL Y+5 R0 FMAX\nCALL PGM HOLE.H\nLBL 1\nL X+0\nLBL 0\nCALL PGM HOLE.H\nEND PGM T MM");
        // HOLE runs through its own label's end (LBL 0) and repeats its section once; the label 1 of the caller is another one.
        Assert.Equal([20.0, 30, 40, 50], tp.Moves.Where(m => m.End.Z == -3 && m.Start.Z != -3).Select(m => m.End.X));
        Assert.Equal([4, 8], tp.Moves.Where(m => m.End.Z == -3).Select(m => m.Line).Distinct());
        Assert.Null(tp.Blank);
    }

    [Fact]
    public void Programs_that_call_each_other_for_ever_stop()
    {
        Files["LOOP"] = "BEGIN PGM LOOP MM\nL IX+1\nCALL PGM LOOP\nEND PGM LOOP MM";
        var tp = Run("BEGIN PGM T MM\nTOOL CALL 1 Z\nL X+0 Y+0 F100\nCALL PGM LOOP\nEND PGM T MM", clean: false);
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("deep"));
        Assert.True(tp.Moves[^1].End.X < 20);
    }

    [Fact]
    public void A_contour_opened_on_its_own_is_drawn_without_errors()
    {
        var tp = Run(Files["LEFT"]);
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Info && d.Message.StartsWith("Contour description"));
        Assert.Equal([1, 2, 3, 4, 5], tp.Moves.Select(m => m.Line));
        Assert.All(tp.Moves.Where(m => !m.IsRapid), m => Assert.True(m.Feed > 0));
    }

    [Fact]
    public void A_contour_with_parameters_from_outside_names_them()
    {
        var tp = Run(Files["ROUND"]);
        Assert.Empty(tp.Moves);
        var message = Assert.Single(tp.Diagnostics, d => d.Message.StartsWith("Contour description"));
        Assert.Contains("Q1, Q2, Q3 get their values there", message.Message);
        Assert.Equal(1, message.Line);
        // With values of its own it is drawn.
        Assert.Equal(15, Run(Files["ROUND"].Replace("CC X", "Q1 = 30\nFN 0: Q2 = +20\nQ3 = Q1 / 2\nCC X")).Moves[^1].Start.X - 30, 6);
    }

    [Theory]
    [InlineData("L X+40\nCALL LBL 1")]
    [InlineData("L X+40\nL Z-5")]
    [InlineData("L X+40 M3")]
    [InlineData("TOOL CALL 5 Z S100\nL X+40")]
    public void A_program_that_machines_still_needs_its_feed(string line)
    {
        var tp = Run($"BEGIN PGM T MM\nL X+0 Y+0 R0 FMAX\n{line}\nEND PGM T MM", clean: false);
        Assert.Contains(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("without a feed"));
    }

    [Fact]
    public void A_formula_opened_on_its_own_draws_its_outline()
    {
        var tp = Run("0 BEGIN PGM MODEL MM\n1 DECLARE CONTOUR QC1 = \"LEFT\"\n2 DECLARE CONTOUR QC2 = \"RIGHT\" DEPTH4\n3 QC10 = QC1 | QC2\n4 END PGM MODEL MM");
        Assert.Contains(tp.Diagnostics, d => d.Message.StartsWith("Contour formula"));
        Assert.All(tp.Moves, m => Assert.Equal(3, m.Line));
        // Both squares together at the top, the one without a depth of its own below 4 mm.
        double Length(double z) => tp.Moves.Where(m => !m.IsRapid && m.End.Z == z).Sum(m => m.Length);
        Assert.Equal(280, Length(0), 6);
        Assert.Equal(200, Length(-4), 6);
        Assert.Empty(Run("BEGIN PGM M MM\nDECLARE CONTOUR QC1 = \"NOWHERE\"\nQC2 = QC1\nEND PGM M MM", clean: false).Moves);
    }

    private static string Slot(string q, params string[] contour) => Program("CYCL DEF 14.0 CONTOUR\nCYCL DEF 14.1 CONTOUR LABEL 1",
        [$"CYCL DEF 275 TROCHOIDAL SLOT {q}", "CYCL CALL"], ["LBL 1", .. contour, "LBL 0"]);

    private const string Usual = "Q215=+0 Q219=+14 Q368=+0.5 Q436=+2 Q207=800 Q351=+1 Q201=-8 Q202=+4 Q206=150 Q338=+0 Q385=300 Q200=2 Q203=+0 Q204=50 Q366=2";

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void A_trochoidal_slot_is_as_wide_as_asked_for(int climb)
    {
        var tp = Run(Slot(Usual.Replace("Q351=+1", $"Q351={climb}"), "L X+20 Y+20 R0", "L X+60", "RND R12", "L Y+60"));
        var z = Cut(tp);
        Assert.All(new[] { (20.0, 20.0), (40, 26.7), (40, 13.3), (14, 20), (60, 60), (66.7, 45), (53.3, 45), (60, 66.5) }, p => Assert.Equal(-8, z(p.Item1, p.Item2), 6));
        Assert.All(new[] { (40.0, 27.4), (40, 12.6), (12.6, 20), (67.4, 45), (52.6, 45), (60, 67.4) }, p => Assert.Equal(0, z(p.Item1, p.Item2), 6));
        // Circles of 2.5 mm, two halves each, in the direction of climb or up-cut milling.
        var circles = tp.Moves.Where(m => m.IsArc && m.Feed == 800).ToList();
        Assert.True(circles.Count > 100);
        Assert.All(circles, m => Assert.Equal(2.5, Math.Sqrt(Math.Pow(m.End.X - m.Center.X, 2) + Math.Pow(m.End.Y - m.Center.Y, 2)), 6));
        Assert.All(tp.Moves.Where(m => m.IsArc && m.Feed == 800), m => Assert.Equal(climb > 0 ? MoveKind.ArcCounterClockwise : MoveKind.ArcClockwise, m.Kind));
        Assert.Equal([-4, -8], circles.Select(m => m.End.Z).Distinct().OrderDescending());
        Assert.Contains(tp.Moves, m => m.Feed == 300 && !m.IsArc);
        Assert.Equal(-8, tp.Moves.Where(m => m.Feed == 300).Min(m => m.End.Z), 6);
    }

    [Fact]
    public void An_open_slot_begins_at_the_point_its_APPR_gives()
    {
        var tp = Run(Slot(Usual, "APPR LT X+80 Y+40 LEN30 R0", "L X+30"));
        var z = Cut(tp);
        Assert.Equal(-8, z(99, 40), 6);
        Assert.Equal(-8, z(24, 40), 6);
        var down = tp.Moves.First(m => m.End.Z < 0);
        Assert.Equal((110.0, 40.0), (down.End.X, down.End.Y)); // straight down, beside the workpiece
        Assert.Equal((110.0, 40.0), (down.Start.X, down.Start.Y));
    }

    [Fact]
    public void A_ring_slot_has_two_walls()
    {
        var z = Cut(Run(Slot(Usual, "CC X+50 Y+40", "LP PR+25 PA+0", "CP IPA+360 DR+")));
        Assert.All(new[] { 18.4, 25, 31.6 }, r => Assert.Equal(-8, z(50, 40 + r), 6));
        Assert.All(new[] { 17.5, 32.5 }, r => Assert.Equal(0, z(50 + r, 40), 6));
    }

    [Fact]
    public void A_slot_as_wide_as_the_tool_is_cut_along_its_middle()
    {
        var tp = Run(Slot(Usual.Replace("Q219=+14", "Q219=+8").Replace("Q366=2", "Q366=0"), "L X+20 Y+20", "L X+60"));
        Assert.DoesNotContain(tp.Moves, m => m.IsArc);
        Assert.Equal(-8, Cut(tp)(40, 20), 6);
    }

    [Theory]
    [InlineData("Q219=+14", "Q219=+6", "does not fit")]
    [InlineData("Q436=+2", "Q436=+0", "Q436")]
    [InlineData("Q202=+4", "Q202=+0", "Q202")]
    [InlineData("Q201=-8", "Q201=+8", "positive")]
    [InlineData("Q436=+2", "Q436=+0.0001", "too many")]
    [InlineData("Q219=+14", "Q219=+30", "twice the tool")]
    [InlineData("Q215=+0", "Q215=+2 Q368=+0", "nothing to finish")]
    public void A_slot_that_cannot_be_cut_says_why(string from, string to, string message)
    {
        string q = to.Contains("Q368") ? Usual.Replace("Q368=+0.5 ", "") : Usual;
        var tp = Run(Slot(q.Replace(from, to), "L X+20 Y+20", "L X+60"), clean: false);
        Assert.Contains(tp.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning && d.Message.Contains(message));
    }
}
