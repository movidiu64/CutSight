using CutSight.Core.Parts;
using OpenTK.Graphics.OpenGL4;

namespace CutSight.App.Rendering;

/// <summary>The fixture (vise, clamps) as flat-shaded triangles, in program coordinates.</summary>
internal sealed class FixtureMesh : IDisposable
{
    private const int FloatsPerVertex = 9;
    private static readonly Rgb Colour = new(0.55f, 0.47f, 0.36f);

    private readonly float[] _data;
    private int _vao, _vbo;

    public FixtureMesh(StlMesh mesh)
    {
        Mesh = mesh;
        var data = new List<float>(mesh.Triangles.Count * 3 * FloatsPerVertex);
        foreach (var (a, b, c) in mesh.Triangles)
        {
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
                data.Add(Colour.R); data.Add(Colour.G); data.Add(Colour.B);
            }
        }
        _data = data.ToArray();
    }

    public StlMesh Mesh { get; }

    public void Draw()
    {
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
        GL.DrawArrays(PrimitiveType.Triangles, 0, _data.Length / FloatsPerVertex);
    }

    public void Dispose()
    {
        if (_vao != 0)
        {
            GL.DeleteBuffer(_vbo);
            GL.DeleteVertexArray(_vao);
            _vao = _vbo = 0;
        }
    }
}
