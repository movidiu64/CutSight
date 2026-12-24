using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;
using OpenTK.Graphics.OpenGL4;

namespace CutSight.App.Rendering;

/// <summary>
/// A turned part in the 3D view: its outline turned round the axis, whole or with the quarter cut away where the path and the tool are.
/// Where driven tools have cut, in small patches. Made again when a cut changed it. Vertex layout as <see cref="ToolMesh"/>: position, normal, colour.
/// </summary>
/// <param name="path">The program, for the tools that cut what is not round.</param>
/// <param name="origin">Program coordinates of the renderer's local zero.</param>
/// <param name="colourOf">The colour of a face by the move that cut it, −1 for the blank.</param>
/// <param name="compared">The outline in the pieces of a comparison, each with its colour, as it was when that was made; null without one.</param>
/// <param name="pieces">With a comparison made all round: the pieces of the surface that are not in <paramref name="compared"/>, each with its colour.</param>
internal sealed class TurnedMesh(TurnedStock stock, Toolpath path, Vec3 origin, bool cutAway, Func<int, Rgb> colourOf, IReadOnlyList<(TurnedFace Face, Rgb Colour)>? compared = null,
    IReadOnlyList<(SurfacePatch Patch, Rgb Colour)>? pieces = null) : IDisposable
{
    private const int Sides = 96, FloatsPerVertex = 9; // a quarter must be a whole number of sides
    private static readonly Rgb SectionColour = new(0.95f, 0.62f, 0.30f);

    private int _vao, _vbo, _ebo, _indexCount;
    private int _version = -1;

    public void Draw()
    {
        if (_version != stock.Version && (compared is null || _version < 0)) // a comparison comes with a mesh of its own
        {
            _version = stock.Version;
            Upload();
        }
        if (_indexCount == 0)
            return;
        GL.BindVertexArray(_vao);
        GL.DrawElements(PrimitiveType.Triangles, _indexCount, DrawElementsType.UnsignedInt, 0);
        GL.BindVertexArray(0);
    }

    private (float[] Vertices, int[] Indices) Build()
    {
        var surface = new TurnedSurface(stock);
        int first = cutAway ? Sides / 4 : 0, count = Sides - first;
        var (cos, sin) = (new double[count + 1], new double[count + 1]);
        for (int s = 0; s <= count; s++)
            (sin[s], cos[s]) = Math.SinCos(2 * Math.PI * (first + s) / Sides);

        var faces = compared ?? [.. surface.Faces.Select(f => (f, colourOf(f.By)))];
        var vertices = new List<float>((faces.Count * 2 * (count + 1) + surface.Bands.Count * 8) * FloatsPerVertex);
        var indices = new List<int>(faces.Count * count * 6 + surface.Bands.Count * 12);
        var milled = stock.Milled is null || (pieces is not null && !cutAway) ? null
            : pieces is null ? new MilledSurface(stock, path, [.. faces.Select(f => f.Item1)], surface.Bands, cutAway) : new MilledSurface(stock, path, surface.Bands);
        foreach (var (face, colour) in milled is null || pieces is not null ? faces : milled.Whole.Select(i => faces[i]))
        {
            int start = vertices.Count / FloatsPerVertex;
            for (int s = 0; s <= count; s++)
            {
                foreach (var p in new[] { face.From, face.To })
                    Add(p.R * cos[s], p.R * sin[s], p.Z, face.Out.R * cos[s], face.Out.R * sin[s], face.Out.Z, colour);
                if (s == count)
                    break;
                int a = start + 2 * s;
                indices.AddRange([a, a + 1, a + 3, a, a + 3, a + 2]);
            }
        }
        foreach (var (patch, colour) in pieces ?? milled?.Patches.Select(p => (p, p.Face >= 0 ? faces[p.Face].Item2 : colourOf(p.By))) ?? [])
        {
            PatchPoint[] corners = [patch.A, patch.B, patch.C, patch.D];
            if (pieces is null || !cutAway || !corners.Any(c => c.At.X > 0 && c.At.Y > 0))
            {
                Fan(corners, colour);
                continue;
            }
            // The quarter between X and Y goes: what is left is on one side of X, or on the other one and beyond Y.
            Fan(Beside(corners, p => -p.X), colour);
            Fan(Beside(Beside(corners, p => p.X), p => -p.Y), colour);
        }
        if (cutAway)
        {
            // In the plane of the path (seen from +Y), and in the one across it.
            foreach (var band in milled?.SectionX ?? surface.Bands)
                Quad(band, (z, r) => (r, 0, z), (0, 1, 0));
            foreach (var band in milled?.SectionY ?? surface.Bands)
                Quad(band, (z, r) => (0, r, z), (1, 0, 0));
        }
        return ([.. vertices], [.. indices]);

        void Fan(IReadOnlyList<PatchPoint> corners, Rgb colour)
        {
            int start = vertices.Count / FloatsPerVertex;
            foreach (var p in corners)
                Add(p.At.X, p.At.Y, p.At.Z, p.Normal.X, p.Normal.Y, p.Normal.Z, colour);
            for (int k = 2; k < corners.Count; k++)
                indices.AddRange([start, start + k - 1, start + k]);
        }

        // The part of a piece on one side of a plane.
        static List<PatchPoint> Beside(IReadOnlyList<PatchPoint> corners, Func<Vec3, double> side)
        {
            var kept = new List<PatchPoint>();
            for (int k = 0; k < corners.Count; k++)
            {
                var (p, q) = (corners[k], corners[(k + 1) % corners.Count]);
                double a = side(p.At), b = side(q.At);
                if (a >= 0)
                    kept.Add(p);
                if (a * b < 0)
                    kept.Add(new PatchPoint(Vec3.Lerp(p.At, q.At, a / (a - b)), Vec3.Lerp(p.Normal, q.Normal, a / (a - b))));
            }
            return kept.Count > 2 ? kept : [];
        }

        void Quad(TurnedBand band, Func<double, double, (double X, double Y, double Z)> at, (double X, double Y, double Z) normal)
        {
            int start = vertices.Count / FloatsPerVertex;
            foreach (var (z, r) in new[] { (band.Z0, band.Inner0), (band.Z1, band.Inner1), (band.Z1, band.Outer1), (band.Z0, band.Outer0) })
            {
                var p = at(z, r);
                Add(p.X, p.Y, p.Z, normal.X, normal.Y, normal.Z, SectionColour);
            }
            indices.AddRange([start, start + 1, start + 2, start, start + 2, start + 3]);
        }

        void Add(double x, double y, double z, double nx, double ny, double nz, Rgb colour) => vertices.AddRange(
            [(float)(x - origin.X), (float)(y - origin.Y), (float)(z - origin.Z), (float)nx, (float)ny, (float)nz, colour.R, colour.G, colour.B]);
    }

    private void Upload()
    {
        var (vertices, indices) = Build();
        _indexCount = indices.Length;
        bool isNew = _vao == 0;
        if (isNew)
            (_vao, _vbo, _ebo) = (GL.GenVertexArray(), GL.GenBuffer(), GL.GenBuffer());
        GL.BindVertexArray(_vao);
        GL.BindBuffer(BufferTarget.ArrayBuffer, _vbo);
        GL.BufferData(BufferTarget.ArrayBuffer, vertices.Length * sizeof(float), vertices, BufferUsageHint.DynamicDraw);
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, _ebo);
        GL.BufferData(BufferTarget.ElementArrayBuffer, indices.Length * sizeof(int), indices, BufferUsageHint.DynamicDraw);
        if (isNew)
        {
            for (int i = 0; i < 3; i++)
            {
                GL.VertexAttribPointer(i, 3, VertexAttribPointerType.Float, false, FloatsPerVertex * sizeof(float), 3 * i * sizeof(float));
                GL.EnableVertexAttribArray(i);
            }
        }
        GL.BindVertexArray(0);
    }

    public void Dispose()
    {
        if (_vao == 0)
            return;
        GL.DeleteBuffer(_vbo);
        GL.DeleteBuffer(_ebo);
        GL.DeleteVertexArray(_vao);
        (_vao, _version) = (0, -1);
    }
}
