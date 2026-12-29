using CutSight.Core.GCode;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Several tools can come to one line, in a subprogram: each is told by itself, with its own depth and as sure as its own sizes are.</summary>
public class CollisionsByToolTests
{
    private static Toolpath Read(string program, string control)
    {
        var (dialect, machine) = ControlCatalog.All[control];
        var path = Interpreter.Run(program, new InterpreterOptions { Dialect = dialect, Machine = machine });
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return path;
    }

    private const string Mill = "(CUTSIGHT STOCK X0 Y0 Z-40 X90 Y40 Z0)\n(CUTSIGHT T1 D5)\n(CUTSIGHT T2 D10 FL6 SO14 SH10 HOLDER D30 L40)\nG21 G90 G17\n"
        + "T1 M6\nG0 X20. Y20. Z30.\nG0 Z2.\n#1=-21.\n<>G0 Z40.\nT2 M6\nG0 X65. Y20. Z30.\nG0 Z2.\n#1=-24.\n<>G0 Z40.\nM30\n";

    private const string Lathe = "(CUTSIGHT STOCK D60 Z-120 Z0)\n(CUTSIGHT T1 CNMG120408 SH25)\n(CUTSIGHT T2 GROOVE W3 R0.2 SH20)\nG21 G18 G99\nG28 U0 W0\n"
        + "T0101\nG97 S700 M3\nG0 X70. Z5.\nG0 Z-12.\n#1=56.\n<>G0 Z5.\nG28 U0 W0\nT0202\nG97 S700 M3\nG0 X70. Z5.\nG0 Z-70.\n#1=50.\n<>G0 Z5.\nM30\n";

    [Theory]
    [InlineData("fanuc", Mill, "G1 Z#1 F100.\nG0 Z30.\n")]
    [InlineData("fanuc-lathe", Lathe, "G0 X#1\nG0 X70.\n")]
    public void A_subprogram_tells_the_same_as_its_blocks_written_out(string control, string program, string blocks)
    {
        List<(int, CollisionKind, double, DiagnosticSeverity)> Told(string text)
        {
            var path = Read(text, control);
            var stock = StockBox.Automatic(path)!;
            var hits = path.IsTurning ? TurnedSimulation.Run(path, stock).Collisions : MaterialSimulation.Run(path, stock, 300).Collisions;
            return [.. hits.Select(c => (c.Tool, c.Kind, c.Depth, c.SeverityIn(path)))];
        }

        var written = Told(program.Replace("<>", blocks));
        Assert.Contains(written, c => c.Item1 == 1);
        Assert.Contains(written, c => c is (2, _, _, DiagnosticSeverity.Error));
        Assert.Equal(written, Told(program.Replace("<>", "M98 P2001\n") + "O2001\n" + blocks + "M99\n"));
    }

    [Fact]
    public void Two_tools_in_the_chuck_on_one_line_are_two()
    {
        const string program = "(CUTSIGHT STOCK D60 Z-120 Z0)\n(CUTSIGHT CHUCK D165 Z-80 L30 J100)\n(CUTSIGHT T1 CNMG120408 SH25)\n(CUTSIGHT T2 GROOVE W3 R0.2 SH20)\nG21 G18 G99\nG28 U0 W0\n"
            + "T0101\nG0 X70. Z5.\n#1=-92.\nM98 P2001\nG28 U0 W0\nT0202\nG0 X70. Z5.\n#1=-95.\nM98 P2001\nM30\nO2001\nG0 Z#1\nG0 Z5.\nM99\n";
        var path = Read(program, "fanuc-lathe");
        Assert.NotNull(path.Settings?.Fixture);
        var hits = LatheFixtureCheck.Run(path, path.Settings.Fixture, StockBox.Automatic(path)).Hits;
        Assert.Equal([1, 2], hits.Select(h => h.Tool).Distinct().Order());
    }

    [Theory]
    [InlineData("FL6 SO14", DiagnosticSeverity.Error, DiagnosticSeverity.Error)]
    [InlineData("SO14", DiagnosticSeverity.Warning, DiagnosticSeverity.Error)]
    [InlineData("FL6", DiagnosticSeverity.Error, DiagnosticSeverity.Warning)]
    [InlineData("", DiagnosticSeverity.Warning, DiagnosticSeverity.Warning)]
    public void A_contact_is_an_error_when_the_length_is_given(string lengths, DiagnosticSeverity shank, DiagnosticSeverity holder)
    {
        var path = Read($"(CUTSIGHT STOCK X0 Y0 Z-60 X90 Y40 Z0)\n(CUTSIGHT T1 D4 {lengths} SH4 HOLDER D30 L40)\nG21 G90 G17\nT1 M6\nG0 X20. Y20. Z30.\nG1 Z-20. F100\nM30\n", "fanuc");
        var told = MaterialSimulation.Run(path, StockBox.Automatic(path)!, 300).Collisions.Select(c => (c.Kind, c.SeverityIn(path)));
        Assert.Equal([(CollisionKind.Shank, shank), (CollisionKind.Holder, holder)], told);
    }
}
