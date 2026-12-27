using System.Globalization;
using Avalonia.Controls.Documents;
using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;

namespace CutSight.Desktop;

/// <summary>
/// The machine state at the selected move or the playback position, in the status bar like a position
/// readout: line, motion, position, feed, spindle, tool, and the modes in force (G90 / G91, work offset,
/// compensation, canned cycle). Wire programs show the H offset, taper cutting condition, U / V, TP / TN and whether the wire is threaded.
/// A click on one of them goes to the line of the program that set it.
/// </summary>
public partial class ViewerControl
{
    private void UpdateMachine(TimelinePosition? playback = null)
    {
        if (playback is null && _stateLine >= 0 && _stateLine == _highlightLine)
            return; // the readout asked about stays while its lines are looked at
        bool playing = playback is { MoveIndex: >= 0 };
        int index = playing ? playback!.Value.MoveIndex : _toolpath.MovesOnLine(_highlightLine).LastOrDefault(-1);
        if (index < 0 || index >= _toolpath.Moves.Count)
        {
            ShowReadout([]);
            ToolTip.SetTip(MachineReadout, null);
            return;
        }
        var m = _toolpath.Moves[index];
        var p = playing ? playback!.Value.Position : m.End;
        var tool = _toolpath.ToolFor(m);
        var mode = m.ProgramIndex < _toolpath.ProgrammedMoves.Count ? _toolpath.ModeOf(_toolpath.ProgrammedMoves[m.ProgramIndex]) : null;
        // In the view the mirror of the second side is laid on the part: here everything is as the program has it.
        bool turned = m.Second is { Mirrored: true } && (m.Frame is not null || m.Plane != Core.Geometry.Plane.XY);
        string motion = m.Kind switch
        {
            MoveKind.Rapid => "G00",
            MoveKind.Linear => "G01",
            MoveKind.ArcClockwise => turned ? "G03" : "G02",
            _ => turned ? "G02" : "G03",
        };
        string comp = m.Compensation switch
        {
            CutterCompensation.Left => turned ? "G42" : "G41",
            CutterCompensation.Right => turned ? "G41" : "G42",
            _ => "G40",
        };
        string plane = m.Plane switch
        {
            Core.Geometry.Plane.ZX => "G18",
            Core.Geometry.Plane.YZ => "G19",
            _ => "G17",
        };
        if (m.Frame is not null && m.Driven is null && m.Rotary is null && m.Axes is null)
            plane += " " + T("tilted");
        string position = m.Driven is { } driven ? OnMachine(driven, p with { Z = OnSide(m, p.Z) }, playing ? playback!.Value.Fraction : 1)
            : m.Axes is { } axes ? OnMachine(axes, p, playing ? playback!.Value.Fraction : 1) : m.Rotary is { } table ? OnMachine(table, p, playing ? playback!.Value.Fraction : 1) : m.Turning is not null ? $"X{L(2 * p.X),9} Z{L(OnSide(m, p.Z)),9}"
            : $"X{L(p.X),9} Y{L(p.Y),9}" + (_toolpath.IsWireEdm ? "" : $" Z{L(p.Z),9}");
        string feed = m.IsRapid ? "F " + T("rapid") : FeedOf(m);
        if (_toolpath.Wire is { } heights && (heights.TableToProgram ?? heights.TableToNext) is not null)
            plane = $"TP {Height(heights.TableToProgram)} TN {Height(heights.TableToNext)}";
        var set = mode?.SetAt ?? StateLines.None;

        // Each part with the line that set it, and the space before it.
        var parts = new List<(string Space, string Text, int Line)>
        {
            ("", $"L{m.Line + 1}", m.Line), ("  ", motion, set.Motion), ("  ", position, -1), ("  ", feed, m.IsRapid ? -1 : set.Feed),
        };
        if (_toolpath.Wire is not null)
        {
            string offset = tool.WireOffset is double h ? L(h) : "—";
            parts.Add(("  ", $"{_toolpath.WireRegister(mode?.Offset ?? m.Tool)} {offset}", set.Offset));
            string lean = (m.Taper != 0 ? FormattableString.Invariant($"A{m.Taper:0.###}°") : "")
                + ((playing ? _toolpath.OtherEnd(index, playback!.Value.Fraction, playback.Value.Swing) : _toolpath.OtherEnd(index, 1)) is { } other ? $"  U{L(other.X - p.X)} V{L(other.Y - p.Y)}" : "");
            if (lean.Trim().Length > 0)
                parts.Add(("  ", lean.Trim(), -1));
            if (mode?.Condition is { } condition)
                parts.Add(("  ", condition, set.Condition));
            if (m.NotCutting)
                parts.Add(("  ", T("unthreaded"), -1));
        }
        else
        {
            if (m.Turning is { } turning)
                parts.Add(("  ", $"T{m.Tool:00}{turning.Offset:00} {ToolSize(tool)}", set.Tool));
            else
                parts.Add(("  ", $"T{m.Tool} Ø{(_toolpath.InchUnits ? tool.Diameter / 25.4 : tool.Diameter).ToString(_toolpath.InchUnits ? "0.####" : "0.###", CultureInfo.InvariantCulture)}", set.Tool));
            if (mode?.Length is int l)
                parts.Add((" ", $"H{l}", set.Length));
            if (mode?.Offset is int d && m.Turning is null)
                parts.Add((" ", $"D{d}", set.Offset));
            if (m.Turning is { SurfaceSpeed: > 0 } constant)
                parts.Add(("  ", $"G96 S{Surface(constant.SurfaceSpeed):0} · {Lathe.SpindleAt(constant, m.SpindleSpeed, p.X):0} {T("rpm")}", set.Speed));
            else if (m.SpindleSpeed > 0)
                parts.Add(("  ", $"S{m.SpindleSpeed:0}", set.Speed));
            if (m.Driven is { } stands)
                parts.Add((" ", T("driven") + " " + (stands.Radial ? "X" : "Z"), set.Tool));
            else if (mode is { SpindleCode: not null })
                parts.Add((" ", mode.SpindleName, set.Spindle));
        }
        string Height(double? z) => z is double at ? L(at) : "—";
        string compText = comp == "G40" ? comp : $"{comp} R{L(m.CompensationRadius)}";
        parts.Add(("  ", compText, set.Compensation));
        if (mode is not null)
        {
            if (m.Turning is null)
                parts.Add(("  ", mode.Incremental ? "G91" : "G90", set.Distance));
            parts.Add((m.Turning is null ? " " : "  ", mode.WorkName, set.Work));
            if (m.Second is not null)
                parts.Add((" ", T("second spindle"), -1));
        }
        if (m.Turning is null)
            parts.Add((mode is null ? "  " : " ", plane, _toolpath.IsWireEdm ? -1 : set.Plane));
        if (mode is { Cycle: > 0 })
            parts.Add((" ", mode.CycleName, set.Motion));
        ShowReadout(parts);
        string readoutTip = (playing ? T("Playback position") : T("End of the selected move"))
            + $" · {UnitName}" + Environment.NewLine
            + T("Motion, position, feed, tool, compensation, then the modes in force (distance mode, work offset, plane, cycle).")
            + Environment.NewLine + T("Click a code to go to the line that set it.")
            + (_toolpath.IsWireEdm ? Environment.NewLine + T("U V: how far the wire is on the other face (TN) from X Y on the program plane (TP).") : "")
            + (m.Turning is null ? "" : Environment.NewLine + T("X is a diameter. The speed in turns per minute is that of this diameter.")
                + (m.Driven is null ? "" : Environment.NewLine + T("A driven tool: X, Y and Z as the machine has them, C is how far the spindle is turned; the letter is the axis the tool stands along.")))
            + (m.Second is null ? "" : Environment.NewLine + T("The part is in the second spindle: Z is from the zero of that side, as the program has it. In the view the part stands still and the tool works from its other end."))
            + (m.Rotary is null ? "" : Environment.NewLine + T("X, Y and Z are where the machine is, A is how far the rotary table is turned. In the view the part stands still and the tool goes round it."))
            + (m.Axes is not { } swung ? "" : Environment.NewLine + (swung.TipHeld
                ? T("X, Y and Z are the place of the tip on the part, as the program has it with tool centre point control or in a tilted plane, from the zero of G54. A, B and C are where the rotary axes are.")
                : T("X, Y and Z are where the machine is, A, B and C where its rotary axes are. In the view the part stands still and the tool goes round it.")))
            + (m.Frame is null || m.Driven is not null || m.Rotary is not null || m.Axes is not null ? "" : Environment.NewLine + T("Tilted plane: the position is on the part, not in the coordinates of the plane."));
        ToolTip.SetTip(MachineReadout, readoutTip);
    }

    /// <summary>A place along the part as the program of its side has it.</summary>
    private static double OnSide(Move move, double z) => move.Second?.InProgram(z) ?? z;

    /// <summary>Where the slides and the C axis are. In the view the part stands still and the tool goes round it.</summary>
    private string OnMachine(DrivenMotion driven, Core.Geometry.Vec3 onPart, double fraction)
    {
        var (p, c) = driven.OnMachine(onPart, fraction);
        c -= 360 * Math.Floor(c / 360 + 1e-9);
        return $"X{L(2 * p.X),9}" + (Math.Abs(p.Y) < 5e-4 ? "" : $" Y{L(p.Y),9}") + $" Z{L(p.Z),9} C{c.ToString("0.###", CultureInfo.InvariantCulture),8}°";
    }

    /// <summary>Where the machine and its rotary table are.</summary>
    private string OnMachine(RotaryMotion table, Core.Geometry.Vec3 onPart, double fraction)
    {
        var (p, a) = table.OnMachine(onPart, fraction);
        return $"X{L(p.X),9} Y{L(p.Y),9} Z{L(p.Z),9} A{a.ToString("0.###", CultureInfo.InvariantCulture),8}°";
    }

    /// <summary>Where the rotary axes of a mill with five axes are, and the slides, or the tip on the part where the control keeps it there.</summary>
    private string OnMachine(AxesMotion axes, Core.Geometry.Vec3 onPart, double fraction)
    {
        var (p, at) = axes.OnMachine(onPart, fraction);
        if (axes.TipHeld)
            p = onPart;
        return $"X{L(p.X),9} Y{L(p.Y),9} Z{L(p.Z),9} " + Angles(axes.Axes, at, 8);
    }

    private static string Angles(MachineAxes axes, AxisAngles at, int width = 0) => string.Join(' ', axes.All.Reverse().Select(a =>
        a.Letter + (Math.Round(axes.AngleOf(a.Letter, at), 3) + 0.0).ToString("0.###", CultureInfo.InvariantCulture).PadLeft(width) + "°"));

    /// <summary>The feed as the program writes it: on a lathe usually per turn.</summary>
    private string FeedOf(Move m)
    {
        double unit = _toolpath.InchUnits ? 1 / 25.4 : 1;
        return m.Turning is { FeedPerTurn: > 0 } turning ? FormattableString.Invariant($"F{turning.FeedPerTurn * unit:0.####} {(_toolpath.InchUnits ? "in" : "mm")}/{T("turn")}")
            : FormattableString.Invariant($"F{m.Feed * unit:0.##}");
    }

    /// <summary>A cutting speed in the units of the program: m/min, or feet a minute.</summary>
    private double Surface(double speed) => _toolpath.InchUnits ? speed / 0.3048 : speed;

    /// <summary>The size of a tool in a word or two: its diameter, or what the insert of a lathe tool is.</summary>
    private string ToolSize(ToolDefinition tool) => tool.Turning is { } insert ? insert.Describe(_toolpath.InchUnits).Local : $"Ø{L(tool.Diameter)}";

    // The readout as pairs of texts, a space and a part. They stay while it changes, many times a second when it plays.
    private readonly List<(TextBlock Space, TextBlock Part)> _readout = [];
    private string _readoutText = "";

    /// <summary>The line a click in the readout went to: it is not followed by the tool, and the readout stays; -1 for none.</summary>
    private int _stateLine = -1;

    private void ShowReadout(IReadOnlyList<(string Space, string Text, int Line)> parts)
    {
        while (_readout.Count < parts.Count)
        {
            var part = new TextBlock { Background = Brushes.Transparent };
            part.PointerEntered += (_, _) =>
            {
                if (part.Tag is not >= 0)
                    return;
                part.TextDecorations = TextDecorations.Underline;
                ToolTip.SetTip(part, StateTip(part.Text ?? "", (int)part.Tag)); // else that of the whole readout
            };
            part.PointerExited += (_, _) => part.TextDecorations = null;
            part.PointerPressed += (_, _) => ShowStateLine(part.Tag as int? ?? -1);
            _readout.Add((new TextBlock(), part));
            MachineReadout.Children.Add(_readout[^1].Space);
            MachineReadout.Children.Add(part);
        }
        for (int i = 0; i < _readout.Count; i++)
        {
            var (space, part) = _readout[i];
            var (gap, text, line) = i < parts.Count ? parts[i] : ("", "", -1);
            if (space.Text != gap)
                space.Text = gap;
            if (part.Text != text)
                part.Text = text;
            if (part.Tag is int before && before == line)
                continue;
            part.Tag = line;
            part.Cursor = line >= 0 ? Cursors.Hand : null;
            ToolTip.SetTip(part, null);
        }
        _readoutText = string.Concat(parts.Select(p => p.Space + p.Text));
    }

    private string StateTip(string state, int line) =>
        T($"{state}: set on line {line + 1}. A click goes there.") + Environment.NewLine + LineText(line);

    /// <summary>Goes to the line that set a state, also in Notepad++. The simulation stops where it is.</summary>
    private void ShowStateLine(int line)
    {
        if (line < 0)
            return;
        Pause();
        _stateLine = line;
        _simLine = -1; // playing on marks the line of the tool again
        HighlightLine(line, fromEditor: false);
    }
}
