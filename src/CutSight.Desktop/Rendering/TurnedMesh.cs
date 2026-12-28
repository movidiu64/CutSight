using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;
using OpenTK.Graphics.OpenGL4;

namespace CutSight.Desktop.Rendering;

/// <summary>
/// A turned part in the 3D view: its outline turned round the axis, whole or with the quarter cut away where the path and the tool are.
/// Where driven tools have cut, in small patches; of these only the pieces that a cut changed are made and sent again. Vertex layout as <see cref="ToolMesh"/>: position, normal, colour.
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

    private const int Small = 32; // patches of a piece that is not worth a buffer of its own

    private readonly Buffer _shared = new(); // the round faces, the section and the small pieces, sent again with each cut
    private readonly Dictionary<SurfacePiece, Buffer> _own = [];
    private readonly Stack<Buffer> _free = [];
    private readonly Vertices _vertices = new();
    private MilledSurface? _milled;
    private int _quads, _quadIndices;
    private int _version = -1, _update;

    /// <summary>It has been drawn, so the graphics card has some of it.</summary>
    public bool IsOnCard => _version >= 0;

    public void Draw()
    {
        if (_version != stock.Version && (compared is null || _version < 0)) // a comparison comes with a mesh of its own
        {
            _version = stock.Version;
            Update();
        }
        _shared.Draw();
        foreach (var buffer in _own.Values)
            buffer.Draw();
        GL.BindVertexArray(0);
    }

    private void Update()
    {
        var surface = new TurnedSurface(stock);
        int first = cutAway ? Sides / 4 : 0, count = Sides - first;
        Span<(float Cos, float Sin)> round = stackalloc (float, float)[count + 1];
        for (int s = 0; s <= count; s++)
        {
            var (sin, cos) = Math.SinCos(2 * Math.PI * (first + s) / Sides);
            round[s] = ((float)cos, (float)sin);
        }

        if (stock.Milled is null || (pieces is not null && !cutAway))
        {
            _milled = null;
        }
        else if (pieces is not null)
        {
            _milled = new MilledSurface(stock, path, surface.Bands);
        }
        else
        {
            _milled ??= new MilledSurface(stock, path, cutAway);
            _milled.Update(compared is null ? surface.Faces : [.. compared.Select(f => f.Face)], surface.Bands);
        }

        _vertices.Clear();
        if (_milled is not null && pieces is null)
        {
            foreach (int i in _milled.Whole)
                Round(round, compared is null ? surface.Faces[i] : compared[i].Face, compared is null ? colourOf(surface.Faces[i].By) : compared[i].Colour);
        }
        else if (compared is not null)
        {
            foreach (var (face, colour) in compared)
                Round(round, face, colour);
        }
        else
        {
            foreach (var face in surface.Faces)
                Round(round, face, colourOf(face.By));
        }
        foreach (var (patch, colour) in pieces ?? [])
        {
            PatchPoint[] corners = [patch.A, patch.B, patch.C, patch.D];
            if (!cutAway || !corners.Any(c => c.At.X > 0 && c.At.Y > 0))
            {
                Patch(patch, colour);
                continue;
            }
            // The quarter between X and Y goes: what is left is on one side of X, or on the other one and beyond Y.
            Fan(Beside(corners, p => -p.X), colour);
            Fan(Beside(Beside(corners, p => p.X), p => -p.Y), colour);
        }
        if (cutAway)
        {
            // In the plane of the path (seen from +Y), and in the one across it.
            foreach (var band in _milled?.SectionX ?? surface.Bands)
                Band(band, true);
            foreach (var band in _milled?.SectionY ?? surface.Bands)
                Band(band, false);
        }

        // What driven tools left: a piece that is still the same one is on the graphics card already.
        _update++;
        var large = new List<SurfacePiece>();
        foreach (var piece in _milled?.Pieces ?? [])
        {
            if (_own.TryGetValue(piece, out var known))
                known.Used = _update;
            else if (piece.Patches.Count > Small)
                large.Add(piece);
            else
                Patches(piece);
        }
        _shared.Upload(_vertices);
        foreach (var (piece, buffer) in _own)
        {
            if (buffer.Used == _update)
                continue;
            _own.Remove(piece);
            _free.Push(buffer);
        }
        foreach (var piece in large)
        {
            _vertices.Clear();
            Patches(piece);
            var buffer = _free.TryPop(out var old) ? old : new Buffer();
            buffer.Upload(_vertices, QuadIndices(piece.Patches.Count));
            buffer.Used = _update;
            _own[piece] = buffer;
        }

        void Patches(SurfacePiece piece)
        {
            foreach (var patch in piece.Patches)
                Patch(patch, patch.Face >= 0 && compared is not null ? compared[patch.Face].Colour : colourOf(compared is null ? patch.By : -1));
        }
    }

    private void Round(ReadOnlySpan<(float Cos, float Sin)> round, TurnedFace face, Rgb colour)
    {
        int start = _vertices.Count;
        var (r0, r1, out0, out1) = ((float)face.From.R, (float)face.To.R, (float)face.Out.R, (float)face.Out.Z);
        float x = (float)origin.X, y = (float)origin.Y, z0 = (float)(face.From.Z - origin.Z), z1 = (float)(face.To.Z - origin.Z);
        for (int s = 0; s < round.Length; s++)
        {
            var (cos, sin) = round[s];
            _vertices.Add(r0 * cos - x, r0 * sin - y, z0, out0 * cos, out0 * sin, out1, colour);
            _vertices.Add(r1 * cos - x, r1 * sin - y, z1, out0 * cos, out0 * sin, out1, colour);
            if (s == round.Length - 1)
                break;
            int a = start + 2 * s;
            _vertices.Triangle(a, a + 1, a + 3);
            _vertices.Triangle(a, a + 3, a + 2);
        }
    }

    private void Patch(in SurfacePatch patch, Rgb colour)
    {
        int start = _vertices.Count;
        Corner(patch.A, colour);
        Corner(patch.B, colour);
        Corner(patch.C, colour);
        Corner(patch.D, colour);
        _vertices.Quad(start);
    }

    private void Corner(in PatchPoint p, Rgb colour) => _vertices.Add((float)(p.At.X - origin.X), (float)(p.At.Y - origin.Y), (float)(p.At.Z - origin.Z),
        (float)p.Normal.X, (float)p.Normal.Y, (float)p.Normal.Z, colour);

    private void Fan(IReadOnlyList<PatchPoint> corners, Rgb colour)
    {
        int start = _vertices.Count;
        foreach (var p in corners)
            Corner(p, colour);
        for (int k = 2; k < corners.Count; k++)
            _vertices.Triangle(start, start + k - 1, start + k);
    }

    /// <summary>A piece of the section: in the plane of X, or in that of Y.</summary>
    private void Band(TurnedBand band, bool inX)
    {
        int start = _vertices.Count;
        var normal = inX ? new Vec3(0, 1, 0) : new Vec3(1, 0, 0);
        Point(band.Z0, band.Inner0);
        Point(band.Z1, band.Inner1);
        Point(band.Z1, band.Outer1);
        Point(band.Z0, band.Outer0);
        _vertices.Quad(start);

        void Point(double z, double r) => Corner(new PatchPoint(inX ? new Vec3(r, 0, z) : new Vec3(0, r, z), normal), SectionColour);
    }

    /// <summary>The part of a piece on one side of a plane.</summary>
    private static List<PatchPoint> Beside(IReadOnlyList<PatchPoint> corners, Func<Vec3, double> side)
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

    /// <summary>The indices of patches one after the other are the same for all pieces: one buffer, as long as the largest piece.</summary>
    private (int Buffer, int Count) QuadIndices(int patches)
    {
        if (_quadIndices == 0)
            _quadIndices = GL.GenBuffer();
        if (patches > _quads)
        {
            _quads = Math.Max(2 * _quads, Math.Max(patches, 1024));
            var indices = new int[_quads * 6];
            for (int q = 0; q < _quads; q++)
            {
                int k = 6 * q, v = 4 * q;
                (indices[k], indices[k + 1], indices[k + 2], indices[k + 3], indices[k + 4], indices[k + 5]) = (v, v + 1, v + 2, v, v + 2, v + 3);
            }
            GL.BindVertexArray(0); // a bound one would take this buffer for its own
            GL.BindBuffer(BufferTarget.ElementArrayBuffer, _quadIndices);
            GL.BufferData(BufferTarget.ElementArrayBuffer, indices.Length * sizeof(int), indices, BufferUsageHint.StaticDraw);
        }
        return (_quadIndices, patches * 6);
    }

    public void Dispose()
    {
        _shared.Dispose();
        foreach (var buffer in _own.Values.Concat(_free))
            buffer.Dispose();
        _own.Clear();
        _free.Clear();
        if (_quadIndices != 0)
            Graphics.DeleteBuffer(_quadIndices);
        (_quadIndices, _quads, _version, _milled) = (0, 0, -1, null);
    }

    /// <summary>Vertices and triangles on their way to the graphics card. The arrays are used again: new large ones for each picture make the program stop to clean up.</summary>
    private sealed class Vertices
    {
        private float[] _data = new float[4096 * FloatsPerVertex];
        private int[] _indices = new int[4096 * 6];

        public int Count { get; private set; }
        public int IndexCount { get; private set; }
        public float[] Data => _data;
        public int[] Indices => _indices;

        public void Clear() => (Count, IndexCount) = (0, 0);

        public void Add(float x, float y, float z, float nx, float ny, float nz, Rgb colour)
        {
            int k = Count * FloatsPerVertex;
            if (k + FloatsPerVertex > _data.Length)
                Array.Resize(ref _data, 2 * _data.Length);
            var to = _data.AsSpan(k, FloatsPerVertex);
            (to[0], to[1], to[2], to[3], to[4], to[5], to[6], to[7], to[8]) = (x, y, z, nx, ny, nz, colour.R, colour.G, colour.B);
            Count++;
        }

        public void Triangle(int a, int b, int c)
        {
            if (IndexCount + 3 > _indices.Length)
                Array.Resize(ref _indices, 2 * _indices.Length);
            (_indices[IndexCount], _indices[IndexCount + 1], _indices[IndexCount + 2]) = (a, b, c);
            IndexCount += 3;
        }

        public void Quad(int start)
        {
            Triangle(start, start + 1, start + 2);
            Triangle(start, start + 2, start + 3);
        }
    }

    /// <summary>A part of the mesh on the graphics card.</summary>
    private sealed class Buffer : IDisposable
    {
        private int _vao, _vbo, _ebo, _indexCount;

        /// <summary>The last update of the mesh that has it.</summary>
        public int Used { get; set; }

        /// <param name="quads">A buffer of indices it shares with others, and how many of them it takes; null for those in <paramref name="from"/>.</param>
        public void Upload(Vertices from, (int Buffer, int Count)? quads = null)
        {
            _indexCount = quads?.Count ?? from.IndexCount;
            bool isNew = _vao == 0;
            if (isNew)
                (_vao, _vbo) = (GL.GenVertexArray(), GL.GenBuffer());
            GL.BindVertexArray(_vao);
            GL.BindBuffer(BufferTarget.ArrayBuffer, _vbo);
            GL.BufferData(BufferTarget.ArrayBuffer, from.Count * FloatsPerVertex * sizeof(float), from.Data, BufferUsageHint.DynamicDraw);
            if (quads is var (shared, _))
            {
                GL.BindBuffer(BufferTarget.ElementArrayBuffer, shared);
            }
            else
            {
                if (_ebo == 0)
                    _ebo = GL.GenBuffer();
                GL.BindBuffer(BufferTarget.ElementArrayBuffer, _ebo);
                GL.BufferData(BufferTarget.ElementArrayBuffer, from.IndexCount * sizeof(int), from.Indices, BufferUsageHint.DynamicDraw);
            }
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

        public void Draw()
        {
            if (_indexCount == 0)
                return;
            GL.BindVertexArray(_vao);
            GL.DrawElements(PrimitiveType.Triangles, _indexCount, DrawElementsType.UnsignedInt, 0);
        }

        public void Dispose()
        {
            if (_vao == 0)
                return;
            Graphics.DeleteBuffer(_vbo);
            if (_ebo != 0)
                Graphics.DeleteBuffer(_ebo);
            Graphics.DeleteVertexArray(_vao);
            (_vao, _vbo, _ebo, _indexCount) = (0, 0, 0, 0);
        }
    }
}
