using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Editing;

/// <summary>
/// The proof of an edit: the program is read again and its path compared with the one before, move by move. An
/// edit that changes anything it should not is found here, whatever the control and the codes in the program.
/// </summary>
internal static class PathCheck
{
    /// <summary>Rounding of the numbers written, mm.</summary>
    public const double Tolerance = 0.002;

    /// <summary>What differs between two paths that should be the same, or null.</summary>
    public static LocalText? Same(Toolpath before, Toolpath after)
    {
        if (before.ProgrammedMoves.Count != after.ProgrammedMoves.Count)
            return $"{before.ProgrammedMoves.Count} moves before, {after.ProgrammedMoves.Count} after";
        for (int i = 0; i < before.ProgrammedMoves.Count; i++)
        {
            if (!Same(before.ProgrammedMoves[i], after.ProgrammedMoves[i]))
                return $"line {before.ProgrammedMoves[i].Line + 1} moves differently";
        }
        int errors = before.Diagnostics.Count(d => d.Severity == Core.GCode.DiagnosticSeverity.Error);
        return after.Diagnostics.Count(d => d.Severity == Core.GCode.DiagnosticSeverity.Error) > errors ? "it has new errors" : null;
    }

    /// <summary>The same motion on the same line; feed, tool and compensation too.</summary>
    public static bool Same(Move a, Move b) =>
        a.Line == b.Line && a.Kind == b.Kind && a.Tool == b.Tool && a.Compensation == b.Compensation && a.Frame == b.Frame
        && Math.Abs(a.Feed - b.Feed) < 1e-6 && Near(a.Start, b.Start) && Near(a.End, b.End)
        // An arc between the same ends is off the most in its middle.
        && (!a.IsArc || (a.Plane == b.Plane && Near(ArcMath.PointAt(a, 0.5), ArcMath.PointAt(b, 0.5), 2 * Tolerance)))
        && (a.Other is null) == (b.Other is null);

    public static bool Near(Vec3 a, Vec3 b, double tolerance = Tolerance) =>
        Math.Abs(a.X - b.X) <= tolerance && Math.Abs(a.Y - b.Y) <= tolerance && Math.Abs(a.Z - b.Z) <= tolerance;
}
