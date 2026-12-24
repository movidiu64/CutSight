using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Parts;

/// <summary>How a piece of a turned part's outline stands to what it is compared with.</summary>
public enum TurnedMatch
{
    /// <summary>Not compared: what is held in the chuck behind the part, or a thread.</summary>
    None,
    Same,
    TooDeep,
    Left,
}

/// <summary>A piece of the outline of the part that was cut.</summary>
/// <param name="Off">The most it is away from what it is compared with, square to it, mm.</param>
public readonly record struct ComparedFace(TurnedFace Face, TurnedMatch Match, double Off);

/// <summary>A turned part compared: its outline in pieces, how much surface is of each kind (mm²), and the worst places.</summary>
public sealed record TurnedComparison(IReadOnlyList<ComparedFace> Faces, double Same, double TooDeep, double Left,
    double Deepest, TurnPoint? DeepestAt, double Most, TurnPoint? MostAt)
{
    public double Surface => Same + TooDeep + Left;

    /// <summary>The pieces of the surface that are not the same all round, when the comparison was made all round; otherwise null.</summary>
    public IReadOnlyList<ComparedPatch>? Patches { get; init; }

    /// <summary>The angle C of the worst places, degrees; null when they are all round.</summary>
    public double? DeepestC { get; init; }
    public double? MostC { get; init; }
}

/// <summary>
/// What a turned part is compared with: a model, or the part that another program leaves. Both are laid in the slices of the bar and their
/// outlines measured against each other, square to the surface, so that undercuts, grooves and bores count like the outside.
/// </summary>
public sealed partial class TurnedReference
{
    /// <summary>A wall that goes through a slice belongs to neither side of it, as after a cut.</summary>
    private const double Beside = 1e-4;

    /// <summary>The smallest part of a turn that is material: a lathe has to leave the largest circle of a hexagon, a flat or a slot.</summary>
    private const double Least = 0.01;

    private readonly TurnedStock _stock;
    private readonly Outline _outline;

    private TurnedReference(TurnedStock stock, bool isRound, double from, StlMesh? mesh, Toolpath? path)
    {
        (_stock, IsPart, IsRound, From, _mesh, _path) = (stock, mesh is not null, isRound, from, mesh, path);
        _outline = new Outline(new TurnedSurface(stock).Faces);
    }

    /// <summary>A model, not the part of another program.</summary>
    public bool IsPart { get; }

    /// <summary>The model is the same all round. Where it is not and no driven tool cuts, its largest circle is compared: what a lathe can make of it.</summary>
    public bool IsRound { get; }

    /// <summary>Where the model ends towards the chuck: the bar behind it is not compared.</summary>
    public double From { get; }

    /// <summary>Some of it lies in the bar.</summary>
    public bool IsThere => _outline.Faces.Count > 0;

    public bool Fits(TurnedStock stock) => stock.Bar == _stock.Bar && stock.Slices == _stock.Slices;

    /// <summary>The part another program leaves of the same bar.</summary>
    /// <param name="path">That program, for the driven tools that cut it.</param>
    public static TurnedReference Of(TurnedStock other, Toolpath path) => new(other, isRound: true, double.NegativeInfinity, null, path);

    /// <summary>A model in program coordinates, turned about Z, laid in the slices of <paramref name="bar"/>.</summary>
    public static TurnedReference Of(StlMesh part, TurnedStock bar)
    {
        var cut = new List<Span>?[2 * bar.Slices];
        foreach (var (a, b, c) in part.Triangles)
        {
            // Which way the triangle looks, by the order of its corners, against the way out from the axis.
            var (u, v) = (b - a, c - a);
            var (outX, outY) = (u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z);
            double low = Math.Min(a.Z, Math.Min(b.Z, c.Z)), high = Math.Max(a.Z, Math.Max(b.Z, c.Z));
            int first = Math.Max(0, (int)Math.Floor((low - bar.Bar.Min.Z) / bar.Step)), last = Math.Min(bar.Slices - 1, (int)Math.Ceiling((high - bar.Bar.Min.Z) / bar.Step));
            for (int i = first; i <= last; i++)
            {
                for (int side = 0; side < 2; side++)
                {
                    double z = bar.ZOf(i) + (side == 0 ? -Beside : Beside);
                    if (z <= low || z >= high || Cross(a, b, c, z) is not var (p, q))
                        continue;
                    double turn = Math.Abs(Math.Atan2(p.X * q.Y - p.Y * q.X, p.X * q.X + p.Y * q.Y)) / (2 * Math.PI);
                    // The corners of a model lie on its circles, the middle of its flat pieces inside them.
                    double radius = Math.Sqrt(Math.Max(p.X * p.X + p.Y * p.Y, q.X * q.X + q.Y * q.Y));
                    double outwards = outX * (p.X + q.X) + outY * (p.Y + q.Y);
                    if (turn > 0)
                        (cut[2 * i + side] ??= []).Add(new Span(radius, outwards > 0 ? turn : -turn));
                }
            }
        }

        bool round = true;
        var rings = new TurnedRing[bar.Slices][];
        for (int i = 0; i < rings.Length; i++)
            rings[i] = Both(Rings(cut[2 * i], ref round), Rings(cut[2 * i + 1], ref round));
        return new(new TurnedStock(bar, rings), round, part.Bounds.Min.Z, part, null);
    }

    /// <summary>A stretch of the model's section: how far out it is, and how much of a turn it takes (less than zero on the inside).</summary>
    private readonly record struct Span(double Radius, double Turn);

    private static (Vec3 P, Vec3 Q)? Cross(Vec3 a, Vec3 b, Vec3 c, double z)
    {
        Vec3? first = null;
        foreach (var (p, q) in new[] { (a, b), (b, c), (c, a) })
        {
            if (p.Z < z == q.Z < z)
                continue;
            var at = p + (q - p) * ((z - p.Z) / (q.Z - p.Z));
            if (first is { } other)
                return (other, at);
            first = at;
        }
        return null;
    }

    /// <summary>From the outside in: every stretch that looks out adds its part of a turn, every one that looks in takes it away again.</summary>
    private static List<TurnedRing> Rings(List<Span>? spans, ref bool round)
    {
        var rings = new List<TurnedRing>();
        if (spans is null)
            return rings;
        spans.Sort((x, y) => y.Radius.CompareTo(x.Radius));
        double share = 0, outer = 0;
        for (int k = 0; k < spans.Count; k++)
        {
            bool was = share > Least;
            share += spans[k].Turn;
            bool now = share > Least;
            if (now && !was)
                outer = spans[k].Radius;
            else if (was && !now && outer - spans[k].Radius > 1e-4)
                rings.Add(new TurnedRing((float)spans[k].Radius, (float)outer));
            double next = k + 1 < spans.Count ? spans[k + 1].Radius : 0;
            if (share is > Least and < 1 - Least && spans[k].Radius - next > 0.05)
                round = false;
        }
        if (share > Least && outer > 1e-4)
            rings.Add(new TurnedRing(0, (float)outer));
        rings.Reverse();
        return rings;
    }

    private static TurnedRing[] Both(List<TurnedRing> a, List<TurnedRing> b)
    {
        var both = new List<TurnedRing>();
        foreach (var x in a)
        {
            foreach (var y in b)
            {
                var (inner, outer) = (Math.Max(x.Inner, y.Inner), Math.Min(x.Outer, y.Outer));
                if (outer - inner > 1e-4f)
                    both.Add(new TurnedRing(inner, outer));
            }
        }
        return [.. both];
    }

    /// <param name="path">The program that cuts the part. With driven tools in it, or in the other one, the comparison is made all round.</param>
    /// <param name="leaveOut">Moves whose surfaces are not compared: threads, which a model has as a plain cylinder.</param>
    public TurnedComparison Compare(TurnedStock cut, Toolpath path, double tolerance, Func<int, bool>? leaveOut = null)
    {
        if (!Fits(cut))
            throw new ArgumentException("Laid in other slices.", nameof(cut));
        if (IsMilled || cut.Milled is not null || path.Moves.Any(m => m.Driven is not null))
            return CompareWhole(cut, path, tolerance, leaveOut);
        var faces = new TurnedSurface(cut).Faces;
        var outline = new Outline(faces);
        var pieces = new List<ComparedFace>(faces.Count);
        double same = 0, deep = 0, left = 0, deepest = 0, most = 0;
        TurnPoint? deepestAt = null, mostAt = null;
        double spacing = Math.Max(cut.Step, 0.05), from = From + 1.01 * cut.Step;

        foreach (var face in faces)
        {
            double length = Length(face.From, face.To);
            int parts = (int)Math.Clamp(Math.Ceiling(length / spacing), 1, 1000), start = 0;
            var (match, off) = (TurnedMatch.None, 0.0);
            for (int k = 0; k < parts; k++)
            {
                var p = Along(face, (k + 0.5) / parts);
                var (now, by) = Match(p, face.By);
                double surface = 2 * Math.PI * p.R * length / parts;
                switch (now)
                {
                    case TurnedMatch.Same: same += surface; break;
                    case TurnedMatch.TooDeep: deep += surface; break;
                    case TurnedMatch.Left: left += surface; break;
                }
                if (k > 0 && now != match)
                {
                    pieces.Add(new(face with { From = Along(face, (double)start / parts), To = Along(face, (double)k / parts) }, match, off));
                    (start, off) = (k, 0);
                }
                (match, off) = (now, Math.Max(off, by));
            }
            pieces.Add(new(face with { From = Along(face, (double)start / parts) }, match, off));
        }

        // From the other side too: a groove or a hole that is not there at all is only seen from the model.
        foreach (var face in _outline.Faces)
        {
            int parts = (int)Math.Clamp(Math.Ceiling(Length(face.From, face.To) / (4 * spacing)), 1, 250);
            for (int k = 0; k <= parts; k++)
            {
                var p = Along(face, (double)k / parts);
                bool solid = cut.SolidAt(p.Z, p.R);
                if (solid && p.Z <= from)
                    continue; // the bar that goes on behind the part
                if (outline.Nearest(p) is var (at, near) && !(leaveOut?.Invoke(outline.Faces[near].By) ?? false) && IsOff(p, at, tolerance, cut.Step))
                    Worst(p, solid ? TurnedMatch.Left : TurnedMatch.TooDeep, Length(p, at));
            }
        }
        return new(pieces, same, deep, left, deepest, deepestAt, most, mostAt);

        (TurnedMatch, double) Match(TurnPoint p, int by)
        {
            if (p.Z < from || (leaveOut?.Invoke(by) ?? false) || _outline.Nearest(p) is not var (at, _))
                return (TurnedMatch.None, 0);
            if (!IsOff(p, at, tolerance, cut.Step))
                return (TurnedMatch.Same, 0);
            double off = Length(p, at);
            var match = _stock.SolidAt(p.Z, p.R) ? TurnedMatch.TooDeep : TurnedMatch.Left;
            Worst(p, match, off);
            return (match, off);
        }

        void Worst(TurnPoint p, TurnedMatch match, double off)
        {
            if (match == TurnedMatch.TooDeep && off > deepest)
                (deepest, deepestAt) = (off, p);
            else if (match == TurnedMatch.Left && off > most)
                (most, mostAt) = (off, p);
        }
    }

    /// <summary>Along Z a place is only as exact as the slices are thick.</summary>
    private static bool IsOff(TurnPoint p, TurnPoint at, double tolerance, double step)
    {
        double z = Math.Max(0, Math.Abs(p.Z - at.Z) - 1.01 * step), r = p.R - at.R;
        return z * z + r * r > (tolerance + 1e-4) * (tolerance + 1e-4);
    }

    private static TurnPoint Along(TurnedFace face, double t) =>
        new(face.From.Z + (face.To.Z - face.From.Z) * t, face.From.R + (face.To.R - face.From.R) * t);

    private static double Length(TurnPoint a, TurnPoint b) => Math.Sqrt((a.Z - b.Z) * (a.Z - b.Z) + (a.R - b.R) * (a.R - b.R));

    /// <summary>The lines of an outline, sorted along Z so that the nearest one is found without trying them all.</summary>
    private sealed class Outline
    {
        private const int Bins = 256;
        private readonly List<int>[] _bins = [.. Enumerable.Range(0, Bins).Select(_ => new List<int>())];
        private readonly double _low, _width;

        public Outline(IReadOnlyList<TurnedFace> faces)
        {
            Faces = faces;
            if (faces.Count == 0)
                return;
            _low = faces.Min(f => Math.Min(f.From.Z, f.To.Z));
            _width = Math.Max((faces.Max(f => Math.Max(f.From.Z, f.To.Z)) - _low) / Bins, 1e-6);
            for (int k = 0; k < faces.Count; k++)
            {
                for (int b = BinOf(Math.Min(faces[k].From.Z, faces[k].To.Z)); b <= BinOf(Math.Max(faces[k].From.Z, faces[k].To.Z)); b++)
                    _bins[b].Add(k);
            }
        }

        public IReadOnlyList<TurnedFace> Faces { get; }

        private int BinOf(double z) => (int)Math.Clamp((z - _low) / _width, 0, Bins - 1);

        /// <summary>The nearest place of the outline, and the line it is on.</summary>
        public (TurnPoint At, int Face)? Nearest(TurnPoint p)
        {
            double best = double.PositiveInfinity;
            (TurnPoint, int)? found = null;
            int middle = BinOf(p.Z);
            for (int away = 0; away < Bins; away++)
            {
                if (away > 1 && (away - 1) * _width > best)
                    break;
                Try(middle - away);
                if (away > 0)
                    Try(middle + away);
            }
            return found;

            void Try(int bin)
            {
                if (bin is < 0 or >= Bins)
                    return;
                foreach (int k in _bins[bin])
                {
                    var (a, b) = (Faces[k].From, Faces[k].To);
                    double dz = b.Z - a.Z, dr = b.R - a.R, size = dz * dz + dr * dr;
                    double t = size < 1e-18 ? 0 : Math.Clamp(((p.Z - a.Z) * dz + (p.R - a.R) * dr) / size, 0, 1);
                    var at = new TurnPoint(a.Z + dz * t, a.R + dr * t);
                    double off = Length(p, at);
                    if (off < best)
                        (best, found) = (off, (at, k));
                }
            }
        }
    }
}
