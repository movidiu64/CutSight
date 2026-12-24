using CutSight.Core.Geometry;
using CutSight.Core.Machining;

namespace CutSight.Core.Parts;

/// <summary>A place where the stock is not as it should be: neighbouring cells, or pieces of a turned outline, that are off to the same side.</summary>
/// <param name="At">Where it is off the most; on a lathe with the radius as X.</param>
/// <param name="Off">How far there: material left is positive, cut too deep is negative, mm.</param>
/// <param name="Size">How much of the surface it is, mm².</param>
/// <param name="Move">The move that cut the place, −1 when it is of the blank or not known.</param>
/// <param name="Cell">The cell of the grid it is off the most in; null on a lathe.</param>
public sealed record ComparedPlace(Vec3 At, double Off, double Size, int Move = -1, (int I, int J)? Cell = null)
{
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
        var off = comparison.Faces.Where(f => f.Match is TurnedMatch.TooDeep or TurnedMatch.Left).ToList();
        // Pieces whose ends are near each other are one place: a short one in between can be just within the tolerance.
        int[] of = [.. Enumerable.Range(0, off.Count)];
        var ends = new Dictionary<(int, int, TurnedMatch), int>();
        for (int k = 0; k < off.Count; k++)
        {
            foreach (var end in new[] { off[k].Face.From, off[k].Face.To })
            {
                var (z, r) = ((int)Math.Floor(end.Z / Near), (int)Math.Floor(end.R / Near));
                for (int a = z - 1; a <= z + 1; a++)
                {
                    for (int b = r - 1; b <= r + 1; b++)
                    {
                        if (ends.TryGetValue((a, b, off[k].Match), out int other))
                            of[Root(other)] = Root(k);
                    }
                }
                ends[(z, r, off[k].Match)] = k;
            }
        }
        return Sorted([.. Enumerable.Range(0, off.Count).GroupBy(Root).Select(group =>
        {
            var worst = off[group.MaxBy(k => off[k].Off)];
            var (a, b) = (worst.Face.From, worst.Face.To);
            return new ComparedPlace(new Vec3((a.R + b.R) / 2, 0, (a.Z + b.Z) / 2), worst.Match == TurnedMatch.Left ? worst.Off : -worst.Off, group.Sum(k => Area(off[k].Face)), worst.Face.By);
        })]);

        int Root(int k)
        {
            while (of[k] != k)
                k = of[k] = of[of[k]];
            return k;
        }

        static double Area(TurnedFace face) => Math.PI * (face.From.R + face.To.R) * Math.Sqrt(Math.Pow(face.To.Z - face.From.Z, 2) + Math.Pow(face.To.R - face.From.R, 2));
    }

    /// <summary>mm.</summary>
    private const double Near = 0.5;

    private static IReadOnlyList<ComparedPlace> Sorted(List<ComparedPlace> places) =>
        [.. places.OrderByDescending(p => Math.Round(Math.Abs(p.Off), 2)).ThenByDescending(p => p.Size)];
}
