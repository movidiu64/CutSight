using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Wire;

/// <summary>
/// One stretch cut with the wire threaded, as programmed (the part's contour in the program plane):
/// from the start hole, where the wire was threaded, to where it stops cutting.
/// </summary>
public sealed record WireContour(int Number, IReadOnlyList<Move> Moves, double Length, bool Closed, Vec3 StartHole)
{
    public int FirstLine => Moves[0].Line;

    public int LastLine => Moves[^1].Line;
}

/// <summary>The part's contours on one face of a tapered cut.</summary>
/// <param name="Z">Height of the face.</param>
/// <param name="Contours">The contours, numbered and in order as in <see cref="WireGeometry.Contours"/>.</param>
public sealed record WireProfile(double Z, IReadOnlyList<WireContour> Contours)
{
    public double Length => Contours.Sum(c => c.Length);
}

/// <summary>The upper and lower profile of a tapered cut; one is the program plane (TP), the other (TN) is worked out from the taper angle or programmed too (4 axes).</summary>
public sealed record WireProfiles(WireProfile Upper, WireProfile Lower, bool ProgramIsUpper)
{
    public WireProfile Program => ProgramIsUpper ? Upper : Lower;

    public WireProfile Other => ProgramIsUpper ? Lower : Upper;
}

/// <summary>An offset register with how much it differs from the one before (the stock left for the next pass).</summary>
public sealed record WireOffsetRow(int Number, double Value, string? Comment, double? FromPrevious);

/// <summary>Contours, start holes, lengths, the other face and the offset table of a wire program.</summary>
public static class WireGeometry
{
    /// <summary>The contours of a wire program in order; empty for a milling program.</summary>
    public static IReadOnlyList<WireContour> Contours(Toolpath toolpath)
    {
        var contours = new List<WireContour>();
        if (!toolpath.IsWireEdm)
            return contours;
        var current = new List<Move>();
        void Close()
        {
            if (current.Count > 0)
            {
                double length = current.Sum(m => m.Length);
                var start = current[0].Start;
                bool closed = Distance2D(current[^1].End, start) < 1e-3;
                contours.Add(new WireContour(contours.Count + 1, current, length, closed, start));
            }
            current = new List<Move>();
        }
        foreach (var m in toolpath.ProgrammedMoves)
        {
            if (!m.NotCutting && !m.IsRapid)
                current.Add(m);
            else
                Close();
        }
        Close();
        return contours;
    }

    /// <summary>Length cut with the wire in all contours, mm (along the program plane).</summary>
    public static double CutLength(Toolpath toolpath) => Contours(toolpath).Sum(c => c.Length);

    /// <summary>
    /// The part's contour on the other face (TN) of a tapered cut, as programmed for it or worked out from
    /// the taper angle; null when nothing is tapered or TP / TN are not both set.
    /// </summary>
    public static IReadOnlyList<Move>? OtherFace(Toolpath toolpath) =>
        Profiles(toolpath)?.Other.Contours.SelectMany(c => c.Moves).ToList();

    /// <summary>
    /// The part's contours on the upper and the lower face; null when nothing is tapered or TP / TN are not
    /// both set. On the other face than the program's, <see cref="Move.Index"/> counts through all contours and
    /// <see cref="Move.SourceIndex"/> is the programmed move the piece belongs to.
    /// </summary>
    public static WireProfiles? Profiles(Toolpath toolpath)
    {
        if (toolpath.Wire is not { TableToProgram: double tp, TableToNext: double tn } || Math.Abs(tn - tp) < 1e-9)
            return null;
        var contours = Contours(toolpath);
        if (!contours.Any(c => c.Moves.Any(m => m.Leans)))
            return null;

        // Contour by contour, so separate contours are not joined across the move between them.
        var others = new List<WireContour>(contours.Count);
        int index = 0;
        foreach (var contour in contours)
        {
            var moves = new List<Move>();
            // The program's own shape for that face (G74, G141 / G142), the one the taper angle gives, or the same.
            var face = contour.Moves.Any(m => m.Other is not null) ? null : WireTaper.OtherFace(contour.Moves, tp, tn);
            foreach (var m in face ?? contour.Moves.Select((m, i) => AtHeight(m.Other?.On(m) ?? m, tn) with { SourceIndex = i }))
                moves.Add(m with { Index = index++, SourceIndex = contour.Moves[m.ProgramIndex].Index });
            others.Add(new WireContour(contour.Number, moves, moves.Sum(m => m.Length),
                moves.Count > 0 && Distance2D(moves[^1].End, moves[0].Start) < 1e-3, contour.StartHole with { Z = tn }));
        }
        var program = new WireProfile(tp, contours);
        var other = new WireProfile(tn, others);
        return tp > tn ? new WireProfiles(program, other, true) : new WireProfiles(other, program, false);
    }

    private static Move AtHeight(Move m, double z) => m with
    {
        Start = m.Start with { Z = z },
        End = m.End with { Z = z },
        Center = m.IsArc ? m.Center with { Z = z } : m.Center,
    };

    /// <summary>The header's offset registers in order, each with its difference from the one before.</summary>
    public static IReadOnlyList<WireOffsetRow> OffsetTable(WireSetup setup)
    {
        var rows = new List<WireOffsetRow>();
        double? previous = null;
        foreach (var offset in setup.Offsets.Values.OrderBy(o => o.Number))
        {
            rows.Add(new WireOffsetRow(offset.Number, offset.Value, offset.Comment, previous is double p ? offset.Value - p : null));
            previous = offset.Value;
        }
        return rows;
    }

    private static double Distance2D(Vec3 a, Vec3 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
