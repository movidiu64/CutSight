using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>Height of the tool's lower surface above its tip, by distance from the axis.</summary>
internal readonly struct ToolProfile
{
    private readonly ToolShape _shape;
    private readonly double _corner;
    private readonly double _coneSlope; // height per mm of radius for a drill point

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
        ShankRadius = tool.Shape == ToolShape.Wire ? Radius : tool.EffectiveShankDiameter / 2;
    }

    /// <summary>Above this height over the tip the tool has no flutes: the shank.</summary>
    public double FluteLength { get; }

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
    public bool IsFlat => _shape != ToolShape.Drill && _corner <= 0;

    public bool IsBall => _shape == ToolShape.Ball;

    /// <summary>The least of cos · height − sin · distance over the tool's lower surface: how far down a slanting plane has to go to clear it.</summary>
    public double Support(double cos, double sin) => _shape == ToolShape.Drill
        ? Math.Min(0, Radius * (cos * _coneSlope - sin))
        : _corner * (cos - 1) - sin * (Radius - _corner);

    public double HeightAt(double d)
    {
        if (_shape == ToolShape.Wire)
            return -1e7; // the wire goes through: everything within its reach is cut to the bottom
        if (_shape == ToolShape.Drill)
            return d * _coneSlope;
        if (_corner <= 0)
            return 0;
        double flat = Radius - _corner;
        if (d <= flat)
            return 0;
        double x = Math.Min(d - flat, _corner);
        return _corner - Math.Sqrt(_corner * _corner - x * x);
    }
}
