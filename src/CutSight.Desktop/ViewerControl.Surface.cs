using CutSight.App.Rendering;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;

namespace CutSight.Desktop;

/// <summary>A click in the 3D view: a line of the path, or else the surface of the stock with the move that cut it.</summary>
public partial class ViewerControl
{
    private CancellationTokenSource? _surfaceCancel;

    private void PickAt(Point p)
    {
        _surfaceCancel?.Cancel();
        var (vp, w, h) = Screen();
        var (origin, direction) = RayAt(p);
        if (_toolpath.IsTurning && _renderer.Turned is { } part)
        {
            PickTurned(p, part, origin, direction);
            return;
        }
        var map = StockCheck.IsChecked == true ? _renderer.StockMap : null;
        var start = _renderer.ToSection(origin, direction);
        StockHit? hit = map is null || start is not { } from ? null : map.Raycast(from, direction);

        // With the stock shown, a line of the path must be hit more exactly, and must not be behind a solid stock.
        int? index;
        if (hit is { } surface)
        {
            double behind = 12 * _camera.ViewHeight / Math.Max(1, h) + 2 * map!.Cell;
            index = _renderer.Pick(vp, (float)p.X, (float)p.Y, w, h, 4,
                hides: _renderer.StockOpacity < 0.999f ? null : (surface.Point + Unit(direction) * behind, direction));
        }
        else
        {
            index = _renderer.Pick(vp, (float)p.X, (float)p.Y, w, h);
        }

        if (index is int i)
        {
            PickMove(i);
        }
        else if (hit is { } at)
        {
            bool onSection = start is { } s && s != origin && Vec3.Distance(at.Point, s) < map!.Cell * 0.01;
            ShowOrigin(map!, at, direction, onSection);
        }
    }

    /// <summary>A line of the path was clicked.</summary>
    private void PickMove(int index)
    {
        var move = _renderer.MoveAt(index);
        HighlightLine(move.Line, fromEditor: false);
        int drawn = _renderer.DrawnIndex(index);
        int centre = _renderer.Mode == PathMode.Programmed ? _toolpath.LastMoveFor(drawn) : drawn;
        if (_simActive && !_playing && centre >= 0)
            JumpTo(EndOf(centre)); // paused: put the tool at the end of the clicked move
    }

    /// <summary>Goes to the line of a move, and in a simulation back to when the tool was a part of the way along it.</summary>
    private void GoToCut(int index, double fraction)
    {
        var move = _toolpath.Moves[index];
        bool simulating = _simActive;
        if (simulating)
        {
            _stateLine = move.Line; // the caret that comes back from Notepad++ does not move the tool to the end of the line
            _simLine = move.Line;
        }
        HighlightLine(move.Line, fromEditor: false);
        if (simulating)
        {
            double start = _timeline.StartOf(index);
            JumpTo(start + (EndOf(index) - start) * fraction);
        }
    }

    private static Vec3 Unit(Vec3 v) => v * (1 / Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z));

    /// <summary>Goes to the line that cut a surface and names its tool; a paused simulation goes back to when it did.</summary>
    private async void ShowOrigin(Heightmap map, StockHit hit, Vec3 direction, bool onSection)
    {
        if (onSection)
        {
            SelectionStatus.Text = T("This is the face of the section, not a surface that was cut.");
            return;
        }
        var toolpath = _toolpath;
        if (_lastStockRun is not { } run || !run.IsOf(toolpath))
            return; // still being worked out
        var cancel = _surfaceCancel = new CancellationTokenSource();
        SurfaceOrigin? origin;
        try
        {
            origin = await Task.Run(() => SurfaceOrigin.Find(run, map, hit, direction, cancel.Token));
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (cancel.IsCancellationRequested || !ReferenceEquals(toolpath, _toolpath))
            return;
        if (origin is null)
        {
            SelectionStatus.Text = T("This surface is of the blank: no move of the program cut it.");
            return;
        }

        Pause();
        var move = toolpath.Moves[origin.MoveIndex];
        GoToCut(origin.MoveIndex, origin.Fraction);
        string tool = toolpath.IsWireEdm ? toolpath.WireRegister(move.Tool) : $"T{move.Tool} Ø{L(toolpath.ToolFor(move).Diameter)}";
        SelectionStatus.Text = T($"This surface was cut by {tool}.") + " " + SelectionStatus.Text;
    }
}
