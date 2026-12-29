using OpenTK.Graphics.OpenGL4;

namespace CutSight.Desktop.Rendering;

/// <summary>
/// Vertices for GL_LINES / GL_POINTS: position (3), colour (3), distance along the move (1),
/// dashed flag (1). Built on the CPU, uploaded when drawn.
/// </summary>
internal sealed class LineBuffer : IDisposable
{
    public const int FloatsPerVertex = 8;

    private readonly List<float> _data = new();
    private int _vao, _vbo, _uploadedCount;
    private bool _dirty = true;

    public int VertexCount => _data.Count / FloatsPerVertex;

    public void Clear()
    {
        _data.Clear();
        if (_data.Capacity > 1 << 20)
            _data.Capacity = 0; // a face of the stock can have a hundred thousand triangles
        _dirty = true;
    }

    public void AddVertex(float x, float y, float z, Rgb color, float distance = 0, bool dashed = false)
    {
        _data.Add(x);
        _data.Add(y);
        _data.Add(z);
        _data.Add(color.R);
        _data.Add(color.G);
        _data.Add(color.B);
        _data.Add(distance);
        _data.Add(dashed ? 1 : 0);
        _dirty = true;
    }

    public void AddLine(OpenTK.Mathematics.Vector3 a, OpenTK.Mathematics.Vector3 b, Rgb color, float distanceA = 0, float distanceB = 0, bool dashed = false)
    {
        AddVertex(a.X, a.Y, a.Z, color, distanceA, dashed);
        AddVertex(b.X, b.Y, b.Z, color, distanceB, dashed);
    }

    public void Draw(PrimitiveType primitive) => Draw(primitive, 0, int.MaxValue);

    /// <summary>Draws vertices [first, first + count), clipped to what is there.</summary>
    public void Draw(PrimitiveType primitive, int first, int count)
    {
        if (_vao == 0)
        {
            _vao = GL.GenVertexArray();
            _vbo = GL.GenBuffer();
            GL.BindVertexArray(_vao);
            GL.BindBuffer(BufferTarget.ArrayBuffer, _vbo);
            int stride = FloatsPerVertex * sizeof(float);
            GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, 0);
            GL.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, stride, 3 * sizeof(float));
            GL.VertexAttribPointer(2, 1, VertexAttribPointerType.Float, false, stride, 6 * sizeof(float));
            GL.VertexAttribPointer(3, 1, VertexAttribPointerType.Float, false, stride, 7 * sizeof(float));
            for (int i = 0; i < 4; i++)
                GL.EnableVertexAttribArray(i);
        }

        GL.BindVertexArray(_vao);
        if (_dirty)
        {
            GL.BindBuffer(BufferTarget.ArrayBuffer, _vbo);
            var array = _data.ToArray();
            GL.BufferData(BufferTarget.ArrayBuffer, array.Length * sizeof(float), array, BufferUsageHint.StaticDraw);
            _uploadedCount = VertexCount;
            _dirty = false;
        }

        first = Math.Clamp(first, 0, _uploadedCount);
        count = (int)Math.Min((long)count, _uploadedCount - first);
        if (count > 0)
            GL.DrawArrays(primitive, first, count);
    }

    public void Dispose()
    {
        if (_vao != 0)
        {
            Graphics.DeleteBuffer(_vbo);
            Graphics.DeleteVertexArray(_vao);
            _vao = _vbo = 0;
            _dirty = true; // drawn again, it is sent again
        }
    }
}

internal readonly record struct Rgb(float R, float G, float B);
