using CutSight.Core.Geometry;
using static CutSight.Core.Tests.RandomParts;

namespace CutSight.Core.Tests;

/// <summary>Writes a random part as a program for one control, in the words of its manual.</summary>
internal abstract class PartWriter
{
    protected List<string> Lines { get; } = [];

    /// <summary>The blocks of the subprograms, written where the control has them.</summary>
    protected List<List<string>> Subprograms { get; } = [];

    protected double Radius { get; private set; }

    /// <summary>Counts the loops, for labels that differ.</summary>
    protected int Loops { get; private set; }

    /// <summary>The height the last block left the tool at.</summary>
    protected double Height { get; private set; }

    public string Write(IEnumerable<Step> steps, double radius)
    {
        Radius = radius;
        Begin();
        foreach (var step in steps)
        {
            switch (step)
            {
                case Step.RapidZ s: Rapid($"Z{V(s.Z)}"); Height = s.Z; break;
                case Step.RapidXY s: Rapid(XY(s.To)); break;
                case Step.Line s: Feed(XY(s.To) + (s.Z is { } z ? $" Z{V(z)}" : ""), s.Feed); Height = s.Z ?? Height; break;
                case Step.Increment s: Increment(s); break;
                case Step.Arc s: Arc(s); Height = s.Z ?? Height; break;
                case Step.Corner s: Corner(s); break;
                case Step.Frame s: Frame(s.At); break;
                case Step.Contour s: Contour(s); break;
                case Step.Holes s: Holes(s); Height = 50; break;
                case Step.Repeat s: Subprograms.Add([.. s.By.Select(p => Increment(p, s.Feed))]); Call(Subprograms.Count, s.Times); break;
                case Step.Pocket s: Pocket(s); break;
                case Step.Region s: Region(s); break;
                case Step.Tilt s: Tilt(s.Plane); break;
                case Step.Loop s: Loops++; Loop(s); break;
            }
        }
        End();
        return string.Join("\n", Lines);
    }

    protected virtual string V(double v) => N(v);
    protected string XY(P2 p) => $"X{V(p.X)} Y{V(p.Y)}";
    protected void Add(params string[] lines) => Lines.AddRange(lines);

    protected abstract void Begin();
    protected abstract void End();
    protected abstract void Rapid(string to);
    protected abstract void Feed(string to, double feed);
    protected abstract string Increment(P2 by, double feed);
    protected virtual void Increment(Step.Increment s) => Add(Increment(s.By, s.Feed));
    protected abstract void Arc(Step.Arc s);
    protected virtual void Corner(Step.Corner s) => throw new NotSupportedException();
    protected abstract void Frame(Placement at);
    protected abstract void Contour(Step.Contour s);
    protected abstract void Holes(Step.Holes s);
    protected abstract void Call(int subprogram, int times);
    protected abstract void Loop(Step.Loop s);
    protected virtual void Pocket(Step.Pocket s) => throw new NotSupportedException();
    protected virtual void Region(Step.Region s) => throw new NotSupportedException();
    protected virtual void Tilt(ProgrammedPlane? plane) => throw new NotSupportedException();

    /// <summary>The outline goes round counter-clockwise.</summary>
    protected static bool IsCounterClockwise(Outline shape) =>
        shape.Sides.Sum(s => s.From.X * s.To.Y - s.From.Y * s.To.X) > 0;
}

/// <summary>Fanuc; Haas and LinuxCNC change what they have otherwise.</summary>
internal class FanucWriter : PartWriter
{
    private Placement _frame = Placement.None;

    protected override void Begin() => Add("%", "O1000", "G21", "G17 G90 G40 G49 G80", $"T1 M6 (D{N(Radius * 2)} END MILL)", "G54 S1000 M3", "G43 H1", "G0 Z50.");

    protected override void End()
    {
        Add("M30");
        for (int i = 0; i < Subprograms.Count; i++)
            Add([$"O{2001 + i}", "G91", .. Subprograms[i], "G90", "M99"]);
        Add("%");
    }

    protected override void Rapid(string to) => Add($"G0 {to}");
    protected override void Feed(string to, double feed) => Add($"G1 {to} F{N(feed)}");
    protected override string Increment(P2 by, double feed) => $"G1 {XY(by)} F{N(feed)}";
    protected override void Increment(Step.Increment s) => Add($"G91 {Increment(s.By, s.Feed)}", "G90");

    protected override void Arc(Step.Arc s) => Add(
        $"{(s.Ccw ? "G3" : "G2")} {XY(s.To)}{(s.Z is { } z ? $" Z{N(z)}" : "")} {(s.Radius is { } r ? $"R{N(r)}" : Center(s.From, s.Center))} F{N(s.Feed)}");

    protected virtual string Center(P2 from, P2 center) => $"I{N(center.X - from.X)} J{N(center.Y - from.Y)}";

    protected override void Corner(Step.Corner s) => Add($"G1 {XY(s.To)} ,{(s.Round ? "R" : "C")}{N(s.Size)} F{N(s.Feed)}");

    protected override void Frame(Placement at)
    {
        if (_frame.Turn != 0)
            Add("G69");
        if (_frame.Scale != 1)
            Add("G50");
        if (_frame.MirrorX || _frame.MirrorY)
            Mirror(_frame, on: false);
        Add($"G52 {XY(at.Shift)}");
        if (at.MirrorX || at.MirrorY)
            Mirror(at, on: true);
        if (at.Scale != 1)
            Add($"G51 {XY(at.ScaleAbout)} Z0. P{Factor(at.Scale)}");
        if (at.Turn != 0)
            Add($"G68 {XY(at.TurnAbout)} R{N(at.Turn)}");
        _frame = at;
    }

    protected virtual string Factor(double scale) => $"{scale * 1000:0}"; // no point: alarm PS0007

    protected virtual void Mirror(Placement at, bool on) =>
        Add((on ? "G51.1" : "G50.1") + (at.MirrorX ? $" X{N(at.MirrorAbout.X)}" : "") + (at.MirrorY ? $" Y{N(at.MirrorAbout.Y)}" : ""));

    protected virtual string Compensation(Outline shape)
    {
        Add($"G10 L12 P1 R{N(shape.Radius)}");
        return shape.Left ? "G41 D1" : "G42 D1";
    }

    protected override void Contour(Step.Contour s)
    {
        var sides = s.Shape.Sides;
        Add($"G0 {XY(s.Shape.Before)}", $"G0 Z{N(s.Z)}");
        string on = Compensation(s.Shape);
        Approach(on, $"{XY(sides[0].From)} F{N(s.Feed)}");
        foreach (var side in sides)
            Add(side.Center is { } c ? $"{(side.Ccw ? "G3" : "G2")} {XY(side.To)} {ArcOf(side, c)}" : $"G1 {XY(side.To)}");
        Approach("G40", XY(s.Shape.After));
        Add("G0 Z50.");
    }

    protected override void Tilt(ProgrammedPlane? plane) => Add(plane is { } p
        ? [$"G68.2 X{N(p.Origin.X)} Y{N(p.Origin.Y)} Z{N(p.Origin.Z)} I{N(p.A)} J{N(p.B)} K{N(p.C)}", "G53.1"]
        : ["G69"]);

    protected virtual void Approach(string compensation, string to) => Add($"{compensation} G1 {to}");
    protected virtual string ArcOf(Side side, P2 center) => $"R{N((side.From - center).Length)}";

    protected override void Holes(Step.Holes s)
    {
        string cycle = s.Peck is { } q ? $"G83 Q{N(q)}" : "G81";
        Add($"{(s.HighBetween ? "G98" : "G99")} {cycle} {XY(s.At[0])} Z{N(s.Depth)} R2. F{N(s.Feed)}");
        Add([.. s.At.Skip(1).Select(XY), "G80", "G0 Z50."]);
    }

    protected override void Call(int subprogram, int times) => Add($"M98 P{2000 + subprogram} L{times}");

    /// <summary>The point of a loop, by the counter #1.</summary>
    protected static string PointOf(Step.Loop s) =>
        $"X[{N(s.Center.X)} + {N(s.Radius)} * COS[#1 * {N(s.Angle)}]] Y[{N(s.Center.Y)} + SIN[#1 * {N(s.Angle)}] * {N(s.Radius)}]";

    protected override void Loop(Step.Loop s) =>
        Add("#1 = 0", $"WHILE [#1 LT {s.Count}] DO1", $"G1 {PointOf(s)} F{N(s.Feed)}", "#1 = #1 + 1", "END1");
}

internal sealed class HaasWriter : FanucWriter
{
    protected override string Factor(double scale) => N(scale);

    protected override void Mirror(Placement at, bool on) =>
        Add((on ? "G101" : "G100") + (at.MirrorX ? " X0." : "") + (at.MirrorY ? " Y0." : ""));

    private readonly List<string> _outlines = [];

    protected override void End()
    {
        base.End();
        Lines.InsertRange(Lines.Count - 1, _outlines);
    }

    /// <summary>A circle with G12 / G13, in passes with L or with one block for each depth; the others with G150.</summary>
    protected override void Region(Step.Region s) => General(s.Inside, s.Shape.Sides, s.Depth, s.Infeed, (s.AlongX ? "J" : "I") + N(s.Beside * Radius), s.Finish, s.Feed);

    private void General(P2 start, IReadOnlyList<Side> outline, double depth, double infeed, string step, double finish, double feed)
    {
        // The cutter is inside: left of an outline that goes round counter-clockwise.
        string side = IsCounterClockwise(new Outline(outline, true, 0, default, default)) ? "G41" : "G42";
        _outlines.AddRange(["O3000", $"G1 {XY(outline[0].From)}",
            .. outline.Select(s => s.Center is { } c ? $"{(s.Ccw ? "G3" : "G2")} {XY(s.To)} R{N((s.From - c).Length)}" : $"G1 {XY(s.To)}"), "M99"]);
        Add($"G10 L12 P1 R{N(Radius)}", $"G0 {XY(start)}", "G0 Z2.",
            $"G150 P3000 Z{N(-depth)} Q{N(infeed)} R1. {step}{(finish > 0 ? $" K{N(finish)}" : "")} {side} D1 F{N(feed)}",
            $"G40 G1 {XY(start)}", "G0 Z50.");
    }

    protected override void Pocket(Step.Pocket s)
    {
        var (shape, step) = (s.Shape, N(s.Beside * Radius));
        int passes = (int)Math.Ceiling(s.Depth / s.Infeed);
        Add($"G0 {XY(shape.Center)}");
        if (shape.IsRound)
        {
            double radius = shape.Width / 2, first = 1.5 * Radius;
            string sizes = radius <= first ? $"I{N(radius)}" : $"I{N(first)} K{N(radius)} Q{step}";
            string code = $"{(s.Climb ? "G13" : "G12")} D1 {sizes} F{N(s.Feed)}";
            Add($"G10 L12 P1 R{N(Radius)}", "G0 Z2.", $"G1 Z0. F{N(s.Feed)}");
            if (s.Hold < 2)
                Add($"G91 {code} Z{N(-s.Depth / passes)} L{passes}", "G90");
            else
                Add([.. Enumerable.Range(1, passes).Select(i => $"{code} Z{N(-s.Depth * i / passes)}")]);
            Add("G0 Z50.");
            return;
        }

        // The outline from the middle of its lower side; the cutter is inside.
        double x = shape.Length / 2, y = shape.Width / 2, r = shape.Corner;
        (double X, double Y)[] corners = [(x, -y), (x, y), (-x, y), (-x, -y)];
        var outline = new List<Side>();
        var at = shape.At(0, -y);
        for (int i = 0; i < 4; i++)
        {
            var (cx, cy) = corners[s.Climb ? i : 3 - i];
            var (inX, inY) = (cx - Math.Sign(cx) * r, cy - Math.Sign(cy) * r);
            var (before, after) = (shape.At(inX, cy), shape.At(cx, inY));
            if (i % 2 == 1)
                (before, after) = (after, before);
            outline.Add(new Side(at, before, null, false));
            outline.Add(new Side(before, at = after, shape.At(inX, inY), s.Climb));
        }
        outline.Add(new Side(at, shape.At(0, -y), null, false));
        General(shape.Center, outline, s.Depth, s.Infeed, (s.Hold < 2 ? "I" : "J") + step, s.Finish, s.Feed);
    }
}

internal sealed class LinuxCncWriter : FanucWriter
{
    protected override void Begin() => Add("; LinuxCNC", "G21 G17 G90 G40 G49 G80 G54", "G10 L2 P1 X0 Y0 Z0 R0", "S1000 M3", "G0 Z50");

    protected override void End()
    {
        Add("M2");
        // Subroutines stand before their call.
        var before = Subprograms.SelectMany((lines, i) => (string[])[$"o{2001 + i} sub", "G91", .. lines, "G90", $"o{2001 + i} endsub"]);
        Lines.InsertRange(1, before.ToList());
    }

    protected override void Frame(Placement at) => Add($"G10 L2 P1 {XY(at.Shift)} R{N(at.Turn)}");

    protected override string Compensation(Outline shape) => $"{(shape.Left ? "G41.1" : "G42.1")} D{N(shape.Radius * 2)}";

    protected override void Call(int subprogram, int times) =>
        Add($"o{3000 + subprogram} repeat [{times}]", $"o{2000 + subprogram} call", $"o{3000 + subprogram} endrepeat");

    protected override void Loop(Step.Loop s) => Add("#1 = 0", $"o{100 + Loops} while [#1 LT {s.Count}]", $"G1 {PointOf(s)} F{N(s.Feed)}",
        "#1 = [#1 + 1]", $"o{100 + Loops} endwhile");
}

/// <summary>Philips 432: one G-code in a block, arc centres absolute.</summary>
internal sealed class PhilipsWriter : FanucWriter
{
    private bool _scaled;

    protected override void Begin() => Add("%PM9001", "N9001", "N1 G17 T1 M6", $"(T1 MILL D:{N(Radius * 2)})", "N2 G90", "N3 S1000 M3", "N4 G0 Z50.");
    protected override void End() => Add("N9000 M30");
    protected override void Increment(Step.Increment s) => Add("G91", Increment(s.By, s.Feed), "G90");
    protected override string Center(P2 from, P2 center) => $"I{N(center.X)} J{N(center.Y)}";
    protected override string ArcOf(Side side, P2 center) => Center(side.From, center);
    protected override string Compensation(Outline shape) => shape.Left ? "G41" : "G42";
    protected override void Approach(string compensation, string to) => Add(compensation, $"G1 {to}");

    protected override void Arc(Step.Arc s) => base.Arc(s with { Radius = s.Radius > 0 ? s.Radius : null });

    protected override void Frame(Placement at)
    {
        if (_scaled)
            Add("G72");
        Add($"G93 {XY(at.Shift)} B4={N(at.Turn)}");
        if (at.MirrorX || at.MirrorY)
            Add("G73" + (at.MirrorX ? " X-1" : "") + (at.MirrorY ? " Y-1" : ""));
        if (at.Scale != 1)
            Add($"G73 A4={N(at.Scale)}");
        _scaled = at.MirrorX || at.MirrorY || at.Scale != 1;
    }

    protected override void Holes(Step.Holes s)
    {
        Add($"{(s.Peck is { } k ? $"G83 K{N(k)} I0 J0" : "G81")} Y2. Z{N(s.Depth)} F{N(s.Feed)}{(s.HighBetween ? " B48." : "")}");
        Add([.. s.At.Select(p => $"G79 {XY(p)} Z0."), "G0 Z50."]);
    }

    /// <summary>G87, G88 and G89 have no finishing cut. A groove is taken at one of its round centres.</summary>
    protected override void Pocket(Step.Pocket s)
    {
        var shape = s.Shape;
        string rest = $"Z{N(-s.Depth)} B2 K{N(s.Infeed)} I{N(s.Beside * 50)}{(s.Climb ? "" : " J-1")} F{N(s.Feed)}";
        var at = shape.Center;
        if (shape.IsRound)
        {
            Add($"G89 R{N(shape.Width / 2)} {rest}");
        }
        else if (shape.IsSlot)
        {
            // The longer one of X and Y is the direction, its sign the side; here along X or along Y with a turn less.
            int side = s.Hold % 2 == 0 ? 1 : -1;
            Add($"G88 {(s.Hold < 2 ? $"X{N(side * shape.Length)} Y{N(shape.Width)}" : $"X{N(shape.Width)} Y{N(side * shape.Length)}")} {rest}");
            at = shape.At(-side * (shape.Length - shape.Width) / 2, 0);
        }
        else
        {
            Add($"G87 X{N(shape.Length)} Y{N(shape.Width)} R{N(shape.Corner)} {rest}");
        }
        double angle = shape.IsSlot && s.Hold >= 2 ? shape.Angle - 90 : shape.Angle;
        Add($"G79 {XY(at)} Z0.{(angle != 0 ? $" B1={N(angle)}" : "")}", "G0 Z50.");
    }

    protected override void Call(int subprogram, int times)
    {
        int first = 100 * subprogram;
        var blocks = Subprograms[subprogram - 1];
        Add(["G91", .. blocks.Select((b, i) => $"N{first + i} {b}")]);
        if (times > 1)
            Add($"G14 N1={first} N2={first + blocks.Count - 1} J{times - 1}");
        Add("G90");
    }

    protected override void Loop(Step.Loop s) => Add("E1=0",
        $"N{5000 + Loops} G1 X={N(s.Center.X)}+{N(s.Radius)}*cos(E1*{N(s.Angle)}) Y={N(s.Center.Y)}+sin(E1*{N(s.Angle)})*{N(s.Radius)} F{N(s.Feed)}",
        "E1=E1+1", $"E3=E1<{s.Count}", $"G29 E3 K0 N={5000 + Loops}");
}

/// <summary>Heidenhain in ISO.</summary>
internal class HeidenhainIsoWriter : PartWriter
{
    protected override string V(double v) => Math.Round(v, 4) < 0 ? N(v) : "+" + N(Math.Abs(v));

    protected virtual string Q(IEnumerable<(int Number, double Value)> values) => string.Join(" ", values.Select(q => $"Q{q.Number}={V(q.Value)}"));

    /// <summary>A helix has its angle, from the start.</summary>
    protected string Sweep(Step.Arc s)
    {
        double angle = Math.Atan2(s.To.Y - s.Center.Y, s.To.X - s.Center.X) - Math.Atan2(s.From.Y - s.Center.Y, s.From.X - s.Center.X);
        angle = (angle * 180 / Math.PI + 720) % 360;
        return V(s.Ccw ? angle : angle - 360);
    }

    /// <summary>Cycle 200 with one infeed or several.</summary>
    protected static (int, double)[] Drilling(Step.Holes s) =>
        [(200, 2), (201, s.Depth), (206, s.Feed), (202, s.Peck ?? 50), (210, 0), (203, 0), (204, s.HighBetween ? 50 : 2), (211, 0)];

    protected override void Begin() => Add("%PART G71 *", $"G99 T1 L+0 R{V(Radius)} *", "T1 G17 S1000 *", "G00 G40 G90 Z+50 M3 *");

    protected override void End()
    {
        Add("G00 G40 G90 M30 *");
        for (int i = 0; i < Subprograms.Count; i++)
            Add([$"G98 L{i + 1} *", .. Subprograms[i], "G90 *", "G98 L0 *"]);
        Add([.. ContourLabels(i => $"G98 L{i} *", "G98 L0 *")]);
        Add("N99999999 %PART G71 *");
    }

    protected override void Rapid(string to) => Add($"G00 G40 G90 {to} *");
    protected override void Feed(string to, double feed) => Add($"G01 {to} F{feed} *");
    protected override string Increment(P2 by, double feed) => $"G01 G91 {XY(by)} F{feed} *";
    protected override void Increment(Step.Increment s) => Add(Increment(s.By, s.Feed), "G90 *");

    protected override void Arc(Step.Arc s)
    {
        string g = s.Ccw ? "G03" : "G02";
        if (s.Radius is { } r)
            Add($"{g} {XY(s.To)} R{V(r)} F{s.Feed} *");
        else if (s.Z is { } z)
            Add($"I{V(s.Center.X)} J{V(s.Center.Y)} *", $"{(s.Ccw ? "G13" : "G12")} G91 H{Sweep(s)} Z{V(z - s.FromZ)} F{s.Feed} *", "G90 *");
        else
            Add($"I{V(s.Center.X)} J{V(s.Center.Y)} *", $"{g} {XY(s.To)} F{s.Feed} *");
    }

    protected override void Corner(Step.Corner s) => Add($"G01 {XY(s.To)} F{s.Feed} *", $"{(s.Round ? "G25" : "G24")} R{N(s.Size)} *");

    protected override void Frame(Placement at)
    {
        string axes = (at.MirrorX ? " X" : "") + (at.MirrorY ? " Y" : "");
        Add("G28 *", "G72 F1 *", "G73 G90 H+0 *", "G54 G90 X+0 Y+0 *");
        foreach (char part in at.Order)
        {
            if (part == 'D' && at.Shift != default)
                Add($"G54 G90 {XY(at.Shift)} *");
            if (part == 'T' && at.Turn != 0)
                Add($"G73 G90 H{V(at.Turn)} *");
            if (part == 'M' && axes != "")
                Add($"G28{axes} *");
            if (part == 'S' && at.Scale != 1)
                Add($"G72 F{N(at.Scale)} *");
        }
    }

    private static string Fine(double v) => Math.Round(v, 9).ToString("+0.0########;-0.0########", System.Globalization.CultureInfo.InvariantCulture);
    private static string Fine(string name, Vec3 v) => $"{name}X{Fine(v.X)} {name}Y{Fine(v.Y)} {name}Z{Fine(v.Z)}";

    protected override void Tilt(ProgrammedPlane? plane)
    {
        if (plane is not { } p)
        {
            Block("PLANE RESET STAY");
            return;
        }
        var (x, y, z) = p.Axes;
        if (p.Kind == TiltKind.Cycle19)
            Cycle19(p);
        else
            Block("PLANE " + p.Kind switch
            {
                TiltKind.Euler => $"EULER EULPR{V(p.A)} EULNU{V(p.B)} EULROT{V(p.C)}",
                TiltKind.Vector => $"VECTOR {Fine("B", x)} {Fine("N", z)}",
                TiltKind.Points => $"POINTS {Fine("P1", z * 5)} {Fine("P2", z * 5 + x * 20)} {Fine("P3", z * 5 + y * 30 - x * 4)}",
                _ => $"{(p.Kind == TiltKind.Relative ? "RELATIV" : "SPATIAL")} SPA{V(p.A)} SPB{V(p.B)} SPC{V(p.C)}",
            } + " STAY");
    }

    protected virtual void Block(string text) => Add(text + " *");
    protected virtual void Cycle19(ProgrammedPlane p) => Add($"G80 A{V(p.A)} B{V(p.B)} C{V(p.C)} *");

    protected override void Contour(Step.Contour s)
    {
        var sides = s.Shape.Sides;
        Rapid(XY(s.Shape.Before));
        Rapid($"Z{V(s.Z)}");
        Add(CompensatedLine(s.Shape.Left, sides[0].From, s.Feed));
        Add([.. sides.Select(SideOf)]);
        Add($"G01 G40 {XY(s.Shape.After)} *");
        Rapid("Z+50");
    }

    protected override void Holes(Step.Holes s)
    {
        Add($"G200 DRILLING {Q(Drilling(s))} *");
        Add([.. s.At.Select(p => $"G00 G40 G90 {XY(p)} M99 *")]);
        Rapid("Z+50");
    }

    /// <summary>The cycles 251 to 253 for pockets and 256 / 257 for studs, called where they take the shape.</summary>
    protected override void Pocket(Step.Pocket s)
    {
        var shape = s.Shape;
        double x = shape.Length / 2, y = shape.Width / 2;
        int hold = shape.IsRound ? 0 : s.Hold;
        var at = hold == 0 ? shape.Center : shape.IsSlot
            ? shape.At(new[] { -x, -x + y, x - y, x }[hold - 1], 0)
            : hold switch { 1 => shape.At(-x, -y), 2 => shape.At(x, -y), 3 => shape.At(x, y), _ => shape.At(-x, y) };
        List<(int, double)> values =
        [
            (207, s.Feed), (351, s.Climb ? 1 : -1), (201, -s.Depth), (202, s.Infeed), (206, 150), (200, 2), (203, 0), (204, 50), (368, shape.Blank is null ? s.Finish : 0),
        ];
        if (shape.Blank is null)
            values.InsertRange(0, [(215, 0), (369, s.Finish / 2), (338, s.Infeed), (366, s.Plunge), (385, s.Feed)]);
        if (!shape.IsSlot || shape.Blank is not null)
            values.Add((370, s.Beside));
        int cycle;
        if (shape.IsRound)
        {
            cycle = shape.Blank is null ? 252 : 257;
            values.AddRange([(223, shape.Width), .. shape.Blank is { } round ? new[] { (222, round.X), (376, 0) } : []]);
        }
        else
        {
            values.AddRange([(218, shape.Length), (219, shape.Width), (367, hold)]);
            if (shape.Blank is { } blank)
                values.AddRange([(424, blank.X), (425, blank.Y), (437, 0)]);
            cycle = shape.Blank is not null ? 256 : shape.IsSlot ? 253 : 251;
            values.Add((cycle == 253 ? 374 : 224, shape.Angle));
            if (cycle != 253)
                values.Add((220, shape.Corner));
        }
        Cycle(cycle, values, at);
        Rapid("Z+50");
    }

    /// <summary>Cycles 14, 20 and 22, then 23 and 24 for what was left. The outline is a pocket and the circle an island by RL / RR and their direction.</summary>
    protected override void Region(Step.Region s)
    {
        Contours(s.Island is null ? "1" : "2");
        Definition(20, [(1, -s.Depth), (2, s.Beside), (3, s.Finish), (4, s.Finish / 2), (5, 0), (6, 2), (7, 50), (8, 0), (9, s.Climb ? 1 : -1)]);
        Definition(22, [(10, -s.Infeed), (11, 150), (12, s.Feed), (18, 0), (19, 0), (208, 5000)]);
        CallHere();
        if (s.Finish > 0)
        {
            Definition(23, [(11, 150), (12, s.Feed), (208, 5000)]);
            CallHere();
            Definition(24, [(9, s.Climb ? 1 : -1), (10, -s.Infeed), (11, 150), (12, s.Feed), (14, 0)]);
            CallHere();
        }
        Rapid("Z+50");
        var circle = Enumerable.Range(0, 2).Select(i =>
            new Side(s.Inside + new P2(i == 0 ? 1 : -1, 0) * (s.Island ?? 0), s.Inside + new P2(i == 0 ? -1 : 1, 0) * (s.Island ?? 0), s.Inside, s.Climb)).ToList();
        _contours.Add((s.Shape.Sides, IsCounterClockwise(s.Shape)));
        if (s.Island is not null)
            _contours.Add((circle, !s.Climb)); // the tool stays outside
    }

    private readonly List<(IReadOnlyList<Side> Sides, bool Left)> _contours = [];

    /// <summary>The labels with the contours of cycle 14, from 30 on.</summary>
    protected IEnumerable<string> ContourLabels(Func<int, string> label, string end) => _contours.SelectMany((contour, i) => (string[])
        [label(30 + i), CompensatedLine(contour.Left, contour.Sides[0].From, null), .. contour.Sides.Select(SideOf), end]);

    protected virtual string CompensatedLine(bool left, P2 to, double? feed) => $"G01 {(left ? "G41" : "G42")} {XY(to)}{(feed is { } f ? $" F{f}" : "")} *";
    protected virtual string SideOf(Side side) =>
        side.Center is { } c ? $"{(side.Ccw ? "G03" : "G02")} {XY(side.To)} R{V((side.From - c).Length)} *" : $"G01 {XY(side.To)} *";
    protected virtual void Contours(string count) => Add($"G37 P01 30{(count == "2" ? " P02 31" : "")} *");
    protected virtual void CallHere() => Add("G79 *");
    protected virtual void Definition(int cycle, IReadOnlyList<(int, double)> values) => Add($"G{(cycle < 100 ? 100 + cycle : cycle)} {Q(values)} *");

    protected virtual void Cycle(int number, IReadOnlyList<(int, double)> values, P2 at) =>
        Add($"G{number} {Q(values)} *", $"G00 G40 G90 {XY(at)} M99 *");

    protected override void Call(int subprogram, int times) => Add([.. Enumerable.Repeat($"L{subprogram},0 *", times)]);

    /// <summary>The point of a loop in Q2 / Q3, by the counter Q1.</summary>
    protected string[] PointOf(Step.Loop s) =>
    [
        $"Q2 = {N(s.Center.X)} + {N(s.Radius)} * COS ( Q1 * {N(s.Angle)} )",
        $"Q3 = {N(s.Center.Y)} + {N(s.Radius)} * SIN ( Q1 * {N(s.Angle)} )",
    ];

    protected override void Loop(Step.Loop s) => Add(["Q1 = 0 *", $"G98 L{50 + Loops} *", .. PointOf(s).Select(l => l + " *"),
        $"G01 X+Q2 Y+Q3 F{s.Feed} *", "Q1 = Q1 + 1 *", $"D12 P01 +Q1 P02 +{s.Count} P03 {50 + Loops} *"]);
}

/// <summary>Heidenhain Klartext.</summary>
internal sealed class KlartextWriter : HeidenhainIsoWriter
{
    protected override void Begin() => Add("BEGIN PGM PART MM", $"TOOL DEF 1 L+0 R{V(Radius)}", "TOOL CALL 1 Z S1000", "L Z+50 R0 FMAX M3");

    protected override void End()
    {
        Add("L M30");
        for (int i = 0; i < Subprograms.Count; i++)
            Add([$"LBL {i + 1}", .. Subprograms[i], "LBL 0"]);
        Add([.. ContourLabels(i => $"LBL {i}", "LBL 0")]);
        Add("END PGM PART MM");
    }

    protected override void Rapid(string to) => Add($"L {to} R0 FMAX");
    protected override void Feed(string to, double feed) => Add($"L {to} F{feed}");
    protected override string Increment(P2 by, double feed) => $"L IX{V(by.X)} IY{V(by.Y)} F{feed}";
    protected override void Increment(Step.Increment s) => Add(Increment(s.By, s.Feed));

    protected override void Arc(Step.Arc s)
    {
        string end = $"{(s.Ccw ? "DR+" : "DR-")} F{s.Feed}";
        if (s.Radius is { } r)
            Add($"CR {XY(s.To)} R{V(r)} {end}");
        else
            Add($"CC {XY(s.Center)}", s.Z is { } z ? $"CP IPA{Sweep(s)} Z{V(z)} {end}" : $"C {XY(s.To)} {end}");
    }

    protected override void Corner(Step.Corner s) => Add($"L {XY(s.To)} F{s.Feed}", $"{(s.Round ? "RND R" : "CHF ")}{N(s.Size)}");

    protected override void Frame(Placement at)
    {
        string axes = (at.MirrorX ? " X" : "") + (at.MirrorY ? " Y" : "");
        Add("CYCL DEF 8.0 MIRROR IMAGE", "CYCL DEF 8.1", "CYCL DEF 11.0 SCALING", "CYCL DEF 11.1 SCL 1", "CYCL DEF 10.0 ROTATION", "CYCL DEF 10.1 ROT+0",
            "CYCL DEF 7.0 DATUM SHIFT", "CYCL DEF 7.1 X+0", "CYCL DEF 7.2 Y+0");
        foreach (char part in at.Order)
        {
            if (part == 'D' && at.Shift != default)
                Add("CYCL DEF 7.0 DATUM SHIFT", $"CYCL DEF 7.1 X{V(at.Shift.X)}", $"CYCL DEF 7.2 Y{V(at.Shift.Y)}");
            if (part == 'T' && at.Turn != 0)
                Add("CYCL DEF 10.0 ROTATION", $"CYCL DEF 10.1 ROT{V(at.Turn)}");
            if (part == 'M' && axes != "")
                Add("CYCL DEF 8.0 MIRROR IMAGE", $"CYCL DEF 8.1{axes}");
            if (part == 'S' && at.Scale != 1)
                Add("CYCL DEF 11.0 SCALING", $"CYCL DEF 11.1 SCL {N(at.Scale)}");
        }
    }

    protected override void Contour(Step.Contour s)
    {
        var sides = s.Shape.Sides;
        Rapid(XY(s.Shape.Before));
        Rapid($"Z{V(s.Z)}");
        Add(CompensatedLine(s.Shape.Left, sides[0].From, s.Feed));
        Add([.. sides.Select(SideOf)]);
        Add($"L {XY(s.Shape.After)} R0");
        Rapid("Z+50");
    }

    protected override void Holes(Step.Holes s)
    {
        Definition(200, Drilling(s));
        Add([.. s.At.Select(p => $"L {XY(p)} R0 FMAX M99")]);
        Rapid("Z+50");
    }

    protected override void Block(string text) => Add(text);
    protected override void Cycle19(ProgrammedPlane p) => Add("CYCL DEF 19.0 WORKING PLANE", $"CYCL DEF 19.1 A{V(p.A)} B{V(p.B)} C{V(p.C)}");

    protected override string CompensatedLine(bool left, P2 to, double? feed) => $"L {XY(to)} {(left ? "RL" : "RR")}{(feed is { } f ? $" F{f}" : "")}";
    protected override string SideOf(Side side) =>
        side.Center is { } c ? $"CR {XY(side.To)} R{V((side.From - c).Length)} {(side.Ccw ? "DR+" : "DR-")}" : $"L {XY(side.To)}";
    protected override void Contours(string count) => Add("CYCL DEF 14.0 CONTOUR", $"CYCL DEF 14.1 CONTOUR LABEL 30{(count == "2" ? " /31" : "")}");
    protected override void CallHere() => Add("CYCL CALL");

    protected override void Definition(int cycle, IReadOnlyList<(int, double)> values)
    {
        Add($"CYCL DEF {cycle} CYCLE ~");
        Add([.. values.Select((q, i) => $"Q{q.Item1}={V(q.Item2)} ;VALUE{(i < values.Count - 1 ? " ~" : "")}")]);
    }

    protected override void Cycle(int number, IReadOnlyList<(int, double)> values, P2 at)
    {
        Definition(number, values);
        Add($"L {XY(at)} R0 FMAX M99");
    }

    protected override void Call(int subprogram, int times) => Add([.. Enumerable.Repeat($"CALL LBL {subprogram}", times)]);

    protected override void Loop(Step.Loop s) => Add(["FN 0: Q1 = +0", $"LBL {50 + Loops}", .. PointOf(s),
        $"L X+Q2 Y+Q3 F{s.Feed}", "FN 1: Q1 = +Q1 + +1", $"FN 10: IF +Q1 NE +{s.Count} GOTO LBL {50 + Loops}"]);
}
