using CutSight.Core.Geometry;

namespace CutSight.Core.Parts;

/// <summary>Where a model is solid at one point, from its triangles over and under it.</summary>
internal sealed class MeshColumns
{
    private const int MostAcross = 256;

    private readonly StlMesh _mesh;
    private readonly bool _topOnly;
    private readonly double _cell;
    private readonly int _nx, _ny;
    private readonly List<int>?[] _over; // the triangles over each field of the box

    /// <param name="topOnly">All under its top is solid, as in a stock that is only seen from above.</param>
    public MeshColumns(StlMesh mesh, bool topOnly)
    {
        (_mesh, _topOnly) = (mesh, topOnly);
        var size = mesh.Bounds.Max - mesh.Bounds.Min;
        _cell = Math.Max(Math.Max(size.X, size.Y) / Math.Clamp((int)Math.Sqrt(mesh.Triangles.Count), 1, MostAcross), 1e-6);
        (_nx, _ny) = ((int)(size.X / _cell) + 1, (int)(size.Y / _cell) + 1);
        _over = new List<int>?[_nx * _ny];
        for (int t = 0; t < mesh.Triangles.Count; t++)
        {
            var (a, b, c) = mesh.Triangles[t];
            if (Math.Abs(Area(a, b, c)) < 1e-14)
                continue; // it stands upright
            var (i0, j0) = Field(Math.Min(a.X, Math.Min(b.X, c.X)), Math.Min(a.Y, Math.Min(b.Y, c.Y)));
            var (i1, j1) = Field(Math.Max(a.X, Math.Max(b.X, c.X)), Math.Max(a.Y, Math.Max(b.Y, c.Y)));
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                    (_over[j * _nx + i] ??= []).Add(t);
            }
        }
    }

    private static double Area(Vec3 a, Vec3 b, Vec3 c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    private (int I, int J) Field(double x, double y) =>
        (Math.Clamp((int)((x - _mesh.Bounds.Min.X) / _cell), 0, _nx - 1), Math.Clamp((int)((y - _mesh.Bounds.Min.Y) / _cell), 0, _ny - 1));

    public bool Has(Vec3 p)
    {
        var (min, max) = (_mesh.Bounds.Min, _mesh.Bounds.Max);
        if (p.X < min.X || p.X > max.X || p.Y < min.Y || p.Y > max.Y || p.Z < min.Z || p.Z > max.Z)
            return false;
        // A hair beside the point, so that the line up from it does not go right through the edge between two triangles.
        double x = p.X + 1.37e-7, y = p.Y + 0.97e-7;
        var (i, j) = Field(p.X, p.Y);
        int over = 0, under = 0;
        foreach (int t in _over[j * _nx + i] ?? [])
        {
            var (a, b, c) = _mesh.Triangles[t];
            double area = Area(a, b, c), u = ((b.X - x) * (c.Y - y) - (b.Y - y) * (c.X - x)) / area, v = ((c.X - x) * (a.Y - y) - (c.Y - y) * (a.X - x)) / area, w = 1 - u - v;
            if (u < 0 || v < 0 || w < 0)
                continue;
            if (u * a.Z + v * b.Z + w * c.Z > p.Z)
                over++;
            else
                under++;
        }
        // A model with a gap does not tell where it is solid: then all is taken from its lowest to its highest face.
        return _topOnly ? over > 0 : (over + under) % 2 == 0 ? over % 2 == 1 : over > 0 && under > 0;
    }
}
