using System.Globalization;
using System.Text.RegularExpressions;

namespace CutSight.Core.Toolpaths;

public enum ToolShape
{
    /// <summary>Flat end mill.</summary>
    Flat,

    /// <summary>Ball nose: corner radius = half the diameter.</summary>
    Ball,

    /// <summary>Bull nose (torus): flat bottom with a corner radius.</summary>
    Bull,

    /// <summary>Drill, spot drill, chamfer mill or countersink: a cone at the tip (118° unless <see cref="ToolDefinition.PointAngle"/> says otherwise).</summary>
    Drill,

    /// <summary>Wire EDM: cuts through the whole part. Diameter is estimated from H when unknown.</summary>
    Wire,

    /// <summary>Any other shape, by its outline: <see cref="ToolDefinition.Form"/>.</summary>
    Form,

    /// <summary>A lathe tool that does not turn: <see cref="ToolDefinition.Turning"/> has its shape, and the diameter is twice its nose radius.</summary>
    Turning,
}

/// <summary>Which part of the tool assembly a profile point belongs to (for colours).</summary>
public enum ToolPart
{
    Cutter,
    Shank,
    Holder,

    /// <summary>The nose of the spindle above a holder (<see cref="ToolDefinition.Nose"/>): only checked, not drawn.</summary>
    Spindle,
}

/// <summary>A point of the tool's half-profile: radius and height above the tool tip, in mm.</summary>
public readonly record struct ProfilePoint(double Radius, double Z, ToolPart Part);

/// <summary>
/// A cutting tool and a generic holder, in mm. Lengths left at 0 get defaults from the
/// diameter (flute 2.5 D, for a twist drill the usual length of its size; stick-out 4 D) until a tool table supplies real values.
/// </summary>
public sealed record ToolDefinition(
    int Number,
    ToolShape Shape,
    double Diameter,
    double CornerRadius = 0,
    double FluteLength = 0,
    double StickOut = 0,
    string? Description = null,
    double PointAngle = 0)
{
    /// <summary>Signed H register and radial spark gap in mm. H can include stock for a later pass.</summary>
    public double? WireOffset { get; init; }
    public double WireGap { get; init; }

    /// <summary>A lathe: it works on the part from the left, on the side that the second spindle leaves free. Only for the drawing and the cut.</summary>
    public bool Backward { get; private init; }

    /// <summary>The same tool turned over, as it works at the second spindle.</summary>
    internal ToolDefinition TurnedOver() => this with { Backward = !Backward, Turning = Turning is { } t ? t with { Backward = !t.Backward } : null };
    public double CuttingRadius => Diameter / 2 + (Shape == ToolShape.Wire ? WireGap : 0);

    /// <summary>Point angle of a drill when none is given, degrees.</summary>
    public const double DefaultDrillAngle = 118;

    /// <summary>Point angle of a spot / centre drill when none is given, degrees.</summary>
    public const double DefaultSpotAngle = 90;

    private static readonly Regex SpotPattern = new(@"\bSPOT|\bCENT(?:ER|RE|RU)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex ChamferPattern = new(@"\bCHAMF|\bCOUNTERSINK|\bC'?SINK|\bCSK\b|\bTE[SȘŞ]I|\bZENCUI|\bFASE", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Tool comments have the angle of a chamfer mill per side: "TAPER=45DEG".
    private static readonly Regex TaperPattern = new(@"\bTAPER\s*[=:]?\s*(\d+(?:\.\d*)?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex AnglePattern = new(@"(\d+(?:\.\d*)?)\s*(?:°|DEG\b|GRD\b|GRADE\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Included angle of the drill point, degrees (180 = flat, for tools that are not drills).</summary>
    public double EffectivePointAngle => Shape != ToolShape.Drill ? 180
        : PointAngle > 0 && PointAngle < 180 ? PointAngle
        : DefaultDrillAngle;

    /// <summary>Height of a drill's cone above its tip, mm.</summary>
    public double PointLength => Shape == ToolShape.Drill
        ? Diameter / 2 / Math.Tan(EffectivePointAngle / 2 * Math.PI / 180)
        : 0;

    private static readonly Regex DiameterPattern = new(
        @"(?:\bDIA(?:METER)?\.?|Ø|⌀|\bD)\s*[=:\-]?\s*(\d+(?:\.\d*)?|\.\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex CornerRadiusPattern = new(
        @"(?:\bCR|\bCORNER\s*RAD(?:IUS)?\.?|\bRAD(?:IUS)?\.?|\bR)\s*[=:\-]?\s*(\d+(?:\.\d*)?|\.\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex FluteLengthPattern = new(
        @"(?:\bFL|\bLC|\bFLUTE(?:\s*LEN(?:GTH)?)?\.?)\s*[=:\-]?\s*(\d+(?:\.\d*)?|\.\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex StickOutPattern = new(
        @"(?:\bSO|\bSTICK\s*-?\s*OUT|\bOL)\s*[=:\-]?\s*(\d+(?:\.\d*)?|\.\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex ShankPattern = new(
        @"\bSH\s*[=:]?\s*(\d+(?:\.\d*)?|\.\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex HolderPattern = new(
        @"\bHOLDER\s*[:=]?\s*((?:D\s*[\d.,/]+\s*L\s*[\d.,]+\s*)+|(?:BT|SK|CAT|HSK)[A-Z\d.-]+\s*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex FormPattern = new($@"\bFORM\s*[:=]?\s*({ToolForm.StepsPattern})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // What programs call tools of such shapes: then one of the tool table can be it.
    private static readonly Regex FormNamePattern = new(@"\bFORM|\bCUSTOM|\bT\s*-?\s*SLOT|\bSLOT\s*CUT|\bDOVETAIL|\bLOLLIPOP|\bUNDERCUT|\bWOODRUFF|\bKEYSEAT|\bTAPER|\bPROFIL|\bR[AÂ]NDUNIC|\bCANAL\s*T\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex BallPattern = new(@"\bBALL|\bSPHER|\bSFERIC", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex DrillPattern = new(@"\bDRILL|\bBURGHIU", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex BullPattern = new(@"\bBULL|\bTOR(?:US|IC)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The holder; null for a generic collet chuck sized after the tool.</summary>
    public ToolHolder? Holder { get; init; }

    /// <summary>The outline of a tool that is none of the usual shapes, from its model or from its comment; null for the others.</summary>
    public ToolForm? Form { get; init; }

    /// <summary>What holds the tool: as given, or what its outline has above the stick-out. Null for a generic collet chuck.</summary>
    public ToolHolder? HeldBy => Holder ?? Form?.HolderAbove(EffectiveStickOut);

    /// <summary>The tool with this outline, as wide as the outline is where it cuts.</summary>
    public ToolDefinition WithForm(ToolForm form, double fluteLength, double stickOut)
    {
        var tool = this with { Shape = ToolShape.Form, Form = form, FluteLength = fluteLength, StickOut = stickOut, CornerRadius = 0, PointAngle = 0, ShankDiameter = 0 };
        // The sizes of the steps are rounded: 24.999 is 25.
        double widest = 2 * form.WidestBetween(0, tool.EffectiveFluteLength), whole = Math.Round(widest, 2);
        return tool with { Diameter = Math.Abs(widest - whole) < 0.0015 ? whole : widest };
    }

    /// <summary>The tool with other lengths, 0 = not given. How wide a shape of its own cuts follows from them.</summary>
    public ToolDefinition WithLengths(double fluteLength, double stickOut) =>
        Form is not null ? WithForm(Form, fluteLength, stickOut) : this with { FluteLength = fluteLength, StickOut = stickOut };

    /// <summary>The same a hair thinner, for what only grazes a wall.</summary>
    internal ToolDefinition Thinner(double by) => this with { Diameter = Diameter - 2 * by, CornerRadius = Math.Max(0, CornerRadius - by), Form = Form?.Thinner(by) };

    /// <summary>Diameter of the shank above the flutes, mm; 0 when it is not given.</summary>
    public double ShankDiameter { get; init; }

    /// <summary>The length that decides whether this part of the tool hits is not given for the tool, only assumed.</summary>
    public static bool IsAssumed(ToolDefinition? tool, ToolPart part) => tool?.Turning is { } insert ? part == ToolPart.Shank && insert.Shank is null : part switch
    {
        ToolPart.Spindle => true, // its size is that of a common one
        ToolPart.Shank => tool is null || tool.FluteLength <= 0,
        ToolPart.Holder => tool is null || tool.StickOut <= 0,
        _ => false,
    };

    /// <summary>The shank as given, otherwise as the holder takes it, otherwise as thick as the tool cuts.</summary>
    public double EffectiveShankDiameter => Form is not null ? 2 * Form.RadiusAt(Math.Max(EffectiveStickOut - 1e-3, 0)) : ShankDiameter > 0 ? ShankDiameter : Holder?.Standard?.Shank ?? Diameter;

    /// <summary>The shank does not go into the holder that is named, or is too thin for it to hold.</summary>
    public bool ShankDoesNotFit => Turning is null && Holder?.Standard is { Capacity: double most } standard
        && (EffectiveShankDiameter > most + 1e-6 || (standard.Kind is HolderKind.Weldon or HolderKind.Shrink && EffectiveShankDiameter < most - 1e-6));

    /// <summary>Radius of the generic collet chuck's nut, mm (the holder widens to 1.6 × this 30 mm higher).</summary>
    private double GenericHolderRadius => Math.Max((Form is null ? Diameter : EffectiveShankDiameter) * 1.8, 16) / 2;

    /// <summary>
    /// The nose of the spindle, from the gauge line at the top of the holder up. Only with a holder that is described: how long the usual one is, is
    /// a guess already. Its width is that of the taper; without one, that of a 40 taper, the most common, or of the holder when that is wider.
    /// </summary>
    public (double Radius, double Bottom)? Nose => HeldBy is not { } holder || Shape is ToolShape.Wire or ToolShape.Turning ? null
        : (Math.Max(holder.Standard?.Taper.Nose ?? SpindleTaper.UsualNose, holder.Steps.Max(s => Math.Max(s.Diameter, s.UpperDiameter))) / 2, EffectiveStickOut + holder.Length);

    /// <summary>What the material and the fixture on a mill are checked against.</summary>
    internal IReadOnlyList<OutlinePiece> HolderPieces
    {
        get
        {
            double bottom = EffectiveStickOut, generic = GenericHolderRadius;
            if (HeldBy is not { } holder)
                return [new(bottom, bottom + 40, generic, generic, double.PositiveInfinity), OutlinePiece.From(generic * 1.6, bottom + 40)];
            var outline = new List<FormSlab>();
            foreach (var step in holder.Steps)
                outline.Add(new(bottom, bottom += step.Length, step.Diameter / 2, step.UpperDiameter / 2));
            return OutlinePiece.Of(outline);
        }
    }

    /// <summary>What the turned part is checked against: cylinders that start at a height above the tip, each wider than those under it.</summary>
    internal IReadOnlyList<(double Radius, double Bottom)> HolderCylinders
    {
        get
        {
            double bottom = EffectiveStickOut;
            if (HeldBy is not { } holder)
                return [(GenericHolderRadius, bottom), (GenericHolderRadius * 1.6, bottom + 40)];
            var cylinders = new List<(double Radius, double Bottom)>();
            foreach (var step in holder.Steps)
            {
                // A cone in slices, each as wide as its upper end: never narrower than the cone.
                int slices = step.UpperDiameter > step.Diameter ? Math.Clamp((int)Math.Ceiling(step.UpperDiameter - step.Diameter), 1, 8) : 1;
                for (int i = 0; i < slices; i++)
                {
                    double radius = (slices == 1 ? Math.Max(step.Diameter, step.UpperDiameter) : step.Diameter + (step.UpperDiameter - step.Diameter) * (i + 1) / slices) / 2;
                    if (cylinders.Count == 0 || radius > cylinders[^1].Radius)
                        cylinders.Add((radius, bottom + step.Length * i / slices));
                }
                bottom += step.Length;
            }
            return cylinders;
        }
    }

    /// <summary>
    /// The tool, but never so thin that it can pass between the middles of the cells of a grid: a thin drill in a large plate would go unseen.
    /// </summary>
    internal ToolDefinition AtLeast(double radius) =>
        Shape is ToolShape.Wire or ToolShape.Turning || Diameter >= 2 * radius ? this : Form is not null ? Thinner(Diameter / 2 - radius) : this with
        {
            Diameter = 2 * radius,
            StickOut = EffectiveStickOut,
            FluteLength = EffectiveFluteLength,
            ShankDiameter = EffectiveShankDiameter >= Diameter ? Math.Max(EffectiveShankDiameter, 2 * radius) : ShankDiameter,
        };

    /// <summary>What the shape is called where a tool is described.</summary>
    public LocalText ShapeName => Shape switch
    {
        ToolShape.Ball => "ball",
        ToolShape.Bull => "bull nose",
        ToolShape.Drill => "drill",
        ToolShape.Wire => "wire",
        ToolShape.Form => "custom shape",
        ToolShape.Turning => Turning?.Kind switch
        {
            TurningToolKind.Groove => "grooving tool",
            TurningToolKind.Thread => "threading tool",
            _ => "turning tool",
        },
        _ => "flat",
    };

    public double EffectiveFluteLength => Shape == ToolShape.Wire ? 1e9
        : Form is not null ? Math.Min(FluteLength > 0 ? FluteLength : Form.UsualFlutes(EffectiveStickOut), EffectiveStickOut) : FluteLength > 0 ? FluteLength
        : IsFaceMill ? Math.Min(2.5 * Diameter, StickOut > 0 ? StickOut : FaceMillHeight)
        : Math.Max(Math.Max(2.5 * Diameter, 3), IsTwistDrill ? UsualDrillFlutes(Diameter) : 0);

    /// <summary>A drill for holes: not a spot drill, chamfer mill or countersink, whose flutes are short.</summary>
    public bool IsTwistDrill => Shape == ToolShape.Drill && EffectivePointAngle > 100
        && (Description is null || !SpotPattern.IsMatch(Description));

    // Flute lengths of common HSS drills: DIN 338 (jobber) up to 20 mm, DIN 345 (taper shank) above.
    private static readonly (double Diameter, double Flutes)[] DrillFlutes =
    [
        (0, 0), (1, 12), (2, 24), (3, 33), (4, 43), (5, 52), (6, 57), (8, 75), (10, 87), (12, 101),
        (16, 120), (20, 140), (25, 160), (30, 175), (40, 200), (50, 220), (60, 235),
    ];

    /// <summary>The flute length of a common drill of this diameter, between the sizes of the table in proportion.</summary>
    private static double UsualDrillFlutes(double diameter)
    {
        for (int i = 1; i < DrillFlutes.Length; i++)
        {
            var (d0, f0) = DrillFlutes[i - 1];
            var (d1, f1) = DrillFlutes[i];
            if (diameter <= d1)
                return f0 + (f1 - f0) * (diameter - d0) / (d1 - d0);
        }
        return DrillFlutes[^1].Flutes;
    }

    public double EffectiveStickOut => Shape == ToolShape.Wire ? 1e9 : Form is not null ? (StickOut > 0 ? StickOut : Form.Length)
        : Math.Max(StickOut > 0 ? StickOut : IsFaceMill ? FaceMillHeight : 4 * Diameter, EffectiveFluteLength + (IsFaceMill ? 0 : 2));

    /// <summary>It sits on an arbor: a body as wide as it cuts, without a shank.</summary>
    private bool IsFaceMill => Holder?.Standard?.Kind == HolderKind.Arbor;

    /// <summary>The usual height of a face mill (ISO 6462), mm.</summary>
    private double FaceMillHeight => Diameter switch { < 71 => 40, < 115 => 50, _ => 63 };

    /// <summary>How far the wire is drawn above and below its program plane, mm.</summary>
    public const double WireReach = 40;

    public double EffectiveCornerRadius => Shape switch
    {
        ToolShape.Ball => Diameter / 2,
        ToolShape.Bull => Math.Clamp(CornerRadius, 0, Diameter / 2),
        _ => 0,
    };

    /// <summary>A tool when nothing is known but a diameter.</summary>
    public static ToolDefinition Default(int number, double diameter) =>
        new(number, ToolShape.Flat, diameter > 0 ? diameter : 10, Description: "assumed");

    /// <summary>A lathe tool: its insert; null for a drill, a tap and for every tool of a mill.</summary>
    public TurningTool? Turning { get; init; }

    /// <summary>A driven tool of a lathe: it stands across the spindle's axis (true) or along it (false); null when nothing says it.</summary>
    public bool? Radial { get; init; }

    /// <summary>Reads a tool of a lathe from a comment: a drill or a tap with its diameter, otherwise an insert. Null when there is nothing to read.</summary>
    public static ToolDefinition? FromTurningComment(int number, string comment, double unitScale = 1)
    {
        bool turnsItself = TurnsItself.IsMatch(comment) || FormPattern.IsMatch(comment);
        if (!turnsItself && TurningTool.FromComment(comment, unitScale) is { } insert)
            return new ToolDefinition(number, ToolShape.Turning, 2 * (insert.NoseRadius ?? 0), Description: comment.Trim()) { Turning = insert };
        // A driven tool may have nothing but its size and the way it stands.
        bool? radial = RadialPattern.IsMatch(comment) ? true : AxialPattern.IsMatch(comment) ? false : null;
        return (turnsItself || radial is not null) && FromComment(number, RadialPattern.Replace(comment, " "), unitScale) is { } tool
            ? tool with { Radial = radial, Description = tool.Form is null ? comment.Trim() : tool.Description } : null;
    }

    private static readonly Regex RadialPattern = new(@"\bRADIAL(?:LY)?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex AxialPattern = new(@"\bAXIAL(?:LY)?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex TurnsItself = new(@"\bDRILL|\bBURGHIU|\bCENT(?:ER|RE|RU)|\bTAP\b|\bTAROD|\bREAM|\bALEZOR|\bMILL\b|\bFREZ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Reads a tool from a CAM comment, e.g. "D10 FLAT END MILL", "D=6. CR=0.5 - bull nose end
    /// mill", "BALL D8 FL20 SO45". Null when the comment holds no diameter.
    /// </summary>
    public static ToolDefinition? FromComment(int number, string comment, double unitScale = 1)
    {
        // The holder has a D of its own, and it is only read where it can be nothing else.
        if (HolderPattern.Match(comment) is { Success: true } written && ToolHolder.Parse(written.Groups[1].Value, unitScale) is { } holder)
            return FromComment(number, comment.Remove(written.Index, written.Length), unitScale) is { } tool ? tool with { Holder = holder } : null;

        // An outline has diameters, lengths and radii of its own, so it goes first; how wide the tool cuts follows from it.
        if (FormPattern.Match(comment) is { Success: true } outline)
        {
            string rest = comment.Remove(outline.Index, outline.Length);
            return ToolForm.Parse(outline.Groups[1].Value, unitScale) is not { } form ? null
                : new ToolDefinition(number, ToolShape.Form, 0, Description: (outline.Groups[1].Length <= 40 ? comment : comment.Remove(outline.Groups[1].Index, outline.Groups[1].Length).Insert(outline.Groups[1].Index, "… ")).Trim())
                    .WithForm(form, (ParseNumber(FluteLengthPattern, rest) ?? 0) * unitScale, (ParseNumber(StickOutPattern, rest) ?? 0) * unitScale);
        }

        double? diameter = ParseNumber(DiameterPattern, comment);
        if (diameter is not double d || d <= 0)
            return null;

        double cornerRadius = ParseNumber(CornerRadiusPattern, comment) ?? 0;
        bool spot = SpotPattern.IsMatch(comment);
        bool chamfer = !spot && !DrillPattern.IsMatch(comment) && ChamferPattern.IsMatch(comment);
        var shape = BallPattern.IsMatch(comment) ? ToolShape.Ball
            : DrillPattern.IsMatch(comment) || spot || chamfer ? ToolShape.Drill
            : BullPattern.IsMatch(comment) || cornerRadius > 0 ? ToolShape.Bull
            : ToolShape.Flat;

        return new ToolDefinition(number, shape, d * unitScale, cornerRadius * unitScale,
            (ParseNumber(FluteLengthPattern, comment) ?? 0) * unitScale, (ParseNumber(StickOutPattern, comment) ?? 0) * unitScale,
            comment.Trim(),
            shape != ToolShape.Drill ? 0
                : chamfer ? ChamferAngle(comment)
                : ParseNumber(AnglePattern, comment) ?? (spot ? DefaultSpotAngle : 0))
        {
            ShankDiameter = (ParseNumber(ShankPattern, comment) ?? 0) * unitScale,
        };
    }

    private static readonly Regex MillPattern = new(@"MILL\b|\bFREZ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex FlatPattern = new(@"\bFLAT|\bPLAT|\bCILINDRIC", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// The tool as the program says it, with what the program leaves out taken from the one of the tool table. The table is the same for every
    /// program, so one of another size or kind is another tool, and gives nothing.
    /// </summary>
    public ToolDefinition With(ToolDefinition table)
    {
        if (!IsLike(table))
            return this;
        return this with
        {
            Shape = table.Shape,
            Form = table.Form,
            CornerRadius = CornerRadius > 0 ? CornerRadius : table.CornerRadius,
            PointAngle = PointAngle > 0 ? PointAngle : table.PointAngle,
            FluteLength = FluteLength > 0 ? FluteLength : table.FluteLength,
            StickOut = StickOut > 0 ? StickOut : table.StickOut,
            ShankDiameter = ShankDiameter > 0 ? ShankDiameter : table.ShankDiameter,
            Holder = Holder ?? table.Holder,
        };
    }

    /// <summary>Whether a tool of the tool table can be the one that the program says: of its size, and of a kind that its comment does not rule out.</summary>
    public bool IsLike(ToolDefinition table)
    {
        if (Math.Abs(Diameter - table.Diameter) > 0.01)
            return false;
        if (Shape == table.Shape)
            return Form is null || Form.Equals(table.Form);
        // A comment without a word for the shape is read as a flat end mill; "END MILL" may have a corner radius that it does not tell.
        string said = Description ?? "";
        if (table.Form is not null)
            return FormNamePattern.IsMatch(said) || (Shape == ToolShape.Flat && !FlatPattern.IsMatch(said) && !MillPattern.IsMatch(said));
        return Shape == ToolShape.Flat && !FlatPattern.IsMatch(said) && (table.Shape == ToolShape.Bull || !MillPattern.IsMatch(said));
    }

    /// <summary>The lengths that are read from such a comment, where they stand in it.</summary>
    internal static IEnumerable<Capture> Sizes(string comment) =>
        new[] { DiameterPattern, CornerRadiusPattern, FluteLengthPattern, StickOutPattern, ShankPattern }
            .Select(p => p.Match(comment)).Where(m => m.Success).Select(m => (Capture)m.Groups[1]).DistinctBy(c => c.Index);

    /// <summary>
    /// The included angle of a chamfer mill or countersink: twice a TAPER= (per side), or the angle
    /// written (45° and less is meant per side: a 45° chamfer), 90° when there is none.
    /// </summary>
    private static double ChamferAngle(string comment)
    {
        double angle = ParseNumber(TaperPattern, comment) is double side ? 2 * side
            : ParseNumber(AnglePattern, comment) is double written ? (written <= 45 ? 2 * written : written)
            : DefaultSpotAngle;
        return angle is > 0 and < 180 ? angle : DefaultSpotAngle;
    }

    private static double? ParseNumber(Regex regex, string text)
    {
        var match = regex.Match(text);
        return match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value
            : null;
    }

    /// <summary>
    /// Half-profile of tool and holder from the tip (z = 0) upwards, radius ≥ 0, to be revolved
    /// around the tool axis. Consecutive points of the same part form the surface.
    /// </summary>
    public IReadOnlyList<ProfilePoint> Profile(int arcSegments = 12)
    {
        double r = Diameter / 2;
        double flute = EffectiveFluteLength;
        double stickOut = EffectiveStickOut;
        double shank = EffectiveShankDiameter / 2;
        var p = new List<ProfilePoint>();
        if (Shape == ToolShape.Wire)
        {
            // A thin line through the part, both ways from the program plane.
            double w = Math.Max(r, 0.05);
            return [new(0, -WireReach, ToolPart.Cutter), new(w, -WireReach, ToolPart.Cutter),
                    new(w, WireReach, ToolPart.Cutter), new(0, WireReach, ToolPart.Cutter)];
        }

        if (Form is not null)
        {
            Add(Form.Between(0, flute), ToolPart.Cutter);
            Add(Form.Between(flute, stickOut), ToolPart.Shank);
            shank = Form.RadiusAt(Math.Max(stickOut - 1e-3, 0));

            void Add(IReadOnlyList<FormSlab> slabs, ToolPart part)
            {
                foreach (var slab in slabs)
                {
                    if (p.Count == 0 && slab.RadiusBottom > 0)
                        p.Add(new(0, slab.Bottom, part));
                    if (p.Count == 0 || p[^1] != new ProfilePoint(slab.RadiusBottom, slab.Bottom, part))
                        p.Add(new(slab.RadiusBottom, slab.Bottom, part));
                    p.Add(new(slab.RadiusTop, slab.Top, part));
                }
            }
        }
        else
        {
            AddUsual();
        }

        if (HeldBy is { } holding)
        {
            double z = stickOut;
            p.Add(new(shank, z, ToolPart.Holder));
            foreach (var step in holding.Steps)
            {
                p.Add(new(step.Diameter / 2, z, ToolPart.Holder));
                p.Add(new(step.UpperDiameter / 2, z += step.Length, ToolPart.Holder));
            }
            p.Add(new(0, z, ToolPart.Holder));
            return p;
        }

        // Generic collet chuck: nut, body and a taper towards the spindle.
        double holder = GenericHolderRadius;
        p.Add(new(shank, stickOut, ToolPart.Holder));
        p.Add(new(holder, stickOut, ToolPart.Holder));
        p.Add(new(holder, stickOut + 30, ToolPart.Holder));
        p.Add(new(holder * 1.6, stickOut + 40, ToolPart.Holder));
        p.Add(new(holder * 1.6, stickOut + 70, ToolPart.Holder));
        p.Add(new(0, stickOut + 70, ToolPart.Holder));
        return p;

        void AddUsual()
        {
            switch (Shape)
            {
                case ToolShape.Drill:
                    // The cone of the point: r / tan(angle / 2) high.
                    p.Add(new(0, 0, ToolPart.Cutter));
                    p.Add(new(r, PointLength, ToolPart.Cutter));
                    break;
                default:
                    double cr = EffectiveCornerRadius;
                    p.Add(new(0, 0, ToolPart.Cutter));
                    if (cr > 1e-9)
                    {
                        if (r - cr > 1e-9)
                            p.Add(new(r - cr, 0, ToolPart.Cutter));
                        for (int i = 1; i <= arcSegments; i++)
                        {
                            double a = -Math.PI / 2 + (Math.PI / 2) * i / arcSegments;
                            p.Add(new(r - cr + cr * Math.Cos(a), cr + cr * Math.Sin(a), ToolPart.Cutter));
                        }
                    }
                    else
                    {
                        p.Add(new(r, 0, ToolPart.Cutter));
                    }
                    break;
            }

            p.Add(new(r, flute, ToolPart.Cutter));
            p.Add(new(shank, flute, ToolPart.Shank));
            p.Add(new(shank, stickOut, ToolPart.Shank));
        }
    }
}
