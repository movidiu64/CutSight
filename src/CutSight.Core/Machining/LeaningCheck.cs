using CutSight.Core.Geometry;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>
/// A tool that leans against the fixture. The fixture is seen from above, as upright lines from its lowest point to its top: one in the
/// middle of each cell of a grid, and where it has an edge or a slope in a cell, others along that.
/// </summary>
internal sealed class LeaningCheck
{
    /// <summary>A ramp goes in steps no higher than this, mm, each at its lower end.</summary>
    private const double Step = 0.25;

    private readonly record struct Line(double X, double Y, double Top, int Index);

    private readonly FixtureSolid _solid;
    private readonly Heightmap _grid;
    private readonly float[] _top;
    private readonly bool[] _uneven;
    private readonly Dictionary<int, Line[]> _lines = [];

    public LeaningCheck(StlMesh fixture, FixtureSolid solid)
    {
        _solid = solid;
        var bounds = fixture.Bounds;
        double longest = Math.Max(bounds.Max.X - bounds.Min.X, bounds.Max.Y - bounds.Min.Y);
        int cells = (int)Math.Clamp(longest / 0.5, 50, 1200); // about 0.5 mm, at most 1200 along the long side
        _grid = new Heightmap(new StockBox(bounds.Min, bounds.Max with { Z = Math.Max(bounds.Max.Z, bounds.Min.Z + 1e-3) }), cells);
        (_top, _uneven) = Lay(fixture);
    }

    public double Cell => _grid.Cell;

    /// <summary>The top of the fixture over the middle of each cell (NaN where there is none), and the cells where that does not tell all.</summary>
    private (float[] Top, bool[] Uneven) Lay(StlMesh fixture)
    {
        var (nx, ny, cell) = (_grid.Nx, _grid.Ny, _grid.Cell);
        var (x0, y0) = (_grid.Stock.Min.X, _grid.Stock.Min.Y);
        var top = new float[nx * ny];
        var highest = new float[nx * ny]; // anywhere in the cell
        Array.Fill(top, float.NaN);
        Array.Fill(highest, float.NegativeInfinity);
        foreach (var (a, b, c) in fixture.Triangles)
        {
            double area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
            if (Math.Abs(area) < 1e-12)
                continue;
            double gx = ((b.Z - a.Z) * (c.Y - a.Y) - (c.Z - a.Z) * (b.Y - a.Y)) / area, gy = ((c.Z - a.Z) * (b.X - a.X) - (b.Z - a.Z) * (c.X - a.X)) / area;
            double high = Math.Max(a.Z, Math.Max(b.Z, c.Z)), low = Math.Min(a.Z, Math.Min(b.Z, c.Z));
            int j0 = Math.Max(0, (int)Math.Floor((Math.Min(a.Y, Math.Min(b.Y, c.Y)) - y0) / cell)), j1 = Math.Min(ny - 1, (int)Math.Floor((Math.Max(a.Y, Math.Max(b.Y, c.Y)) - y0) / cell));
            for (int j = j0; j <= j1; j++)
            {
                double y = y0 + j * cell;
                if (Between(a, b, c, y, y + cell) is var (from, to))
                {
                    for (int i = Math.Max(0, (int)Math.Floor((from - x0) / cell)); i <= Math.Min(nx - 1, (int)Math.Floor((to - x0) / cell)); i++)
                        highest[j * nx + i] = Math.Max(highest[j * nx + i], (float)high);
                }
                y = _grid.CellY(j);
                if (Between(a, b, c, y, y) is not var (first, last))
                    continue;
                for (int i = Math.Max(0, (int)Math.Floor((first - x0) / cell)); i <= Math.Min(nx - 1, (int)Math.Floor((last - x0) / cell)); i++)
                {
                    double x = _grid.CellX(i);
                    if (x < first - 1e-9 || x > last + 1e-9)
                        continue;
                    float z = (float)Math.Clamp(a.Z + gx * (x - a.X) + gy * (y - a.Y), low, high);
                    ref float here = ref top[j * nx + i];
                    if (float.IsNaN(here) || z > here)
                        here = z;
                }
            }
        }

        // One height tells all where it is the same all round and nothing in the cell is higher.
        var uneven = new bool[top.Length];
        for (int j = 0; j < ny; j++)
        {
            for (int i = 0; i < nx; i++)
            {
                int k = j * nx + i;
                if (float.IsNegativeInfinity(highest[k]))
                    continue;
                bool even = highest[k] <= top[k] + ToolReach.Along && i > 0 && j > 0 && i < nx - 1 && j < ny - 1;
                for (int v = -1; even && v <= 1; v++)
                {
                    for (int u = -1; even && u <= 1; u++)
                        even = Math.Abs(top[k + v * nx + u] - top[k]) <= ToolReach.Along; // not where there is none
                }
                uneven[k] = !even;
            }
        }
        return (top, uneven);
    }

    /// <summary>From which X to which a triangle goes between two lines of constant Y; null when it is not there.</summary>
    private static (double From, double To)? Between(Vec3 a, Vec3 b, Vec3 c, double y0, double y1)
    {
        double from = double.PositiveInfinity, to = double.NegativeInfinity;
        Edge(a, b);
        Edge(b, c);
        Edge(c, a);
        return to >= from ? (from, to) : null;

        void Edge(Vec3 p, Vec3 q)
        {
            if (p.Y > q.Y)
                (p, q) = (q, p);
            if (q.Y < y0 || p.Y > y1)
                return;
            double way = q.Y - p.Y;
            Take(way < 1e-12 ? p.X : p.X + (q.X - p.X) * Math.Clamp((y0 - p.Y) / way, 0, 1));
            Take(way < 1e-12 ? q.X : p.X + (q.X - p.X) * Math.Clamp((y1 - p.Y) / way, 0, 1));
        }

        void Take(double x) => (from, to) = (Math.Min(from, x), Math.Max(to, x));
    }

    private Line[] LinesIn(int i, int j)
    {
        int cell = j * _grid.Nx + i;
        if (_lines.TryGetValue(cell, out var lines))
            return lines;
        double x = _grid.Stock.Min.X + i * _grid.Cell, y = _grid.Stock.Min.Y + j * _grid.Cell;
        return _lines[cell] = [.. _solid.CornersIn(x, y, x + _grid.Cell, y + _grid.Cell).Select(c => new Line(c.X, c.Y, c.Z, c.Index)).Distinct()];
    }

    /// <summary>How deep the fixture stands in the tool along a move, along its axis, and which part it meets; null when it is clear.</summary>
    /// <param name="met">Gets the triangles that stand in the tool.</param>
    /// <param name="places">Gets the places along the move, with what stands in the fixture there.</param>
    public (double Depth, ToolPart Part)? Along(Move move, PlaneFrame frame, ToolDefinition tool, HashSet<int> met, List<(double At, ToolPart? Part)> places)
    {
        var profile = new ToolProfile(tool);
        double bottom = _grid.Bottom;
        (double Depth, ToolPart Part)? worst = null, here = null;
        var previous = move.Start;
        var points = Heightmap.Polyline(move, 1).ToList();
        for (int k = 0; k < points.Count; k++)
        {
            var point = points[k];
            int steps = TiltedSweep.Steps(previous, point, frame, Step);
            var from = previous;
            for (int s = 1; s <= steps; s++)
            {
                var to = Vec3.Lerp(previous, point, (double)s / steps);
                if (profile.Form is { } form)
                {
                    foreach (var (radius, height) in form.Cutter)
                        Check(TiltedSweep.Cylinder(from, to, frame, radius, height), ToolPart.Cutter);
                }
                else
                {
                    Check(TiltedSweep.Cutter(from, to, frame, profile), ToolPart.Cutter);
                }
                if (profile.ShankRadius > profile.Radius + 1e-6)
                    Check(TiltedSweep.Cylinder(from, to, frame, profile.ShankRadius, profile.FluteLength), ToolPart.Shank);
                foreach (var (radius, height) in profile.Shank)
                    Check(TiltedSweep.Cylinder(from, to, frame, radius, height), ToolPart.Shank);
                foreach (var (radius, height) in profile.Holder)
                    Check(TiltedSweep.Cylinder(from, to, frame, radius, height), ToolPart.Holder);
                if (here is null && tool.Nose is var (nose, above))
                    Check(TiltedSweep.Cylinder(from, to, frame, nose, above), ToolPart.Spindle);
                places.Add(((k + (s - 0.5) / steps) / points.Count, here?.Part));
                if (here is { } now && (worst is null || now.Depth > worst.Value.Depth))
                    worst = now;
                here = null;
                from = to;
            }
            previous = point;
        }
        return worst;

        void Check(in TiltedSweep sweep, ToolPart part)
        {
            if (sweep.Over(_grid.Stock) is not { } shadow)
                return;
            double cell = _grid.Cell;
            var (i0, j0, i1, j1) = _grid.CellsIn((shadow.MinX, shadow.MinY, shadow.MaxX, shadow.MaxY), 0);
            for (int j = j0; j <= j1; j++)
            {
                // Of the whole row, not only of its middle: an edge can be anywhere in a cell.
                double y = _grid.Stock.Min.Y + j * cell, least = double.PositiveInfinity, most = double.NegativeInfinity;
                foreach (double at in (ReadOnlySpan<double>)[y, y + cell / 2, y + cell])
                {
                    if (shadow.Row(at, out double x0, out double x1))
                        (least, most) = (Math.Min(least, x0), Math.Max(most, x1));
                }
                if (most < least)
                    continue;
                int first = Math.Max(i0, (int)Math.Floor((least - _grid.Stock.Min.X) / cell)), last = Math.Min(i1, (int)Math.Floor((most - _grid.Stock.Min.X) / cell));
                for (int i = first; i <= last; i++)
                {
                    int k = j * _grid.Nx + i;
                    if (!float.IsNaN(_top[k]) && Stands(sweep, _grid.CellX(i), _grid.CellY(j), _top[k], part) && _solid.TopAt(_grid.CellX(i), _grid.CellY(j)) is >= 0 and var index)
                        met.Add(index);
                    if (!_uneven[k])
                        continue;
                    foreach (var line in LinesIn(i, j))
                    {
                        if (Stands(sweep, line.X, line.Y, line.Top, part))
                            met.Add(line.Index);
                    }
                }
            }
        }

        bool Stands(in TiltedSweep sweep, double x, double y, double top, ToolPart part)
        {
            if (!sweep.Reach(x, y, bottom, top, out double low, out double high) || high - low < ToolReach.Along)
                return false;
            double depth = Math.Max(sweep.Above(x, y, low), sweep.Above(x, y, high));
            if (depth <= ToolReach.Along)
                return false;
            if (here is null || depth > here.Value.Depth)
                here = (depth, part);
            return true;
        }
    }
}
