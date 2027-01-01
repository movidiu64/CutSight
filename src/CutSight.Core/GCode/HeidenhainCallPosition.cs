using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>Where CYCL CALL POS calls the cycle: X and Y in the program's coordinates; Z as a place of the tool, and as the datum shift it is for the cycle.</summary>
/// <param name="FeedBefore">The feed before this block: that of the block is taken to hold for the way to the position only.</param>
internal readonly record struct CycleCallPosition(Vec3 Point, double Shift, MoveKind Travel, double FeedBefore);

/// <summary>
/// Heidenhain CYCL CALL POS, in ISO G79 with G00 / G01 and a position, after the TNC 640 Cycle Programming manual
/// (10/2017, p. 61–62).
/// </summary>
public sealed partial class Interpreter
{
    /// <summary>Takes the position out of the block: the way there depends on the cycle.</summary>
    private void TakeCallPosition(List<int> gCodes, Dictionary<char, Word> words, bool absolute, bool stepsInZ, int line, State s)
    {
        double At(char axis, double now) => words.Remove(axis, out var word) ? (absolute ? 0 : now) + Length(word, s) : now;
        bool hasZ = words.ContainsKey('Z');
        if (!hasZ && !words.ContainsKey('X') && !words.ContainsKey('Y'))
            return;
        var point = new Vec3(At('X', s.Position.X), At('Y', s.Position.Y), At('Z', s.Position.Z));
        bool isStep = hasZ && (!absolute || stepsInZ);
        double shift = !hasZ ? 0 : isStep ? point.Z - s.Position.Z : point.Z;
        if (isStep && Math.Abs(shift) > 1e-9)
            s.WarnOnce("hh-pos-step", line, "An incremental Z with the position of a cycle call is read as the shift of the cycle in Z (assumed). Check it on the control.");
        bool isRapid = gCodes.Contains(0) || (!gCodes.Contains(10) && s.Motion == MotionRapid);
        s.CycleCallAt = new CycleCallPosition(point, shift, isRapid ? MoveKind.Rapid : MoveKind.Linear, s.Feed);
    }

    /// <summary>
    /// The cycle at a position. Above the surface of the cycle the tool goes there in the plane and then down; below it, first up to
    /// the clearance height. The coordinate in the tool axis is one more datum shift for the cycle.
    /// </summary>
    private void HeidenhainAtPosition(CycleCallPosition at, int line, State s)
    {
        void Go(Vec3 to)
        {
            if (at.Travel == MoveKind.Linear && !to.ApproximatelyEquals(s.Position))
                RequireFeed(line, s);
            AddLinear(at.Travel, to, line, s);
        }

        if (s.HeidenhainCycle is not int cycle || cycle is ProgramCycle or 1 or 17)
        {
            // These start from where the tool is: it goes to the point itself, the higher part of the way first.
            Go(at.Point.Z > s.Position.Z ? s.Position with { Z = at.Point.Z } : at.Point with { Z = s.Position.Z });
            Go(at.Point);
            s.Feed = at.FeedBefore;
            HeidenhainDrill(line, s);
            return;
        }

        bool isContour = IsContourCycle(cycle);
        double surface = CycleLength(s, isContour ? 5 : cycle is 232 or 233 ? 227 : 203) + at.Shift;
        double clearance = isContour ? Math.Max(Math.Abs(CycleLength(s, 6)), CycleLength(s, 7) - CycleLength(s, 5))
            : Math.Max(Math.Abs(CycleLength(s, 200)), Math.Abs(CycleLength(s, 204)));
        if (s.Position.Z <= surface)
            Go(s.Position with { Z = surface + clearance });
        Go(at.Point with { Z = s.Position.Z });
        s.Feed = at.FeedBefore;

        bool isAside = Math.Abs(at.Point.X) > 1e-9 || Math.Abs(at.Point.Y) > 1e-9;
        if (isContour)
        {
            if (isAside)
                s.WarnOnce($"hh-pos-contour-{cycle}", line, $"CYCL CALL POS with G{cycle}: the contour is machined where its coordinates are, not shifted to the X and Y of the call. Check it on the control.");
            if (at.Shift == 0)
            {
                HeidenhainDrill(line, s);
                return;
            }
            s.PatternRun = new PatternRun { Points = [new Vec3(0, 0, at.Shift)], Cycle = cycle, Line = line, Shift = s.LocalShift };
            NextPatternPoint(s, failed: false);
            return;
        }

        // A start point of the cycle's own is taken to count from the position of the call: not confirmed by a page of the manual.
        bool hasOwnStart = cycle == 232 || (cycle == 254 && (int)Math.Round(CycleValue(s, 367, 0)) == 0);
        if (hasOwnStart && isAside)
            s.InfoOnce($"hh-pos-start-{cycle}", line, $"CYCL CALL POS with G{cycle}: the start point in the cycle is taken to count from the position of the call (assumed). Check it on the control.");
        var shift = hasOwnStart ? new Vec3(at.Point.X, at.Point.Y, at.Shift) : new Vec3(0, 0, at.Shift);
        var before = s.LocalShift;
        s.ShiftDatum(before + s.Transform.ApplyLinear(shift));
        HeidenhainDrill(line, s);
        s.ShiftDatum(before);
    }
}
