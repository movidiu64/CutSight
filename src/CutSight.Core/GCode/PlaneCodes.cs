using CutSight.Core.Geometry;

namespace CutSight.Core.GCode;

/// <summary>
/// The codes of Fanuc and Haas for a tilted working plane: G68.2 with Euler angles, P1 angles about the axes of the part, P2 three points, P3 two
/// vectors, P4 projected angles; G68.4 the same from the plane in force; G68.3 the plane the tool stands square on (Fanuc B-64484EN/05, 22.6); Haas
/// G268 (Mill NGC 2025, 7.1.73). G53.1, G53.6 and G253 turn the rotary axes to it.
/// </summary>
public sealed partial class Interpreter
{
    /// <summary>What the blocks of G68.2 P2 and P3 have given so far.</summary>
    private sealed class PlaneBlocks
    {
        public Dictionary<int, Vec3> Points { get; } = [];
        public Dictionary<int, Vec3> Vectors { get; } = [];
        public double Rotation { get; set; }
        public int Line { get; set; }
    }

    private sealed partial class State
    {
        public PlaneBlocks? PlaneBlocks { get; set; }
    }

    private const string PlaneFormat = "the control stops (PS5457). The working plane stays as it was.";

    /// <summary>A tilted plane, or the axes turned to it. True when the block was one of these.</summary>
    private bool PlaneCodes(List<int> gCodes, Dictionary<char, Word> words, int line, State s)
    {
        if (_dialect.HeidenhainCycles)
            return false;
        int g = gCodes.Find(c => c is 682 or 683 or 684 or 2680 or 531 or 536 or 2530);
        if (g == 0)
            return false;
        if (g is 531 or 536 or 2530)
        {
            if (s.Axes is { } axes)
                StandSquare(g, words, line, s, axes);
            return s.Axes is not null || g != 531;
        }
        double W(char letter) => words.TryGetValue(letter, out var w) ? w.Value : 0;
        double L(char letter) => words.TryGetValue(letter, out var w) ? Length(w, s) : 0;
        double A(char letter) => words.TryGetValue(letter, out var w) ? Angle(w) : 0;
        int kind = (int)Math.Round(W('P'));
        var origin = new Vec3(L('X'), L('Y'), L('Z'));
        Affine3? turn = null;
        if (g == 683)
            turn = ToolPlane(kind == 1, A('R'), line, s);
        else if (g == 2680)
            turn = words.ContainsKey('I') || words.ContainsKey('J') || words.ContainsKey('K')
                ? InOrder(A('I'), A('J'), A('K'), words.ContainsKey('Q') ? W('Q') : 123) : MachinePlane(s);
        else if (kind is 2 or 3)
        {
            if (!PlaneOfBlocks(kind, words, origin, line, s, ref turn, ref origin))
                return true; // its other blocks follow
        }
        else
        {
            turn = kind switch
            {
                0 => Euler(A('I'), A('J'), A('K')),
                1 => InOrder(A('I'), A('J'), A('K'), words.ContainsKey('Q') ? W('Q') : 123),
                4 => Projected(A('I'), A('J'), A('K')),
                _ => null,
            };
        }
        if (g != 683 && !(g != 2680 && kind is 2 or 3) && s.PlaneBlocks is not null)
            s.PlaneBlocks = null;
        if (turn is not { } tilt || !double.IsFinite(tilt.M00 + tilt.M11 + tilt.M22))
        {
            s.Error(line, $"{FormatG(g)}{(kind != 0 ? $" P{kind}" : "")} does not give a plane as it is written here: {PlaneFormat}");
            return true;
        }
        if (g == 683 && !"XYZ".Any(words.ContainsKey))
            origin = s.PlaneOrigin();
        else if (g == 683 && !"XYZ".All(words.ContainsKey))
        {
            s.Error(line, $"G68.3 with only a part of X, Y and Z: {PlaneFormat}");
            return true;
        }
        if (s.Axes is { } known)
            known.HasPlane = true;
        else if (g != 684 && origin == Vec3.Zero && IsUnturned(tilt))
        {
            s.Untilt(line); // programs have it with zeros too, for operations along Z
            return true;
        }
        s.TiltBy(tilt with { T = origin }, line, isRelative: g == 684);
        return true;
    }

    private static bool IsUnturned(Affine3 m) =>
        Math.Abs(m.M00 - 1) + Math.Abs(m.M11 - 1) + Math.Abs(m.M22 - 1) + Math.Abs(m.M01) + Math.Abs(m.M02) + Math.Abs(m.M10) + Math.Abs(m.M12) + Math.Abs(m.M20) + Math.Abs(m.M21) < 1e-12;

    /// <summary>I about X, J about Y, K about Z, the axes of the part, in the order that Q names (123: X first). Null for another Q.</summary>
    private static Affine3? InOrder(double i, double j, double k, double order)
    {
        string digits = ((int)Math.Round(order)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (string.Concat(digits.Order()) != "123")
            return null;
        var turn = Affine3.Identity;
        foreach (char axis in digits)
            turn = turn.Then(axis switch { '1' => Turn(i, 'A'), '2' => Turn(j, 'B'), _ => Turn(k, 'C') });
        return turn;
    }

    /// <summary>X turned by one angle about Y and Y turned by another about X lie in the plane; its X is the first one, turned in it by the third.</summary>
    private static Affine3? Projected(double aboutY, double aboutX, double inPlane)
    {
        Vec3 a = Turn(aboutY, 'B').ApplyLinear(new Vec3(1, 0, 0)), b = Turn(aboutX, 'A').ApplyLinear(new Vec3(0, 1, 0));
        var normal = Cross(a, b);
        if (normal.Length < Math.Sin(Math.PI / 180))
            return null; // less than 1° between them
        return Axes(a, normal) is { } plane ? Turn(inPlane, 'C').Then(plane) : null;
    }

    private static Vec3 Cross(Vec3 a, Vec3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    /// <summary>G68.2 P2 and P3 stand in several blocks. True once all of them are there, with the plane they give (null for none).</summary>
    private bool PlaneOfBlocks(int kind, Dictionary<char, Word> words, Vec3 place, int line, State s, ref Affine3? turn, ref Vec3 origin)
    {
        var blocks = s.PlaneBlocks ??= new PlaneBlocks();
        int q = words.TryGetValue('Q', out var qw) ? (int)Math.Round(qw.Value) : -1;
        double A(char letter) => words.TryGetValue(letter, out var w) ? Angle(w) : 0;
        if (kind == 3)
        {
            if (q == 1)
                blocks.Points[1] = place;
            blocks.Vectors[q] = new Vec3(A('I'), A('J'), A('K'));
            if (!blocks.Vectors.ContainsKey(1) || !blocks.Vectors.ContainsKey(2))
                return false;
            var (x, z) = (blocks.Vectors[1], blocks.Vectors[2]);
            origin = blocks.Points[1];
            s.PlaneBlocks = null;
            // More than 5° from a right angle is refused; less is made square.
            double cos = Math.Abs(x.X * z.X + x.Y * z.Y + x.Z * z.Z) / Math.Max(1e-12, x.Length * z.Length);
            turn = cos > Math.Sin(5 * Math.PI / 180) ? null : Axes(x, z - x * ((x.X * z.X + x.Y * z.Y + x.Z * z.Z) / Math.Max(1e-12, x.Length * x.Length)));
            return true;
        }
        blocks.Points[q] = place;
        if (words.ContainsKey('R'))
            blocks.Rotation = A('R');
        if (!blocks.Points.ContainsKey(1) || !blocks.Points.ContainsKey(2) || !blocks.Points.ContainsKey(3))
            return false;
        // X from the first point to the second, the third on the side of +Y; Q0 moves the zero in the plane.
        Vec3 along = blocks.Points[2] - blocks.Points[1], other = blocks.Points[3] - blocks.Points[1];
        turn = Axes(along, Cross(along, other)) is { } plane ? Turn(blocks.Rotation, 'C').Then(plane) : null;
        origin = blocks.Points[1];
        if (blocks.Points.TryGetValue(0, out var shift) && turn is { } square)
            origin += square.ApplyLinear(shift);
        return true;
    }

    /// <summary>G68.3: the plane the tool stands square on, its X at right angles to the Z of the machine; with P1 its axes are those that turn with the head.</summary>
    private static Affine3? ToolPlane(bool withHead, double rotation, int line, State s)
    {
        if (s.Axes is not { } axes)
        {
            s.WarnOnce("g68.3-axes", line, "G68.3 takes the plane from how the tool stands, and this program has no rotary axes: it is taken along Z.");
            return Turn(rotation, 'C');
        }
        var (x, y, z) = axes.Axes.HeadDirections(axes.At);
        if (!withHead)
        {
            // Square to the reference direction Z; along it as the machine's own X (table 22.6.2 (a)).
            double flat = Math.Sqrt(z.X * z.X + z.Y * z.Y);
            (x, y) = flat < 1e-6 ? (new Vec3(1, 0, 0), new Vec3(0, 1, 0)) : (new Vec3(-z.Y / flat, z.X / flat, 0), y);
            if (flat >= 1e-6)
                y = Cross(z, x);
        }
        s.InfoOnce("g68.3", line, "G68.3: the X of the plane is taken at right angles to the Z of the machine, as with parameters 12321 and 19697 for a tool along Z.");
        var plane = Of(axes.Axes.DirectionOnPart(x, axes.At), axes.Axes.DirectionOnPart(y, axes.At), axes.Axes.DirectionOnPart(z, axes.At));
        return withHead ? plane : Turn(rotation, 'C').Then(plane);
    }

    /// <summary>Haas G268 without angles: the plane square to the spindle, with the axes of the machine as they stand on the part.</summary>
    private static Affine3 MachinePlane(State s) => s.Axes is not { } axes ? Affine3.Identity
        : Of(axes.Axes.DirectionOnPart(new Vec3(1, 0, 0), axes.At), axes.Axes.DirectionOnPart(new Vec3(0, 1, 0), axes.At), axes.Axes.DirectionOnPart(new Vec3(0, 0, 1), axes.At));

    private static Affine3 Of(Vec3 x, Vec3 y, Vec3 z) => new(x.X, y.X, z.X, x.Y, y.Y, z.Y, x.Z, y.Z, z.Z, Vec3.Zero);

    private sealed partial class State
    {
        /// <summary>Where the tool stands, as the origin of a plane: in the coordinates of the part before the shift that G68.2 adds.</summary>
        public Vec3 PlaneOrigin() => OnPart() - Shift;
    }

    /// <summary>What a PLANE function does with the rotary axes (TNC 640 ISO 9/2016, p. 476–481): MOVE keeps the tip on its place, or a point DIST above it, TURN turns only the axes, STAY only sets Q120 to Q122.</summary>
    private void PositionForPlane(PlaneFunction plane, int line, State s)
    {
        if (s.Axes is not { } axes)
            return;
        axes.HasPlane = true;
        var angles = plane.Kind == "AXIAL" ? AxialAngles(plane, s, axes) : SquareToPlane(line, s, axes, plane.Sign);
        if (angles is not { } to)
            return;
        s.SetTiltAngles(to);
        if (plane.Way == PlaneWay.Turn)
            s.TurnTo(to, line);
        else if (plane.Way == PlaneWay.Move)
            s.TurnAbout(to, (plane.Distance?.In(s.QValueOf) ?? 0) * (s.Inch ? 25.4 : 1), MoveKindOf(plane), line);
    }

    private static Toolpaths.MoveKind MoveKindOf(PlaneFunction plane) => plane.Feeds ? Toolpaths.MoveKind.Linear : Toolpaths.MoveKind.Rapid;

    private static Toolpaths.AxisAngles? AxialAngles(PlaneFunction plane, State s, AxesState axes)
    {
        var to = axes.At;
        foreach (var (name, value) in plane.Values.Where(v => v.Key is "A" or "B" or "C"))
            to = axes.Axes[name[0]] is null ? to : axes.With(to, name[0], value.In(s.QValueOf));
        return to;
    }

    private sealed partial class State
    {
        /// <summary>Q120 to Q122: the angles of A, B and C that the control has worked out for the tilted plane.</summary>
        public void SetTiltAngles(Toolpaths.AxisAngles at)
        {
            foreach (var axis in Axes!.Axes.All)
                Q[120 + (axis.Letter - 'A')] = Axes.Axes.AngleOf(axis.Letter, at);
        }
    }
}
