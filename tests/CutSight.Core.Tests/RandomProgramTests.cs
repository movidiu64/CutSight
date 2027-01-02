using System.Globalization;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;
using static CutSight.Core.Tests.RandomParts;

namespace CutSight.Core.Tests;

/// <summary>
/// Parts made up at random, written for every control in the words of its manual. The moves are worked out here from the part
/// and not by CutSight, so that a control read wrong, or in another way than the others, is seen. A part that fails is named
/// with its number and its program.
/// </summary>
public partial class RandomProgramTests
{
    private const int Parts = 40;

    /// <summary>The numbers in the programs have 4 digits, which a frame may double.</summary>
    private const double Near = 0.0008;

    /// <summary>The centre of an arc that is given by R moves more than its ends when they are rounded.</summary>
    private const double NearCenter = 0.02;

    /// <summary>One thing the tool has to do: a move, or a hole with the height the tool comes over it at and the one it leaves from.</summary>
    private sealed record Expected(MoveKind Kind, P2 To, double Z, P2? Center = null, double Feed = 0, double? Over = null, double? After = null);

    [Theory]
    [InlineData("fanuc")]
    [InlineData("haas")]
    [InlineData("linuxcnc")]
    [InlineData("philips-432")]
    [InlineData("heidenhain-iso")]
    [InlineData("heidenhain-iso", true)]
    public void Milled_part_is_what_the_program_says(string control, bool klartext = false)
    {
        for (int number = 0; number < Parts; number++)
        {
            var random = new RandomParts(number);
            string? order = OrderOf(control);
            var steps = random.Mill(frames: control != "linuxcnc", corners: control is not ("linuxcnc" or "philips-432"), order, centers: control == "fanuc");
            string program = WriterOf(control, klartext).Write(steps, random.Radius);
            var path = Run(program, control);
            string? wrong = WrongMessage(path)
                ?? WrongMove(path.ProgrammedMoves, Moves(steps, scalesHeight: control != "philips-432"))
                ?? WrongContour(path.Moves, steps, control == "philips-432");
            Assert.True(wrong is null, $"Part {number}, {control}: {wrong}\n\n{program}");
        }
    }

    /// <summary>
    /// Closed contours cut with the wire, in one or two passes, upright or leaning to one side. Beside each side of the contour the
    /// wire is as far as its offset on the plane that holds the size, and by the lean further to one side on the other face.
    /// </summary>
    [Theory]
    [InlineData("sodick-wire")]
    [InlineData("fanuc-wire")]
    [InlineData("charmilles-wire")]
    public void Wire_is_beside_the_contour_on_both_faces(string control)
    {
        for (int number = 0; number < Parts; number++)
        {
            var part = WirePart.Random(number, control == "charmilles-wire");
            string program = control switch { "sodick-wire" => part.Sodick(), "fanuc-wire" => part.Fanuc(), _ => part.Charmilles() };
            var path = Run(program, control);
            string? wrong = WrongMessage(path) ?? part.Wrong(path);
            Assert.True(wrong is null, $"Part {number}, {control}: {wrong}\n\n{program}");
        }
    }

    /// <summary>Two shapes, one on each face, in the ways the controls have. Both paths of the wire are beside their own shape.</summary>
    [Theory]
    [InlineData("sodick-wire", WireShapes.Way.SodickBoth)]
    [InlineData("sodick-wire", WireShapes.Way.SodickUV)]
    [InlineData("fanuc-wire", WireShapes.Way.Fanuc)]
    [InlineData("charmilles-wire", WireShapes.Way.CharmillesUV)]
    [InlineData("charmilles-wire", WireShapes.Way.CharmillesTwist)]
    internal void Wire_is_beside_both_shapes(string control, WireShapes.Way way)
    {
        for (int number = 0; number < Parts; number++)
        {
            var part = WireShapes.Random(number, way);
            var path = Run(part.Program, control);
            string? wrong = WrongMessage(path) ?? part.Wrong(path);
            Assert.True(wrong is null, $"Part {number}, {control}: {wrong}\n\n{part.Program}");
        }
    }

    private static PartWriter WriterOf(string control, bool klartext) => control switch
    {
        "fanuc" => new FanucWriter(),
        "haas" => new HaasWriter(),
        "linuxcnc" => new LinuxCncWriter(),
        "philips-432" => new PhilipsWriter(),
        _ => klartext ? new KlartextWriter() : new HeidenhainIsoWriter(),
    };

    /// <summary>
    /// How the control puts mirror, scale and rotation together. Fanuc: a mirror turns the rotation round (B-64604EN §15.1).
    /// Philips: scale and mirror, then the rotation (9.6.3). Heidenhain: as they are programmed.
    /// </summary>
    private static string? OrderOf(string control) =>
        control switch { "linuxcnc" => null, "philips-432" => "DTSM", "heidenhain-iso" => "*", _ => "DMTS" };

    private static Toolpath Run(string program, string control)
    {
        var (dialect, machine) = ControlCatalog.All[control];
        return Interpreter.Run(program, new InterpreterOptions { Dialect = dialect, Machine = machine });
    }

    private static string? WrongMessage(Toolpath path) =>
        path.Diagnostics.FirstOrDefault(d => d.Severity != DiagnosticSeverity.Info) is { } d ? $"line {d.Line + 1}: {d.Message}" : null;

    /// <summary>The moves of a part without compensation, those of a contour too.</summary>
    private static List<Expected> Moves(IEnumerable<Step> steps, bool scalesHeight)
    {
        var moves = new List<Expected>();
        var frame = Placement.None;
        P2 at = default;
        double z = 50;

        double Height(double v) => scalesHeight ? v * frame.Scale : v;
        void Go(MoveKind kind, P2 to, double height, double feed = 0) =>
            moves.Add(new Expected(kind, frame.Of(at = to), Height(z = height), Feed: feed));
        void Turn(P2 to, double height, P2 center, bool ccw, double feed) => moves.Add(new Expected(
            ccw != frame.SwapsSides ? MoveKind.ArcCounterClockwise : MoveKind.ArcClockwise, frame.Of(at = to), Height(z = height), frame.Of(center), feed));

        var list = steps.ToList();
        for (int i = 0; i < list.Count; i++)
        {
            switch (list[i])
            {
                case Step.RapidZ s:
                    Go(MoveKind.Rapid, at, s.Z);
                    break;
                case Step.RapidXY s:
                    Go(MoveKind.Rapid, s.To, z);
                    break;
                case Step.Line s:
                    Go(MoveKind.Linear, s.To, s.Z ?? z, s.Feed);
                    break;
                case Step.Increment s:
                    Go(MoveKind.Linear, s.To, z, s.Feed);
                    break;
                case Step.Arc s:
                    Turn(s.To, s.Z ?? z, s.Center, s.Ccw, s.Feed);
                    break;
                case Step.Corner s:
                    var next = list[i + 1] is Step.Corner c ? c.To : ((Step.Line)list[i + 1]).To;
                    var (back, on) = ((moves.Count > 0 ? at : s.To) - s.To, next - s.To);
                    // The corner before this one has moved the start along the same line, so the direction stays.
                    (back, on) = (back.Normalized, on.Normalized);
                    double half = Math.Acos(back.X * on.X + back.Y * on.Y) / 2;
                    double cut = s.Round ? s.Size / Math.Tan(half) : s.Size;
                    Go(MoveKind.Linear, s.To + back * cut, z, s.Feed);
                    if (s.Round)
                        Turn(s.To + on * cut, z, s.To + (back + on).Normalized * (s.Size / Math.Sin(half)), back.X * on.Y - back.Y * on.X < 0, s.Feed);
                    else
                        Go(MoveKind.Linear, s.To + on * cut, z, s.Feed);
                    break;
                case Step.Frame s:
                    frame = s.At;
                    break;
                case Step.Contour s:
                    Go(MoveKind.Rapid, s.Shape.Before, 50);
                    Go(MoveKind.Rapid, at, s.Z);
                    Go(MoveKind.Linear, s.Shape.Sides[0].From, z, s.Feed);
                    foreach (var side in s.Shape.Sides)
                    {
                        if (side.Center is { } center)
                            Turn(side.To, z, center, side.Ccw, s.Feed);
                        else
                            Go(MoveKind.Linear, side.To, z, s.Feed);
                    }
                    Go(MoveKind.Linear, s.Shape.After, z, s.Feed);
                    Go(MoveKind.Rapid, at, 50);
                    break;
                case Step.Holes s:
                    double between = Height(s.HighBetween ? 50 : 2);
                    for (int k = 0; k < s.At.Count; k++)
                    {
                        // The first one is reached at the height from before, which a new scale does not move.
                        moves.Add(new Expected(MoveKind.Linear, frame.Of(at = s.At[k]), Height(s.Depth), Feed: s.Feed, Over: k == 0 ? null : between, After: between));
                    }
                    Go(MoveKind.Rapid, at, 50);
                    break;
                case Step.Repeat s:
                    for (int k = 0; k < s.Times; k++)
                        foreach (var by in s.By)
                            Go(MoveKind.Linear, at + by, z, s.Feed);
                    break;
                case Step.Loop s:
                    for (int k = 0; k < s.Count; k++)
                    {
                        var (sin, cos) = Math.SinCos(k * s.Angle * Math.PI / 180);
                        Go(MoveKind.Linear, s.Center + new P2(cos, sin) * s.Radius, z, s.Feed);
                    }
                    break;
            }
        }
        return moves;
    }

    /// <summary>The first programmed move that is not the expected one. Rapids are compared by where they end, holes by what they cut.</summary>
    private static string? WrongMove(IEnumerable<Move> path, List<Expected> expected)
    {
        var moves = path.Where(m => m.IsArc || m.Start != m.End).ToList();
        int i = 0;
        static bool At(Vec3 p, P2 to) => Math.Abs(p.X - to.X) < Near && Math.Abs(p.Y - to.Y) < Near;
        string Got() => i < moves.Count ? Export.MoveList.Text(moves[i]) : "nothing";

        for (int k = 0; k < expected.Count; k++)
        {
            var e = expected[k];
            if (e.After is { } after)
            {
                if (Hole(e, after) is { } wrong)
                    return $"hole {Text(e)}: {wrong}";
                continue;
            }
            if (e.Kind == MoveKind.Rapid)
            {
                if (k + 1 < expected.Count && (expected[k + 1].Kind == MoveKind.Rapid || expected[k + 1].After is not null))
                    continue;
                while (i < moves.Count && moves[i].IsRapid)
                    i++;
                if (i == 0 || !At(moves[i - 1].End, e.To) || Math.Abs(moves[i - 1].End.Z - e.Z) > Near)
                    return $"expected {Text(e)}, not {(i == 0 ? "nothing" : Export.MoveList.Text(moves[i - 1]))}";
                continue;
            }
            if (i < moves.Count && moves[i].Kind == e.Kind && At(moves[i].End, e.To) && Math.Abs(moves[i].End.Z - e.Z) < Near && Math.Abs(moves[i].Feed - e.Feed) < 0.01
                && (e.Center is not { } c || Math.Abs(moves[i].Center.X - c.X) < NearCenter && Math.Abs(moves[i].Center.Y - c.Y) < NearCenter))
                i++;
            else
                return $"expected {Text(e)}, not {Got()}";
        }
        return i < moves.Count ? $"more than expected: {Got()}" : null;

        string? Hole(Expected e, double after)
        {
            double over = double.MinValue;
            while (i < moves.Count && moves[i].IsRapid && !(At(moves[i].Start, e.To) && At(moves[i].End, e.To)))
            {
                over = Math.Max(moves[i].Start.Z, moves[i].End.Z);
                i++;
            }
            if (e.Over is { } wanted && Math.Abs(over - wanted) > Near)
                return $"the tool comes at Z{over:0.###}, not Z{wanted:0.###}";
            double cut = double.MaxValue;
            for (; i < moves.Count; i++)
            {
                var m = moves[i];
                if (!At(m.Start, e.To) || !At(m.End, e.To))
                    return $"leaves it with {Got()}";
                if (m.IsRapid && m.End.Z < Math.Min(cut, 0) - Near)
                    return $"a rapid into the material: {Got()}";
                if (!m.IsRapid && m.End.Z < m.Start.Z)
                {
                    cut = Math.Min(cut, m.End.Z);
                    if (Math.Abs(m.Feed - e.Feed) > 0.01)
                        return $"another feed: {Got()}";
                }
                if (Math.Abs(cut - e.Z) < Near && Math.Abs(m.End.Z - after) < Near)
                {
                    i++;
                    return null;
                }
            }
            return $"cut to Z{cut:0.###}, and not left at Z{after:0.###}";
        }
    }

    private static string Text(Expected e) => string.Create(CultureInfo.InvariantCulture,
        $"{e.Kind} to ({e.To.X:0.####}, {e.To.Y:0.####}, {e.Z:0.####}){(e.Center is { } c ? $" centre ({c.X:0.####}, {c.Y:0.####})" : "")} F{e.Feed}");

    /// <summary>
    /// The tool centre round each contour is as far from it as the cutter radius, never nearer and never further, on the right
    /// side of every side.
    /// </summary>
    private static string? WrongContour(IEnumerable<Move> path, IEnumerable<Step> steps, bool philips = false)
    {
        var frame = Placement.None;
        var cuts = Compensated(path);
        int n = 0;
        foreach (var step in steps)
        {
            if (step is Step.Frame f)
                frame = f.At;
            if (step is not Step.Contour { Shape: var shape })
                continue;
            if (n >= cuts.Count)
                return $"contour {n + 1} has no compensation";
            var sides = shape.Sides.Select(s => s.Placed(frame)).ToList();
            var cut = cuts[n++];
            // The way in ends beside the first side, or before its corner on LinuxCNC; from there on nothing may be nearer.
            foreach (var m in cut.Skip(1))
            {
                for (int i = 0; i <= 8; i++)
                {
                    var p = On(m, i / 8.0);
                    double distance = sides.Min(s => Distance(p, s));
                    // LinuxCNC joins directions that differ by less than 0.05 without a corner: 1 - cos(0.05) of the radius.
                    // Philips goes on to where the offsets of a corner meet: further from the corner, never nearer.
                    bool beyond = philips && distance <= 2 * shape.Radius && sides.Exists(s => Math.Min((p - s.From).Length, (p - s.To).Length) < distance + 1e-6);
                    if (distance < shape.Radius * 0.9987 - 0.001 || (distance > shape.Radius + 0.001 && !beyond))
                        return $"contour {n}: {distance:0.####} away, not {shape.Radius}: {Export.MoveList.Text(m)}";
                }
            }
            if (Beside(cut, sides, shape.Left != frame.SwapsSides ? shape.Radius : -shape.Radius, 0.003) is { } missing)
                return $"contour {n}: {missing}";
        }
        return n == cuts.Count ? null : "more compensated moves than contours";
    }

    /// <summary>The runs of moves with compensation.</summary>
    internal static List<List<Move>> Compensated(IEnumerable<Move> moves)
    {
        var runs = new List<List<Move>>();
        bool on = false;
        foreach (var m in moves)
        {
            if (m.Compensation == CutterCompensation.Off)
            {
                on = false;
                continue;
            }
            if (!on)
                runs.Add([]);
            on = true;
            runs[^1].Add(m);
        }
        return runs;
    }

    /// <summary>A side whose middle, moved to the left by the offset, is not on the path; null when all are.</summary>
    internal static string? Beside(IReadOnlyList<Move> path, IReadOnlyList<Side> sides, double offset, double tolerance)
    {
        foreach (var side in sides)
        {
            var (point, left) = side.Middle;
            var wanted = point + left * offset;
            if (sides.Any(s => Distance(wanted, s) < Math.Abs(offset) - tolerance / 2))
                continue; // the next side is too near for the tool to come here
            double away = path.Min(m => Distance(wanted, new Side(Flat(m.Start), Flat(m.End), m.IsArc ? Flat(m.Center) : null, m.Kind == MoveKind.ArcCounterClockwise)));
            if (away > tolerance)
                return $"the path is {away:0.####} away from ({wanted.X:0.###}, {wanted.Y:0.###}), beside the side to ({side.To.X:0.###}, {side.To.Y:0.###})";
        }
        return null;
    }

    private static P2 Flat(Vec3 p) => new(p.X, p.Y);

    private static P2 On(Move m, double part)
    {
        if (!m.IsArc)
            return Flat(m.Start) + (Flat(m.End) - Flat(m.Start)) * part;
        var (center, arm) = (Flat(m.Center), Flat(m.Start) - Flat(m.Center));
        double angle = Math.Atan2(arm.Y, arm.X) + part * ArcMath.Sweep(m); // as it is cut: a full circle when it ends where it starts
        return center + new P2(Math.Cos(angle), Math.Sin(angle)) * arm.Length;
    }

    internal static P2 On(Side s, double part)
    {
        if (s.Center is not { } center)
            return s.From + (s.To - s.From) * part;
        var arm = s.From - center;
        double angle = Math.Atan2(arm.Y, arm.X) + part * Sweep(arm, s.To - center, s.Ccw);
        return center + new P2(Math.Cos(angle), Math.Sin(angle)) * arm.Length;
    }

    private static double Sweep(P2 from, P2 to, bool ccw)
    {
        double angle = Math.Atan2(from.X * to.Y - from.Y * to.X, from.X * to.X + from.Y * to.Y);
        return ccw ? (angle < 0 ? angle + 2 * Math.PI : angle) : angle > 0 ? angle - 2 * Math.PI : angle;
    }

    internal static double Distance(P2 p, Side s)
    {
        double ends = Math.Min((p - s.From).Length, (p - s.To).Length);
        if (s.Center is { } c)
        {
            double part = Sweep(s.From - c, p - c, s.Ccw) / Sweep(s.From - c, s.To - c, s.Ccw);
            return part <= 1 ? Math.Abs((p - c).Length - (s.From - c).Length) : ends;
        }
        var along = s.To - s.From;
        double length = along.Length;
        if (length < 1e-9)
            return ends;
        double t = ((p - s.From).X * along.X + (p - s.From).Y * along.Y) / (length * length);
        return t is < 0 or > 1 ? ends : (p - (s.From + along * t)).Length;
    }
}
