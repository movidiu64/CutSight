using CutSight.Core.Geometry;
using CutSight.Core.Parts;

namespace CutSight.Core.Machining;

/// <summary>A stock that earlier programs have cut already (<see cref="CutPart"/>).</summary>
public sealed partial class Heightmap
{
    /// <summary>Lays the raw material and cuts the earlier moves in it. What they leave counts as raw: no operation of this program has cut it.</summary>
    private void CutEarlier(CutPart part)
    {
        LayRaw(part.Raw);
        OnlyCuts = true;
        foreach (var move in part.Cuts.Moves)
            Cut(move, part.Cuts.ToolFor(move), 0);
        OnlyCuts = false;
        Array.Clear(_cutBy);
        _openedBy = null;
    }

    private void LayRaw(RawPart raw)
    {
        if (raw.Mesh is { } mesh)
        {
            LaySolid(mesh);
            return;
        }
        if (raw.Axis < 0)
            return; // the grid is no larger than the block
        double middleX = (raw.Min.X + raw.Max.X) / 2, middleY = (raw.Min.Y + raw.Max.Y) / 2, middle = (raw.Min.Z + raw.Max.Z) / 2;
        double outside = raw.Radius, inside = raw.Bore / 2;
        Span<Layer> column = stackalloc Layer[2];
        for (int j = 0; j < Ny; j++)
        {
            for (int i = 0; i < Nx; i++)
            {
                double x = CellX(i) - middleX, y = CellY(j) - middleY;
                if (raw.Axis == 2)
                {
                    double away2 = x * x + y * y;
                    if (away2 > outside * outside || away2 < inside * inside)
                        SetColumn(j * Nx + i, []);
                    continue;
                }
                double across = raw.Axis == 0 ? y : x;
                double half = Math.Sqrt(Math.Max(0, outside * outside - across * across)), hole = Math.Sqrt(Math.Max(0, inside * inside - across * across));
                if (hole > 0)
                {
                    column[0] = new((float)(middle - half), (float)(middle - hole), 0, 0);
                    column[1] = new((float)(middle + hole), (float)(middle + half), 0, 0);
                }
                else
                {
                    column[0] = new((float)(middle - half), (float)(middle + half), 0, 0);
                }
                SetColumn(j * Nx + i, column[..(hole > 0 ? 2 : 1)]);
            }
        }
    }

    /// <summary>Gives a column of a new grid its material, as far as it is in the box of the stock.</summary>
    private void SetColumn(int c, ReadOnlySpan<Layer> layers)
    {
        float bottom = (float)Bottom, top = (float)Top;
        Span<Layer> kept = layers.Length <= 8 ? stackalloc Layer[8] : new Layer[layers.Length];
        int n = 0;
        foreach (var layer in layers)
        {
            float low = Math.Max(layer.Low, bottom), high = Math.Min(layer.High, top);
            if (high > low + Thinnest)
                kept[n++] = layer with { Low = low, High = high };
        }
        if (n == 0)
        {
            (_outside ??= new bool[_height.Length])[c] = true;
            _height[c] = bottom;
            return;
        }
        _height[c] = kept[n - 1].High;
        if (n > 1 || kept[0].Low > bottom)
            (_layers ??= new LayerGrid(Nx, Ny)).Set(c, kept[..n]);
    }

    /// <summary>A closed model that may stand any way: each column has material between the faces that it goes in and out of.</summary>
    private void LaySolid(StlMesh mesh)
    {
        // A little beside the middle of the cell, so that a column does not go right through the edge between two triangles.
        const double beside = 1.37e-5;
        var through = new List<float>?[_height.Length];
        foreach (var (a, b, c) in mesh.Triangles)
        {
            double area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
            if (Math.Abs(area) < 1e-14)
                continue; // it stands upright
            var (i0, j0, i1, j1) = CellsIn((Math.Min(a.X, Math.Min(b.X, c.X)), Math.Min(a.Y, Math.Min(b.Y, c.Y)), Math.Max(a.X, Math.Max(b.X, c.X)), Math.Max(a.Y, Math.Max(b.Y, c.Y))), Cell);
            for (int j = j0; j <= j1; j++)
            {
                double y = CellY(j) + beside * 0.71;
                for (int i = i0; i <= i1; i++)
                {
                    double x = CellX(i) + beside;
                    double u = ((b.X - x) * (c.Y - y) - (b.Y - y) * (c.X - x)) / area, v = ((c.X - x) * (a.Y - y) - (c.Y - y) * (a.X - x)) / area, w = 1 - u - v;
                    if (u >= 0 && v >= 0 && w >= 0)
                        (through[j * Nx + i] ??= []).Add((float)(u * a.Z + v * b.Z + w * c.Z));
                }
            }
        }
        for (int k = 0; k < through.Length; k++)
        {
            if (through[k] is not { } heights)
            {
                SetColumn(k, []);
                continue;
            }
            heights.Sort();
            // A model with a gap does not tell where it is solid: then all is taken from its lowest to its highest face.
            var layers = heights.Count % 2 == 0 ? new Layer[heights.Count / 2] : [new Layer(heights[0], heights[^1], 0, 0)];
            for (int n = 0; heights.Count % 2 == 0 && n < layers.Length; n++)
                layers[n] = new Layer(heights[2 * n], heights[2 * n + 1], 0, 0);
            SetColumn(k, layers);
        }
    }

    /// <summary>The lowest and the highest material, but for hairs thinner than <paramref name="thinnest"/>; null when there is none.</summary>
    internal (double Low, double High)? Reach(double thinnest)
    {
        float low = float.PositiveInfinity, high = float.NegativeInfinity;
        for (int j = 0; j < Ny; j++)
        {
            for (int i = 0; i < Nx; i++)
            {
                int n = LayersOf(i, j, out var layer, out var all);
                for (int k = 0; k < n; k++)
                {
                    if (!all.IsEmpty) layer = all[k];
                    if (layer.High - layer.Low < thinnest)
                        continue;
                    low = Math.Min(low, layer.Low);
                    high = Math.Max(high, layer.High);
                }
            }
        }
        return high > low ? (low, high) : null;
    }

    /// <summary>In how many pieces the material is, seen from above; crumbs of a few cells do not count.</summary>
    internal int CountPieces()
    {
        const int crumb = 25;
        var seen = new bool[_height.Length];
        var queue = new Queue<int>();
        int pieces = 0;
        for (int start = 0; start < seen.Length; start++)
        {
            if (seen[start] || !Joins(start))
                continue;
            int size = 0;
            Visit(start);
            while (queue.TryDequeue(out int k))
            {
                size++;
                if (k % Nx > 0) Visit(k - 1);
                if (k % Nx < Nx - 1) Visit(k + 1);
                if (k >= Nx) Visit(k - Nx);
                if (k < seen.Length - Nx) Visit(k + Nx);
            }
            if (size > crumb)
                pieces++;
        }
        return Math.Max(pieces, 1);

        void Visit(int k)
        {
            if (seen[k] || !Joins(k))
                return;
            seen[k] = true;
            queue.Enqueue(k);
        }
    }
}
