using CutSight.Core.GCode;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>A thin pin or web is told however deep the rapid goes: also when the tool comes out under the part.</summary>
public class PinBelowTheToolTests
{
    private static IReadOnlyList<Collision> Hits(string stock, string moves, string tool = "D10 FL20 SO40", string control = "linuxcnc", int cells = 800)
    {
        var (dialect, machine) = ControlCatalog.All[control];
        var path = Interpreter.Run($"(CUTSIGHT STOCK {stock})\n(CUTSIGHT T1 {tool})\nG21 G90 G17\nT1 M6\nG0 Z80.\n{moves}\nG0 Z80.\nM30\n", new InterpreterOptions { Dialect = dialect, Machine = machine });
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return MaterialSimulation.Run(path, StockBox.Automatic(path)!, cells).Collisions;
    }

    private static string Circles(double radius) => FormattableString.Invariant(
        $"G0 X{200.25 + radius} Y200.\nG0 Z2.\nG3 X{200.25 + radius} Y200. Z-5. I{-radius} J0 F200\nG3 X{200.25 + radius} Y200. Z-11. I{-radius} J0\nG3 X{200.25 + radius} Y200. I{-radius} J0\nG0 Z5.");

    [Theory]
    [InlineData("X0 Y0 Z-10 X600 Y400 Z0")]
    [InlineData("D400 Z-10 Z0 X200 Y200")]
    public void A_pin_in_a_through_hole_is_told_at_any_depth(string stock)
    {
        foreach (string down in new[] { "-9", "-9.99", "-10", "-10.01", "-10.5", "-11", "-19" })
        {
            string moves = $"{Circles(5.25)}\nG0 X200.25 Y200.\nG0 Z{down}";
            var hit = Assert.Single(Hits(stock, moves));
            Assert.Equal((12, CollisionKind.Rapid), (hit.Line, hit.Kind));
            Assert.Equal(Math.Min(10, -double.Parse(down, System.Globalization.CultureInfo.InvariantCulture)), hit.Depth, 0.1);
            // Without the pin the same rapid is clear.
            Assert.Empty(Hits(stock, moves.Replace(Circles(5.25), Circles(4.9) + "\n" + Circles(5.25))));
        }
    }

    [Fact]
    public void A_rapid_at_a_good_height_after_one_below_the_part_is_told_too()
    {
        // The first rapid goes down beside the pin, the second one over it, higher.
        var hits = Hits("X0 Y0 Z-10 X600 Y400 Z0", $"{Circles(5.25)}\nG0 X205.5 Y200.\nG0 Z-12.\nG0 Z5.\nG0 X200.25 Y200.\nG0 Z-6.");
        Assert.Equal((15, CollisionKind.Rapid), Assert.Single(hits) is var hit ? (hit.Line, hit.Kind) : default);
    }

    [Theory]
    [InlineData(-9)]
    [InlineData(-10.5)]
    public void A_web_between_two_through_slots_is_told(double z)
    {
        string Slots(double y) => FormattableString.Invariant($"G0 X50. Y50.\nG0 Z2.\nG1 Z-11. F200\nX550.\nG0 Z5.\nG0 X50. Y{y}\nG0 Z2.\nG1 Z-11.\nX550.\nG0 Z5.\nG0 X300. Y{(50 + y) / 2}\nG0 Z{z}");
        var hit = Assert.Single(Hits("X0 Y0 Z-10 X600 Y400 Z0", Slots(60.08)));
        Assert.Equal((16, CollisionKind.Rapid), (hit.Line, hit.Kind));
        Assert.Empty(Hits("X0 Y0 Z-10 X600 Y400 Z0", Slots(60)));
    }

    /// <summary>At the side of a bar that lies the material ends higher than in its middle.</summary>
    [Theory]
    [InlineData(-10, true)]
    [InlineData(-25, true)]
    [InlineData(-45, true)]
    [InlineData(-45, false)]
    public void A_web_at_the_side_of_a_bar_is_told(double z, bool web)
    {
        string moves = FormattableString.Invariant($"G0 X50. Y14.\nG0 Z45.\nG1 Z-45. F200\nX150.\nG0 Z45.\nG0 X50. Y{(web ? 24.1 : 24)}\nG1 Z-45.\nX150.\nG0 Z45.\nG0 X100. Y19.05\nG0 Z{z}");
        var hits = Hits("D60 X0 X200", moves, "D10 FL100 SO110", "haas", 300);
        Assert.Equal(web ? [(15, CollisionKind.Rapid)] : [], hits.Select(h => (h.Line, h.Kind)));
    }

    /// <summary>The same with the part turned over on a rotary table: the tool leans in the part.</summary>
    [Fact]
    public void A_pin_is_told_when_the_part_is_turned()
    {
        string moves = "G0 A90.\nG0 X105.5 Y0\nG0 Z25.\nG3 X105.5 Y0 Z-21. I-5.25 J0 F200\nG3 X105.5 Y0 I-5.25 J0\nG0 Z25.\nG0 X100.25 Y0\nG0 Z";
        foreach (string z in new[] { "-19.", "-21.", "-30." })
        {
            var hits = Hits("X0 Y-20 Z-50 X300 Y20 Z50", moves + z, "D10 FL60 SO70", "haas", 800);
            Assert.Equal((12, CollisionKind.Rapid), Assert.Single(hits) is var hit ? (hit.Line, hit.Kind) : default);
        }
    }
}
