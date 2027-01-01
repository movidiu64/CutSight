using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>Height of the tool's lower surface above its tip, by distance from the axis.</summary>
internal readonly struct ToolProfile
{
    private readonly ToolShape _shape;
    private readonly double _corner;
    private readonly double _coneSlope; // height per mm of radius for a drill point
    private readonly FormProfile? _form;

    public ToolProfile(ToolDefinition tool)
    {
        _shape = tool.Shape;
        Radius = Math.Max(tool.CuttingRadius, 1e-3);
        _corner = tool.Shape switch
        {
            ToolShape.Ball => Radius,
            ToolShape.Bull => Math.Clamp(tool.CornerRadius, 0, Radius),
            _ => 0,
        };
        _coneSlope = tool.Shape == ToolShape.Drill ? 1 / Math.Tan(tool.EffectivePointAngle / 2 * Math.PI / 180) : 0;
        FluteLength = tool.EffectiveFluteLength;
        StickOut = tool.EffectiveStickOut;
        Holder = tool.HolderCylinders;
        _form = tool.Form?.Profile(FluteLength, StickOut);
        ShankRadius = _form is not null ? 0 : tool.Shape == ToolShape.Wire ? Radius : tool.EffectiveShankDiameter / 2;
    }

    /// <summary>Above this height over the tip the tool has no flutes: the shank.</summary>
    public double FluteLength { get; }

    /// <summary>The outline of a custom shape; null for the usual ones, which only cut from above.</summary>
    public FormProfile? Form => _form;

    /// <summary>The shank of a custom shape as cylinders, each from a height on; empty for the others, which have <see cref="ShankRadius"/>.</summary>
    public IReadOnlyList<(double Radius, double Bottom)> Shank => _form?.Shank ?? [];

    /// <summary>Radius of the shank. A thicker one than the cutter reaches past what the cutter takes away; beside a thinner one there is room.</summary>
    public double ShankRadius { get; }

    /// <summary>Height of the holder's lower face over the tip.</summary>
    public double StickOut { get; }

    /// <summary>The cylinders of the holder, by their radius and the height of their lower face over the tip.</summary>
    public IReadOnlyList<(double Radius, double Bottom)> Holder { get; }

    public double Radius { get; }

    /// <summary>A wire: cuts through the whole part wherever it is, even from the program plane on top.</summary>
    public bool IsWire => _shape == ToolShape.Wire;

    /// <summary>Flat bottom all the way to the radius.</summary>
    public bool IsFlat => _shape != ToolShape.Drill && _form is null && _corner <= 0;

    public bool IsBall => _shape == ToolShape.Ball;

    /// <summary>The least of cos · height − sin · distance over the tool's lower surface: how far down a slanting plane has to go to clear it.</summary>
    public double Support(double cos, double sin) => _form is not null ? -sin * Radius : _shape == ToolShape.Drill
        ? Math.Min(0, Radius * (cos * _coneSlope - sin))
        : _corner * (cos - 1) - sin * (Radius - _corner);

    /// <summary>
    /// The lowest that the tool's surface comes over a point while the tip goes a straight way, over the height of the tip where the way starts.
    /// Not for wires.
    /// </summary>
    /// <param name="past">How far along the way the point is, seen along the axis.</param>
    /// <param name="beside2">The square of its distance from the line of the way. Somewhere on the way the point is within the radius.</param>
    /// <param name="slope">How much the tip goes up per mm of the way.</param>
    public double LowestAt(double past, double beside2, double length, double slope)
    {
        // Down is the same way backwards.
        if (slope < 0)
            return slope * length + LowestAt(length - past, beside2, length, -slope);
        // The farther the tip still has to go to the point, the lower it is, but the higher is the surface at that distance.
        double farthest = Math.Sqrt(Math.Max(0, Radius * Radius - beside2)), ahead;
        if (_form is not null)
            return slope * past + _form.LowestAhead(beside2, slope, past - length, past);
        if (_shape == ToolShape.Drill)
            ahead = _coneSlope > slope ? Math.Min(farthest, slope * Math.Sqrt(beside2 / (_coneSlope * _coneSlope - slope * slope))) : farthest;
        else if (_corner <= 0)
            ahead = farthest;
        else if (_corner >= Radius)
            ahead = slope * farthest / Math.Sqrt(1 + slope * slope);
        else
            ahead = AheadOnCorner(beside2, farthest, slope);
        ahead = Math.Clamp(ahead, past - length, Math.Max(past, past - length));
        return slope * (past - ahead) + HeightAt(Math.Min(Radius, Math.Sqrt(beside2 + ahead * ahead)));
    }

    /// <summary>Where the rounded corner rises as steeply as the way does: there the surface is lowest over the point.</summary>
    private double AheadOnCorner(double beside2, double farthest, double slope)
    {
        double flat = Radius - _corner, near = Math.Sqrt(Math.Max(0, flat * flat - beside2)), far = farthest;
        for (int k = 0; k < 26; k++)
        {
            double u = (near + far) / 2, d = Math.Sqrt(beside2 + u * u), x = d - flat, y2 = _corner * _corner - x * x;
            if (x > 0 && (y2 <= 0 || x * u > slope * d * Math.Sqrt(y2)))
                far = u;
            else
                near = u;
        }
        return near;
    }

    public double HeightAt(double d)
    {
        if (_shape == ToolShape.Wire)
            return -1e7; // the wire goes through: everything within its reach is cut to the bottom
        if (_shape == ToolShape.Drill)
            return d * _coneSlope;
        if (_form is not null)
            return _form.HeightAt(d);
        if (_corner <= 0)
            return 0;
        double flat = Radius - _corner;
        if (d <= flat)
            return 0;
        double x = Math.Min(d - flat, _corner);
        return _corner - Math.Sqrt(_corner * _corner - x * x);
    }
}
