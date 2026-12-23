using System.Globalization;
using CutSight.Core.Toolpaths;

namespace CutSight.App;

/// <summary>
/// The machine state at the selected move or the playback position, in the status bar like a position
/// readout: line, motion, position, feed, spindle, tool, and the modes in force (G90 / G91, work offset,
/// compensation, canned cycle). Wire programs show the H offset, taper cutting condition, U / V, TP / TN and whether the wire is threaded.
/// </summary>
public partial class ViewerControl
{
    private void UpdateMachine(TimelinePosition? playback = null)
    {
        bool playing = playback is { MoveIndex: >= 0 };
        int index = playing ? playback!.Value.MoveIndex : _toolpath.MovesOnLine(_highlightLine).LastOrDefault(-1);
        if (index < 0 || index >= _toolpath.Moves.Count)
        {
            MachineReadout.Text = "";
            MachineReadout.ToolTip = null;
            return;
        }
        var m = _toolpath.Moves[index];
        var p = playing ? playback!.Value.Position : m.End;
        var tool = _toolpath.ToolFor(m);
        var mode = m.ProgramIndex < _toolpath.ProgrammedMoves.Count ? _toolpath.ModeOf(_toolpath.ProgrammedMoves[m.ProgramIndex]) : null;
        string motion = m.Kind switch
        {
            MoveKind.Rapid => "G00",
            MoveKind.Linear => "G01",
            MoveKind.ArcClockwise => "G02",
            _ => "G03",
        };
        string comp = m.Compensation switch
        {
            CutterCompensation.Left => "G41",
            CutterCompensation.Right => "G42",
            _ => "G40",
        };
        string plane = m.Plane switch
        {
            Core.Geometry.Plane.ZX => "G18",
            Core.Geometry.Plane.YZ => "G19",
            _ => "G17",
        };
        if (m.Frame is not null)
            plane += " " + T("tilted");
        string position = $"X{L(p.X),9} Y{L(p.Y),9}" + (_toolpath.IsWireEdm ? "" : $" Z{L(p.Z),9}");
        string feed = m.IsRapid ? "F " + T("rapid") : $"F{(_toolpath.InchUnits ? m.Feed / 25.4 : m.Feed):0.##}";
        if (_toolpath.Wire is { } heights && (heights.TableToProgram ?? heights.TableToNext) is not null)
            plane = $"TP {Height(heights.TableToProgram)} TN {Height(heights.TableToNext)}";
        string modes = mode is null ? plane : $"{(mode.Incremental ? "G91" : "G90")} {mode.WorkName} {plane}";
        if (mode is { Cycle: > 0 })
            modes += " " + mode.CycleName;

        string toolText;
        if (_toolpath.Wire is not null)
        {
            string offset = tool.WireOffset is double h ? L(h) : "—";
            toolText = $"{_toolpath.WireRegister(mode?.Offset ?? m.Tool)} {offset}" + (m.Taper != 0 ? FormattableString.Invariant($"  A{m.Taper:0.###}°") : "")
                + ((playing ? _toolpath.OtherEnd(index, playback!.Value.Fraction, playback.Value.Swing) : _toolpath.OtherEnd(index, 1)) is { } other ? $"  U{L(other.X - p.X)} V{L(other.Y - p.Y)}" : "")
                + (mode?.Condition is { } condition ? "  " + condition : "")
                + (m.NotCutting ? "  " + T("unthreaded") : "");
        }
        else
        {
            toolText = $"T{m.Tool} Ø{(_toolpath.InchUnits ? tool.Diameter / 25.4 : tool.Diameter).ToString(_toolpath.InchUnits ? "0.####" : "0.###", CultureInfo.InvariantCulture)}"
                + (mode?.Length is int l ? $" H{l}" : "") + (mode?.Offset is int d ? $" D{d}" : "") + (m.SpindleSpeed > 0 ? $"  S{m.SpindleSpeed:0}" : "")
                + mode?.Spindle switch { SpindleTurn.Clockwise => " M03", SpindleTurn.CounterClockwise => " M04", SpindleTurn.Stopped => " M05", _ => "" };
        }
        string Height(double? z) => z is double at ? L(at) : "—";
        string compText = comp == "G40" ? comp : $"{comp} R{L(m.CompensationRadius)}";
        MachineReadout.Text = $"L{m.Line + 1}  {motion}  {position}  {feed}  {toolText}  {compText}  {modes}";
        MachineReadout.ToolTip = (playing ? T("Playback position") : T("End of the selected move"))
            + $" · {UnitName}" + Environment.NewLine
            + T("Motion, position, feed, tool, compensation, then the modes in force (distance mode, work offset, plane, cycle).")
            + (_toolpath.IsWireEdm ? Environment.NewLine + T("U V: how far the wire is on the other face (TN) from X Y on the program plane (TP).") : "")
            + (m.Frame is null ? "" : Environment.NewLine + T("Tilted plane: the position is on the part, not in the coordinates of the plane."));
    }
}
