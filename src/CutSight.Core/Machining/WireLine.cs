using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>
/// The wire along a move, as the straight line that it is between its two guides: upright, or leaning through its places on the program
/// plane (TP) and on the other face (TN), and as straight above and below them, where the clamps are.
/// </summary>
internal sealed class WireLine
{
    private readonly Toolpath _toolpath;
    private readonly Move _move;
    private readonly double _low, _high;  // the heights that matter
    private readonly double _lowAt, _highAt; // the same, as 0 on the program plane and 1 on the other face
    private readonly bool _leans;

    /// <param name="fixture">What it is held against.</param>
    public WireLine(Toolpath toolpath, int index, Bounds3 fixture)
    {
        (_toolpath, _move) = (toolpath, toolpath.Moves[index]);
        (_low, _high) = (fixture.Min.Z - 1, fixture.Max.Z + 1);
        Radius = toolpath.ToolFor(_move).CuttingRadius;
        if (toolpath.WireLeans(index) && toolpath.Wire is { TableToProgram: double tp, TableToNext: double tn } && Math.Abs(tn - tp) > 1e-9)
            (_leans, _lowAt, _highAt) = (true, (_low - tp) / (tn - tp), (_high - tp) / (tn - tp));
    }

    /// <summary>The wire with its gap: that far it takes the clamp away too.</summary>
    public double Radius { get; }

    /// <summary>
    /// Goes along the move, and then with the wire as it swings round corners that are only on the other face, in steps no longer than the way
    /// to what is near.
    /// </summary>
    /// <param name="away">Says for a line from the lowest to the highest point how far it is from everything; not above 0: it goes through something.</param>
    /// <returns>Whether it is a swing, how far along it is, 0 to 1, and how far from everything.</returns>
    public IEnumerable<(bool Swing, double At, double Away)> Places(double beside, double inside, Func<Vec3, Vec3, double> away)
    {
        double here = _move.Length, there = 0, round = 0;
        if (_leans)
        {
            var swings = _toolpath.Swings(_move.Index);
            round = swings.Sum(m => m.Length);
            there = _toolpath.OtherMoves(_move.Index).Sum(m => m.Length) - round;
        }
        foreach (bool swing in (bool[])[false, true])
        {
            // How far any point of the line can go at most, at the heights that matter.
            double way = swing ? round * Math.Max(Math.Abs(_lowAt), Math.Abs(_highAt))
                : !_leans ? here : Math.Max(Math.Abs(1 - _lowAt) * here + Math.Abs(_lowAt) * there, Math.Abs(1 - _highAt) * here + Math.Abs(_highAt) * there);
            if (swing && round <= 0)
                yield break;
            for (double at = 0; ;)
            {
                double part = way > 1e-9 ? Math.Min(1, at / way) : 1;
                var (from, to) = Line(swing ? 1 : part, swing ? part : 0);
                double distance = away(from, to);
                yield return (swing, part, distance);
                if (part >= 1)
                    break;
                at += distance > 0 ? Math.Max(distance, beside) : inside;
            }
        }
    }

    private (Vec3 From, Vec3 To) Line(double fraction, double swing)
    {
        var p = ToolpathTimeline.PointAt(_move, fraction);
        var q = _leans ? _toolpath.OtherEnd(_move.Index, fraction, swing) ?? p : p;
        Vec3 At(double t, double z) => new(p.X + (q.X - p.X) * t, p.Y + (q.Y - p.Y) * t, z);
        return (At(_lowAt, _low), At(_highAt, _high));
    }
}
