using System.Text.RegularExpressions;

namespace CutSight.Core.GCode;

/// <summary>
/// Control-specific reading rules. Only what the interpreter needs today; machine kinematics
/// come later, the wire EDM codes are in <see cref="WireEdmDialect"/>.
/// </summary>
public sealed record Dialect
{
    public required string Name { get; init; }

    /// <summary>
    /// Fanuc-style "calculator off": a coordinate written without a decimal point counts in
    /// least input increments, so X1000 means 1.000 mm (metric) and X10000 means 1.0000 in.
    /// </summary>
    public bool NumbersWithoutPointAreIncrements { get; init; }

    public double LeastIncrementMetric { get; init; } = 0.001;

    public double LeastIncrementInch { get; init; } = 0.0001;

    /// <summary>Largest allowed difference, in mm, between the start and end radius of an arc before it is reported.</summary>
    public double ArcRadiusTolerance { get; init; } = 0.005;

    /// <summary>
    /// Retract after each peck of G73 and the stop above the previous depth for G83, in mm
    /// (Fanuc parameters 5114 and 5115; set on each machine).
    /// </summary>
    public double PeckClearance { get; init; } = 0.5;

    /// <summary>
    /// Where Fanuc and Haas read the same words differently (G73 K, G04 P with a point, M97,
    /// the Haas-only G-codes): true reads them as Haas, false as Fanuc, null decides from the
    /// block (the generic dialect: Haas codes are read, ambiguous words by their context).
    /// </summary>
    public bool? HaasRules { get; init; }

    /// <summary>Arc centres I / J / K are absolute coordinates, not distances from the start point.</summary>
    public bool ArcCentersAbsolute { get; init; }

    /// <summary>G70 inch / G71 metric (instead of G20 / G21).</summary>
    public bool UnitsG70G71 { get; init; }

    /// <summary>
    /// Heidenhain ISO: cycles G200… with Q parameters, called with M99 (once) or M89 (after
    /// every positioning); T is the tool call; G30 / G31 define the blank.
    /// </summary>
    public bool HeidenhainCycles { get; init; }

    /// <summary>
    /// MAHO / Philips 432: drilling cycles G81… defined (Y set-up clearance, Z depth) and run
    /// at each G79 (X / Y the hole, Z the surface); G43 / G44 approach with radius compensation.
    /// </summary>
    public bool PhilipsCycles { get; init; }

    /// <summary>
    /// Charmilles Robofil ISO (wire EDM): G38 / G39 change the offset or taper at a segment's
    /// start / end, D picks a register of the machine's offset table, A is the taper angle with
    /// G28 / G29 / G30, H the part height, W / R the reference and secondary planes, Z the upper
    /// guide height, F the G04 dwell. I / J are absolute centres kept from arc to arc.
    /// </summary>
    public bool CharmillesWire { get; init; }

    /// <summary>
    /// Fanuc wire EDM: D the offset register (on the machine, or G10 P R), S the cutting condition, M60 / M50 thread and
    /// cut, G92 with I / J the part's planes, G51 / G52 T the taper, U / V the lean, M98 P an O program.
    /// </summary>
    public bool FanucWire { get; init; }

    /// <summary>A lathe: X is a diameter, T0101 the tool with its offset, G70–G76 and G90–G94 the turning cycles; see <c>Turning.cs</c>.</summary>
    public bool Turning { get; init; }

    /// <summary>
    /// LinuxCNC (RS274/NGC): O-codes (sub, call, if, while, repeat), named parameters, its own
    /// expressions and codes; the program is read by <see cref="LinuxCncParser"/>.
    /// </summary>
    public bool LinuxCnc { get; init; }

    /// <summary>ISO / Fanuc G-code with decimal points (what CAM systems write). The default.</summary>
    public static Dialect Generic { get; } = new() { Name = "Generic ISO / Fanuc" };

    /// <summary>Fanuc 0i / 30i milling: no Haas codes, K on a cycle counts repeats, P of G04 in ms.</summary>
    public static Dialect Fanuc { get; } = new() { Name = "Fanuc", HaasRules = false };

    /// <summary>Haas NGC milling: G154, G187, M97… and Haas's reading of G73 K and G04 P.</summary>
    public static Dialect Haas { get; } = new() { Name = "Haas", HaasRules = true };

    /// <summary>Fanuc with decimal-point programming off: X1000 = 1 mm.</summary>
    public static Dialect FanucIncrementNumbers { get; } = new()
    {
        Name = "Fanuc (numbers without a point are increments)",
        NumbersWithoutPointAreIncrements = true,
        HaasRules = false,
    };

    /// <summary>The dialects a user can choose, in the order they are offered.</summary>
    public static IReadOnlyList<Dialect> All => [Fanuc, FanucIncrementNumbers, Haas, HeidenhainIso, Philips432, LinuxCncNgc, CharmillesRobofil, FanucWireEdm, FanucLathe, HaasLathe];

    /// <summary>
    /// Charmilles Robofil wire EDM, ISO programming (manual 4 939 420/F, 1996): absolute arc
    /// centres, G70 / G71 units, numbers without a point in 0.001 mm (0.0001 in), as in format
    /// X+053 with the implicit decimal point.
    /// </summary>
    public static Dialect CharmillesRobofil { get; } = new()
    {
        Name = "Charmilles Robofil ISO (wire)",
        ArcCentersAbsolute = true,
        UnitsG70G71 = true,
        NumbersWithoutPointAreIncrements = true,
        CharmillesWire = true,
    };

    /// <summary>Fanuc wire EDM (ROBOCUT and older).</summary>
    public static Dialect FanucWireEdm { get; } = new() { Name = "Fanuc wire EDM", HaasRules = false, FanucWire = true };

    /// <summary>Fanuc lathes, G code systems A and B.</summary>
    public static Dialect FanucLathe { get; } = new() { Name = "Fanuc lathe", HaasRules = false, Turning = true };

    /// <summary>Haas lathes (NGC): as Fanuc system A, with the cycles in one block and R of a drilling cycle as a position.</summary>
    public static Dialect HaasLathe { get; } = new() { Name = "Haas lathe", HaasRules = true, Turning = true };

    /// <summary>Heidenhain TNC in ISO programming (%name G71 … N99999999 %name G71).</summary>
    public static Dialect HeidenhainIso { get; } = new()
    {
        Name = "Heidenhain ISO",
        ArcCentersAbsolute = true,
        UnitsG70G71 = true,
        HeidenhainCycles = true,
    };

    /// <summary>MAHO / Philips CNC 432 (%PM, G79 cycle calls).</summary>
    public static Dialect Philips432 { get; } = new()
    {
        Name = "MAHO / Philips 432",
        ArcCentersAbsolute = true,
        UnitsG70G71 = true,
        PhilipsCycles = true,
    };

    /// <summary>LinuxCNC (.ngc programs).</summary>
    public static Dialect LinuxCncNgc { get; } = new()
    {
        Name = "LinuxCNC",
        PeckClearance = 0.254,
        LinuxCnc = true,
    };

    private static readonly Regex HeidenhainStart = new(@"^\s*%\s*[^\s*;]+\s+G7[01]\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    /// <summary>What only LinuxCNC writes: O-codes, named parameters, G33.1, G59.1–G59.3 and G64 P.</summary>
    private static readonly Regex LinuxCncOnly = new(
        @"^\s*/?\s*(?:N\s*\d+\s*)?O\s*(?:\d+|<[^>]*>|\[.*\]|#\S+)\s*(?:sub|endsub|call|return|if|elseif|else|endif|while|endwhile|do|repeat|endrepeat|break|continue)(?![A-Z])" +
        @"|#\s*<[^>]+>|(?<![A-Z])G\s*(?:33\.1|59\.[123])(?!\d)|(?<![A-Z])G\s*64\s*P\s*[\d.#\[]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex HeidenhainEnd = new(@"^\s*N\s*9{6,}\s*%", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex HeidenhainCycle = new(@"\bG2\d\d\b.*\bQ\d+\s*=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PhilipsStart = new(@"^\s*%\s*[PM]M(?![A-Z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PhilipsCall = new(@"\bG79\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex DrillCycle = new(@"\bG8[1-9]\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PhilipsCallN = new(@"\bG79\b.*\bN\s*\d", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex AxisY = new(@"\bY\s*[-+.\d]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex AxisZ = new(@"\bZ\s*[-+.\d]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex AxisR = new(@"\bR\s*[-+.\d]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex CharmillesOffsetChange = new(@"(?<![A-Z])G\s*0*3[89](?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    internal static readonly Regex OriginBlock = new(@"(?<![A-Z])G\s*0*92(?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex MillWords = new(@"(?<![A-Z])[ST]\s*[\d#\[]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PlaneWords = new(@"(?<![A-Z])[HWR]\s*[-+.\d]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SodickHeader = new(@"^\s*[HC]\s*\d+\s*=|\bT[PN]\s*[-+.\d]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>G92 with I (the way to the other face of the part), or the taper angle T in a G51 / G52 block.</summary>
    private static readonly Regex OriginWithI = new(@"(?<![A-Z])G\s*0*92(?![\d.]).*(?<![A-Z])I\s*[-+.\d]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex TaperT = new(@"(?<![A-Z])G\s*0*5[12](?![\d.]).*(?<![A-Z])T\s*[-+]?(?:\d+\.|\.\d|\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex MillOnly = new(@"(?<![A-Z])(?:Z\s*[-+.\d#\[]|M\s*0*6(?![\d.]))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Codes only Haas has: G154, G187, G47, G150, G110–G129, G234, G253–G255, G268, G269, M97.</summary>
    private static readonly Regex HaasOnly = new(@"(?<![A-Z])(?:G\s*0*(?:154|187|47|150|1[12]\d|234|25[345]|26[89])|M\s*0*97)(?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // A lathe: a limit for G96, a home of one axis with U or W, a cycle with a figure from P to Q, a thread cycle with P Q R, or a tool with its
    // offset (T0101) in a program without Y and without a tool change M06.
    private static readonly Regex TurningOnly = new(
        @"(?<![A-Z])G\s*0*96(?![\d.])|(?<![A-Z])G\s*0*50(?![\d.])\s*S\s*\d|(?<![A-Z])G\s*(?:28|30)\s*[UW]\s*[-+.\d]" +
        @"|(?<![A-Z])G\s*7[0-3](?![\d.]).*(?<![A-Z])P\s*\d+.*(?<![A-Z])Q\s*\d+\s*(?:[UWDFIKS].*)?$|(?<![A-Z])G\s*76\s*P\s*\d{5,6}(?![\d.])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex TurretTool = new(@"(?<![A-Z])T\s*(\d{3,4})(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ToolChangeM6 = new(@"(?<![A-Z])M\s*0*6(?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex AxisX = new(@"(?<![A-Z])X\s*[-+.\d]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex AnyY = new(@"(?<![A-Z])Y\s*[-+.\d#\[]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>What a Haas lathe writes: the cycles in one block with D or K, T101 for tool 1, and G14, G198 or G199 for its second spindle, G170–G172 for X as a radius or a diameter.</summary>
    private static readonly Regex HaasTurning = new(
        @"(?<![A-Z])G\s*7[12](?![\d.]).*P\s*\d.*D\s*[.\d]|(?<![A-Z])G\s*76(?![\d.]).*X.*K\s*[.\d]|(?<![A-Z])G\s*0*(?:14|17[012]|19[89])(?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// The dialect a program is written in, from what only that control writes: Heidenhain's
    /// "%name G71" start, "N99999999 %" end or G200… Q…= cycles; Philips' "%PM" / "%MM" start or G79
    /// cycle calls; LinuxCNC from O-codes, #&lt;names&gt;, G33.1, G59.1–G59.3 or G64 P; Haas from a code only Haas has (G154, G187, G47, G150, G110–G129, M97);
    /// Charmilles Robofil wire from G38 / G39, or a G92 with W / H / R, with G92 and no spindle,
    /// tool or Sodick header; a lathe from G96, G50 S, G28 U / W, a cycle with a figure (G71 P Q), or T0101 without Y and M06; Fanuc wire from a G92 with I, or T with G51 / G52, and neither Z, a tool change nor a Sodick header.
    /// Anything else is <see cref="Generic"/>: Fanuc and Haas have no sure mark of their own.
    /// </summary>
    public static Dialect Detect(IReadOnlyList<string> lines)
    {
        string? first = lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));
        if (first is not null && HeidenhainStart.IsMatch(first))
            return HeidenhainIso;
        if (first is not null && PhilipsStart.IsMatch(first))
            return Philips432;
        bool g79 = false, drill = false, haas = false;
        bool fanucWire = false, millOnly = false;
        bool g38 = false, g92 = false, mill = false, sodick = false;
        bool turning = false, turret = false, x = false, z = false, y = false, m6 = false, haasTurning = false;
        foreach (string line in lines)
        {
            string code = Regex.Replace(line, @"\([^)]*\)?|;.*", " ");
            // Charmilles wire: G38 / G39 (offset change at a segment's start / end) with a G92
            // origin, and nothing a mill writes (S, T; Charmilles has neither: M3 is the wire drive there) nor a Sodick header. Fanuc's own
            // G38 / G39 (vector hold, corner arc) come with a spindle and a tool.
            g38 |= CharmillesOffsetChange.IsMatch(code);
            // A G92 with the part's planes (W, H, R) is Charmilles too, also without G38 / G39.
            bool origin = OriginBlock.IsMatch(code);
            g38 |= origin && PlaneWords.IsMatch(code);
            g92 |= origin;
            mill |= MillWords.IsMatch(code);
            sodick |= SodickHeader.IsMatch(code);
            fanucWire |= OriginWithI.IsMatch(code) || TaperT.IsMatch(code);
            millOnly |= MillOnly.IsMatch(code);
            turning |= TurningOnly.IsMatch(code);
            var tool = TurretTool.Match(code);
            turret |= tool.Success;
            haasTurning |= tool is { Success: true, Groups: [_, { Length: 3 }] } || HaasTurning.IsMatch(code);
            x |= AxisX.IsMatch(code);
            z |= AxisZ.IsMatch(code);
            y |= AnyY.IsMatch(code);
            m6 |= ToolChangeM6.IsMatch(code);
            if (HeidenhainEnd.IsMatch(code) || HeidenhainCycle.IsMatch(code))
                return HeidenhainIso;
            if (LinuxCncOnly.IsMatch(code))
                return LinuxCncNgc;
            // NUM and Fagor use G79 too (a jump, cycle parameters): only a Philips-like G79 and
            // drilling cycle count (G79 with coordinates and no N; G8x with Y and Z and no R).
            haas |= HaasOnly.IsMatch(code);
            g79 |= PhilipsCall.IsMatch(code) && !PhilipsCallN.IsMatch(code);
            drill |= DrillCycle.IsMatch(code) && AxisY.IsMatch(code) && AxisZ.IsMatch(code) && !AxisR.IsMatch(code);
        }
        if (!m6 && !sodick && x && z && ((turning && !(g79 && drill)) || (turret && !y)))
            return haas || haasTurning ? HaasLathe : FanucLathe;
        if (fanucWire && g92 && !millOnly && !sodick)
            return FanucWireEdm;
        if (g38 && g92 && !mill && !sodick && !haas && !(g79 && drill))
            return CharmillesRobofil;
        return g79 && drill ? Philips432 : haas ? Haas : Generic;
    }
}
