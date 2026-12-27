using System.Text.RegularExpressions;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>What a PLANE function does with the rotary axes: STAY nothing, TURN turns them, MOVE too while the tip keeps its place on the part.</summary>
internal enum PlaneWay { Stay, Turn, Move }

/// <summary>A Heidenhain PLANE function as written: SPATIAL, EULER, VECTOR…, its values, and MB (how far the tool goes back first; infinity for MB MAX).</summary>
internal sealed record PlaneFunction(string Kind, IReadOnlyDictionary<string, QValue> Values, QValue? Retract)
{
    public PlaneWay Way { get; private init; }

    /// <summary>MOVE … DIST: how far above the tip the point is that the tool turns about.</summary>
    public QValue? Distance { get; private init; }

    /// <summary>MOVE at a feed (F1000), not at rapid.</summary>
    public bool Feeds { get; private init; }

    /// <summary>SEQ+ or SEQ-: the sign of the tilting axis.</summary>
    public TiltSign Sign { get; private init; }

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Value = @"[+-]?\s*(?:Q\s*\d+|\d+\.?\d*|\.\d+)";
    private static readonly Regex Line = new(@"^\s*(?:N\s*\d+\s*)?PLANE\s+(?<kind>SPATIAL|PROJECTED|EULER|VECTOR|POINTS|RELATIVE?|AXIAL|RESET)\b(?<rest>.*)$", Options);
    private static readonly Regex Word = new(@"(?<![A-Z])(?<name>SP[ABC]|EULPR|EULNUT?|EULROT|[BN][XYZ]|P[123][XYZ]|I?[ABC])\s*(?<value>" + Value + ")", Options);
    private static readonly Regex Back = new(@"(?<![A-Z])MB\s*(?<value>MAX|" + Value + ")", Options);

    private static readonly Regex Positioning = new(@"(?<![A-Z])(?:MOVE|TURN|STAY)(?![A-Z])", Options);
    private static readonly Regex Dist = new(@"(?<![A-Z])DIST\s*(?<value>" + Value + ")", Options);
    private static readonly Regex FeedValue = new(@"(?<![A-Z])F\s*[\d.Q]", Options);
    private static readonly Regex Sequence = new(@"(?<![A-Z])(?:SEQ|SYM)\s*(?<sign>[+-])", Options);

    /// <summary>Reads a block without its comment; null when it is not a PLANE function.</summary>
    public static PlaneFunction? Read(string code)
    {
        var m = Line.Match(code);
        if (!m.Success)
            return null;
        var values = new Dictionary<string, QValue>();
        foreach (Match w in Word.Matches(m.Groups["rest"].Value))
        {
            if (QValue.Read(Regex.Replace(w.Groups["value"].Value, @"\s+", "")) is { } value)
                values[w.Groups["name"].Value.ToUpperInvariant()] = value;
        }
        var back = Back.Match(m.Groups["rest"].Value);
        QValue? retract = !back.Success ? null
            : back.Groups["value"].Value.Equals("MAX", StringComparison.OrdinalIgnoreCase) ? new QValue(double.PositiveInfinity)
            : QValue.Read(Regex.Replace(back.Groups["value"].Value, @"\s+", ""));
        var way = Positioning.Match(m.Groups["rest"].Value);
        var distance = Dist.Match(m.Groups["rest"].Value);
        var sign = Sequence.Match(m.Groups["rest"].Value);
        return new PlaneFunction(m.Groups["kind"].Value.ToUpperInvariant(), values, retract)
        {
            Way = way.Value.ToUpperInvariant() switch { "MOVE" => PlaneWay.Move, "TURN" => PlaneWay.Turn, _ => PlaneWay.Stay },
            Distance = distance.Success ? QValue.Read(Regex.Replace(distance.Groups["value"].Value, @"\s+", "")) : null,
            Feeds = FeedValue.IsMatch(m.Groups["rest"].Value),
            Sign = !sign.Success ? TiltSign.Any : sign.Groups["sign"].Value == "+" ? TiltSign.Positive : TiltSign.Negative,
        };
    }
}

/// <summary>
/// Tilted working planes (3+2 machining): Heidenhain PLANE and cycle 19 (G80), Fanuc G68.2. What follows is
/// programmed in the plane's own coordinates; the moves are put where they are on the part. Written after the
/// TNC 640 ISO manual (9/2016, 12.2).
/// </summary>
public sealed partial class Interpreter
{
    private const string TiltNote = "Tilted working plane: how the machine's axes turn into it is not simulated. " +
        "The tool is taken to stand no lower over the datum after the turn than before it.";

    private static Affine3 Turn(double degrees, char axis) =>
        Affine3.Rotation(degrees, Vec3.Zero, axis switch { 'A' => Plane.YZ, 'B' => Plane.ZX, _ => Plane.XY });

    /// <summary>Spatial angles: about the axes of the part, first A, then B, then C.</summary>
    private static Affine3 Spatial(double a, double b, double c) => Turn(a, 'A').Then(Turn(b, 'B')).Then(Turn(c, 'C'));

    /// <summary>Euler angles: about Z, then about the turned X, then about the Z of the plane.</summary>
    private static Affine3 Euler(double precession, double nutation, double rotation) =>
        Turn(rotation, 'C').Then(Turn(nutation, 'A')).Then(Turn(precession, 'C'));

    /// <summary>The turn that puts X along one direction and Z along another (made square to it); null when they are parallel or zero.</summary>
    private static Affine3? Axes(Vec3 x, Vec3 z)
    {
        var y = Cross(z, x);
        if (z.Length < 1e-9 || y.Length < 1e-9 * Math.Max(1, x.Length))
            return null;
        z *= 1 / z.Length;
        y *= 1 / y.Length;
        x = Cross(y, z);
        return Of(x, y, z);
    }

    private void TiltPlane(PlaneFunction plane, int line, State s)
    {
        if (plane.Retract is { } retract && s.Moves.Count > 0)
        {
            if (double.IsInfinity(retract.Number))
                GoHomeZ(line, s);
            else if (Math.Abs(retract.In(s.QValueOf)) is > 0 and var back && double.IsFinite(back))
                AddLinear(MoveKind.Rapid, s.Position + new Vec3(0, 0, back * (s.Inch ? 25.4 : 1)), line, s);
        }
        double V(string name) => plane.Values.TryGetValue(name, out var value) ? value.In(s.QValueOf) : 0;
        Vec3 Point(string prefix) => new(V(prefix + "X"), V(prefix + "Y"), V(prefix + "Z"));
        Affine3? turn;
        switch (plane.Kind)
        {
            case "RESET":
                s.Untilt(line);
                if (s.Axes is { } mill)
                {
                    PositionForPlane(plane, line, s);
                    mill.HasPlane = false;
                }
                return;
            case "SPATIAL" or "RELATIV" or "RELATIVE":
                turn = Spatial(V("SPA"), V("SPB"), V("SPC"));
                break;
            case "EULER":
                turn = Euler(V("EULPR"), plane.Values.ContainsKey("EULNUT") ? V("EULNUT") : V("EULNU"), V("EULROT"));
                break;
            case "VECTOR":
                turn = Axes(Point("B"), Point("N"));
                break;
            case "POINTS":
            {
                // X from the first point to the second; the third is on the side of +Y.
                Vec3 x = Point("P2") - Point("P1"), other = Point("P3") - Point("P1");
                turn = Axes(x, new Vec3(x.Y * other.Z - x.Z * other.Y, x.Z * other.X - x.X * other.Z, x.X * other.Y - x.Y * other.X));
                break;
            }
            case "AXIAL" when MirroredTilt(line, s) && !plane.Values.Keys.Any(k => k[0] == 'I'):
                if (plane.Values.Keys.Count(k => Math.Abs(V(k)) > 1e-9) > 1)
                    s.InfoOnce("hh-axial", line, "PLANE AXIAL with several axes is read as on a machine whose C axis is the nearest to the workpiece.");
                turn = Spatial(V("A"), V("B"), V("C"));
                break;
            default:
                s.WarnOnce($"hh-plane-{plane.Kind}", line, $"PLANE {plane.Kind}{(plane.Kind == "AXIAL" ? (LocalText)" with incremental angles" : "")} is not simulated: the working plane stays as it was.");
                return;
        }
        if (turn is not { } tilt || !double.IsFinite(tilt.M00 + tilt.M11 + tilt.M22))
        {
            s.Error(line, $"PLANE {plane.Kind} does not give a plane (vectors or points on one line, or zero); the working plane stays as it was.");
            return;
        }
        s.TiltBy(tilt, line, isRelative: plane.Kind.StartsWith("RELATIV", StringComparison.Ordinal));
        PositionForPlane(plane, line, s);
    }

    /// <summary>A mirror from before the tilt mirrors the plane too, but not one of cycle 19 or PLANE AXIAL (9/2016, p. 459): that is said. Always true.</summary>
    private static bool MirroredTilt(int line, State s)
    {
        if (s.MirrorX || s.MirrorY || s.MirrorZ)
            s.WarnOnce("hh-mirror-tilt", line, "The mirror (cycle 8) does not turn the plane of cycle 19 and PLANE AXIAL round on the control; here the plane is mirrored too. Check this one on the machine.");
        return true;
    }

    private sealed partial class State
    {
        /// <summary>The tilted plane being machined in; null in the part's own X/Y.</summary>
        public TiltedPlane? Tilt { get; private set; }

        /// <summary>A tilted plane was programmed: the rotary axes are positioned for it.</summary>
        public bool HasTilted { get; private set; }

        // The datum shift, mirror, scaling and rotation from before the tilt; they hold again after it.
        private Action? _untilted;

        /// <summary>
        /// Turns the working plane about the datum in force, or the plane in force about its own (relative).
        /// </summary>
        public void TiltBy(Affine3 turn, int line, bool isRelative = false)
        {
            var (here, axis, height) = (OnPart(), ToolAxis, Position.Z);
            if (!isRelative)
                _untilted?.Invoke();
            var plane = turn.Then(Transform).Then(Moved(Shift));
            if (isRelative && Tilt is not null)
                plane = plane.Then(Tilt.Map);
            _untilted ??= Restore();
            (MirrorX, MirrorY, MirrorZ, ExchangeXY) = (false, false, false, false);
            (ScaleFactors, RotationDegrees, LocalShift) = (new Vec3(1, 1, 1), 0, Vec3.Zero);
            (Built, HhShift) = ([], Vec3.Zero);
            UpdateTransform(rebase: false);
            UpdateShift();
            Tilt = new TiltedPlane(Moved(Shift * -1).Then(plane));
            HasTilted = true;
            SettledTilts++;
            StandAt(here);
            if (Axes is not null)
                return; // how the axes turn into it is simulated
            KeepHeight(axis, height, line);
            if (!Tilt.IsUpright)
                InfoOnce("tilt", line, TiltNote);
        }

        /// <summary>Back to the part's own plane, with the datum shift, mirror… from before the tilt.</summary>
        public void Untilt(int line)
        {
            HasTilted = true;
            if (Tilt is null)
                return;
            var (here, axis, height) = (OnPart(), ToolAxis, Position.Z);
            _untilted?.Invoke();
            (_untilted, Tilt) = (null, null);
            StandAt(here);
            if (Axes is null)
                KeepHeight(axis, height, line);
        }

        /// <summary>The way the tool stands on the part.</summary>
        private Vec3 ToolAxis => Tilt?.Map.ApplyLinear(new Vec3(0, 0, 1)) ?? new Vec3(0, 0, 1);

        /// <summary>
        /// A tool drawn back before the axes turn is clear of the part after it too: the part turns under it, at the same
        /// height. The point it had on the part may be in the material seen from the new side, so it is lifted to that height.
        /// </summary>
        private void KeepHeight(Vec3 axisBefore, double height, int line)
        {
            if (Moves.Count == 0 || height <= Position.Z + 1e-6 || (ToolAxis - axisBefore).Length < 1e-9)
                return;
            IsTurning = true;
            AddLinear(MoveKind.Rapid, Position with { Z = height }, line, this);
            IsTurning = false;
        }

        /// <summary>The move being added stands for the turning of the axes: it is drawn, and touches nothing.</summary>
        public bool IsTurning { get; private set; }

        private Action Restore()
        {
            var saved = (MirrorX, MirrorY, MirrorZ, ExchangeXY, ScaleFactors, RotationDegrees, LocalShift);
            var centres = (MirrorAt, ScaleCentre, RotationCentre, RotationPlane);
            var (built, shift) = (Built, HhShift);
            return () =>
            {
                (MirrorX, MirrorY, MirrorZ, ExchangeXY, ScaleFactors, RotationDegrees, LocalShift) = saved;
                (MirrorAt, ScaleCentre, RotationCentre, RotationPlane) = centres;
                (Built, HhShift) = (built, shift);
                UpdateTransform(rebase: false);
                UpdateShift();
            };
        }

        private static Affine3 Moved(Vec3 by) => Affine3.Identity with { T = by };

        private Vec3 OnPart() => ShownOnPart(Transform.Apply(Position) + Shift);

        private void StandAt(Vec3 onPart)
        {
            if (Moves.Count > 0) // before the first move the tool is not anywhere known yet
                Position = ToProgram(PartAsShown(onPart) - Shift);
        }
    }
}
