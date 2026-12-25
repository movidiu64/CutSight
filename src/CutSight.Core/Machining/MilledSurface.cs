using System.Collections.Concurrent;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

public readonly record struct PatchPoint(Vec3 At, Vec3 Normal);

/// <summary>A small piece of a part's surface, its corners in order round it.</summary>
/// <param name="By">The move that cut it, −1 for the blank.</param>
/// <param name="Face">The round face it is a piece of, by its number; −1 where a driven tool cut.</param>
public readonly record struct SurfacePatch(PatchPoint A, PatchPoint B, PatchPoint C, PatchPoint D, int By, int Face);

/// <summary>
/// Some patches that lie together. It is never changed, so a picture made of it holds for as long as it is in the surface; only the numbers of
/// the round faces are brought up to date.
/// </summary>
public sealed class SurfacePiece
{
    internal SurfacePiece(SurfacePatch[] patches, long cut, long rings) => (_patches, Cut, Rings) = (patches, cut, rings);

    private readonly SurfacePatch[] _patches;

    public IReadOnlyList<SurfacePatch> Patches => _patches;

    /// <summary>The last change of the cells and of the rings it was made from.</summary>
    internal long Cut { get; }
    internal long Rings { get; }

    /// <summary>The last update that found it in the part.</summary>
    internal long Seen { get; set; }

    internal void Number(int face)
    {
        if (_patches.Length == 0 || _patches[0].Face == face)
            return;
        for (int i = 0; i < _patches.Length; i++)
            _patches[i] = _patches[i] with { Face = face };
    }
}

/// <summary>
/// The surface of a turned part where driven tools have cut: what they left of the round faces, and the floors and walls of what they took. The
/// cells of <see cref="MilledVoid"/> are small steps; a wall is drawn where the side of its tool really was. It can be kept while the part is
/// cut: then only the pieces that a cut changed are made again.
/// </summary>
public sealed class MilledSurface
{
    private readonly TurnedStock _stock;
    private MilledVoid _gone;
    private readonly bool _cutAway;
    private readonly Toolpath _path;
    private readonly List<SurfacePatch> _patches = []; // of a piece being made
    private readonly List<int> _whole = [];
    private readonly List<TurnedBand> _sectionX = [], _sectionY = [];
    private readonly double _joined;
    private readonly int _quarter;

    private const int Slices = 24; // of a piece; round the axis it is as wide as a block of the cells

    private readonly SurfacePiece?[] _milled = [];
    private readonly Dictionary<(TurnedFace Face, int Block), SurfacePiece> _round = [];
    private readonly List<SurfacePiece> _pieces = [];
    private IReadOnlyList<SurfacePatch>? _all;
    private readonly ConcurrentBag<MilledSurface> _makers = []; // each makes one piece at a time; their lists are used again

    // The rings at each slice of the cells as they were last seen, and the update that found them changed.
    private readonly IReadOnlyList<TurnedRing>?[] _rings = [];
    private readonly long[] _ringsChanged = [];
    private long _update;

    /// <param name="faces">The round faces of the part.</param>
    /// <param name="bands">What the section shows, from the same surface.</param>
    /// <param name="cutAway">With the quarter between X and Y cut away.</param>
    public MilledSurface(TurnedStock stock, Toolpath path, IReadOnlyList<TurnedFace> faces, IReadOnlyList<TurnedBand> bands, bool cutAway)
        : this(stock, path, cutAway) => Update(faces, bands);

    /// <summary>A surface to be kept while the part is cut; nothing is in it before the first <see cref="Update"/>.</summary>
    public MilledSurface(TurnedStock stock, Toolpath path, bool cutAway)
    {
        (_stock, _gone, _path, _cutAway) = (stock, stock.Milled ?? throw new ArgumentException("Nothing is milled.", nameof(stock)), path, cutAway);
        _quarter = _gone.Sectors / 4;
        _joined = 4 * Math.Max(_gone.Step, 2 * Math.PI * _gone.Radius / _gone.Sectors);
        _milled = new SurfacePiece?[(_gone.Slices + Slices - 1) / Slices * MilledVoid.Blocks];
        (_rings, _ringsChanged) = (new IReadOnlyList<TurnedRing>?[_gone.Slices], new long[_gone.Slices]);
    }

    /// <summary>
    /// Brings the surface to the part as it is now. While the program plays this is done for each picture, so only the pieces whose cells or
    /// rings changed since the last time are made again, on all processors.
    /// </summary>
    /// <param name="faces">The round faces of the part.</param>
    /// <param name="bands">What the section shows, from the same surface.</param>
    public void Update(IReadOnlyList<TurnedFace> faces, IReadOnlyList<TurnedBand> bands)
    {
        _gone = _stock.Milled ?? throw new InvalidOperationException("Nothing is milled.");
        _update++;
        _all = null;
        _pieces.Clear();
        _whole.Clear();
        for (int j = 0; j < _rings.Length; j++)
        {
            var rings = RingsOf(j);
            if (!ReferenceEquals(rings, _rings[j]))
                (_rings[j], _ringsChanged[j]) = (rings, _update);
        }

        var work = new List<(int Face, int Block, int First, int Last, long Cut, long Rings)>();
        for (int k = 0; k < faces.Count; k++)
        {
            var (_, _, first, last) = RowsOf(faces[k]);
            if (!Near(first, last))
            {
                _whole.Add(k);
                continue;
            }
            for (int block = 0; block < MilledVoid.Blocks; block++)
            {
                if (Hidden(block))
                    continue;
                long cut = _gone.LastChange(block, first, last);
                if (_round.TryGetValue((faces[k], block), out var piece) && piece.Cut == cut)
                {
                    piece.Number(k);
                    piece.Seen = _update;
                }
                else
                {
                    work.Add((k, block, first, last, cut, 0));
                }
            }
        }
        for (int i = 0; i < _milled.Length; i++)
        {
            int block = i % MilledVoid.Blocks, first = i / MilledVoid.Blocks * Slices, last = Math.Min(first + Slices, _gone.Slices) - 1;
            if (Hidden(block))
                continue;
            // The slices next to it count too: walls and slopes come from both sides.
            long cut = _gone.LastChange(block, first - 1, last + 1), rings = 0;
            if (cut == 0)
            {
                _milled[i] = null;
                continue;
            }
            for (int j = Math.Max(first - 1, 0); j <= Math.Min(last + 1, _gone.Slices - 1); j++)
                rings = Math.Max(rings, _ringsChanged[j]);
            if (_milled[i] is not { } piece || piece.Cut != cut || piece.Rings != rings)
                work.Add((-1, i, first, last, cut, rings));
        }

        var made = new SurfacePiece[work.Count];
        Parallel.For(0, made.Length, n =>
        {
            var (face, block, first, last, cut, rings) = work[n];
            var part = _makers.TryTake(out var used) ? used : new MilledSurface(this);
            part._gone = _gone;
            part._patches.Clear();
            if (face >= 0)
                part.Round(faces[face], face, block);
            else
                part.Milled(first, last, block % MilledVoid.Blocks);
            made[n] = new SurfacePiece([.. part._patches], cut, rings) { Seen = _update };
            _makers.Add(part);
        });
        for (int n = 0; n < made.Length; n++)
        {
            if (work[n].Face >= 0)
                _round[(faces[work[n].Face], work[n].Block)] = made[n];
            else
                _milled[work[n].Block] = made[n];
        }
        foreach (var (key, piece) in _round)
        {
            if (piece.Seen != _update)
                _round.Remove(key);
            else if (piece.Patches.Count > 0)
                _pieces.Add(piece);
        }
        _pieces.AddRange(_milled.OfType<SurfacePiece>().Where(p => p.Patches.Count > 0));

        _sectionX.Clear();
        _sectionY.Clear();
        if (_cutAway)
            Sections(bands);

        bool Hidden(int block) => _cutAway && block > 0 && block < MilledVoid.Blocks / 4; // of the first block the ray at X is still seen

        bool Near(int first, int last)
        {
            for (int j = first; j <= last; j++)
            {
                if (_gone.HasCuts(j))
                    return true;
            }
            return false;
        }
    }

    /// <summary>Only what the section shows.</summary>
    public MilledSurface(TurnedStock stock, Toolpath path, IReadOnlyList<TurnedBand> bands)
    {
        (_stock, _gone, _path, _cutAway) = (stock, stock.Milled ?? throw new ArgumentException("Nothing is milled.", nameof(stock)), path, true);
        _quarter = _gone.Sectors / 4;
        Sections(bands);
    }

    private void Sections(IReadOnlyList<TurnedBand> bands)
    {
        foreach (var band in bands)
        {
            Section(band, 0, _sectionX);
            Section(band, _quarter, _sectionY);
        }
    }

    private MilledSurface(MilledSurface whole) =>
        (_stock, _gone, _path, _cutAway, _quarter, _joined, _tools) = (whole._stock, whole._gone, whole._path, whole._cutAway, whole._quarter, whole._joined, whole._tools);

    /// <summary>All of it that is not in <see cref="Whole"/>, in pieces that stay the same ones until a cut changes them.</summary>
    public IReadOnlyList<SurfacePiece> Pieces => _pieces;

    /// <summary>The patches of all pieces.</summary>
    public IReadOnlyList<SurfacePatch> Patches => _all ??= [.. _pieces.SelectMany(p => p.Patches)];

    /// <summary>The round faces, by their number, that no driven tool came near: they are drawn all round.</summary>
    public IReadOnlyList<int> Whole => _whole;

    /// <summary>What the section shows in the plane of X, and in that of Y.</summary>
    public IReadOnlyList<TurnedBand> SectionX => _sectionX;
    public IReadOnlyList<TurnedBand> SectionY => _sectionY;

    private bool Hidden(int sector) => _cutAway && sector > 0 && sector < _quarter;

    /// <summary>The two edges of a sector, radians; next to the quarter that is cut away only up to it.</summary>
    private (double From, double To) Edges(int sector)
    {
        double half = Math.PI / _gone.Sectors, at = _gone.AngleOf(sector);
        return (_cutAway && sector == _quarter ? at : at - half, _cutAway && sector == 0 ? at : at + half);
    }

    private bool Gone(int slice, int sector, double radius)
    {
        foreach (var span in _gone.SpansAt(slice, sector))
        {
            if (radius > span.Low && radius < span.High)
                return true;
        }
        return false;
    }

    // ---------------------------------------------------------------- what is left of the round faces

    /// <summary>The slices a round face lies in, a little inside the material: what only comes up to a face leaves it.</summary>
    private (double Z0, double Z1, int First, int Last) RowsOf(TurnedFace face)
    {
        double z0 = face.From.Z - 0.6 * _gone.Step * face.Out.Z, z1 = face.To.Z - 0.6 * _gone.Step * face.Out.Z;
        return (z0, z1, _gone.SliceAt(Math.Min(z0, z1)), _gone.SliceAt(Math.Max(z0, z1)));
    }

    private void Round(TurnedFace face, int index, int block)
    {
        var (z0, z1, first, last) = RowsOf(face);
        int sectors = _gone.Sectors / MilledVoid.Blocks, from = block * sectors;
        // Pieces along the face: one for each slice, and each tenth across.
        var cuts = new List<double> { 0 };
        double dz = z1 - z0, dr = face.To.R - face.From.R;
        for (int j = first; j < last; j++)
        {
            double t = (_gone.ZOf(j) + _gone.Step / 2 - z0) / dz;
            if (t is > 1e-6 and < 1 - 1e-6)
                cuts.Add(t);
        }
        int across = (int)Math.Ceiling(Math.Abs(dr) / _gone.Step);
        for (int i = 1; i < across; i++)
            cuts.Add((double)i / across);
        cuts.Add(1);
        cuts.Sort();

        bool[]? before = null;
        double since = 0;
        for (int i = 1; i < cuts.Count; i++)
        {
            double middle = (cuts[i - 1] + cuts[i]) / 2, r = face.From.R + dr * middle - 0.01 * face.Out.R;
            int slice = _gone.SliceAt(z0 + dz * middle);
            var here = new bool[sectors + 2]; // with the one on either side of the block
            for (int n = 0; n < here.Length; n++)
            {
                int k = (from + n - 1 + _gone.Sectors) % _gone.Sectors;
                here[n] = !Hidden(k) && !Gone(slice, k, r);
            }
            if (before is null || !here.AsSpan().SequenceEqual(before))
            {
                if (before is not null)
                    Strip(face, index, from, since, cuts[i - 1], before);
                (before, since) = (here, cuts[i - 1]);
            }
        }
        if (before is not null)
            Strip(face, index, from, since, 1, before);
    }

    /// <param name="first">The first sector of the block.</param>
    /// <param name="here">Where the face is there, from the sector before the block to the one after it.</param>
    private void Strip(TurnedFace face, int index, int first, double from, double to, bool[] here)
    {
        int side = _gone.Sectors / 96, sectors = here.Length - 2;
        TurnPoint At(double t) => new(face.From.Z + (face.To.Z - face.From.Z) * t, face.From.R + (face.To.R - face.From.R) * t);
        var (a, b) = (At(from), At(to));
        for (int n = 0; n < sectors;)
        {
            if (!here[n + 1])
            {
                n++;
                continue;
            }
            int end = n + 1;
            while (end < sectors && here[end + 1] && (first + end) % side != 0)
                end++;
            double a0 = Edges(first + n).From, a1 = Edges(first + end - 1).To;
            bool open0 = !here[n], open1 = !here[end + 1];
            PatchPoint Point(TurnPoint p, double angle, bool atEdge)
            {
                var (sin, cos) = Math.SinCos(atEdge ? RimOf(p.R, p.Z, angle, face) : angle);
                return new PatchPoint(new Vec3(p.R * cos, p.R * sin, p.Z), new Vec3(face.Out.R * cos, face.Out.R * sin, face.Out.Z));
            }
            _patches.Add(new SurfacePatch(Point(a, a0, open0), Point(b, a0, open0), Point(b, a1, open1), Point(a, a1, open1), face.By, index));
            n = end;
        }
    }

    /// <summary>
    /// The angle at which a strip really ends beside what a driven tool took: round the axis only, so that it still meets the strips next to it.
    /// </summary>
    private double RimOf(double radius, double z, double angle, TurnedFace face)
    {
        double cell = 2 * Math.PI / _gone.Sectors;
        int slice = _gone.SliceAt(z - 0.6 * _gone.Step * face.Out.Z);
        for (int side = -1; side <= 1; side += 2)
        {
            var (s0, c0) = Math.SinCos(angle + side * cell / 2);
            foreach (var span in _gone.SpansAt(slice, _gone.SectorAt(c0, s0)))
            {
                if (radius - 0.01 < span.Low - 1e-3 || radius - 0.01 > span.High + 1e-3)
                    continue;
                double Off(double at)
                {
                    var (sin, cos) = Math.SinCos(at);
                    var p = new Vec3(radius * cos, radius * sin, z);
                    return OnTool(p, span.LowBy, span.HighBy) is { } on ? Dot(on.At - p, on.Normal) : double.NaN;
                }
                double a = angle, off = Off(a);
                for (int i = 0; i < 4 && Math.Abs(off) > 1e-3; i++)
                {
                    double slope = (Off(a + cell / 8) - off) / (cell / 8);
                    if (!(Math.Abs(slope) > 0.1 * radius))
                        return angle; // the rim runs along the strip here
                    a = Math.Clamp(a - off / slope, angle - 1.5 * cell, angle + 1.5 * cell);
                    off = Off(a);
                }
                return double.IsNaN(off) ? angle : a;
            }
        }
        return angle;
    }

    // ---------------------------------------------------------------- what driven tools made

    /// <summary>An end of a span that lies in the material: the floor of a cut, or the roof over it.</summary>
    private static bool InMaterial(IReadOnlyList<TurnedRing> rings, double radius)
    {
        foreach (var ring in rings)
        {
            if (radius > ring.Inner + 1e-4 && radius < ring.Outer - 1e-4)
                return true;
        }
        return false;
    }

    private IReadOnlyList<TurnedRing> RingsOf(int slice) => _stock.RingsOf(_stock.SliceAt(_gone.ZOf(slice)));

    private int Next(int sector, int by) => (sector + by + _gone.Sectors) % _gone.Sectors;

    /// <summary>A floor or a roof in one cell, with the radius at its four corners: first the lower slice, then the right side.</summary>
    private readonly record struct FloorCell(double R00, double R01, double R10, double R11, double AlongZ, double Round, int By, Vec3? Side);

    /// <summary>A piece that the next slice may make longer.</summary>
    private readonly record struct Open(int Patch, int First, int Last, double From, double To, double FromEnd, double ToEnd, int By, int Slice);

    private void Milled(int firstSlice, int lastSlice, int block)
    {
        int sectors = _gone.Sectors / MilledVoid.Blocks, from = block * sectors, to = from + sectors;
        var floors = new Dictionary<(int Sector, bool Low, int Number), Open>();
        var walls = new Dictionary<(int Sector, int Side, int Number), Open>();
        for (int j = firstSlice; j <= lastSlice; j++)
        {
            if (!_gone.HasCuts(j))
                continue;
            var rings = RingsOf(j);
            for (int k = from; k < to; k++)
            {
                var spans = _gone.SpansAt(j, k);
                if (spans.Length == 0 || Hidden(k))
                    continue;
                foreach (var span in spans)
                {
                    Wall(j, k, -1, 0, span, walls);
                    Wall(j, k, 1, 0, span, walls);
                    Wall(j, k, 0, -1, span, walls);
                    Wall(j, k, 0, 1, span, walls);
                }
            }
            for (int end = 0; end < 2; end++)
                Floors(j, rings, from, to, end == 0, floors);
        }
    }

    /// <summary>The floors of a slice, joined round the axis as far as they are straight, and with those of the slice before.</summary>
    private void Floors(int j, IReadOnlyList<TurnedRing> rings, int from, int to, bool low, Dictionary<(int, bool, int), Open> open)
    {
        for (int number = 0; ; number++)
        {
            bool any = false;
            for (int k = from; k < to;)
            {
                if (CellOf(k, number) is not { } first)
                {
                    k++;
                    continue;
                }
                any = true;
                int last = k;
                var at = first;
                _run.Clear();
                while (last + 1 < to && last - k < 15 && !(_cutAway && last == _quarter) && CellOf(last + 1, number) is { } next && next.By == first.By && next.Side == first.Side
                    && Math.Abs(next.R00 - at.R01) < 1e-3 && Math.Abs(next.R10 - at.R11) < 1e-3 && Straight(k, first, last + 1, next, at))
                {
                    (at, last) = (next, last + 1);
                }
                Add(k, first, last, at, number);
                k = last + 1;
            }
            if (!any)
                return;
        }

        bool HasEnd(int k, int number) => !Hidden(k) && _gone.SpansAt(j, k) is { } spans && spans.Length > number && InMaterial(rings, low ? spans[number].Low : spans[number].High);

        FloorCell? CellOf(int k, int number)
        {
            if (Hidden(k) || _gone.SpansAt(j, k) is not { Length: > 0 } spans || spans.Length <= number)
                return null;
            double radius = low ? spans[number].Low : spans[number].High;
            return InMaterial(rings, radius) ? FloorOf(j, k, radius, low, low ? spans[number].LowBy : spans[number].HighBy) : null;
        }

        // The corners between lie on the line from the first to the last one.
        bool Straight(int k, FloorCell first, int last, FloorCell next, FloorCell before)
        {
            _run.Add((Edges(last - 1).To, before.R01, before.R11));
            double a0 = Edges(k).From, a1 = Edges(last).To;
            return On(first.R00, next.R01, false) && On(first.R10, next.R11, true);

            bool On(double r0, double r1, bool upper)
            {
                double x0 = r0 * Math.Cos(a0), y0 = r0 * Math.Sin(a0), x = r1 * Math.Cos(a1) - x0, y = r1 * Math.Sin(a1) - y0, length = Math.Sqrt(x * x + y * y);
                foreach (var (angle, lower, higher) in _run)
                {
                    double r = upper ? higher : lower;
                    if (Math.Abs((r * Math.Cos(angle) - x0) * y - (r * Math.Sin(angle) - y0) * x) > 0.012 * length)
                        return false;
                }
                return true;
            }
        }

        void Add(int k, FloorCell a, int last, FloorCell b, int number)
        {
            double z = _gone.ZOf(j), half = _gone.Step / 2, z0 = Math.Max(z - half, _gone.Bottom), z1 = Math.Min(z + half, _gone.ZOf(_gone.Slices - 1));
            double a0 = Edges(k).From, a1 = Edges(last).To, cell = 2 * Math.PI / _gone.Sectors;
            // Where it ends at a wall it goes on a little behind it: the wall is where the tool was, not at the edge of a cell.
            if (!(_cutAway && k == _quarter) && !HasEnd(Next(k, -1), number))
                a0 -= cell / 2;
            if (!(_cutAway && last == 0) && !HasEnd(Next(last, 1), number))
                a1 += cell / 2;
            if (Alone(j - 1))
                z0 = Math.Max(z0 - half, _gone.Bottom);
            if (Alone(j + 1))
                z1 = Math.Min(z1 + half, _gone.ZOf(_gone.Slices - 1));
            var (c, d) = (PointOf(a.R10, a0, z1, a, low), PointOf(b.R11, a1, z1, b, low));
            var key = (k, low, number);
            if (open.TryGetValue(key, out var o) && o.Slice == j - 1 && o.Last == last && o.By == a.By && Near(o.From, a.R00) && Near(o.To, b.R01)
                && Near(o.FromEnd, a.R10) && Near(o.ToEnd, b.R11) && Near(a.R00, a.R10) && Near(b.R01, b.R11))
            {
                _patches[o.Patch] = _patches[o.Patch] with { B = c, C = d };
                open[key] = o with { Slice = j };
                return;
            }
            open[key] = new Open(_patches.Count, k, last, a.R00, b.R01, a.R10, b.R11, a.By, j);
            _patches.Add(new SurfacePatch(PointOf(a.R00, a0, z0, a, low), c, d, PointOf(b.R01, a1, z0, b, low), a.By, -1));

            bool Alone(int slice)
            {
                for (int i = k; i <= last; i++)
                {
                    if (Beside(slice, i, a.R00, low) is not null)
                        return false;
                }
                return true;
            }
        }

        static bool Near(double a, double b) => Math.Abs(a - b) < 1e-3;
    }

    private readonly List<(double Angle, double Lower, double Upper)> _run = [];

    private static PatchPoint PointOf(double r, double angle, double z, FloorCell cell, bool low)
    {
        var (sin, cos) = Math.SinCos(angle);
        if (cell.Side is { } side)
            return new PatchPoint(new Vec3(r * cos, r * sin, z), side);
        double length = (low ? 1 : -1) * Math.Sqrt(1 + cell.AlongZ * cell.AlongZ + cell.Round * cell.Round);
        return new PatchPoint(new Vec3(r * cos, r * sin, z), new Vec3((cos + cell.Round * sin) / length, (sin - cell.Round * cos) / length, -cell.AlongZ / length));
    }

    /// <summary>The same end of a span in a cell beside, near enough to be one surface with it.</summary>
    private double? Beside(int slice, int sector, double radius, bool low)
    {
        if (slice < 0 || slice >= _gone.Slices)
            return null;
        double? nearest = null;
        foreach (var span in _gone.SpansAt(slice, sector))
        {
            double end = low ? span.Low : span.High;
            if (Math.Abs(end - radius) < _joined && (nearest is null || Math.Abs(end - radius) < Math.Abs(nearest.Value - radius)))
                nearest = end;
        }
        return nearest;
    }

    private FloorCell FloorOf(int j, int k, double radius, bool low, int by)
    {
        int right = Next(k, -1), left = Next(k, 1);
        double? below = Beside(j - 1, k, radius, low), above = Beside(j + 1, k, radius, low), r = Beside(j, right, radius, low), l = Beside(j, left, radius, low);
        double Corner(double? a, double? b, double? c)
        {
            double sum = radius + (a ?? 0) + (b ?? 0) + (c ?? 0);
            return sum / (1 + (a is null ? 0 : 1) + (b is null ? 0 : 1) + (c is null ? 0 : 1));
        }
        double Slope(double? before, double? after, double step) =>
            before is double p && after is double q ? (q - p) / (2 * step) : before is double p0 ? (radius - p0) / step : after is double q0 ? (q0 - radius) / step : 0;
        var (cos, sin) = _gone.RayOf(k);
        // A ray that leans against the side of the tool ends there: that is a wall, too.
        var on = l is null || r is null || below is null || above is null || Math.Abs(l.Value - r.Value) > _gone.Step ? OnTool(new Vec3(radius * cos, radius * sin, _gone.ZOf(j)), by, by) : null;
        return new FloorCell(Corner(below, r, Beside(j - 1, right, radius, low)), Corner(below, l, Beside(j - 1, left, radius, low)),
            Corner(above, r, Beside(j + 1, right, radius, low)), Corner(above, l, Beside(j + 1, left, radius, low)),
            Slope(below, above, _gone.Step), Slope(r, l, 2 * Math.PI / _gone.Sectors) / Math.Max(radius, 0.05), by, on?.Normal);
    }

    /// <summary>The wall between a cell that is cut and the material in the one beside it.</summary>
    private void Wall(int j, int k, int dj, int dk, MilledSpan span, Dictionary<(int, int, int), Open> open)
    {
        int slice = j + dj, sector = Next(k, dk);
        if (slice < 0 || slice >= _gone.Slices || Hidden(sector) || (_cutAway && ((k == 0 && sector == 1) || (k == _quarter && sector == _quarter - 1))))
            return;
        var there = _gone.SpansAt(slice, sector);
        if (there.Length == 1 && there[0].Low <= span.Low && there[0].High >= span.High)
            return;
        int number = 0;
        foreach (var ring in RingsOf(slice))
        {
            double low = Math.Max(span.Low, ring.Inner), high = Math.Min(span.High, ring.Outer);
            foreach (var other in there)
            {
                if (other.High <= low || other.Low >= high)
                    continue;
                // A little step from floor to floor is one surface already.
                if (other.Low > low && !(low == span.Low && other.Low - low < _joined))
                    Quad(low, other.Low);
                low = Math.Max(low, other.High);
            }
            if (high > low && !(high == span.High && low > span.Low && high - low < _joined))
                Quad(low, high);
        }

        void Quad(double low, double high)
        {
            if (high - low < 1e-4)
                return;
            double half = _gone.Step / 2, z = _gone.ZOf(j);
            var (a0, a1) = Edges(k);
            var ends = dj != 0
                ? ((Angle: a0, Z: z + dj * half), (Angle: a1, Z: z + dj * half))
                : ((Angle: dk < 0 ? a0 : a1, Z: Math.Max(z - half, _gone.Bottom)), (Angle: dk < 0 ? a0 : a1, Z: Math.Min(z + half, _gone.ZOf(_gone.Slices - 1))));
            var (sin, cos) = Math.SinCos((ends.Item1.Angle + ends.Item2.Angle) / 2);
            // Towards the room that is cut, when no tool tells better.
            var plain = dj != 0 ? new Vec3(0, 0, -dj) : new Vec3(dk * sin, -dk * cos, 0);
            PatchPoint Point((double Angle, double Z) p, double r)
            {
                var (s, c) = Math.SinCos(p.Angle);
                var at = new Vec3(r * c, r * s, p.Z);
                return OnTool(at, span.LowBy, span.HighBy, dj != 0 ? plain : null) ?? new PatchPoint(at, plain);
            }
            // Beside a hole along the axis the same wall goes on from slice to slice.
            var key = (k, dk, number++);
            if (dk != 0 && open.TryGetValue(key, out var o) && o.Slice == j - 1 && o.By == span.LowBy && Math.Abs(o.From - low) < 1e-4 && Math.Abs(o.To - high) < 1e-4)
            {
                _patches[o.Patch] = _patches[o.Patch] with { B = Point(ends.Item2, low), C = Point(ends.Item2, high) };
                open[key] = o with { Slice = j };
                return;
            }
            if (dk != 0)
                open[key] = new Open(_patches.Count, k, k, low, high, low, high, span.LowBy, j);
            _patches.Add(new SurfacePatch(Point(ends.Item1, low), Point(ends.Item2, low), Point(ends.Item2, high), Point(ends.Item1, high), span.LowBy, -1));
        }
    }

    // ---------------------------------------------------------------- where the side of a tool was

    private readonly ConcurrentDictionary<int, (Vec3[] Path, Move Move, ToolDefinition Tool, double Radius, double Corner)?> _tools = []; // one for all pieces

    private (Vec3[] Path, Move Move, ToolDefinition Tool, double Radius, double Corner)? ToolOf(int index)
    {
        if (_tools.TryGetValue(index, out var known))
            return known;
        if (index < 0 || index >= _path.Moves.Count || _path.Moves[index] is not { Driven: not null, IsRapid: false } move)
            return _tools[index] = null;
        var tool = _path.ToolFor(move);
        return _tools[index] = ([.. ArcMath.Tessellate(move)], move, tool, tool.CuttingRadius, Math.Max(tool.EffectiveCornerRadius, tool.PointLength));
    }

    /// <summary>A place of a patch where the tool really was, on its side or its tip; null when it was not that near.</summary>
    internal PatchPoint? Exact(PatchPoint p, int by) => OnTool(p.At, by, by, p.Normal, 0.5);

    /// <summary>The place on the side of the tool that made a wall, next to a corner of its cells, with the direction into the room it cut.</summary>
    /// <param name="facing">Where the wall looks: then the end of the tool counts too, when it looks there.</param>
    /// <param name="alike">How much the side of the tool must look there (the cosine).</param>
    private PatchPoint? OnTool(Vec3 p, int lowBy, int highBy, Vec3? facing = null, double alike = -2)
    {
        double most = 1.5 * Math.Max(_gone.Step, 2 * Math.PI * _gone.Radius / _gone.Sectors);
        PatchPoint? best = null;
        double nearest = most;
        Try(lowBy);
        if (highBy != lowBy)
            Try(highBy);
        // A curve round the axis is many short moves: the next ones made the wall too.
        if (best is null && lowBy >= 0 && lowBy < _path.Moves.Count)
        {
            for (int i = 1; i <= 2; i++)
            {
                Try(lowBy - i);
                Try(lowBy + i);
            }
        }
        return best;

        void Try(int index)
        {
            if (ToolOf(index) is not var (path, move, tool, radius, corner))
                return;
            for (int i = 1; i < path.Length; i++)
            {
                var (a, b) = (path[i - 1], path[i]);
                double t = 0.5;
                Vec3 axis = default, off = default;
                for (int turn = 0; turn < 2; turn++) // the tool may turn a little about the part on the way
                {
                    axis = MilledVoid.AxisOf(move, (i - 1 + t) / (path.Length - 1));
                    var way = Across(b - a, axis);
                    var from = Across(p - a, axis);
                    double square = Dot(way, way);
                    t = square < 1e-12 ? 0 : Math.Clamp(Dot(from, way) / square, 0, 1);
                    off = from - way * t;
                }
                double distance = Math.Sqrt(Dot(off, off));
                if (tool.Form is { } form)
                {
                    OnForm(form, tool.EffectiveStickOut, a, b, axis, off, distance);
                    continue;
                }
                if (facing is { } way0)
                    OnEnd(tool, radius, a, b, axis, off, distance, way0);
                if (distance < 1e-6 || Math.Abs(distance - radius) >= nearest || (facing is { } side && Dot(off, side) * -1 < alike * distance))
                    continue;
                // Under the round or the point of the tool its side is somewhere else.
                double height = Math.Max(Dot(p - a, axis), Dot(p - b, axis));
                if (height < corner - 0.05)
                    continue;
                nearest = Math.Abs(distance - radius);
                best = new PatchPoint(p + off * ((radius - distance) / distance), off * (-1 / distance));
            }
        }

        // A custom shape: the nearest place of its outline, seen in the plane of its axis.
        void OnForm(ToolForm form, double top, Vec3 a, Vec3 b, Vec3 axis, Vec3 off, double distance)
        {
            if (distance < 1e-6 || (Math.Abs(Dot(b - a, axis)) > 1e-6 && Dot(Across(b - a, axis), Across(b - a, axis)) > 1e-12))
                return;
            var outer = off * (1 / distance);
            double low = Math.Min(Dot(p - a, axis), Dot(p - b, axis)), high = Math.Max(Dot(p - a, axis), Dot(p - b, axis));
            foreach (double height in high - low > 1e-6 ? new[] { low, high } : [high])
            {
                double lastRadius = 0;
                foreach (var s in form.Between(0, top))
                {
                    if (Math.Abs(s.RadiusBottom - lastRadius) > 1e-6)
                        Side(height, lastRadius, s.Bottom, s.RadiusBottom, s.Bottom);
                    Side(height, s.RadiusBottom, s.Bottom, s.RadiusTop, s.Top);
                    lastRadius = s.RadiusTop;
                }
            }

            void Side(double height, double r0, double z0, double r1, double z1)
            {
                double dr = r1 - r0, dz = z1 - z0, length = Math.Sqrt(dr * dr + dz * dz);
                if (length < 1e-9)
                    return;
                double t = Math.Clamp(((distance - r0) * dr + (height - z0) * dz) / (length * length), 0, 1), r = r0 + t * dr, z = z0 + t * dz;
                double away = Math.Sqrt((distance - r) * (distance - r) + (height - z) * (height - z));
                // Out of the material, into the tool.
                var normal = outer * (-dz / length) + axis * (dr / length);
                if (away >= nearest || (facing is { } look && Dot(normal, look) < Math.Max(alike, 0.2)))
                    return;
                nearest = away;
                best = new PatchPoint(p + outer * (r - distance) + axis * (z - height), normal);
            }
        }

        // The flat, the round or the point at the end of the tool, seen in the plane of its axis: how high and how far out.
        void OnEnd(ToolDefinition tool, double radius, Vec3 a, Vec3 b, Vec3 axis, Vec3 off, double distance, Vec3 facing)
        {
            double climb = Dot(b - a, axis);
            if (Math.Abs(climb) > 1e-6 && Dot(Across(b - a, axis), Across(b - a, axis)) > 1e-12)
                return; // on a ramp the end leaves another shape
            double height = Math.Max(Dot(p - a, axis), Dot(p - b, axis)), round = tool.EffectiveCornerRadius, flat = radius - round;
            if (distance > radius + nearest)
                return;
            double toHeight, toOut, normalUp, normalOut;
            if (tool.PointLength > 0)
            {
                double length = Math.Sqrt(tool.PointLength * tool.PointLength + radius * radius), up = tool.PointLength / length, outwards = radius / length;
                double along = Math.Clamp(height * up + distance * outwards, 0, length);
                (toHeight, toOut, normalUp, normalOut) = (along * up, along * outwards, outwards, -up);
            }
            else if (round > 0 && distance > flat && height < round)
            {
                double h = height - round, o = distance - flat, length = Math.Sqrt(h * h + o * o);
                if (length < 1e-6)
                    return;
                (toHeight, toOut, normalUp, normalOut) = (round + h / length * round, flat + o / length * round, -h / length, -o / length);
            }
            else
            {
                (toHeight, toOut, normalUp, normalOut) = (0, Math.Min(distance, radius), 1, 0);
            }
            double away = Math.Sqrt((height - toHeight) * (height - toHeight) + (distance - toOut) * (distance - toOut));
            var outer = distance > 1e-6 ? off / distance : default;
            var normal = axis * normalUp + outer * normalOut;
            if (away >= nearest || Dot(normal, facing) < Math.Max(alike, 0.2))
                return;
            nearest = away;
            best = new PatchPoint(p + axis * (toHeight - height) + outer * (toOut - distance), normal);
        }
    }

    private static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    private static Vec3 Across(Vec3 v, Vec3 axis) => v - axis * Dot(v, axis);

    // ---------------------------------------------------------------- the section

    private void Section(TurnedBand band, int sector, List<TurnedBand> shown)
    {
        int first = _gone.SliceAt(band.Z0), last = _gone.SliceAt(band.Z1);
        double at = band.Z0;
        double Part(double z) => band.Z1 > band.Z0 ? (z - band.Z0) / (band.Z1 - band.Z0) : 0;
        double Inner(double z) => band.Inner0 + (band.Inner1 - band.Inner0) * Part(z);
        double Outer(double z) => band.Outer0 + (band.Outer1 - band.Outer0) * Part(z);
        for (int j = first; j <= last; j++)
        {
            var spans = _gone.SpansAt(j, sector);
            if (spans.Length == 0)
                continue;
            double z0 = Math.Clamp(_gone.ZOf(j) - _gone.Step / 2, at, band.Z1), z1 = Math.Clamp(_gone.ZOf(j) + _gone.Step / 2, at, band.Z1);
            if (z0 > at)
                shown.Add(new TurnedBand(at, Inner(at), Outer(at), z0, Inner(z0), Outer(z0)));
            double low0 = Inner(z0), low1 = Inner(z1);
            foreach (var span in spans)
            {
                if (span.Low > low0 || span.Low > low1)
                    Add(low0, Math.Min(span.Low, Outer(z0)), low1, Math.Min(span.Low, Outer(z1)));
                (low0, low1) = (Math.Max(low0, span.High), Math.Max(low1, span.High));
            }
            Add(low0, Outer(z0), low1, Outer(z1));
            at = z1;

            void Add(double inner0, double outer0, double inner1, double outer1)
            {
                if (outer0 > inner0 || outer1 > inner1)
                    shown.Add(new TurnedBand(z0, inner0, Math.Max(inner0, outer0), z1, inner1, Math.Max(inner1, outer1)));
            }
        }
        if (band.Z1 > at)
            shown.Add(new TurnedBand(at, Inner(at), Outer(at), band.Z1, band.Inner1, band.Outer1));
    }
}
