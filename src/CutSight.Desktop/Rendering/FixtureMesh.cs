using CutSight.Core.Parts;
using OpenTK.Graphics.OpenGL4;

namespace CutSight.Desktop.Rendering;

/// <summary>The fixture (vise, clamps) as flat-shaded triangles, in program coordinates.</summary>
internal sealed class FixtureMesh : IDisposable
{
    private const int FloatsPerVertex = 9;
    private static readonly Rgb Colour = new(0.55f, 0.47f, 0.36f);

    private static readonly Rgb StruckColour = new(0.86f, 0.30f, 0.26f);

    private readonly float[] _data;
    private readonly int _firstStruck = -1; // vertex
    private int _vao, _vbo;

    public FixtureMesh(StlMesh mesh, IReadOnlySet<int>? struck)
    {
        (Mesh, Struck) = (mesh, struck?.Count ?? 0);
        var data = new List<float>(mesh.Triangles.Count * 3 * FloatsPerVertex);
        // The pieces that are hit come last: they are drawn on their own, half clear.
        foreach (int t in Enumerable.Range(0, mesh.Triangles.Count).OrderBy(t => struck?.Contains(t) == true))
        {
            if (struck?.Contains(t) == true && _firstStruck < 0)
                _firstStruck = data.Count / FloatsPerVertex;
            var (a, b, c) = mesh.Triangles[t];
            var colour = struck?.Contains(t) == true ? StruckColour : Colour;
            var u = b - a;
            var v = c - a;
            var n = new CutSight.Core.Geometry.Vec3(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X);
            double length = Math.Sqrt(n.X * n.X + n.Y * n.Y + n.Z * n.Z);
            if (length < 1e-12)
                continue;
            float nx = (float)(n.X / length), ny = (float)(n.Y / length), nz = (float)(n.Z / length);
            foreach (var p in new[] { a, b, c })
            {
                data.Add((float)p.X); data.Add((float)p.Y); data.Add((float)p.Z);
                data.Add(nx); data.Add(ny); data.Add(nz);
                data.Add(colour.R); data.Add(colour.G); data.Add(colour.B);
            }
        }
        _data = data.ToArray();
    }

    public StlMesh Mesh { get; }

    /// <summary>How many of its triangles are of pieces that are hit.</summary>
    public int Struck { get; }

    /// <summary>It has been drawn, so the graphics card has it.</summary>
    public bool IsOnCard => _vao != 0;

    /// <summary>Draws the pieces that are clear of the tool, or those that it runs into.</summary>
    public void Draw(bool struck)
    {
        int all = _data.Length / FloatsPerVertex, first = _firstStruck < 0 ? all : _firstStruck;
        if ((struck ? all - first : first) == 0)
            return;
        if (_vao == 0)
        {
            _vao = GL.GenVertexArray();
            _vbo = GL.GenBuffer();
            GL.BindVertexArray(_vao);
            GL.BindBuffer(BufferTarget.ArrayBuffer, _vbo);
            GL.BufferData(BufferTarget.ArrayBuffer, _data.Length * sizeof(float), _data, BufferUsageHint.StaticDraw);
            int stride = FloatsPerVertex * sizeof(float);
            GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, 0);
            GL.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, stride, 3 * sizeof(float));
            GL.VertexAttribPointer(2, 3, VertexAttribPointerType.Float, false, stride, 6 * sizeof(float));
            for (int i = 0; i < 3; i++)
                GL.EnableVertexAttribArray(i);
        }
        GL.BindVertexArray(_vao);
        GL.DrawArrays(PrimitiveType.Triangles, struck ? first : 0, struck ? all - first : first);
    }

    public void Dispose()
    {
        if (_vao != 0)
        {
            Graphics.DeleteBuffer(_vbo);
            Graphics.DeleteVertexArray(_vao);
            _vao = _vbo = 0;
        }
    }
}
