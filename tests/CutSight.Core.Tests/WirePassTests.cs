using CutSight.Core.Analysis;
using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;

namespace CutSight.Core.Tests;

public class WirePassTests
{
    private static readonly string[] Header =
        ["C001 = 1;", "C002 = 2;", "H000 = +000000.010000;", "H001 = +000000.200000;", "H002 = +000000.150000;", "H003 = +000000.130000;", "G92 X0 Y0;"];

    private static Toolpath Read(string[] lines) => Interpreter.Run(string.Join("\n", lines), new InterpreterOptions());

    private static Toolpath Run(params string[] lines) => Read([.. Header, .. lines, "M02;"]);

    /// <summary>A 20 × 20 opening from its start hole, counter-clockwise (the wire inside is on the left), back to the hole.</summary>
    private static string[] Opening(double x, string side, string register, bool reversed = false)
    {
        string P(double dx, double y) => FormattableString.Invariant($"G01 X{x + dx} Y{y};");
        string[] round = [P(10, -10), P(10, 10), P(-10, 10), P(-10, -10), P(0, -10)];
        string[] back = [P(-10, -10), P(-10, 10), P(10, 10), P(10, -10), P(0, -10)];
        return [$"{side} H000;", P(0, -10), register, .. reversed ? back : round, "G40 H000;", P(0, 0)];
    }

    private static string Jump(double x) => FormattableString.Invariant($"G00 X{x} Y0;");

    [Fact]
    public void Passes_back_and_forth_are_one_contour()
    {
        var tp = Run(["T91;", "C001;", .. Opening(0, "G41", "H001;"), "C002;", .. Opening(0, "G42", "H002;", true), .. Opening(0, "G41", "H003;"), "T90;"]);
        var shape = Assert.Single(WirePasses.Find(tp));
        Assert.True(shape.Closed);
        Assert.Equal(80, shape.Length, 6);
        Assert.Equal([WirePassKind.Rough, WirePassKind.Finish, WirePassKind.Finish], shape.Passes.Select(p => p.Kind));
        Assert.Equal([1, 2, 3], shape.Passes.Select(p => p.Register));
        Assert.Equal([false, true, false], shape.Passes.Select(p => p.Reversed));
        Assert.Equal(["C001", "C002", "C002"], shape.Passes.Select(p => p.Condition));
        Assert.Null(shape.Passes[0].Takes);
        Assert.Equal(0.05, shape.Passes[1].Takes!.Value, 9);
        Assert.Equal(0.02, shape.Passes[2].Takes!.Value, 9);
        Assert.Equal([0.07, 0.02, 0], shape.Passes.Select(p => Math.Round(p.Leaves!.Value, 9)));
        Assert.Empty(shape.Notes);

        // The way in and back from the start hole goes with its pass, without gaps or overlaps between the passes.
        var spans = shape.Passes.Select(p => p.Span).ToList();
        Assert.Equal((0, tp.ProgrammedMoves.Count - 1), (spans[0].First, spans[2].Last));
        Assert.Equal(spans[1].First, spans[0].Last + 1);
        Assert.Equal(spans[2].First, spans[1].Last + 1);
        Assert.True(spans[0].First < shape.Passes[0].FirstMove && spans[0].Last > shape.Passes[0].LastMove);
    }

    [Fact]
    public void All_contours_roughed_first_then_finished()
    {
        var tp = Run([
            "T91;", .. Opening(0, "G41", "H001;"), "T90;", Jump(50), "T91;", .. Opening(50, "G41", "H001;"), "T90;",
            Jump(0), "T91;", .. Opening(0, "G42", "H002;", true), "T90;", Jump(50), "T91;", .. Opening(50, "G42", "H002;", true), "T90;"]);
        var shapes = WirePasses.Find(tp);
        Assert.Equal(2, shapes.Count);
        Assert.All(shapes, s => Assert.Equal([1, 2], s.Passes.Select(p => p.Register)));
        Assert.All(shapes, s => Assert.Empty(s.Notes));
        Assert.True(shapes[0].Passes[1].FirstMove > shapes[1].Passes[0].LastMove);
    }

    [Fact]
    public void The_start_hole_belongs_in_the_waste()
    {
        // The same opening with the wire on its outside: the hole in the middle would be in the part.
        var tp = Run(["T91;", .. Opening(0, "G42", "H001;"), "T90;"]);
        var note = Assert.Single(Assert.Single(WirePasses.Find(tp)).Notes);
        Assert.Equal(DiagnosticSeverity.Warning, note.Severity);
        Assert.Contains("on the side of the part", note.Message);

        // A punch, cut from outside and the other way round: nothing to say.
        string[] Punch(double from) => ["T91;", "G42 H000;", "G01 X0 Y-10;", "H001;", "G01 X10 Y-10;", "G01 X10 Y10;", "G01 X-10 Y10;", "G01 X-10 Y-10;",
            "G01 X0 Y-10;", "G40 H000;", FormattableString.Invariant($"G01 X0 Y{from};"), "T90;"];
        Assert.Empty(Assert.Single(WirePasses.Find(Run(["G92 X0 Y-20;", .. Punch(-20)]))).Notes);
        note = Assert.Single(Assert.Single(WirePasses.Find(Run(["G92 X0 Y-10.6;", .. Punch(-10.6)]))).Notes);
        Assert.Equal(DiagnosticSeverity.Info, note.Severity);
        Assert.Contains("0.6 mm from the contour; a hole over Ø1.2", note.Message);
    }

    [Fact]
    public void Each_condition_has_its_speed()
    {
        string[] program = [.. Header, "T91;", "C001;", .. Opening(0, "G41", "H001;"), "C002;", .. Opening(0, "G42", "H002;", true), "C003;", "G01 X5;", "T90;", "M02;"];
        var rates = WireRates.Parse("C1 F2.5, c002=6")!;
        var tp = Interpreter.Run(string.Join("\n", program), new InterpreterOptions { WireRates = rates, WireFeedRate = 4 });
        double Feed(string condition) => Assert.Single(tp.ProgrammedMoves.Where(m => tp.ModeOf(m)?.Condition == condition).Select(m => m.Feed).Distinct());
        Assert.Equal([2.5, 6, 4], [Feed("C001"), Feed("C002"), Feed("C003")]);
        Assert.Equal(3, tp.Diagnostics.Count(d => d.Message.StartsWith("Wire time estimated", StringComparison.Ordinal)));

        // The comment of the program wins over what is set in the viewer.
        tp = Interpreter.Run(string.Join("\n", ["(CUTSIGHT RATE C001 F1.5)", .. program]), new InterpreterOptions { WireRates = rates });
        Assert.Equal([1.5, 6, 3], [Feed("C001"), Feed("C002"), Feed("C003")]);
    }

    [Fact]
    public void One_average_speed_for_all_the_passes_counts_the_contour_once()
    {
        // 80 mm round, three passes, 2 mm/min on average: 40 minutes for all of them, not for each.
        string[] program = ["T91;", .. Opening(0, "G41", "H001;"), .. Opening(0, "G42", "H002;", true), .. Opening(0, "G41", "H003;"), "T90;",
            Jump(50), "T91;", .. Opening(50, "G41", "H001;"), "T90;"];
        string text = string.Join("\n", [.. Header, .. program, "M02;"]);
        var tp = Interpreter.Run(text, new InterpreterOptions { WireFeedRate = 2, WireFeedIsAverage = true });
        var shapes = WirePasses.Find(tp);
        Assert.Equal([40, 40], shapes.Select(s => Math.Round(WireRates.Minutes(tp, s)!.Value, 6)));
        Assert.All(shapes, s => Assert.Equal(2, WireRates.AverageOf(tp, s)!.Value, 6));
        Assert.All(tp.Moves.Where(m => !m.IsRapid), m => Assert.Equal(tp.ProgrammedMoves[m.ProgramIndex].Feed, m.Feed));
        Assert.Equal(100, tp.Statistics.EstimatedTime.TotalMinutes, 2.0); // with 10 minutes in and back for each contour
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("average speed of a contour"));

        // An average for three passes only; the contour with one pass keeps the feed. A known condition wins.
        tp = Interpreter.Run("(CUTSIGHT RATE P3 F1.6)\n" + text, new InterpreterOptions { WireFeedRate = 2 });
        shapes = WirePasses.Find(tp);
        Assert.Equal([1.6, 2], shapes.Select(s => Math.Round(WireRates.AverageOf(tp, s)!.Value, 6)));
        tp = Interpreter.Run(text.Replace("H003;", "C003 H003;"), new InterpreterOptions { WireFeedRate = 2, WireFeedIsAverage = true, WireRates = WireRates.Parse("C003 F9")! });
        Assert.Equal([6, 6, 9], WirePasses.Find(tp)[0].Passes.Select(p => tp.ProgrammedMoves[p.LastMove].Feed));

        // A feed in the program is never changed.
        tp = Interpreter.Run(text.Replace("G01 X10 Y-10;", "G01 X10 Y-10 F5;"), new InterpreterOptions { WireFeedRate = 2, WireFeedIsAverage = true });
        Assert.Contains(tp.ProgrammedMoves, m => m.Feed == 5);
    }

    [Theory]
    [InlineData("P3 F2 p1=4", "P1 F4  P3 F2")]
    [InlineData("C001 F2.5  C002 F6", "C001 F2.5  C002 F6")]
    [InlineData("s1 2,5; S02 F6", "S1 F2.5  S2 F6")]
    [InlineData("C1 2.5, C2 6,", "C001 F2.5  C002 F6")]
    [InlineData("", "")]
    [InlineData("C001", null)]
    [InlineData("C001 F0", null)]
    [InlineData("C001 F2.5 fast", null)]
    [InlineData("X10 F2", null)]
    public void Speeds_are_read_as_written(string text, string? read) =>
        Assert.Equal(read, WireRates.Parse(text) is { } rates ? WireRates.Format(rates) : null);

    [Fact]
    public void The_tab_is_a_pass_of_its_own()
    {
        // A punch: 40 round it, the last 6 mm hold it until the finishing pass is done.
        var tp = Run("T91;", "G42 H001;", "G01 X3 Y5;", "X10;", "Y15;", "X-10;", "Y5;", "X-3;", "G40;", "G01 Y0;",
            "G41 H002;", "G01 Y5;", "X-10;", "Y15;", "X10;", "Y5;", "X3;", "G40;", "G01 Y0;",
            "G01 X-4 Y0;", "G42 H001;", "G01 X-3 Y5;", "X3;", "G40;", "G01 Y0;", "T90;");
        var shape = Assert.Single(WirePasses.Find(tp));
        Assert.Equal([WirePassKind.Rough, WirePassKind.Finish, WirePassKind.Tab], shape.Passes.Select(p => p.Kind));
        Assert.Equal(1, shape.Passes[2].Number);
        Assert.Equal(2, shape.Rounds);
        Assert.Empty(shape.Notes);
    }

    [Fact]
    public void A_pass_on_the_wrong_side_or_too_far_out_is_reported()
    {
        // Turned round, but still G41: the wire goes into the part.
        var wrong = Run(["T91;", .. Opening(0, "G41", "H001;"), .. Opening(0, "G41", "H002;", true), "T90;"]);
        var note = Assert.Single(Assert.Single(WirePasses.Find(wrong)).Notes);
        Assert.Equal(DiagnosticSeverity.Warning, note.Severity);
        Assert.Contains("other side", note.Message);
        Assert.Single(wrong.Diagnostics, d => d == note); // shown without Analyze, and only once with it
        Assert.Single(ProgramAnalyzer.Analyze(wrong, []).All, d => d == note);

        var far = Run(["T91;", .. Opening(0, "G41", "H002;"), .. Opening(0, "G42", "H001;", true), "T90;"]);
        note = Assert.Single(Assert.Single(WirePasses.Find(far)).Notes);
        Assert.Equal(DiagnosticSeverity.Warning, note.Severity);
        Assert.Contains("H001 is 0.05 mm larger", note.Message);
    }

    [Fact]
    public void A_missing_pass_and_a_roughing_condition_are_mentioned()
    {
        var tp = Run([
            "C001;", "T91;", .. Opening(0, "G41", "H001;"), .. Opening(0, "G42", "H002;", true), "T90;",
            Jump(50), "T91;", .. Opening(50, "G41", "H001;"), "T90;"]);
        var shapes = WirePasses.Find(tp);
        Assert.Contains("condition of the first pass (C001)", Assert.Single(shapes[0].Notes).Message);
        Assert.Contains("Contour 2 has 1 pass; another one in the program has 2", Assert.Single(shapes[1].Notes).Message);
        Assert.All(shapes.SelectMany(s => s.Notes), n => Assert.Equal(DiagnosticSeverity.Info, n.Severity));
    }

    [Fact]
    public void Without_compensation_every_threaded_stretch_is_a_contour()
    {
        var tp = Run("T91;", "G01 X10;", "Y10;", "X0;", "Y0;", "T90;", "G00 X50;", "T91;", "G01 X60;", "Y10;", "T90;");
        var shapes = WirePasses.Find(tp);
        Assert.Equal([true, false], shapes.Select(s => s.Closed));
        Assert.All(shapes, s => Assert.Null(Assert.Single(s.Passes).Offset));
        Assert.Empty(WirePasses.Find(Read(["G0 X0 Y0", "G1 X10 F100"])));
    }

    [Fact]
    public void Fanuc_passes_by_their_D_register_and_condition()
    {
        var tp = Read([
            "O0001", "G21", "G10 P1 R0.2", "G10 P2 R0.15", "G92 X0 Y0 I20. J0.", "M60",
            "D1 S1 G41 G01 X0 Y-10.", "X10.", "Y10.", "X-10.", "Y-10.", "X0.", "G40 G01 Y0",
            "D2 S2 G42 G01 X0 Y-10.", "X-10.", "Y10.", "X10.", "Y-10.", "X0.", "G40 G01 Y0", "M50", "M30"]);
        Assert.True(tp.IsWireEdm);
        var shape = Assert.Single(WirePasses.Find(tp));
        Assert.Equal([("S1", 0.2), ("S2", 0.15)], shape.Passes.Select(p => (p.Condition!, p.Offset!.Value)));
        Assert.Equal("D2", tp.WireRegister(shape.Passes[1].Register));
        Assert.Empty(shape.Notes);
    }
}
