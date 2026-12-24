using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Parts;

/// <summary>A small piece of the surface of a part that is not round everywhere, compared.</summary>
/// <param name="Off">The most it is away from what it is compared with, mm.</param>
public readonly record struct ComparedPatch(SurfacePatch Patch, TurnedMatch Match, double Off);

/// <summary>
/// The comparison all round the part, for what driven tools cut: each place of the surface against the nearest one of the model or of the other
/// part, wherever that is. Then the angle counts too: C0 of the program is the X axis of the model.
/// </summary>
public sealed partial class TurnedReference
{
    private const int Sides = 96; // as the round faces are drawn

    private readonly StlMesh? _mesh;
    private readonly Toolpath? _path;
    private PartSurface? _whole;
    private WholeSurface? _cut;

    /// <summary>What is compared with was cut with driven tools.</summary>
    public bool IsMilled => _stock.Milled is not null;

    private PartSurface Whole => _whole ??= _mesh is not null ? PartSurface.Of(_mesh) : (_cut = new WholeSurface(_stock, _path!)).Pieces;

    /// <summary>The surface of a cut part: its round faces and what driven tools left, laid where the tools really were.</summary>
    private sealed class WholeSurface
    {
        private readonly MilledSurface? _milled;

        public WholeSurface(TurnedStock stock, Toolpath path)
        {
            var surface = new TurnedSurface(stock);
            Faces = surface.Faces;
            if (stock.Milled is { } gone)
            {
                _milled = new MilledSurface(stock, path, surface.Faces, surface.Bands, cutAway: false);
                (Whole, Cell) = (_milled.Whole, Math.Max(gone.Step, 2 * Math.PI * gone.Radius / gone.Sectors));
                var patches = new SurfacePatch[_milled.Patches.Count];
                Parallel.For(0, patches.Length, i =>
                {
                    var p = _milled.Patches[i];
                    patches[i] = p.Face >= 0 ? p : p with { A = Exact(p.A, p.By), B = Exact(p.B, p.By), C = Exact(p.C, p.By), D = Exact(p.D, p.By) };
                });
                Patches = patches;
            }
            else
            {
                Whole = [.. Enumerable.Range(0, Faces.Count)];
            }
            Pieces = PartSurface.Of(Faces, Whole, Patches);
        }

        public IReadOnlyList<TurnedFace> Faces { get; }
        public IReadOnlyList<int> Whole { get; }
        public IReadOnlyList<SurfacePatch> Patches { get; } = [];
        public PartSurface Pieces { get; }

        /// <summary>How large the cells are that driven tools are cut in, mm: an edge is only as exact as this.</summary>
        public double Cell { get; }

        public PatchPoint Exact(PatchPoint p, int by) => OnTool(p, by) ?? p;

        /// <summary>The nearest place that the tool of a move has touched; null when that is further than a cell or two.</summary>
        public PatchPoint? OnTool(PatchPoint p, int by) => _milled?.Exact(p, by);
    }

    /// <summary>What a stretch of the surface adds to the result.</summary>
    private sealed class Tally
    {
        public double Same, TooDeep, Left, Deepest, Most;
        public Vec3? DeepestAt, MostAt;

        public void Worst(Vec3 p, TurnedMatch match, double off)
        {
            if (match == TurnedMatch.TooDeep && off > Deepest)
                (Deepest, DeepestAt) = (off, p);
            else if (match == TurnedMatch.Left && off > Most)
                (Most, MostAt) = (off, p);
        }

        public void Count(TurnedMatch match, double surface)
        {
            switch (match)
            {
                case TurnedMatch.Same: Same += surface; break;
                case TurnedMatch.TooDeep: TooDeep += surface; break;
                case TurnedMatch.Left: Left += surface; break;
            }
        }

        public void Add(Tally other)
        {
            (Same, TooDeep, Left) = (Same + other.Same, TooDeep + other.TooDeep, Left + other.Left);
            if (other.DeepestAt is { } deep)
                Worst(deep, TurnedMatch.TooDeep, other.Deepest);
            if (other.MostAt is { } most)
                Worst(most, TurnedMatch.Left, other.Most);
        }
    }

    private TurnedComparison CompareWhole(TurnedStock cut, Toolpath path, double tolerance, Func<int, bool>? leaveOut)
    {
        var part = new WholeSurface(cut, path);
        var with = Whole;
        double from = From + 1.01 * cut.Step, step = 1.01 * cut.Step;
        double cell = Math.Max(part.Cell, _stock.Milled is { } other ? Math.Max(other.Step, 2 * Math.PI * other.Radius / other.Sectors) : 0), beside = 0.75 * cell;
        double all = part.Faces.Sum(f => Math.PI * (f.From.R + f.To.R) * Length(f.From, f.To)), spacing = Math.Clamp(Math.Sqrt(all / 60000), 0.3, 3);
        var total = new Tally();
        var faces = new List<ComparedFace>();
        var patches = new List<ComparedPatch>();

        void Each(int count, Action<int, Tally, List<ComparedFace>, List<ComparedPatch>> compare)
        {
            const int together = 64;
            var parts = new (Tally Tally, List<ComparedFace> Faces, List<ComparedPatch> Patches)[(count + together - 1) / together];
            Parallel.For(0, parts.Length, k =>
            {
                parts[k] = (new Tally(), [], []);
                for (int i = k * together; i < Math.Min(count, (k + 1) * together); i++)
                    compare(i, parts[k].Tally, parts[k].Faces, parts[k].Patches);
            });
            foreach (var p in parts)
            {
                total.Add(p.Tally);
                faces.AddRange(p.Faces);
                patches.AddRange(p.Patches);
            }
        }

        Each(part.Whole.Count, (i, tally, done, pieces) => Round(part.Faces[part.Whole[i]], part.Whole[i], tally, done, pieces));
        Each(part.Patches.Count, (i, tally, _, pieces) => Milled(part.Patches[i], tally, pieces));

        // From the other side too: a hole that is not there at all, or not deep enough, is only seen whole from the model.
        var places = with.Places(1.5 * spacing).ToArray();
        Each(places.Length, (i, tally, _, _) =>
        {
            var p = places[i].At;
            bool solid = cut.SolidAt(p);
            if ((solid && p.Z <= from) || part.Pieces.Nearest(p) is not var (at, piece) || (leaveOut?.Invoke(part.Pieces.ByOf(piece)) ?? false))
                return;
            double off = Vec3.Distance(p, at);
            if (off > tolerance + Math.Max(cell, step))
                tally.Worst(p, solid ? TurnedMatch.Left : TurnedMatch.TooDeep, off);
        });

        static TurnPoint? Place(Vec3? p) => p is { } at ? new TurnPoint(at.Z, PartSurface.RadiusOf(at)) : null;
        return new(faces, total.Same, total.TooDeep, total.Left, total.Deepest, Place(total.DeepestAt), total.Most, Place(total.MostAt))
        {
            Patches = patches,
            DeepestC = total.DeepestAt is { } d ? Lathe.AngleOf(d) : null,
            MostC = total.MostAt is { } m ? Lathe.AngleOf(m) : null,
        };

        // One place of the surface, with the way out of the material there.
        (TurnedMatch Match, double Off) Match(Vec3 p, Vec3 normal, double alongZ)
        {
            if (with.Nearest(p) is not var (at, piece))
                return (TurnedMatch.None, 0);
            // Where a wall leans along a ray the pieces are coarse: the tool of the other program tells it exactly.
            if (_cut is not null && Vec3.Distance(at, p) > tolerance && _cut.OnTool(new(p, normal), with.ByOf(piece)) is { } there && Vec3.Distance(there.At, p) < Vec3.Distance(at, p))
                at = there.At;
            var way = at - p;
            double square = PartSurface.Dot(way, normal), level = (way - normal * square).Length;
            // Along a face its edge is only as exact as the cells, and along Z a place as the slices are thick.
            if (alongZ > 0 && Math.Abs(normal.Z) > 0.5)
                square = Math.Max(0, Math.Abs(square) - alongZ);
            level = Math.Max(0, level - Math.Max(beside, alongZ));
            if (square * square + level * level <= (tolerance + 1e-4) * (tolerance + 1e-4))
                return (TurnedMatch.Same, 0);
            bool inside = _mesh is not null ? with.Holds(p) : _stock.SolidAt(p);
            return (inside ? TurnedMatch.TooDeep : TurnedMatch.Left, Math.Sqrt(square * square + level * level));
        }

        // Some of a patch hangs over an edge, by less than a cell. What it shows there does not count.
        (TurnedMatch Match, double Off) Count(Vec3 p, Vec3 normal, double alongZ, bool isThere, double surface, Tally tally)
        {
            var (match, off) = Match(p, normal, alongZ);
            if (!isThere)
                return off < tolerance + 2 * cell ? (TurnedMatch.Same, 0) : (match, off);
            tally.Count(match, surface);
            if (off > 0)
                tally.Worst(p, match, off);
            return (match, off);
        }

        void Round(TurnedFace face, int index, Tally tally, List<ComparedFace> done, List<ComparedPatch> pieces)
        {
            double length = Length(face.From, face.To), round = 2 * Math.PI * Math.Max(face.From.R, face.To.R);
            if (leaveOut?.Invoke(face.By) ?? false)
            {
                done.Add(new(face, TurnedMatch.None, 0));
                return;
            }
            int parts = (int)Math.Clamp(Math.Ceiling(length / spacing), 1, 1000), start = 0, about = 12;
            while (about < Sides && round / about > spacing)
                about *= 2;
            var row = new (TurnedMatch Match, double Off)[about];
            (TurnedMatch Match, double Off)? open = null;
            for (int k = 0; k < parts; k++)
            {
                var p = Along(face, (k + 0.5) / parts);
                bool behind = p.Z < from;
                for (int s = 0; s < about; s++)
                {
                    var (sin, cos) = Math.SinCos(2 * Math.PI * (s + 0.5) / about);
                    row[s] = behind ? (TurnedMatch.None, 0) : Count(new(p.R * cos, p.R * sin, p.Z), new(face.Out.R * cos, face.Out.R * sin, face.Out.Z), step, true, 2 * Math.PI * p.R * length / parts / about, tally);
                }
                bool alike = Array.TrueForAll(row, r => r.Match == row[0].Match);
                if (open is { } before && (!alike || before.Match != row[0].Match))
                {
                    done.Add(new(face with { From = Along(face, (double)start / parts), To = Along(face, (double)k / parts) }, before.Match, before.Off));
                    open = null;
                }
                if (alike)
                {
                    if (open is null)
                        start = k;
                    open = (row[0].Match, Math.Max(open?.Off ?? 0, row.Max(r => r.Off)));
                    continue;
                }
                var (a, b) = (Along(face, (double)k / parts), Along(face, (k + 1.0) / parts));
                for (int s = 0; s < Sides; s++)
                {
                    var (match, off) = row[s * about / Sides];
                    PatchPoint At(TurnPoint q, int side)
                    {
                        var (sin, cos) = Math.SinCos(2 * Math.PI * side / Sides);
                        return new(new(q.R * cos, q.R * sin, q.Z), new(face.Out.R * cos, face.Out.R * sin, face.Out.Z));
                    }
                    pieces.Add(new(new SurfacePatch(At(a, s), At(b, s), At(b, s + 1), At(a, s + 1), face.By, index), match, off));
                }
            }
            if (open is { } last)
                done.Add(new(face with { From = Along(face, (double)start / parts) }, last.Match, last.Off));
        }

        void Milled(SurfacePatch patch, Tally tally, List<ComparedPatch> pieces)
        {
            if (leaveOut?.Invoke(patch.By) ?? false)
            {
                pieces.Add(new(patch, TurnedMatch.None, 0));
                return;
            }
            var (a, b, c, d) = (patch.A.At, patch.B.At, patch.C.At, patch.D.At);
            int along = Math.Clamp((int)Math.Ceiling(Math.Max(Vec3.Distance(a, b), Vec3.Distance(d, c)) / spacing), 1, 500),
                across = Math.Clamp((int)Math.Ceiling(Math.Max(Vec3.Distance(a, d), Vec3.Distance(b, c)) / spacing), 1, 500);
            double surface = PartSurface.Cross(c - a, d - b).Length / 2 / (along * across);
            var found = new (TurnedMatch Match, double Off)[along * across];
            for (int i = 0; i < along; i++)
            {
                for (int k = 0; k < across; k++)
                {
                    var p = At((i + 0.5) / along, (k + 0.5) / across);
                    if (p.At.Z < from)
                        continue; // not compared
                    // The round face is where the insert was, the others where the driven tool was.
                    if (patch.Face < 0)
                        p = part.Exact(p, patch.By);
                    bool isThere = patch.Face < 0 ? !cut.SolidAt(p.At + p.Normal * (0.7 * cell)) : cut.Milled?.At(p.At - p.Normal * 0.02) is null;
                    found[i * across + k] = Count(p.At, p.Normal, patch.Face < 0 ? 0 : step, isThere, surface, tally);
                }
            }
            if (Array.TrueForAll(found, f => f.Match == found[0].Match && f.Off == 0))
            {
                pieces.Add(new(patch, found[0].Match, 0));
                return;
            }
            for (int i = 0; i < along; i++)
            {
                for (int k = 0; k < across; k++)
                {
                    double u0 = (double)i / along, u1 = (i + 1.0) / along, v0 = (double)k / across, v1 = (k + 1.0) / across;
                    var (match, off) = found[i * across + k];
                    pieces.Add(new(patch with { A = At(u0, v0), B = At(u1, v0), C = At(u1, v1), D = At(u0, v1) }, match, off));
                }
            }

            PatchPoint At(double u, double v)
            {
                var p = Vec3.Lerp(Vec3.Lerp(a, b, u), Vec3.Lerp(d, c, u), v);
                var normal = Vec3.Lerp(Vec3.Lerp(patch.A.Normal, patch.B.Normal, u), Vec3.Lerp(patch.D.Normal, patch.C.Normal, u), v);
                double size = normal.Length;
                normal = size > 1e-6 ? normal / size : patch.A.Normal;
                if (patch.Face < 0)
                    return new(p, normal);
                double r = PartSurface.RadiusOf(a) + (PartSurface.RadiusOf(b) - PartSurface.RadiusOf(a)) * u, now = PartSurface.RadiusOf(p);
                return new(now > 1e-9 ? new(p.X * r / now, p.Y * r / now, p.Z) : p, normal);
            }
        }
    }
}
