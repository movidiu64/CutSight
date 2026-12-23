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
}

/// <summary>Fanuc; Haas and LinuxCNC change what they have otherwise.</summary>
internal class FanucWriter : PartWriter
{
    private Placement _frame = Placement.None;

    protected override void Begin() => Add("%", "O1000", "G21", "G17 G90 G40 G49 G80", "T1 M6", "G54 S1000 M3", "G43 H1", "G0 Z50.");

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
    protected override string V(double v) => v < 0 ? N(v) : "+" + N(v);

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

    protected override void Contour(Step.Contour s)
    {
        var sides = s.Shape.Sides;
        Rapid(XY(s.Shape.Before));
        Rapid($"Z{V(s.Z)}");
        Add($"G01 {(s.Shape.Left ? "G41" : "G42")} {XY(sides[0].From)} F{s.Feed} *");
        foreach (var side in sides)
            Add(side.Center is { } c ? $"{(side.Ccw ? "G03" : "G02")} {XY(side.To)} R{V((side.From - c).Length)} *" : $"G01 {XY(side.To)} *");
        Add($"G01 G40 {XY(s.Shape.After)} *");
        Rapid("Z+50");
    }

    protected override void Holes(Step.Holes s)
    {
        Add($"G200 DRILLING {Q(Drilling(s))} *");
        Add([.. s.At.Select(p => $"G00 G40 G90 {XY(p)} M99 *")]);
        Rapid("Z+50");
    }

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
        Add($"L {XY(sides[0].From)} {(s.Shape.Left ? "RL" : "RR")} F{s.Feed}");
        foreach (var side in sides)
            Add(side.Center is { } c ? $"CR {XY(side.To)} R{V((side.From - c).Length)} {(side.Ccw ? "DR+" : "DR-")}" : $"L {XY(side.To)}");
        Add($"L {XY(s.Shape.After)} R0");
        Rapid("Z+50");
    }

    protected override void Holes(Step.Holes s)
    {
        var values = Drilling(s);
        Add("CYCL DEF 200 DRILLING ~");
        Add([.. values.Select((q, i) => $"Q{q.Item1}={V(q.Item2)} ;VALUE{(i < values.Length - 1 ? " ~" : "")}")]);
        Add([.. s.At.Select(p => $"L {XY(p)} R0 FMAX M99")]);
        Rapid("Z+50");
    }

    protected override void Call(int subprogram, int times) => Add([.. Enumerable.Repeat($"CALL LBL {subprogram}", times)]);

    protected override void Loop(Step.Loop s) => Add(["FN 0: Q1 = +0", $"LBL {50 + Loops}", .. PointOf(s),
        $"L X+Q2 Y+Q3 F{s.Feed}", "FN 1: Q1 = +Q1 + +1", $"FN 10: IF +Q1 NE +{s.Count} GOTO LBL {50 + Loops}"]);
}
