using System.Globalization;
using System.Text;
using CutSight.Core.Geometry;

namespace CutSight.Core.Parts;

/// <summary>A triangle mesh read from an STL file (binary or ASCII), in the file's units (mm assumed).</summary>
public sealed class StlMesh
{
    private readonly Lazy<int[]> _pieces;

    /// <param name="pieces">Which piece each triangle belongs to, when that is known; otherwise worked out from the corners they share.</param>
    public StlMesh(IReadOnlyList<(Vec3 A, Vec3 B, Vec3 C)> triangles, int[]? pieces = null)
    {
        _pieces = pieces is null ? new(FindPieces) : new(pieces);
        Triangles = triangles;
        var bounds = Bounds3.Empty;
        foreach (var (a, b, c) in triangles)
            bounds = bounds.Include(a).Include(b).Include(c);
        Bounds = bounds;
    }

    public IReadOnlyList<(Vec3 A, Vec3 B, Vec3 C)> Triangles { get; }

    public Bounds3 Bounds { get; }

    /// <summary>A number for each triangle, the same for all those of one body (a clamp, a jaw).</summary>
    public IReadOnlyList<int> Pieces => _pieces.Value;

    /// <summary>The same model somewhere else, turned and shifted.</summary>
    public StlMesh Moved(Affine3 to) => new([.. Triangles.Select(t => (to.Apply(t.A), to.Apply(t.B), to.Apply(t.C)))], _pieces.IsValueCreated ? _pieces.Value : null);

    private int[] FindPieces()
    {
        // Triangles with a corner in common belong together.
        var first = new Dictionary<Vec3, int>();
        var with = Enumerable.Range(0, Triangles.Count).ToArray();
        for (int t = 0; t < with.Length; t++)
        {
            var (a, b, c) = Triangles[t];
            foreach (var corner in new[] { a, b, c })
            {
                if (first.TryGetValue(corner, out int other))
                    with[Root(t)] = Root(other);
                else
                    first[corner] = t;
            }
        }
        return [.. with.Select((_, t) => Root(t))];

        int Root(int t)
        {
            while (with[t] != t)
                t = with[t] = with[with[t]];
            return t;
        }
    }

    public static StlMesh Load(string path) => Read(File.ReadAllBytes(path));

    public static StlMesh Read(byte[] data)
    {
        // Binary: 80-byte header, a count, 50 bytes per triangle. ASCII files start with "solid"
        // but some binary ones do too, so the size decides. Some programs write a few bytes more at the end.
        if (data.Length >= 84)
        {
            uint count = BitConverter.ToUInt32(data, 80);
            long size = 84 + 50L * count;
            if (size == data.Length || (count > 0 && size < data.Length && Array.IndexOf(data, (byte)0, 0, 84) >= 0))
                return ReadBinary(data, (int)count);
        }
        return ReadAscii(Encoding.ASCII.GetString(data));
    }

    private static StlMesh Checked(List<(Vec3 A, Vec3 B, Vec3 C)> triangles)
    {
        if (triangles.Exists(t => !IsPlace(t.A) || !IsPlace(t.B) || !IsPlace(t.C)))
            throw new FormatException("STL: a corner has a number that is no place.");
        return new StlMesh(triangles);

        static bool IsPlace(Vec3 p) => double.IsFinite(p.X) && double.IsFinite(p.Y) && double.IsFinite(p.Z);
    }

    private static StlMesh ReadBinary(byte[] data, int count)
    {
        var triangles = new List<(Vec3, Vec3, Vec3)>(count);
        Vec3 V(int offset) => new(BitConverter.ToSingle(data, offset), BitConverter.ToSingle(data, offset + 4), BitConverter.ToSingle(data, offset + 8));
        for (int t = 0; t < count; t++)
        {
            int o = 84 + 50 * t + 12; // after the normal
            triangles.Add((V(o), V(o + 12), V(o + 24)));
        }
        return Checked(triangles);
    }

    private static StlMesh ReadAscii(string text)
    {
        var triangles = new List<(Vec3, Vec3, Vec3)>();
        var corners = new List<Vec3>(3);
        var c = CultureInfo.InvariantCulture;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (!line.StartsWith("vertex", StringComparison.OrdinalIgnoreCase))
            {
                if (line.StartsWith("endfacet", StringComparison.OrdinalIgnoreCase))
                    corners.Clear();
                continue;
            }
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4)
                throw new FormatException("STL: a vertex line needs three coordinates.");
            corners.Add(new Vec3(double.Parse(parts[1], NumberStyles.Float, c), double.Parse(parts[2], NumberStyles.Float, c), double.Parse(parts[3], NumberStyles.Float, c)));
            if (corners.Count == 3)
            {
                triangles.Add((corners[0], corners[1], corners[2]));
                corners.Clear();
            }
        }
        if (triangles.Count == 0)
            throw new FormatException("STL: no triangles found.");
        return Checked(triangles);
    }
}
