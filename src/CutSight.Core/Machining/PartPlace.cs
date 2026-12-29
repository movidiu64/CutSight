using System.Globalization;
using System.Text.RegularExpressions;
using CutSight.Core.Geometry;

namespace CutSight.Core.Machining;

/// <summary>A side of a part as it stood in an earlier clamping.</summary>
public enum PartFace { Top, Bottom, Front, Back, Left, Right }

/// <summary>
/// How a part stands in this clamping, against the one of the program before: the side that is up now, how it is turned on the table, and
/// where the zero is on it. In a CUTSIGHT comment: <c>STOCK FROM OP1 UP BACK TURN 90 ZERO LEFT FRONT X5</c>.
/// </summary>
/// <param name="File">The program before, as it is written: with or without its extension, beside this one.</param>
/// <param name="Up">The side that is up now; null when the part was not taken out.</param>
/// <param name="Turn">Then turned on the table, seen from above, against the clock: 0, 90, 180 or 270 degrees.</param>
/// <param name="Zero">The point the zero is counted from; null when that is not said.</param>
/// <param name="Shift">Where the zero is from that point, mm.</param>
public sealed record PartPlace(string File, PartFace? Up = null, int Turn = 0, ZeroPoint? Zero = null, Vec3 Shift = default)
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private const string Number = @"[+-]?(?:\d+(?:[.,]\d*)?|[.,]\d+)";

    /// <summary>What can stand after the name of the file.</summary>
    private const string Words = $@"UP\s+(?:TOP|BOTTOM|FRONT|BACK|LEFT|RIGHT)\b|TURN\s+-?\d+(?![\w.])|ZERO\b(?:\s+(?:TOP|BOTTOM|FRONT|BACK|LEFT|RIGHT|MIDDLE)\b)*|[XYZ]\s*=?\s*{Number}(?![\w.])";

    private static readonly Regex Whole = new($@"^FROM\b\s*(?:""(?<file>[^""]+)""|(?<file>[^\s""].*?))(?<words>(?:\s+(?:{Words}))*)\s*$", Options);
    private static readonly Regex Each = new(Words, Options);

    /// <summary>All the points that a zero can be on: corners, middles of edges and of sides, and the middle of the part.</summary>
    public static IReadOnlyList<ZeroPoint> Points { get; } = [.. Enumerable.Range(0, 27).Select(i => new ZeroPoint(i % 3 - 1, i / 3 % 3 - 1, i / 9 - 1))];

    /// <summary>The part was not taken out, and the zero is where it was.</summary>
    public bool IsSame => Up is null && Turn == 0 && Zero is null;

    /// <summary>Whether what stands after STOCK speaks of an earlier program.</summary>
    internal static bool Speaks(string rest) => Regex.IsMatch(rest, @"^FROM\b", Options);

    /// <summary>Reads what stands after STOCK; null when it cannot be read.</summary>
    /// <param name="scale">Of the units of the program: 25.4 for inches.</param>
    internal static PartPlace? Read(string rest, double scale)
    {
        if (Whole.Match(rest) is not { Success: true } whole)
            return null;
        var place = new PartPlace(whole.Groups["file"].Value.Trim());
        var said = new HashSet<string>();
        double[] shift = [0, 0, 0];
        foreach (Match word in Each.Matches(whole.Groups["words"].Value))
        {
            string text = word.Value.ToUpperInvariant();
            bool axis = text[0] is 'X' or 'Y' or 'Z' && text[1..].TrimStart(' ', '=') is [not 'E', ..];
            if (!said.Add(axis ? text[..1] : text.Split((char[]?)null, 2)[0]))
                return null;
            string[] parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (axis)
            {
                shift[text[0] - 'X'] = double.Parse(text[1..].Trim(' ', '=').Replace(',', '.'), CultureInfo.InvariantCulture) * scale;
            }
            else if (parts[0] == "UP")
            {
                place = place with { Up = Enum.Parse<PartFace>(parts[1], ignoreCase: true) };
            }
            else if (parts[0] == "TURN")
            {
                if (!int.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int degrees) || degrees % 90 != 0)
                    return null;
                place = place with { Turn = (degrees % 360 + 360) % 360 };
            }
            else if (ZeroPoint.Read(parts[1..]) is { } zero)
            {
                place = place with { Zero = zero };
            }
            else
            {
                return null;
            }
        }
        return place with { Shift = new Vec3(shift[0], shift[1], shift[2]) };
    }

    /// <summary>Reads what <see cref="Write"/> has written in mm; null when it cannot be read.</summary>
    public static PartPlace? Read(string text) => Read(text, 1);

    /// <summary>What stands after STOCK; null when a comment cannot carry the name of the file.</summary>
    public string? Write(bool inch)
    {
        if (File.Length == 0 || File.Any(c => c is '(' or ')' or '"' or '\n' or '\r' or ';'))
            return null;
        // In quotes when a part of the name would be read as something else.
        bool plain = Read($"FROM {File}", 1) is { } alone && alone == new PartPlace(File) && Read($"FROM {File} UP TOP", 1) == new PartPlace(File, PartFace.Top);
        string text = plain ? $"FROM {File}" : $"FROM \"{File}\"";
        if (Up is { } up)
            text += " UP " + up.ToString().ToUpperInvariant();
        if (Turn != 0)
            text += FormattableString.Invariant($" TURN {Turn}");
        if (Zero is { } zero)
            text += " ZERO " + zero;
        foreach (var (letter, value) in new[] { ('X', Shift.X), ('Y', Shift.Y), ('Z', Shift.Z) })
        {
            string number = (inch ? value / 25.4 : value).ToString(inch ? "0.####" : "0.###", CultureInfo.InvariantCulture);
            if (number is not ("0" or "-0"))
                text += $" {letter}{number}";
        }
        return text;
    }

    /// <summary>The place with another side up: the one that now looks this way. It is not turned on the table then.</summary>
    /// <param name="way">A direction along one of the axes, in the coordinates of this clamping.</param>
    public PartPlace WithUp(Vec3 way)
    {
        var there = Rotation.Inverse().ApplyLinear(way);
        var face = Math.Abs(there.X) > 0.5 ? there.X > 0 ? PartFace.Right : PartFace.Left : Math.Abs(there.Y) > 0.5 ? there.Y > 0 ? PartFace.Back : PartFace.Front
            : there.Z > 0 ? PartFace.Top : PartFace.Bottom;
        return face == (Up ?? PartFace.Top) ? this : this with { Up = face, Turn = 0 };
    }

    /// <summary>What the turn does to directions of the clamping before.</summary>
    internal Affine3 Rotation
    {
        get
        {
            Vec3 x = new(1, 0, 0), y = new(0, 1, 0), z = new(0, 0, 1);
            // Tipped the short way, so that what stays on its side stays there: the front of a part turned over is in front again.
            var tipped = (Up ?? PartFace.Top) switch
            {
                PartFace.Front => Of(x, z * -1, y),
                PartFace.Back => Of(x, z, y * -1),
                PartFace.Left => Of(z * -1, y, x),
                PartFace.Right => Of(z, y, x * -1),
                PartFace.Bottom => Of(x * -1, y, z * -1),
                _ => Affine3.Identity,
            };
            var turned = Turn switch
            {
                90 => Of(y, x * -1, z),
                180 => Of(x * -1, y * -1, z),
                270 => Of(y * -1, x, z),
                _ => Affine3.Identity,
            };
            return tipped.Then(turned);

            // Where the X, Y and Z of before point now.
            static Affine3 Of(Vec3 a, Vec3 b, Vec3 c) => new(a.X, b.X, c.X, a.Y, b.Y, c.Y, a.Z, b.Z, c.Z, Vec3.Zero);
        }
    }

    /// <summary>All ways a part can lie on one of its sides, turned by quarters.</summary>
    internal static IEnumerable<PartPlace> Ways => Enum.GetValues<PartFace>().SelectMany(up => new[] { 0, 90, 180, 270 }.Select(turn => new PartPlace("", up, turn)));

    /// <summary>
    /// The place that puts a part where this map puts it: a map made of quarter turns and a shift. The zero is counted from the given point, or
    /// from the one that is nearest to it.
    /// </summary>
    /// <param name="part">The box round the part, before it is moved.</param>
    internal static PartPlace Of(Affine3 to, Bounds3 part, ZeroPoint? from = null)
    {
        var way = Ways.MinBy(w => Off(w.Rotation, to))!;
        var turn = way.Rotation;
        var box = Bounds3.Empty.Include(turn.Apply(part.Min)).Include(turn.Apply(part.Max));
        var zero = to.T * -1; // on the turned part
        var point = from ?? Points.MinBy(p => (p.On(box) - zero).Length);
        var shift = zero - point.On(box);
        return way with { Zero = point, Shift = new Vec3(Clean(shift.X), Clean(shift.Y), Clean(shift.Z)) };

        static double Off(Affine3 a, Affine3 b) => Math.Abs(a.M00 - b.M00) + Math.Abs(a.M01 - b.M01) + Math.Abs(a.M02 - b.M02) + Math.Abs(a.M10 - b.M10) + Math.Abs(a.M11 - b.M11)
            + Math.Abs(a.M12 - b.M12) + Math.Abs(a.M20 - b.M20) + Math.Abs(a.M21 - b.M21) + Math.Abs(a.M22 - b.M22);
        static double Clean(double v) => Math.Round(v, 4) + 0.0; // a model is in single precision
    }

    /// <summary>From the coordinates of the program before to those of this one.</summary>
    /// <param name="left">The box round what that program has left, in its coordinates.</param>
    public Affine3 From(Bounds3 left)
    {
        if (IsSame)
            return Affine3.Identity with { T = Shift * -1 };
        var turn = Rotation;
        var box = Bounds3.Empty.Include(turn.Apply(left.Min)).Include(turn.Apply(left.Max));
        return turn with { T = ((Zero ?? ZeroPoint.Usual).On(box) + Shift) * -1 };
    }
}

/// <summary>One of the points of the box round a part, from which its zero is counted: -1 is left, front or bottom, 0 the middle, 1 right, back or top.</summary>
public readonly record struct ZeroPoint(int X, int Y, int Z)
{
    /// <summary>The corner that is taken when none is said.</summary>
    public static ZeroPoint Usual { get; } = new(-1, -1, 1);

    internal static ZeroPoint? Read(IReadOnlyList<string> words)
    {
        int? x = null, y = null, z = null;
        foreach (string word in words)
        {
            bool taken = word switch
            {
                "LEFT" or "RIGHT" => x is not null,
                "FRONT" or "BACK" => y is not null,
                _ => z is not null,
            };
            if (taken)
                return null;
            switch (word)
            {
                case "LEFT": x = -1; break;
                case "RIGHT": x = 1; break;
                case "FRONT": y = -1; break;
                case "BACK": y = 1; break;
                case "TOP": z = 1; break;
                case "BOTTOM": z = -1; break;
                default: z = 0; break; // MIDDLE
            }
        }
        return new(x ?? 0, y ?? 0, z ?? 1);
    }

    /// <summary>Where it is on a box.</summary>
    public Vec3 On(Bounds3 box) => new(At(box.Min.X, box.Max.X, X), At(box.Min.Y, box.Max.Y, Y), At(box.Min.Z, box.Max.Z, Z));

    private static double At(double min, double max, int side) => side < 0 ? min : side > 0 ? max : (min + max) / 2;

    /// <summary>As it is written after ZERO. In X and Y the middle is what is not said, and in Z the top is; one word stands there always.</summary>
    public override string ToString()
    {
        string[] words = [X < 0 ? "LEFT" : X > 0 ? "RIGHT" : "", Y < 0 ? "FRONT" : Y > 0 ? "BACK" : "", Z < 0 ? "BOTTOM" : Z == 0 ? "MIDDLE" : X == 0 && Y == 0 ? "TOP" : ""];
        return string.Join(' ', words.Where(w => w.Length > 0));
    }
}
