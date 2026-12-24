using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Parts;

/// <summary>A place where the stock is not as it should be: neighbouring cells, or pieces of a turned outline, that are off to the same side.</summary>
/// <param name="At">Where it is off the most; on a lathe, where it goes all round, with the radius as X.</param>
/// <param name="Off">How far there: material left is positive, cut too deep is negative, mm.</param>
/// <param name="Size">How much of the surface it is, mm².</param>
/// <param name="Move">The move that cut the place, −1 when it is of the blank or not known.</param>
/// <param name="Cell">The cell of the grid it is off the most in; null on a lathe.</param>
public sealed record ComparedPlace(Vec3 At, double Off, double Size, int Move = -1, (int I, int J)? Cell = null)
{
    /// <summary>The angle C of the place on a lathe, degrees; null where it goes all round.</summary>
    public double? C { get; init; }

    /// <summary>The places of a stock out of tolerance, the worst first.</summary>
    public static IReadOnlyList<ComparedPlace> Of(StockReference with, Heightmap sim, double tolerance)
    {
        if (sim.Nx != with.Nx || sim.Ny != with.Ny)
            throw new ArgumentException("Laid on a different grid.", nameof(sim));
        with.Allow(tolerance);
        int nx = sim.Nx, ny = sim.Ny;
        var side = new sbyte[nx * ny];
        var off = new float[nx * ny];
        Parallel.For(0, ny, j =>
        {
            for (int i = 0; i < nx; i++)
            {
                side[j * nx + i] = (sbyte)with.Side(sim, i, j, tolerance, out double d);
                off[j * nx + i] = (float)d;
            }
        });

        var places = new List<ComparedPlace>();
        var open = new Stack<int>();
        for (int start = 0; start < side.Length; start++)
        {
            int kind = side[start];
            if (kind == 0)
                continue;
            int worst = start, cells = 0;
            side[start] = 0;
            open.Push(start);
            while (open.TryPop(out int k))
            {
                cells++;
                if (Math.Abs(off[k]) > Math.Abs(off[worst]))
                    worst = k;
                int i = k % nx, j = k / nx;
                for (int b = Math.Max(0, j - 1); b <= Math.Min(ny - 1, j + 1); b++)
                {
                    for (int a = Math.Max(0, i - 1); a <= Math.Min(nx - 1, i + 1); a++)
                    {
                        int next = b * nx + a;
                        if (side[next] != kind)
                            continue;
                        side[next] = 0;
                        open.Push(next);
                    }
                }
            }
            var (ci, cj) = (worst % nx, worst / nx);
            places.Add(new(new Vec3(sim.CellX(ci), sim.CellY(cj), sim[ci, cj]), off[worst], cells * sim.Cell * sim.Cell, Cell: (ci, cj)));
        }
        return Sorted(places);
    }

    /// <summary>The places of a turned part out of tolerance, the worst first.</summary>
    public static IReadOnlyList<ComparedPlace> Of(TurnedComparison comparison)
    {
        var faces = comparison.Faces.Where(f => IsOff(f.Match)).ToList();
        var patches = comparison.Patches?.Where(p => IsOff(p.Match)).ToList() ?? [];
        // Pieces whose ends are near each other are one place: a short one in between can be just within the tolerance.
        int[] of = [.. Enumerable.Range(0, faces.Count + patches.Count)];
        var rings = new Dictionary<(int, int, TurnedMatch), int>(); // the ends of what goes all round
        for (int k = 0; k < faces.Count; k++)
        {
            foreach (var end in new[] { faces[k].Face.From, faces[k].Face.To })
            {
                JoinRings(k, end.Z, end.R, faces[k].Match);
                rings[(CellOf(end.Z), CellOf(end.R), faces[k].Match)] = k;
            }
        }
        var corners = new Dictionary<(int, int, int, TurnedMatch), int>();
        for (int k = 0; k < patches.Count; k++)
        {
            var (patch, match, _) = patches[k];
            foreach (var p in new[] { patch.A.At, patch.B.At, patch.C.At, patch.D.At })
            {
                if (faces.Count > 0)
                    JoinRings(faces.Count + k, p.Z, PartSurface.RadiusOf(p), match);
                for (int side = 0; side < 8; side++)
                {
                    double Beside(double v, int bit) => v + ((side >> bit & 1) - 0.5) * Near / 2;
                    if (corners.TryGetValue((CellOf(Beside(p.X, 0)), CellOf(Beside(p.Y, 1)), CellOf(Beside(p.Z, 2)), match), out int other))
                        of[Root(other)] = Root(faces.Count + k);
                }
                corners[(CellOf(p.X), CellOf(p.Y), CellOf(p.Z), match)] = faces.Count + k;
            }
        }

        var places = Enumerable.Range(0, of.Length).GroupBy(Root).Select(group =>
        {
            int worst = group.MaxBy(k => k < faces.Count ? faces[k].Off : patches[k - faces.Count].Off);
            double size = group.Sum(k => k < faces.Count ? Area(faces[k].Face) : Area(patches[k - faces.Count].Patch));
            if (worst < faces.Count)
            {
                var (face, match, off) = faces[worst];
                return new ComparedPlace(new Vec3((face.From.R + face.To.R) / 2, 0, (face.From.Z + face.To.Z) / 2), Signed(match, off), size, face.By);
            }
            var (piece, side, by) = patches[worst - faces.Count];
            var at = (piece.A.At + piece.B.At + piece.C.At + piece.D.At) * 0.25;
            return new ComparedPlace(at, Signed(side, by), size, piece.By) { C = Lathe.AngleOf(at) };
        }).ToList();
        // A hole or a groove that is not there at all is only seen from what the part is compared with.
        Missing(TurnedMatch.TooDeep, comparison.Deepest, comparison.DeepestAt, comparison.DeepestC);
        Missing(TurnedMatch.Left, comparison.Most, comparison.MostAt, comparison.MostC);
        return Sorted(places);

        void JoinRings(int k, double z, double r, TurnedMatch match)
        {
            var (i, j) = (CellOf(z), CellOf(r));
            for (int a = i - 1; a <= i + 1; a++)
            {
                for (int b = j - 1; b <= j + 1; b++)
                {
                    if (rings.TryGetValue((a, b, match), out int other))
                        of[Root(other)] = Root(k);
                }
            }
        }

        void Missing(TurnedMatch match, double off, TurnPoint? at, double? angle)
        {
            if (at is not { } p || places.Any(place => place.Off < 0 == (match == TurnedMatch.TooDeep) && Math.Abs(place.Off) > 0.95 * off))
                return;
            var there = new Vec3(p.R, 0, p.Z);
            places.Add(new(angle is double c ? Lathe.Turned(there, c) : there, Signed(match, off), 0) { C = angle });
        }

        int Root(int k)
        {
            while (of[k] != k)
                k = of[k] = of[of[k]];
            return k;
        }

        static bool IsOff(TurnedMatch match) => match is TurnedMatch.TooDeep or TurnedMatch.Left;
        static double Signed(TurnedMatch match, double off) => match == TurnedMatch.Left ? off : -off;
        static int CellOf(double v) => (int)Math.Floor(v / Near);
    }

    private static double Area(TurnedFace face) =>
        Math.PI * (face.From.R + face.To.R) * Math.Sqrt(Math.Pow(face.To.Z - face.From.Z, 2) + Math.Pow(face.To.R - face.From.R, 2));

    private static double Area(SurfacePatch patch) => PartSurface.Cross(patch.C.At - patch.A.At, patch.D.At - patch.B.At).Length / 2;

    /// <summary>mm.</summary>
    private const double Near = 0.5;

    private static IReadOnlyList<ComparedPlace> Sorted(List<ComparedPlace> places) =>
        [.. places.OrderByDescending(p => Math.Round(Math.Abs(p.Off), 2)).ThenByDescending(p => p.Size)];
}
