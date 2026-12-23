using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

public class FixtureTests
{
    /// <summary>A box as 12 triangles.</summary>
    private static StlMesh Box(Vec3 min, Vec3 max)
    {
        Vec3 P(int x, int y, int z) => new(x == 0 ? min.X : max.X, y == 0 ? min.Y : max.Y, z == 0 ? min.Z : max.Z);
        var t = new List<(Vec3, Vec3, Vec3)>();
        void Quad(Vec3 a, Vec3 b, Vec3 c, Vec3 d) { t.Add((a, b, c)); t.Add((a, c, d)); }
        Quad(P(0, 0, 1), P(1, 0, 1), P(1, 1, 1), P(0, 1, 1)); // top
        Quad(P(0, 0, 0), P(0, 1, 0), P(1, 1, 0), P(1, 0, 0)); // bottom
        Quad(P(0, 0, 0), P(1, 0, 0), P(1, 0, 1), P(0, 0, 1));
        Quad(P(0, 1, 0), P(0, 1, 1), P(1, 1, 1), P(1, 1, 0));
        Quad(P(0, 0, 0), P(0, 0, 1), P(0, 1, 1), P(0, 1, 0));
        Quad(P(1, 0, 0), P(1, 1, 0), P(1, 1, 1), P(1, 0, 1));
        return new StlMesh(t);
    }

    // A vise jaw: X 40..60, Y -20..20, Z -40..15 (15 above the part's top at Z0).
    private static readonly StlMesh Jaw = Box(new Vec3(40, -20, -40), new Vec3(60, 20, 15));

    [Fact]
    public void A_rapid_into_the_jaw_is_found()
    {
        var tp = Interpreter.Run(string.Join("\n", "(T1 D10 FLAT)", "T1 M6", "G0 X50. Y-50. Z50.", "Z-5.", "Y0", "G0 Z50."));
        var hits = FixtureCheck.Check(tp, Jaw);
        var hit = hits[0];                   // (and again on the way out, line 5)
        Assert.Equal(4, hit.Line);           // "Y0": into the jaw at Z-5
        Assert.Equal(ToolPart.Cutter, hit.Part);
        Assert.Equal(20, hit.Depth, 1);      // the jaw's top is 20 above the tip
    }

    [Fact]
    public void The_holder_is_checked_too()
    {
        // Tip at Z-30 next to the jaw: the Ø10 cutter (to X38) clears it, the holder (R9, 40 above the
        // tip, so from Z10) reaches X42 and meets the jaw 5 below its top.
        var tp = Interpreter.Run(string.Join("\n", "(T1 D10 FLAT)", "T1 M6", "G0 X33. Y-50. Z50.", "Z-30.", "G1 Y0 F500", "G0 Z50."));
        var hit = FixtureCheck.Check(tp, Jaw)[0];
        Assert.Equal(4, hit.Line);
        Assert.Equal(ToolPart.Holder, hit.Part);
        Assert.Equal(5, hit.Depth, 1);
    }

    [Fact]
    public void Moves_away_from_the_fixture_are_clear()
    {
        var tp = Interpreter.Run(string.Join("\n", "(T1 D10 FLAT)", "T1 M6", "G0 X0 Y0 Z50.", "Z2.", "G1 Z-5. F100", "X20.", "G0 Z50."));
        Assert.Empty(FixtureCheck.Check(tp, Jaw));
    }
}
