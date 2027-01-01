using System.Globalization;
using System.Text.RegularExpressions;

namespace CutSight.Core.Toolpaths;

/// <summary>A piece of the outline of a tool from its side: from one diameter to another over a length, mm.</summary>
/// <param name="Radius">0 for a straight side; otherwise that of a round one, above 0 when it bulges out and below 0 when it goes in.</param>
public readonly record struct FormStep(double Diameter, double UpperDiameter, double Length, double Radius = 0);

/// <summary>A piece of a tool between two heights over its tip, with the radius at both: a cylinder or a cone.</summary>
internal readonly record struct FormSlab(double Bottom, double Top, double RadiusBottom, double RadiusTop);

/// <summary>
/// The outline of a tool of any shape, as it is seen from the side while it turns: steps from the tip up, each with its two diameters, its
/// length and, when it is round, its radius. It goes as far as the model that it was taken from, with the shank and the holder when they are in it.
/// </summary>
public sealed class ToolForm : IEquatable<ToolForm>
{
    private const string Number = @"(?:\d+(?:\.\d*)?|\.\d+)";

    /// <summary>What stands after FORM in the comment of a tool.</summary>
    internal const string StepsPattern = $@"(?:D\s*{Number}(?:\s*/\s*{Number})?\s*L\s*{Number}(?:\s*R\s*[-+]?{Number})?[\s;]*)+";

    private static readonly Regex Step = new($@"D\s*(?<low>{Number})(?:\s*/\s*(?<high>{Number}))?\s*L\s*(?<length>{Number})(?:\s*R\s*(?<radius>[-+]?{Number}))?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Written = new($@"^\s*{StepsPattern}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>How far the short straight pieces that stand for a round side are off it, mm.</summary>
    private const double Chord = 0.003;

    private readonly FormSlab[] _slabs;

    private ToolForm(IReadOnlyList<FormStep> steps)
    {
        Steps = steps;
        var slabs = new List<FormSlab>();
        double z = 0;
        foreach (var step in steps)
        {
            double top = z + step.Length;
            var (from, radius) = (z, step.Diameter / 2);
            foreach (var (height, r) in Round(step))
            {
                slabs.Add(new(from, z + height, radius, r));
                (from, radius) = (z + height, r);
            }
            slabs.Add(new(from, top, radius, step.UpperDiameter / 2));
            z = top;
        }
        _slabs = [.. slabs.Where(s => s.Top > s.Bottom)];
        Length = z;
    }

    private ToolForm(FormSlab[] slabs, double length) => (Steps, _slabs, Length) = ([.. slabs.Select(s => new FormStep(2 * s.RadiusBottom, 2 * s.RadiusTop, s.Top - s.Bottom))], slabs, length);

    public IReadOnlyList<FormStep> Steps { get; }

    /// <summary>From the tip to the upper end, mm.</summary>
    public double Length { get; }

    /// <summary>The outline in straight pieces, from the tip up.</summary>
    internal IReadOnlyList<FormSlab> Slabs => _slabs;

    /// <summary>Where the round side of a step passes between its two ends: heights over its lower one, with the radius there.</summary>
    private static IEnumerable<(double Height, double Radius)> Round(FormStep step)
    {
        if (step.Radius == 0)
            yield break;
        double r0 = step.Diameter / 2, r1 = step.UpperDiameter / 2, round = Math.Abs(step.Radius), dz = step.Length, side = Math.Sign(step.Radius);
        var (centreR, centreZ) = CentreOf(step);
        if (side > 0 && Math.Abs(centreR) < 0.005)
            centreR = 0; // a ball: its ends are rounded numbers, its width is twice its radius
        double from = Math.Atan2(0 - centreZ, (r0 - centreR) * side), to = Math.Atan2(dz - centreZ, (r1 - centreR) * side);
        int pieces = (int)Math.Clamp(Math.Ceiling((to - from) / (2 * Math.Acos(Math.Max(0, 1 - Chord / round)))), 2, 90);
        var angles = Enumerable.Range(1, pieces - 1).Select(i => from + (to - from) * i / pieces);
        // The widest or the thinnest place is one of them, so that the diameter is right.
        foreach (double angle in (from < -1e-6 && to > 1e-6 ? angles.Where(a => Math.Abs(a) > 1e-6).Append(0).Order() : angles))
        {
            var (sin, cos) = Math.SinCos(angle);
            yield return (Math.Clamp(centreZ + round * sin, 0, dz), Math.Max(0, centreR + side * round * cos));
        }
    }

    /// <summary>The centre of a round side, beside the middle of the straight line from one end to the other: its distance from the axis, and its height over the lower end.</summary>
    internal static (double R, double Z) CentreOf(FormStep step)
    {
        double r0 = step.Diameter / 2, r1 = step.UpperDiameter / 2, dr = r1 - r0, dz = step.Length, chord = Math.Sqrt(dr * dr + dz * dz);
        double off = Math.Sqrt(Math.Max(0, step.Radius * step.Radius - chord * chord / 4)), side = Math.Sign(step.Radius);
        return ((r0 + r1) / 2 - side * off * dz / chord, dz / 2 + side * off * dr / chord);
    }

    /// <summary>One of these steps, from the tip up; null when a size cannot be right.</summary>
    public static ToolForm? Of(IEnumerable<FormStep> steps)
    {
        var list = steps.ToList();
        return list.Count is > 0 and <= 500 && list.All(IsGood) && list.Any(s => s.Diameter > 0 || s.UpperDiameter > 0) ? new ToolForm(list) : null;

        static bool IsGood(FormStep s)
        {
            if (s is not { Diameter: >= 0 and < 1e4, UpperDiameter: >= 0 and < 1e4, Length: > 0 and < 1e4 } || !double.IsFinite(s.Radius))
                return false;
            if (s.Radius == 0)
                return true;
            // It goes from the one end to the other, a little off by the rounding of the numbers, and does not turn back on its way up.
            double dr = (s.UpperDiameter - s.Diameter) / 2, chord = Math.Sqrt(dr * dr + s.Length * s.Length), round = Math.Abs(s.Radius);
            return 2 * round >= chord - 0.01 && Math.Sqrt(Math.Max(0, round * round - chord * chord / 4)) * s.Length >= Math.Abs(dr) * chord / 2 - 0.02 * chord;
        }
    }

    /// <summary>Reads <c>D16/20 L3 D8 L40</c>; <c>D0/10 L5 R5</c> has a round side, R-5 one that goes in. Null when it is no such text.</summary>
    public static ToolForm? Parse(string text, double unitScale = 1)
    {
        if (!Written.IsMatch(text))
            return null;
        return Of(Step.Matches(text).Select(m =>
        {
            double low = Value(m.Groups["low"]);
            return new FormStep(low, m.Groups["high"].Success ? Value(m.Groups["high"]) : low, Value(m.Groups["length"]), m.Groups["radius"].Success ? Value(m.Groups["radius"]) : 0);
        }));

        double Value(Group group) => double.Parse(group.Value, CultureInfo.InvariantCulture) * unitScale;
    }

    /// <summary>The outline as <see cref="Parse"/> reads it.</summary>
    public string Write(bool inch)
    {
        return string.Join(" ", Steps.Select(s => $"D{N(s.Diameter)}{(N(s.UpperDiameter) == N(s.Diameter) ? "" : "/" + N(s.UpperDiameter))} L{N(s.Length)}{(s.Radius == 0 ? "" : " R" + N(s.Radius))}"));

        string N(double value) => (inch ? value / 25.4 : value).ToString(inch ? "0.####" : "0.###", CultureInfo.InvariantCulture);
    }

    public override string ToString() => Write(false);

    /// <summary>The radius just over a height above the tip; past the end that of the end.</summary>
    internal double RadiusAt(double height)
    {
        foreach (var s in _slabs)
        {
            if (height < s.Top - 1e-9)
                return s.RadiusBottom + (s.RadiusTop - s.RadiusBottom) * Math.Clamp((height - s.Bottom) / (s.Top - s.Bottom), 0, 1);
        }
        return _slabs[^1].RadiusTop;
    }

    /// <summary>The outline between two heights; what lies past the end goes on as thick as the end is.</summary>
    internal IReadOnlyList<FormSlab> Between(double from, double to)
    {
        var cut = new List<FormSlab>();
        foreach (var s in _slabs)
        {
            double a = Math.Max(s.Bottom, from), b = Math.Min(s.Top, to), slope = (s.RadiusTop - s.RadiusBottom) / (s.Top - s.Bottom);
            if (b > a + 1e-9)
                cut.Add(new(a, b, s.RadiusBottom + slope * (a - s.Bottom), s.RadiusBottom + slope * (b - s.Bottom)));
        }
        if (to > Length + 1e-9)
            cut.Add(new(Math.Max(from, Length), to, _slabs[^1].RadiusTop, _slabs[^1].RadiusTop));
        return cut;
    }

    internal double WidestBetween(double from, double to) => Between(from, to).Select(s => Math.Max(s.RadiusBottom, s.RadiusTop)).DefaultIfEmpty(RadiusAt(from)).Max();

    /// <summary>Where the head of the tool ends when the part under a height goes over a neck and on up a shank; else that height.
    /// A step down at that height is the upper end of a cutter, whatever is under it.</summary>
    internal double HeadUnder(double below)
    {
        const double Told = 0.05;
        var under = Between(0, below);
        if (under.Count == 0 || RadiusAt(below + 0.01) < under[^1].RadiusTop - Told)
            return below;
        double neck = double.PositiveInfinity;
        for (int i = under.Count - 1; i >= 0; i--)
        {
            neck = Math.Min(neck, under[i].RadiusTop);
            if (Math.Max(under[i].RadiusBottom, under[i].RadiusTop) <= neck + Told)
                continue;
            // From here up, to where it is as thin as the neck.
            while (i + 1 < under.Count && under[i].RadiusTop > neck + 1e-3 && under[i + 1].RadiusBottom > neck + 1e-3)
                i++;
            return under[i].Top;
        }
        return below;
    }

    /// <summary>What cuts when nobody says it: from the tip up to the end of the widest part under a height.</summary>
    internal double UsualFlutes(double below)
    {
        var under = Between(0, below);
        double widest = under.Max(s => Math.Max(s.RadiusBottom, s.RadiusTop));
        int last = 0;
        while (Math.Max(under[last].RadiusBottom, under[last].RadiusTop) <= widest - 1e-3)
            last++;
        while (last + 1 < under.Count && Math.Min(under[last + 1].RadiusBottom, under[last + 1].RadiusTop) > widest - 1e-3)
            last++;
        // The upper side of a dovetail or a lollipop cuts too, down to its neck.
        while (last + 1 < under.Count && under[last + 1].RadiusTop < under[last + 1].RadiusBottom - 1e-6 && Math.Abs(under[last + 1].RadiusBottom - under[last].RadiusTop) < 1e-3)
            last++;
        return under[last].Top;
    }

    /// <summary>What is above a height, as a holder; null when the outline ends there.</summary>
    internal ToolHolder? HolderAbove(double height) => height >= Length - 1e-3 ? null
        : ToolHolder.Of(Between(height, Length).Where(s => Math.Max(s.RadiusBottom, s.RadiusTop) > 0.01).Select(s => new HolderStep(2 * Math.Max(s.RadiusBottom, 0.005), s.Top - s.Bottom, 2 * Math.Max(s.RadiusTop, 0.005))));

    /// <summary>The same a hair thinner all round, for what only grazes a wall.</summary>
    internal ToolForm Thinner(double by) => _thinner is { } known && known.By == by ? known.Form
        : (_thinner = new(by, new ToolForm([.. _slabs.Select(s => s with { RadiusBottom = Math.Max(0, s.RadiusBottom - by), RadiusTop = Math.Max(0, s.RadiusTop - by) })], Length))).Form;

    private sealed record Thin(double By, ToolForm Form);

    private Thin? _thinner;
    private FormProfile? _profile;

    /// <summary>What the material meets of it. Asked for at every move, so the last one is kept.</summary>
    internal FormProfile Profile(double flutes, double stickOut) => _profile is { } known && known.Flutes == flutes && known.StickOut == stickOut ? known
        : _profile = new FormProfile(this, flutes, stickOut);

    public bool Equals(ToolForm? other) => other is not null && (ReferenceEquals(this, other) || Steps.SequenceEqual(other.Steps));

    public override bool Equals(object? obj) => Equals(obj as ToolForm);

    public override int GetHashCode() => Steps.Aggregate(Steps.Count, HashCode.Combine);
}

/// <summary>Slabs of an outline that follow each other, <c>From</c> one up to before another, with their heights and their widest place.</summary>
internal readonly record struct FormGroup(double Bottom, double Top, double Radius, int From, int To);

/// <summary>
/// The outline of a tool as the material meets it: what cuts, from the tip to the end of the flutes, and above it whatever passes where it has
/// cut. Unlike a mill it may cut under material: a T-slot cutter, a dovetail, a lollipop.
/// </summary>
internal sealed class FormProfile
{
    /// <summary>As high as anything stands over the tip.</summary>
    private const double Endless = 1e7;

    private readonly double[] _outward, _height; // the lower side: how high the first place is that reaches so far out
    private readonly double[] _widest; // how far out each slab and those under it reach

    public FormProfile(ToolForm form, double flutes, double stickOut)
    {
        (Flutes, StickOut) = (flutes, stickOut);
        var cutter = form.Between(0, flutes);
        Radius = Math.Max(cutter.Max(s => Math.Max(s.RadiusBottom, s.RadiusTop)), 1e-3);
        var all = new List<FormSlab>(cutter);
        // A thicker shank does not cut: it runs into the material, which is told.
        all.AddRange(form.Between(flutes, stickOut).Select(s => s with { RadiusBottom = Math.Min(s.RadiusBottom, Radius), RadiusTop = Math.Min(s.RadiusTop, Radius) }));
        all.Add(new(stickOut, Endless, all[^1].RadiusTop, all[^1].RadiusTop));
        Slabs = [.. all];

        var (outward, height) = (new List<double> { 0 }, new List<double> { 0 });
        foreach (var s in Slabs)
        {
            if (s.RadiusBottom > outward[^1] + 1e-9)
            {
                Add(outward[^1], s.Bottom);
                Add(s.RadiusBottom, s.Bottom);
            }
            if (s.RadiusTop <= outward[^1] + 1e-9)
                continue;
            // The part of a cone that is farther out than all below it.
            if (s.RadiusBottom < outward[^1] - 1e-9)
                Add(outward[^1], s.Bottom + (outward[^1] - s.RadiusBottom) / (s.RadiusTop - s.RadiusBottom) * (s.Top - s.Bottom));
            else if (s.Bottom > height[^1] + 1e-9)
                Add(s.RadiusBottom, s.Bottom); // it goes on straight up before it widens
            Add(s.RadiusTop, s.Top);
        }
        (_outward, _height) = ([.. outward], [.. height]);

        double widest = 0;
        _widest = new double[Slabs.Length];
        for (int i = 0; i < Slabs.Length; i++)
        {
            var s = Slabs[i];
            CutsUnder |= s.RadiusBottom < widest - 1e-3 || s.RadiusTop < s.RadiusBottom - 1e-3;
            _widest[i] = widest = Math.Max(widest, Math.Max(s.RadiusBottom, s.RadiusTop));
        }

        const int together = 8;
        Groups = [.. Slabs.Chunk(together).Select((g, i) => new FormGroup(g[0].Bottom, g[^1].Top, g.Max(s => Math.Max(s.RadiusBottom, s.RadiusTop)), i * together, i * together + g.Length))];

        // The shank a hair thinner: a neck goes along the wall of the slot that was cut for it.
        Shank = flutes < stickOut - 1e-9 ? CylindersOf(form.Between(flutes, stickOut), 0.02) : [];
        Cutter = CylindersOf(cutter, 0);

        void Add(double r, double z)
        {
            outward.Add(r);
            height.Add(z);
        }
    }

    /// <summary>An outline as cylinders, each from its height on and wider than those under it; a cone in slices as wide as their upper ends.</summary>
    private static List<(double Radius, double Bottom)> CylindersOf(IReadOnlyList<FormSlab> outline, double thinner)
    {
        var cylinders = new List<(double Radius, double Bottom)>();
        foreach (var s in outline)
        {
            int slices = Math.Clamp((int)Math.Ceiling(2 * (s.RadiusTop - s.RadiusBottom)), 1, 8);
            for (int i = 0; i < slices; i++)
            {
                double radius = Math.Max(s.RadiusBottom, s.RadiusBottom + (s.RadiusTop - s.RadiusBottom) * (i + 1) / slices) - thinner;
                if (radius > 0 && (cylinders.Count == 0 || radius > cylinders[^1].Radius + 1e-6))
                    cylinders.Add((radius, s.Bottom + (s.Top - s.Bottom) * i / slices));
            }
        }
        return cylinders;
    }

    public double Flutes { get; }

    public double StickOut { get; }

    /// <summary>The widest place that cuts.</summary>
    public double Radius { get; }

    /// <summary>The outline from the tip up without end, no wider than <see cref="Radius"/>.</summary>
    public FormSlab[] Slabs { get; }

    /// <summary>The same slabs a few at a time, to leave out those that a line does not come near.</summary>
    public FormGroup[] Groups { get; }

    /// <summary>Somewhere it is thinner than below: material can stay above it.</summary>
    public bool CutsUnder { get; }

    /// <summary>The shank as cylinders, each from its height on and wider than those under it.</summary>
    public IReadOnlyList<(double Radius, double Bottom)> Shank { get; }

    /// <summary>What cuts, in the same way: for what stands in its way.</summary>
    public IReadOnlyList<(double Radius, double Bottom)> Cutter { get; }

    /// <summary>Height of the lower side over the tip, at a distance from the axis.</summary>
    public double HeightAt(double d)
    {
        int low = 0, high = _outward.Length - 1;
        if (d > _outward[high])
            return _height[high];
        while (high - low > 1)
        {
            int middle = (low + high) / 2;
            if (_outward[middle] < d) low = middle;
            else high = middle;
        }
        double span = _outward[high] - _outward[low];
        return span < 1e-12 ? _height[low] : _height[low] + (_height[high] - _height[low]) * (d - _outward[low]) / span;
    }

    /// <summary>The least of its lower side at a place less what the tip comes lower until it is there, for a point that the tool still goes up to.</summary>
    /// <param name="beside2">The square of the distance of the point from the line of the way.</param>
    /// <param name="slope">How much the tip goes up per mm of the way.</param>
    /// <param name="from">The places ahead of the tip that the point can be at: from here</param>
    /// <param name="to">to here.</param>
    public double LowestAhead(double beside2, double slope, double from, double to)
    {
        double least = double.PositiveInfinity;
        // Each straight piece of the lower side is a flat ring or a cone: lowest at one of its ends, or where it rises as steeply as the way.
        for (int i = 1; i < _outward.Length; i++)
        {
            double inner = _outward[i - 1], outer = _outward[i], low = _height[i - 1];
            if (outer * outer < beside2 || outer - inner < 1e-12)
                continue;
            double rise = (_height[i] - low) / (outer - inner), first = Math.Sqrt(Math.Max(0, inner * inner - beside2)), last = Math.Sqrt(outer * outer - beside2);
            double steep = rise > slope ? slope * Math.Sqrt(beside2 / (rise * rise - slope * slope)) : last;
            double ahead = Math.Clamp(Math.Clamp(steep, first, last), from, Math.Max(from, to)), d = Math.Sqrt(beside2 + ahead * ahead);
            if (d >= inner - 1e-9 && d <= outer + 1e-9)
                least = Math.Min(least, low + rise * Math.Max(0, d - inner) - slope * ahead);
        }
        return double.IsInfinity(least) ? _height[^1] - slope * Math.Clamp(0, from, Math.Max(from, to)) : least;
    }

    /// <summary>The first slab from the tip up that reaches as far out as a distance from the axis: a round side has hundreds of them. As many as there are when none does.</summary>
    public int FirstAt(double d)
    {
        int low = 0, high = _widest.Length;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (_widest[middle] < d) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    /// <summary>The lowest height over the tip where a slab reaches so far out.</summary>
    public static double LowestAt(in FormSlab s, double d) => s.RadiusBottom < d ? s.Bottom + (d - s.RadiusBottom) / (s.RadiusTop - s.RadiusBottom) * (s.Top - s.Bottom) : s.Bottom;

    /// <summary>The heights over the tip where it reaches as far out as a distance from its axis, from the lowest up; returns how many there are.</summary>
    /// <param name="first">From <see cref="FirstAt"/>.</param>
    public int HeightsAt(double d, int first, Span<(double Low, double High)> into)
    {
        int count = 0;
        foreach (var s in Slabs.AsSpan(first))
        {
            if (Math.Max(s.RadiusBottom, s.RadiusTop) < d)
                continue;
            double low = LowestAt(s, d), high = s.Top;
            if (s.RadiusBottom >= d && s.RadiusTop < d)
                high = s.Bottom + (s.RadiusBottom - d) / (s.RadiusBottom - s.RadiusTop) * (s.Top - s.Bottom);
            Join(low, high, into, ref count);
        }
        return count;
    }

    /// <summary>Adds a stretch that begins no lower than the last one; the two become one when they touch, or when there is no room for more.</summary>
    public static void Join(double low, double high, Span<(double Low, double High)> into, ref int count)
    {
        if (count > 0 && (low <= into[count - 1].High + 1e-6 || count == into.Length))
            into[count - 1].High = Math.Max(into[count - 1].High, high);
        else
            into[count++] = (low, high);
    }

    /// <summary>
    /// Where a straight line is inside a piece of a tool that stands at the origin with its axis along Z: from one place on it to another, or
    /// false when it misses the piece. A piece has no hollows, so it is one stretch.
    /// </summary>
    /// <param name="q">A point of the line, and <paramref name="v"/> how it goes on.</param>
    public static bool Meets(in FormSlab slab, double qx, double qy, double qz, double vx, double vy, double vz, ref double from, ref double to)
    {
        if (!Clip(qz, vz, slab.Bottom, slab.Top, ref from, ref to))
            return false;
        // The distance from the axis less the radius there, both squared: a s² + 2 b s + c, at most 0 inside.
        var (r, dr) = RadiusAlong(slab, qz, vz);
        double a = vx * vx + vy * vy - dr * dr, b = qx * vx + qy * vy - r * dr, c = qx * qx + qy * qy - r * r;
        Span<double> at = stackalloc double[4];
        int n = 0;
        at[n++] = from;
        if (Math.Abs(a) < 1e-12)
        {
            if (Math.Abs(b) > 1e-12)
                Root(-c / (2 * b), from, to, at, ref n);
        }
        else if (b * b - a * c is > 0 and var under)
        {
            double root = Math.Sqrt(under), first = (-b - root) / a, second = (-b + root) / a;
            Root(Math.Min(first, second), from, to, at, ref n);
            Root(Math.Max(first, second), from, to, at, ref n);
        }
        at[n++] = to;
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        for (int i = 1; i < n; i++)
        {
            double middle = (at[i - 1] + at[i]) / 2;
            if (a * middle * middle + 2 * b * middle + c > 0)
                continue;
            low = Math.Min(low, at[i - 1]);
            high = Math.Max(high, at[i]);
        }
        (from, to) = (low, high);
        return high > low;

        static void Root(double s, double from, double to, Span<double> at, ref int n)
        {
            if (s > from && s < to)
                at[n++] = s;
        }
    }

    /// <summary>The radius of a piece along a line that goes up by <paramref name="vz"/>: at its first point, and how it grows.</summary>
    public static (double At, double Slope) RadiusAlong(in FormSlab slab, double qz, double vz)
    {
        double slope = (slab.RadiusTop - slab.RadiusBottom) / (slab.Top - slab.Bottom);
        return (slab.RadiusBottom + slope * (qz - slab.Bottom), slope * vz);
    }

    /// <summary>Keeps the part of a stretch where value + slope · s lies between two limits.</summary>
    public static bool Clip(double value, double slope, double min, double max, ref double from, ref double to)
    {
        if (Math.Abs(slope) < 1e-12)
            return value >= min - 1e-9 && value <= max + 1e-9 && to > from;
        double a = (min - value) / slope, b = (max - value) / slope;
        from = Math.Max(from, Math.Min(a, b));
        to = Math.Min(to, Math.Max(a, b));
        return to > from;
    }
}
