using CutSight.Core.Toolpaths;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace CutSight.App.Rendering;

/// <summary>
/// The tool and holder as a lit triangle mesh: the tool's half-profile revolved around Z, tip
/// at the origin. Vertex layout: position (3), normal (3), colour (3).
/// </summary>
internal sealed class ToolMesh : IDisposable
{
    private const int FloatsPerVertex = 9;
    private const int Sides = 40;

    private static readonly Rgb CutterColor = new(0.62f, 0.72f, 0.92f);
    private static readonly Rgb ShankColor = new(0.70f, 0.71f, 0.74f);
    private static readonly Rgb HolderColor = new(0.16f, 0.58f, 0.36f);

    private readonly float[] _data;
    private int _vao, _vbo;

    /// <param name="hit">The part that runs into something, drawn in <paramref name="hitColour"/>.</param>
    public ToolMesh(ToolDefinition tool, bool includeHolder, ToolPart? hit = null, Rgb hitColour = default)
    {
        Tool = tool;
        var profile = tool.Profile().ToList();
        if (!includeHolder)
        {
            // Cutter and shank only, closed at the top of the shank.
            profile = profile.Where(p => p.Part != ToolPart.Holder).ToList();
            var top = profile[^1];
            profile.Add(new ProfilePoint(0, top.Z, ToolPart.Shank));
        }
        _data = Build(profile, hit, hitColour);
    }

    public ToolDefinition Tool { get; }

    private static float[] Build(IReadOnlyList<ProfilePoint> profile, ToolPart? hit, Rgb hitColour)
    {
        var data = new List<float>(profile.Count * Sides * 6 * FloatsPerVertex);
        for (int i = 1; i < profile.Count; i++)
        {
            var a = profile[i - 1];
            var b = profile[i];
            // The band between two points takes the colour of the upper point's part.
            double dr = b.Radius - a.Radius, dz = b.Z - a.Z;
            double length = Math.Sqrt(dr * dr + dz * dz);
            if (length < 1e-9)
                continue;

            // Outward normal of the profile segment in the (r, z) half-plane.
            float nr = (float)(dz / length), nz = (float)(-dr / length);
            var color = b.Part == hit ? hitColour : b.Part switch
            {
                ToolPart.Cutter => CutterColor,
                ToolPart.Shank => ShankColor,
                _ => HolderColor,
            };

            for (int s = 0; s < Sides; s++)
            {
                double a0 = 2 * Math.PI * s / Sides, a1 = 2 * Math.PI * (s + 1) / Sides;
                var (c0, s0, c1, s1) = ((float)Math.Cos(a0), (float)Math.Sin(a0), (float)Math.Cos(a1), (float)Math.Sin(a1));
                var p00 = new Vector3((float)a.Radius * c0, (float)a.Radius * s0, (float)a.Z);
                var p01 = new Vector3((float)a.Radius * c1, (float)a.Radius * s1, (float)a.Z);
                var p10 = new Vector3((float)b.Radius * c0, (float)b.Radius * s0, (float)b.Z);
                var p11 = new Vector3((float)b.Radius * c1, (float)b.Radius * s1, (float)b.Z);
                var n0 = new Vector3(nr * c0, nr * s0, nz);
                var n1 = new Vector3(nr * c1, nr * s1, nz);
                Add(data, p00, n0, color);
                Add(data, p01, n1, color);
                Add(data, p11, n1, color);
                Add(data, p00, n0, color);
                Add(data, p11, n1, color);
                Add(data, p10, n0, color);
            }
        }
        return data.ToArray();
    }

    private static void Add(List<float> data, Vector3 p, Vector3 n, Rgb c)
    {
        data.Add(p.X); data.Add(p.Y); data.Add(p.Z);
        data.Add(n.X); data.Add(n.Y); data.Add(n.Z);
        data.Add(c.R); data.Add(c.G); data.Add(c.B);
    }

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
