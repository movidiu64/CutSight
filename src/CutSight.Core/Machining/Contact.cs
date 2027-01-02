using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>A stretch of a move along which the tool stands in the stock or in the fixture where it must not.</summary>
/// <param name="MoveIndex">Index in <see cref="Toolpath.Moves"/>.</param>
/// <param name="From">Where along the move it begins, 0 to 1.</param>
/// <param name="To">Where along the move it ends, 0 to 1.</param>
/// <param name="Part">What of the tool stands in it: the part that is deepest.</param>
/// <param name="Way">
/// Only for a rapid that is clear on the straight line and hits if the axes run each at its own speed
/// (<see cref="RapidShape.NotKnown"/>): the points of the stretch on that way.
/// </param>
public sealed record Contact(int MoveIndex, double From, double To, ToolPart Part, IReadOnlyList<Vec3>? Way = null)
{
    public bool IfEachAxis => Way is not null;

    /// <summary>On a probing move, where the probe may have stopped before (<see cref="FixtureHit.IfProbeGoesOn"/>).</summary>
    public bool IfProbeGoesOn { get; init; }

    /// <summary>Puts places along a whole move, in order, together to stretches; each place stands for half the way to its neighbours.</summary>
    /// <param name="places">How far along the move, and what of the tool stands in something there (null: it is clear).</param>
    internal static IEnumerable<Contact> Along(int moveIndex, IReadOnlyList<(double At, ToolPart? Part)> places)
    {
        for (int k = 0; k < places.Count; k++)
        {
            if (places[k].Part is not { } part)
                continue;
            int first = k;
            while (k + 1 < places.Count && places[k + 1].Part == part)
                k++;
            double from = first == 0 ? 0 : (places[first - 1].At + places[first].At) / 2;
            double to = k == places.Count - 1 ? 1 : (places[k].At + places[k + 1].At) / 2;
            yield return new Contact(moveIndex, from, to, part);
        }
    }
}
