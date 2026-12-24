using CutSight.Core.Machining;

namespace CutSight.Core.Parts;

/// <summary>Counts and extremes of the simulated stock against what it is compared with, over the stock's cells.</summary>
/// <param name="GougeAt">Program X / Y of the deepest gouge, or null.</param>
/// <param name="LeftAt">Program X / Y of the most material left, or null.</param>
public sealed record ComparisonSummary(int InTolerance, int Gouged, int Left, double DeepestGouge, double MostLeft,
    (double X, double Y)? GougeAt = null, (double X, double Y)? LeftAt = null)
{
    public int Cells => InTolerance + Gouged + Left;
}

/// <summary>What the simulated stock is compared with, laid on its grid: a part, or the stock another program leaves.</summary>
public abstract class StockReference(int nx, int ny)
{
    public int Nx { get; } = nx;

    public int Ny { get; } = ny;

    /// <summary>Material the stock has too much (positive) or too little (negative) in a cell, mm along Z.</summary>
    public abstract double Deviation(Heightmap sim, int i, int j);

    /// <summary>The tolerance the deviations are read with, for what depends on it.</summary>
    public virtual void Allow(double tolerance)
    {
    }

    /// <summary>Whether a cell counts at all.</summary>
    protected virtual bool Counts(Heightmap sim, int i, int j) => !sim.IsOutside(i, j);

    /// <summary>What a cell is to what it is compared with: too much (1), too little (-1), the same or not compared (0).</summary>
    internal int Side(Heightmap sim, int i, int j, double tolerance, out double off)
    {
        off = Counts(sim, i, j) ? Deviation(sim, i, j) : 0;
        return off > tolerance ? 1 : off < -tolerance ? -1 : 0;
    }

    public ComparisonSummary Compare(Heightmap sim, double tolerance)
    {
        if (sim.Nx != Nx || sim.Ny != Ny)
            throw new ArgumentException("Laid on a different grid.", nameof(sim));
        Allow(tolerance);
        var rows = new Row[Ny];
        Parallel.For(0, Ny, j =>
        {
            var row = default(Row);
            for (int i = 0; i < Nx; i++)
            {
                if (!Counts(sim, i, j))
                    continue;
                double d = Deviation(sim, i, j);
                if (d < -tolerance)
                {
                    row.Gouged++;
                    if (-d > row.Deepest) (row.Deepest, row.DeepestAt) = (-d, i);
                }
                else if (d > tolerance)
                {
                    row.Left++;
                    if (d > row.Most) (row.Most, row.MostAt) = (d, i);
                }
                else
                {
                    row.Ok++;
                }
            }
            rows[j] = row;
        });

        int ok = 0, gouged = 0, left = 0;
        double deepest = 0, most = 0;
        (double, double)? gougeAt = null, leftAt = null;
        for (int j = 0; j < Ny; j++)
        {
            var row = rows[j];
            ok += row.Ok;
            gouged += row.Gouged;
            left += row.Left;
            if (row.Deepest > deepest) (deepest, gougeAt) = (row.Deepest, (sim.CellX(row.DeepestAt), sim.CellY(j)));
            if (row.Most > most) (most, leftAt) = (row.Most, (sim.CellX(row.MostAt), sim.CellY(j)));
        }
        return new ComparisonSummary(ok, gouged, left, deepest, most, gougeAt, leftAt);
    }

    private struct Row
    {
        public int Ok, Gouged, Left, DeepestAt, MostAt;
        public double Deepest, Most;
    }
}
