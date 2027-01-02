using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Solids;

/// <summary>A turned part as a solid: its outline turned round the axis.</summary>
internal static class TurnedSolid
{
    private static readonly Vec3 Axis = new(0, 0, 1);

    public static SolidShape Of(IReadOnlyList<IReadOnlyList<OutlinePiece>> outline)
    {
        var bodies = new List<(double Volume, List<SolidFace> Faces, IReadOnlyList<OutlinePiece> Pieces)>();
        foreach (var pieces in outline)
            bodies.Add((Volume(pieces), Faces(pieces), pieces));
        var solids = bodies.Where(b => b.Volume > 1e-6).OrderByDescending(b => b.Volume).ToList();
        var hollows = bodies.Where(b => b.Volume < -1e-6).ToList();
        return new([.. solids.Select(s => new SolidBody(s.Faces, [.. hollows.Where(h => solids.LastOrDefault(o => IsIn(h.Pieces, o.Pieces)) == s).Select(h => (IReadOnlyList<SolidFace>)h.Faces)]))], 0.001, 0, 0);
    }

    /// <summary>By the areas under the pieces, turned; less than nothing for a space that is closed in.</summary>
    internal static double Volume(IReadOnlyList<OutlinePiece> pieces)
    {
        double sum = 0;
        foreach (var piece in pieces)
        {
            var last = piece.From;
            foreach (var p in Along(piece, 64).Skip(1))
            {
                sum -= Math.PI * (p.Z - last.Z) * (p.R * p.R + p.R * last.R + last.R * last.R) / 3;
                last = p;
            }
        }
        return sum;
    }

    private static bool IsIn(IReadOnlyList<OutlinePiece> inner, IReadOnlyList<OutlinePiece> outer)
    {
        var p = inner[0].From;
        bool inside = false;
        foreach (var piece in outer)
        {
            var last = piece.From;
            foreach (var q in Along(piece, 32).Skip(1))
            {
                if (q.Z > p.Z != last.Z > p.Z && p.R < last.R + (q.R - last.R) * (p.Z - last.Z) / (q.Z - last.Z))
                    inside = !inside;
                last = q;
            }
        }
        return inside;
    }

    /// <summary>Places on a piece, from one end to the other.</summary>
    internal static IEnumerable<TurnPoint> Along(OutlinePiece piece, int count)
    {
        if (piece.Turn == 0)
            return [piece.From, piece.To];
        double from = Math.Atan2(piece.From.R - piece.Centre.R, piece.From.Z - piece.Centre.Z), to = Math.Atan2(piece.To.R - piece.Centre.R, piece.To.Z - piece.Centre.Z);
        double turn = piece.Turn * (to - from);
        turn = piece.Turn * (turn <= 0 ? turn + 2 * Math.PI : turn);
        return [piece.From, .. Enumerable.Range(1, count - 1).Select(k => from + turn * k / count)
            .Select(a => new TurnPoint(piece.Centre.Z + piece.Radius * Math.Cos(a), piece.Centre.R + piece.Radius * Math.Sin(a))), piece.To];
    }

    /// <summary>The same as triangles.</summary>
    /// <param name="within">How far they may be from it, mm.</param>
    public static SolidTriangles Triangles(IReadOnlyList<IReadOnlyList<OutlinePiece>> outline, double within)
    {
        double largest = outline.SelectMany(o => o).Select(p => Math.Max(p.From.R, p.To.R)).DefaultIfEmpty(0).Max();
        int round = Steps(largest, 2 * Math.PI, within);
        var points = new List<Vec3>();
        var triangles = new List<(int, int, int)>();
        foreach (var pieces in outline)
        {
            var places = new List<TurnPoint> { pieces[0].From };
            foreach (var piece in pieces)
                places.AddRange(Along(piece, piece.Turn == 0 ? 1 : Steps(piece.Radius, Math.PI, within)).Skip(1));
            bool closed = Same(places[0], places[^1]);
            var starts = places.Take(places.Count - (closed ? 1 : 0)).Select(p =>
            {
                int first = points.Count;
                for (int k = 0; k < (p.R < 1e-5 ? 1 : round); k++)
                    points.Add(p.R < 1e-5 ? new(0, 0, p.Z) : new(p.R * Math.Cos(2 * Math.PI * k / round), p.R * Math.Sin(2 * Math.PI * k / round), p.Z));
                return (First: first, OnAxis: p.R < 1e-5);
            }).ToList();
            for (int n = 0; n < places.Count - 1; n++)
            {
                var (a, b) = (starts[n], starts[(n + 1) % starts.Count]);
                for (int k = 0; k < round; k++)
                {
                    int next = (k + 1) % round;
                    int a0 = a.First + (a.OnAxis ? 0 : k), a1 = a.First + (a.OnAxis ? 0 : next), b0 = b.First + (b.OnAxis ? 0 : k), b1 = b.First + (b.OnAxis ? 0 : next);
                    if (!a.OnAxis) triangles.Add((a0, b0, a1));
                    if (!b.OnAxis) triangles.Add((a1, b0, b1));
                }
            }
        }
        return new(points, triangles);

        static int Steps(double radius, double turn, double within) => radius <= within ? 12 : Math.Clamp((int)Math.Ceiling(turn / (2 * Math.Acos(1 - within / radius))), 12, 1440);
    }

    private static bool Same(TurnPoint a, TurnPoint b) => Math.Abs(a.Z - b.Z) < 1e-5 && Math.Abs(a.R - b.R) < 1e-5;

    private static List<SolidFace> Faces(IReadOnlyList<OutlinePiece> pieces)
    {
        var faces = new List<SolidFace>();
        SolidEdge? first = null, last = null;
        for (int k = 0; k < pieces.Count; k++)
        {
            var piece = pieces[k];
            var from = k == 0 ? first = Round(piece.From) : last;
            // An outline that comes back to where it began is closed by the same edge.
            var to = k == pieces.Count - 1 && Same(piece.To, pieces[0].From) ? first : Round(piece.To);
            last = to;
            var loops = new List<IReadOnlyList<(SolidEdge, bool)>>();
            if (from is not null) loops.Add([(from, false)]);
            if (to is not null) loops.Add([(to, true)]);
            if (loops.Count == 0 && piece.Turn == 0)
                continue; // along the axis
            var (model, hollow) = ModelOf(piece);
            bool comesToPoint = model.Shape == FaceShape.Cone || (model.Shape == FaceShape.Torus && model.Radius < model.Round);
            var tip = comesToPoint && loops.Count == 1 ? new SolidCorner(new(0, 0, from is null ? piece.From.Z : piece.To.Z)) : null;
            faces.Add(new(model, hollow, loops) { Tip = tip });
        }
        return faces;

        static SolidEdge? Round(TurnPoint p)
        {
            if (p.R < 1e-5)
                return null;
            var corner = new SolidCorner(new(p.R, 0, p.Z));
            return new(corner, corner, new SolidCircle(new(0, 0, p.Z), Axis, p.R));
        }
    }

    private static (FaceModel Model, bool Hollow) ModelOf(OutlinePiece piece)
    {
        var (from, to) = (piece.From, piece.To);
        if (piece.Turn != 0)
        {
            // With the material on the left, an arc that goes counterclockwise is round outwards.
            bool hollow = piece.Turn < 0;
            var centre = new Vec3(0, 0, piece.Centre.Z);
            return Math.Abs(piece.Centre.R) < 1e-4 ? (new(FaceShape.Sphere, Axis, centre, piece.Radius), hollow)
                : (new(FaceShape.Torus, Axis, centre, piece.Centre.R, 0, piece.Radius), hollow);
        }
        double dz = to.Z - from.Z, dr = to.R - from.R;
        if (Math.Abs(dz) < 1e-6)
            return (new(FaceShape.Plane, dr > 0 ? Axis : Axis * -1, new(0, 0, from.Z)), false);
        if (Math.Abs(dr) < 1e-6)
            return (new(FaceShape.Cylinder, Axis, new(0, 0, (from.Z + to.Z) / 2), (from.R + to.R) / 2), dz > 0);
        double slope = Math.Atan(dr / dz);
        return (new(FaceShape.Cone, slope > 0 ? Axis : Axis * -1, new(0, 0, (from.Z + to.Z) / 2), (from.R + to.R) / 2, Math.Abs(slope)), dz > 0);
    }
}
