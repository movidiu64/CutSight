using CutSight.Core.Geometry;
using CutSight.Core.Languages;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Parts;

/// <summary>Why no tool could be made of a model.</summary>
public sealed class ToolModelException(LocalText text) : FormatException(text.English), IHasText
{
    public LocalText Text => text;
}

/// <summary>
/// A tool from its 3D model (STEP or STL): the outline that it has while it turns. The axis is the line that the round surfaces go about, wherever
/// the model lies. The tip is the end with the flutes; where the flutes and the shank end is worked out too, and can be corrected.
/// </summary>
public sealed class ToolModel
{
    private readonly StlMesh _mesh;
    private readonly IReadOnlyList<string> _names;
    private readonly PlaneFrame _axis;
    private readonly Vec3 _on; // a point of the axis

    private ToolModel(StlMesh mesh, IReadOnlyList<string> names)
    {
        (_mesh, _names) = (mesh, names);
        (_axis, _on) = FindAxis(mesh);
        double up = FlutesUp();
        (UpsideDown, KnowsTip) = (up > 0, up != 0);
    }

    /// <summary>The tip was found at the upper end of the axis, so the model is turned over.</summary>
    public bool UpsideDown { get; }

    /// <summary>The flutes, or the names of the bodies, tell which end is the tip; otherwise it was assumed.</summary>
    public bool KnowsTip { get; }

    /// <exception cref="ToolModelException">It is not the model of a tool that turns.</exception>
    public static ToolModel Of(StlMesh mesh, IReadOnlyList<string>? names = null) => new(mesh, names ?? []);

    /// <summary>Reads a STEP or an STL file. The first time a STEP file takes a while.</summary>
    public static ToolModel Load(string path) => StepFile.IsStep(path) && StepFile.Load(path) is var step ? Of(step.Mesh, step.Names) : Of(StlMesh.Load(path));

    /// <summary>A point as seen from the axis, which goes along Z.</summary>
    private Vec3 FromAxis(Vec3 p) => _axis.ToPlane(p - _on);

    // ---------------------------------------------------------------- the axis

    private static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    private static Vec3 Cross(Vec3 a, Vec3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    /// <summary>
    /// The square to a surface that is round about an axis meets that axis. So for each direction the line that most squares meet is looked for,
    /// first along X, Y and Z, where nearly all models have it, then along the way the model lies.
    /// </summary>
    private static (PlaneFrame Axis, Vec3 On) FindAxis(StlMesh mesh)
    {
        var faces = new List<((Vec3 A, Vec3 B, Vec3 C) Triangle, Vec3 Normal, double Area)>(mesh.Triangles.Count);
        foreach (var (a, b, c) in mesh.Triangles)
        {
            var normal = Cross(b - a, c - a);
            double twice = normal.Length;
            if (twice > 1e-12)
                faces.Add(((a, b, c), normal * (1 / twice), twice / 2));
        }
        if (faces.Count == 0)
            throw new ToolModelException("There is no shape in the model.");
        double whole = faces.Sum(f => f.Area), size = (mesh.Bounds.Max - mesh.Bounds.Min).Length, near = Math.Max(0.002 * size, 0.02);

        (double Score, PlaneFrame? Frame, Vec3 On) best = default;
        foreach (var direction in new Vec3[] { new(0, 0, 1), new(0, 1, 0), new(1, 0, 0) }.Concat(Lies(faces, whole)))
        {
            var found = About(direction);
            if (found.Score > best.Score + 0.02)
                best = found;
        }
        if (best.Score < 0.35 || best.Frame is null)
            throw new ToolModelException("This is not a tool that turns: its surfaces are not round about one axis. Lathe inserts and their holders cannot be read from a model.");
        return (best.Frame, best.On);

        (double Score, PlaneFrame? Frame, Vec3 On) About(Vec3 direction)
        {
            var across = Math.Abs(direction.Z) < 0.9 ? new Vec3(0, 0, 1) : new Vec3(1, 0, 0);
            var x = Cross(across, direction);
            x *= 1 / x.Length;
            var y = Cross(direction, x);
            var squares = faces.Select(f => (At: MiddleAcross(f.Triangle, direction), f.Normal, f.Area)).Select(f => (X: Dot(f.At, x), Y: Dot(f.At, y), Nx: Dot(f.Normal, x), Ny: Dot(f.Normal, y), f.Area)).Where(f => f.Nx * f.Nx + f.Ny * f.Ny > 0.01).ToList();
            double cx = (Dot(mesh.Bounds.Min, x) + Dot(mesh.Bounds.Max, x)) / 2, cy = (Dot(mesh.Bounds.Min, y) + Dot(mesh.Bounds.Max, y)) / 2;
            double Off((double X, double Y, double Nx, double Ny, double Area) f) => (f.Nx * (f.Y - cy) - f.Ny * (f.X - cx)) / Math.Sqrt(f.Nx * f.Nx + f.Ny * f.Ny);
            // Least squares, again and again with less of what is far off: flutes and flats do not count in the end.
            double width = size;
            for (int turn = 0; turn < 40; turn++)
            {
                double xx = 0, xy = 0, yy = 0, bx = 0, by = 0;
                foreach (var f in squares)
                {
                    double off = Off(f) / width, weight = f.Area / (1 + off * off) / (1 + off * off), length = Math.Sqrt(f.Nx * f.Nx + f.Ny * f.Ny), nx = f.Nx / length, ny = f.Ny / length;
                    double right = nx * f.Y - ny * f.X;
                    (xx, xy, yy) = (xx + weight * ny * ny, xy - weight * nx * ny, yy + weight * nx * nx);
                    (bx, by) = (bx - weight * ny * right, by + weight * nx * right);
                }
                double determinant = xx * yy - xy * xy;
                if (determinant < 1e-9 * (xx + yy) * (xx + yy))
                    return default;
                (cx, cy) = ((bx * yy - by * xy) / determinant, (by * xx - bx * xy) / determinant);
                width = Math.Max(width * 0.7, near / 2);
            }
            // Flat ends are round about anything along them, so they count little.
            double round = 0, sides = squares.Sum(f => f.Area);
            var ways = new HashSet<int>(); // the sides of a block meet an axis too, but they look in four directions only
            foreach (var f in squares.Where(f => Math.Abs(Off(f)) < near))
            {
                round += f.Area;
                ways.Add((int)Math.Round(Math.Atan2(f.Ny, f.Nx) / (Math.PI / 18)));
            }
            if (sides < 0.05 * whole || ways.Count < 12)
                return default;
            Centre(mesh, x, y, direction, ref cx, ref cy);
            return (round / sides, new PlaneFrame(x, y, direction), x * cx + y * cy);
        }
    }

    /// <summary>
    /// A place on the middle line of the flat piece that a triangle is half of: a round surface is drawn with flat pieces, and only from their
    /// middle lines do the squares meet the axis. The side that goes straight across the axis is as wide as the piece. Without one, the middle of the triangle.
    /// </summary>
    private static Vec3 MiddleAcross((Vec3 A, Vec3 B, Vec3 C) t, Vec3 axis)
    {
        foreach (var (a, b) in new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) })
        {
            if ((b - a).Length is > 1e-9 and var length && Math.Abs(Dot(b - a, axis)) < 1e-4 * length)
                return (a + b) * 0.5;
        }
        return (t.A + t.B + t.C) * (1.0 / 3);
    }

    /// <summary>The axis to a thousandth: the corners of the triangles at one height and one distance lie on a circle round it.</summary>
    private static void Centre(StlMesh mesh, Vec3 x, Vec3 y, Vec3 z, ref double cx, ref double cy)
    {
        var corners = mesh.Triangles.SelectMany(t => new[] { t.A, t.B, t.C }).Distinct().Select(p => (X: Dot(p, x), Y: Dot(p, y), Z: Dot(p, z))).ToList();
        foreach (double wide in new[] { 0.3, 0.1, 0.03, 0.01, 0.01 })
        {
            double xx = 0, xy = 0, yy = 0, bx = 0, by = 0, x0 = cx, y0 = cy;
            foreach (var circle in corners.Select(p => (p.X, p.Y, p.Z, R: Math.Sqrt((p.X - x0) * (p.X - x0) + (p.Y - y0) * (p.Y - y0)))).Where(p => p.R > 0.2)
                .GroupBy(p => (Math.Round(p.Z, 3), Math.Round(p.R / wide))).Select(g => g.ToList()))
            {
                // Round all the way, or nearly: a corner of the flutes here and there says nothing.
                if (circle.Count < 8 || circle.Select(p => (int)Math.Floor(Math.Atan2(p.Y - y0, p.X - x0) / (Math.PI / 4))).Distinct().Count() < 5)
                    continue;
                double mx = circle.Average(p => p.X), my = circle.Average(p => p.Y), square = circle.Average(p => p.X * p.X + p.Y * p.Y);
                foreach (var p in circle)
                {
                    double dx = 2 * (p.X - mx), dy = 2 * (p.Y - my), d = p.X * p.X + p.Y * p.Y - square;
                    (xx, xy, yy, bx, by) = (xx + dx * dx, xy + dx * dy, yy + dy * dy, bx + dx * d, by + dy * d);
                }
            }
            double determinant = xx * yy - xy * xy;
            if (determinant < 1e-6 * (xx + yy) * (xx + yy) || xx + yy == 0)
                return;
            double nx = (bx * yy - by * xy) / determinant, ny = (by * xx - bx * xy) / determinant;
            if (Math.Abs(nx - cx) + Math.Abs(ny - cy) > 0.5)
                return; // that is another line
            (cx, cy) = (nx, ny);
        }
    }

    /// <summary>The directions in which the model lies: that of its length, and those across.</summary>
    private static IEnumerable<Vec3> Lies(List<((Vec3 A, Vec3 B, Vec3 C) Triangle, Vec3 Normal, double Area)> faces, double whole)
    {
        // The squares to a round body are all across its axis but those of its ends: the direction with the least of them.
        double[,] m = new double[3, 3];
        foreach (var (_, n, area) in faces)
        {
            double[] v = [n.X, n.Y, n.Z];
            for (int i = 0; i < 3; i++)
            {
                for (int j = 0; j < 3; j++)
                    m[i, j] += area / whole * v[i] * v[j];
            }
        }
        // Jacobi: turned until nothing is left beside the diagonal.
        double[,] turned = { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
        for (int sweep = 0; sweep < 30; sweep++)
        {
            foreach (var (p, q) in new[] { (0, 1), (0, 2), (1, 2) })
            {
                if (Math.Abs(m[p, q]) < 1e-15)
                    continue;
                double angle = 0.5 * Math.Atan2(2 * m[p, q], m[q, q] - m[p, p]);
                var (sin, cos) = Math.SinCos(angle);
                for (int k = 0; k < 3; k++)
                    (m[k, p], m[k, q]) = (cos * m[k, p] - sin * m[k, q], sin * m[k, p] + cos * m[k, q]);
                for (int k = 0; k < 3; k++)
                    (m[p, k], m[q, k]) = (cos * m[p, k] - sin * m[q, k], sin * m[p, k] + cos * m[q, k]);
                for (int k = 0; k < 3; k++)
                    (turned[k, p], turned[k, q]) = (cos * turned[k, p] - sin * turned[k, q], sin * turned[k, p] + cos * turned[k, q]);
            }
        }
        return Enumerable.Range(0, 3).OrderBy(k => m[k, k]).Select(k => new Vec3(turned[0, k], turned[1, k], turned[2, k]));
    }

    // ---------------------------------------------------------------- what is flutes

    private const int Bands = 200;

    private static bool IsCut(string name) => name.Contains("CUT", StringComparison.OrdinalIgnoreCase) && !IsNoCut(name);

    private static bool IsNoCut(string name) => new[] { "NOCUT", "NO_CUT", "NO-CUT", "NON_CUT", "NON-CUT", "NONCUT", "NOTCUT", "NOT_CUT" }.Any(n => name.Contains(n, StringComparison.OrdinalIgnoreCase));

    private string NameOf(int piece) => piece >= 0 && piece < _names.Count ? _names[piece] : "";

    private (double Low, double High) Ends()
    {
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        foreach (var (a, b, c) in _mesh.Triangles)
        {
            foreach (var p in new[] { a, b, c })
            {
                double z = FromAxis(p).Z;
                (low, high) = (Math.Min(low, z), Math.Max(high, z));
            }
        }
        return (low, high);
    }

    /// <summary>For each band along the axis, how much of the outside is not round about it: flutes, inserts, flats.</summary>
    private double[] NotRound(double low, double high)
    {
        double[] odd = new double[Bands], all = new double[Bands], widest = new double[Bands];
        var pieces = new List<(int Band, double R, double Area, bool Round)>();
        double near = Math.Max(0.002 * (_mesh.Bounds.Max - _mesh.Bounds.Min).Length, 0.02);
        int BandOf(double z) => Math.Clamp((int)((z - low) / (high - low) * Bands), 0, Bands - 1);
        foreach (var (pa, pb, pc) in _mesh.Triangles)
        {
            var (a, b, c) = (FromAxis(pa), FromAxis(pb), FromAxis(pc));
            var normal = Cross(b - a, c - a);
            double twice = normal.Length, side = Math.Sqrt(normal.X * normal.X + normal.Y * normal.Y);
            if (twice < 1e-12)
                continue;
            var at = MiddleAcross((a, b, c), new(0, 0, 1));
            bool round = side < 1e-3 * twice || Math.Abs(normal.X * at.Y - normal.Y * at.X) / side < near;
            // A long triangle counts in all the bands it goes through.
            int first = BandOf(Math.Min(a.Z, Math.Min(b.Z, c.Z))), last = BandOf(Math.Max(a.Z, Math.Max(b.Z, c.Z)));
            double r = Math.Sqrt(at.X * at.X + at.Y * at.Y), far = new[] { a, b, c }.Max(p => Math.Sqrt(p.X * p.X + p.Y * p.Y));
            for (int k = first; k <= last; k++)
            {
                pieces.Add((k, r, twice / 2 / (last - first + 1), round));
                widest[k] = Math.Max(widest[k], far);
            }
        }
        foreach (var (band, r, area, round) in pieces)
        {
            // Not the holes for the coolant, which are inside.
            if (r < 0.5 * widest[band])
                continue;
            all[band] += area;
            odd[band] += round ? 0 : area;
        }
        return [.. odd.Select((o, k) => all[k] > 0 ? o / all[k] : 0)];
    }

    /// <summary>Above 0 when the flutes are at the upper end of the axis, below 0 at the lower one, 0 when nothing tells.</summary>
    private double FlutesUp()
    {
        var (low, high) = Ends();
        double middle = (low + high) / 2;
        double cut = 0, other = 0;
        for (int t = 0; t < _mesh.Triangles.Count && _names.Any(n => n.Length > 0); t++)
        {
            string name = NameOf(_mesh.Pieces[t]);
            var (a, b, c) = _mesh.Triangles[t];
            double z = (FromAxis(a).Z + FromAxis(b).Z + FromAxis(c).Z) / 3 - middle, area = Cross(b - a, c - a).Length;
            if (IsCut(name)) cut += z * area;
            else if (IsNoCut(name)) other += area;
        }
        if (cut != 0 && other > 0)
            return cut;
        double up = 0, all = 0;
        var odd = NotRound(low, high);
        for (int k = 0; k < Bands; k++)
        {
            up += odd[k] * (k + 0.5 - Bands / 2.0);
            all += odd[k];
        }
        if (all > 0.003 * Bands && Math.Abs(up) > 0.05 * all * Bands)
            return up;

        // No flutes, but a holder: the tool is what comes out of the widest body.
        var bodies = new Dictionary<int, (double Low, double High, double Radius)>();
        for (int t = 0; t < _mesh.Triangles.Count; t++)
        {
            var (a, b, c) = _mesh.Triangles[t];
            foreach (var p in new[] { FromAxis(a), FromAxis(b), FromAxis(c) })
            {
                var now = bodies.GetValueOrDefault(_mesh.Pieces[t], (double.PositiveInfinity, double.NegativeInfinity, 0));
                bodies[_mesh.Pieces[t]] = (Math.Min(now.Item1, p.Z), Math.Max(now.Item2, p.Z), Math.Max(now.Item3, Math.Sqrt(p.X * p.X + p.Y * p.Y)));
            }
        }
        var holder = bodies.Values.MaxBy(b => b.Radius);
        double below = holder.Low - low, above = high - holder.High;
        return Math.Abs(above - below) < 0.1 * (high - low) || holder.High - holder.Low < 0.25 * (high - low) ? 0 : above - below;
    }

    // ---------------------------------------------------------------- the tool

    /// <summary>The tool, standing on its tip.</summary>
    /// <param name="turnedOver">With the tip at the other end than the one that was found.</param>
    /// <param name="notes">What was assumed, or could not be told.</param>
    public ToolDefinition Tool(bool turnedOver, out IReadOnlyList<LocalText> notes)
    {
        var (low, high) = Ends();
        bool over = UpsideDown != turnedOver;
        double tip = over ? high : low, length = high - low;
        double Height(Vec3 inFrame) => over ? tip - inFrame.Z : inFrame.Z - tip;

        var sides = new List<(Vec3 Low, Vec3 High)>(3 * _mesh.Triangles.Count);
        var bodies = new Dictionary<int, (double Low, double High, double Radius)>();
        for (int t = 0; t < _mesh.Triangles.Count; t++)
        {
            var (a, b, c) = _mesh.Triangles[t];
            Vec3 At(Vec3 p) => FromAxis(p) is var q ? q with { Z = Height(q) } : default;
            var (pa, pb, pc) = (At(a), At(b), At(c));
            int piece = _mesh.Pieces[t];
            Add(pa, pb);
            Add(pb, pc);
            Add(pc, pa);

            void Add(Vec3 p, Vec3 q)
            {
                double rp = Math.Sqrt(p.X * p.X + p.Y * p.Y);
                var now = bodies.GetValueOrDefault(piece, (double.PositiveInfinity, double.NegativeInfinity, 0));
                bodies[piece] = (Math.Min(now.Item1, p.Z), Math.Max(now.Item2, p.Z), Math.Max(now.Item3, rp));
                sides.Add(p.Z <= q.Z ? (p, q) : (q, p));
            }
        }

        var form = ToolForm.Of(ToolOutline.StepsOf(ToolOutline.Of(sides, length)))
            ?? throw new ToolModelException("The outline of the tool could not be read from the model.");

        var told = new List<LocalText>();
        if (!KnowsTip)
            told.Add("Which end is the tip does not follow from the model: turn it over if it is the other one.");

        // The bodies that begin well above the tip and are wider than what comes out of them are the holder.
        double stickOut = form.Length;
        var starts = bodies.Values.Where(b => b.Low > 0.15 * length && b.High > b.Low + 0.05 * length).OrderBy(b => b.Low).ToList();
        foreach (var body in starts)
        {
            double tool = bodies.Values.Where(b => b.Low < body.Low - 1e-3 && b.High > body.Low + 1e-3).Select(b => b.Radius).DefaultIfEmpty(0).Max();
            if (tool == 0 || body.Radius < form.RadiusAt(Math.Max(body.Low - 0.01, 0)) * 1.05)
                continue;
            stickOut = body.Low;
            break;
        }

        double flutes = 0;
        var cutting = bodies.Where(b => IsCut(NameOf(b.Key))).Select(b => b.Value).ToList();
        if (cutting.Count > 0 && bodies.Any(b => IsNoCut(NameOf(b.Key))) && cutting.Min(b => b.Low) < 0.1 * length)
            flutes = cutting.Max(b => b.High);
        if (flutes == 0)
        {
            // From the tip up, as far as the outside is not round.
            var odd = NotRound(low, high);
            int last = -1;
            for (int k = 0; k < Bands && k - last < 5; k++)
            {
                if (odd[over ? Bands - 1 - k : k] > 0.12)
                    last = k;
            }
            if (last >= 1)
            {
                flutes = Math.Min((last + 1) * length / Bands, stickOut);
                // They mostly end where the outline has a step.
                double end = 0, best = flutes, near = 3 * length / Bands;
                foreach (var step in form.Steps)
                {
                    end += step.Length;
                    if (Math.Abs(end - flutes) < near && end <= stickOut)
                        (best, near) = (end, Math.Abs(end - flutes));
                }
                flutes = best;
            }
        }
        // Grooves that run out on the neck or on the shank, or a body with the name of the cutter that has them too: nothing cuts there.
        if (flutes > 0 && Math.Round(form.HeadUnder(Math.Min(flutes, stickOut)), 3) is var head && head < flutes - 0.5)
        {
            told.Add($"In the model the cutting part goes on to {flutes:0.#} mm, over the neck. It is taken to cut up to {head:0.#} mm, where the neck begins. Type the flute length if it is another one.");
            flutes = head;
        }
        if (flutes < 1e-3 || flutes > stickOut)
        {
            flutes = Math.Round(Math.Min(form.UsualFlutes(stickOut), form.HeadUnder(stickOut)), 3);
            told.Add("The flutes cannot be told in the model, so it is taken to cut up to the end of its widest part. Type the flute length if it is another one.");
        }
        notes = told;
        // Rounded towards the tip, never past where the holder begins.
        return new ToolDefinition(0, ToolShape.Form, 0).WithForm(form, Math.Min(Math.Round(flutes, 2), stickOut), Math.Min(Math.Round(stickOut, 3), form.Length));
    }
}
