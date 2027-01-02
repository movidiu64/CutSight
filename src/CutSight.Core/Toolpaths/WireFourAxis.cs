using CutSight.Core.GCode;
using CutSight.Core.Geometry;

namespace CutSight.Core.Toolpaths;

/// <summary>
/// 4-axis wire cutting: the wire-centre path on the other face of the part (TN) when the program gives that face
/// a shape of its own (<see cref="Move.Other"/>). The wire offset applies to it as to the program plane's shape.
/// </summary>
public static class WireFourAxis
{
    /// <summary>
    /// The wire's path on the other face, for taper angles and shapes of their own alike; null when the wire
    /// stands upright throughout. <see cref="Move.SourceIndex"/> is the move of <paramref name="centrePath"/> it runs with.
    /// </summary>
    public static IReadOnlyList<Move>? OtherPath(IReadOnlyList<Move> programmed, IReadOnlyList<Move> centrePath, double tableToProgram, double tableToNext,
        List<Diagnostic> diagnostics)
    {
        var misfits = new List<Diagnostic>();
        var tapered = WireTaper.OtherFace(centrePath, tableToProgram, tableToNext, misfits);
        foreach (var d in misfits.DistinctBy(d => d.Line))
        {
            // What does not fit on the program plane is said there.
            if (diagnostics.Exists(known => known.Line == d.Line && CutterCompensator.SaysNoFit(known)))
                continue;
            double angle = centrePath.Where(m => m.Line == d.Line && m.Taper != 0).Select(m => Math.Abs(m.Taper)).DefaultIfEmpty(centrePath.Max(m => Math.Abs(m.Taper))).Max();
            diagnostics.Add(d with { Text = $"Other face of the part: the taper of {angle:0.###}° over {Math.Abs(tableToNext - tableToProgram):0.###} mm does not fit into this corner: the wire runs past it there and cuts into the part." });
        }
        if (!programmed.Any(m => m.Other is not null) || Math.Abs(tableToNext - tableToProgram) < 1e-9)
            return tapered;

        var found = new List<Diagnostic>();
        var own = CutterCompensator.Apply(programmed.Select(m => m.Other is { } other ? other.On(m) : m).ToList(), found);
        // The same problem on both faces is reported once.
        foreach (var d in found.Where(d => programmed.Any(m => m.Line == d.Line && m.Other is not null)))
        {
            if (!diagnostics.Contains(d))
                diagnostics.Add(d with { Text = $"Other face of the part: {d.Text}" });
        }

        // Which cuts have a shape of their own: a cut runs from one move without the wire in the part to the next.
        var hasOwn = new bool[programmed.Count];
        for (int first = 0; first < programmed.Count;)
        {
            int end = first;
            while (end < programmed.Count && Cuts(programmed[end]))
                end++;
            end = Math.Max(end, first + 1);
            Array.Fill(hasOwn, programmed.Skip(first).Take(end - first).Any(m => m.Other is not null), first, end - first);
            first = end;
        }

        var ownPieces = own.ToLookup(m => m.ProgramIndex);
        var taperedPieces = (tapered ?? []).ToLookup(m => m.SourceIndex);
        var result = new List<Move>(centrePath.Count + 16);
        for (int i = 0; i < centrePath.Count;)
        {
            // The moves of one programmed move: itself, and what compensation put round the corner after it.
            int source = centrePath[i].ProgramIndex, last = i;
            while (last + 1 < centrePath.Count && centrePath[last + 1].ProgramIndex == source)
                last++;
            if (hasOwn[source])
            {
                var pieces = ownPieces[source].ToList();
                int main = Enumerable.Range(i, last - i + 1).FirstOrDefault(k => !centrePath[k].IsCorner, i);
                // A corner on this face only: the wire turns there while its other end stands at the end of its move.
                foreach (var piece in pieces)
                    Add(piece, piece.IsCorner && last > main ? last : main);
            }
            else
            {
                for (int k = i; k <= last; k++)
                {
                    if (tapered is null)
                        Add(centrePath[k], k);
                    foreach (var piece in taperedPieces[k])
                        Add(piece, k);
                }
            }
            i = last + 1;
        }
        return result;

        void Add(Move move, int runsWith) => result.Add(move with
        {
            Index = result.Count,
            SourceIndex = runsWith,
            Start = move.Start with { Z = tableToNext },
            End = move.End with { Z = tableToNext },
            Center = move.IsArc ? move.Center with { Z = tableToNext } : move.Center,
        });
    }

    private static bool Cuts(Move m) => !m.NotCutting && !m.IsRapid;
}
