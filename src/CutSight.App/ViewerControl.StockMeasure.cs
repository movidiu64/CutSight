using System.Windows;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Measure;
using OpenTK.Mathematics;
using MeasureDimension = CutSight.Core.Measure.Dimension;

namespace CutSight.App;

/// <summary>
/// Measuring the stock as the program is measured: under the cursor the edge or corner of a wall
/// (top or bottom) lights up and snaps, else the surface (wall, floor, top) is taken. Points are made
/// exact from the tool paths; the result is drawn as dimensions in the view.
/// </summary>
public partial class ViewerControl
{
    /// <summary>A pick on the stock: an edge or corner (Snap), or a surface (Surface).</summary>
    private sealed record StockPick(string Name, Vec3 Point, (double X, double Y)? Normal, StockSnap? Snap,
        ProbeResult? Surface, double High = double.NaN, double Low = double.NaN)
    {
        /// <summary>On a turned part: the surface or corner, measured as an element of the program is.</summary>
        public PathPick? Turned { get; init; }
    }

    private readonly List<StockPick> _stockPicks = new(2);
    private StockPick? _stockHover;

    private static string SnapName(StockSnap snap) => snap.Kind switch
    {
        StockSnapKind.TopEdge => T("Top edge"),
        StockSnapKind.BottomEdge => T("Bottom edge"),
        StockSnapKind.TopCorner => T("Top corner"),
        _ => T("Floor corner"),
    };

    /// <summary>What a click here would take on the stock; <paramref name="exact"/> makes it exact (on a click).</summary>
    private StockPick? FindStockPick(Point mouse, bool exact)
    {
        if (_toolpath.IsTurning)
            return FindTurnedPick(mouse);
        var map = _renderer.StockMap;
        var (vp, w, h) = Screen();
        if (map is null || w < 1 || h < 1)
            return null;
        var (origin, direction) = RayAt(mouse);
        if (map.Raycast(origin, direction) is not StockHit hit)
            return null;

        // Edges and corners within about 12 pixels of the hit.
        double pixel = _camera.ViewHeight / Math.Max(1, h);
        int radius = Math.Clamp((int)Math.Ceiling(12 * pixel / map.Cell), 2, 25);
        StockSnap? best = null;
        double bestDistance = SnapPixels;
        int bestRank = int.MaxValue;
        foreach (var snap in StockSnaps.Near(map, hit.I, hit.J, radius, Math.Max(0.02, map.Cell * 0.2)))
        {
            Point? s = snap.IsCorner ? ToScreen(snap.Point, vp, w, h)
                : NearestOnSegment(snap.RunA, snap.RunB, mouse, vp, w, h, out var on) is Point at ? at : null;
            if (s is not Point screen)
                continue;
            double d = (screen - mouse).Length;
            int rank = snap.IsCorner ? 0 : 1;
            if (d < bestDistance - 1 || (d <= bestDistance + 1 && rank < bestRank))
            {
                best = snap;
                bestDistance = Math.Min(d, bestDistance);
                bestRank = rank;
            }
        }
        if (best is { IsCorner: false })
        {
            // The whole edge, and the point on it where the cursor is (not the cell it was found in).
            best = StockSnaps.Extend(map, best, Math.Max(0.02, map.Cell * 0.2));
            best = best with { Point = PointOnRun(best, mouse, vp, w, h) };
        }

        var probe = exact ? ProbeFor(map) : null;
        if (best is not null)
        {
            if (probe is null)
                return new StockPick(SnapName(best), best.Point, (best.NormalX, best.IsCorner ? best.SecondNormalY : best.NormalY), best, null);
            var point = StockSnaps.Refine(probe, map, best);
            // The exact levels on both sides of the wall.
            double nx = best.NormalX, ny = best.IsCorner ? best.SecondNormalY : best.NormalY, reach = 0.5 * map.Cell;
            double high = probe.SurfaceAt(point.X - nx * reach, point.Y - ny * reach) ?? best.High;
            double low = probe.SurfaceAt(point.X + nx * reach, point.Y + ny * reach) ?? best.Low;
            return new StockPick(SnapName(best), point, best.IsCorner ? null : (best.NormalX, best.NormalY), best, null, high, low);
        }

        if (probe is null)
        {
            string name = hit.OnSide ? T("Wall") : hit.Point.Z >= map.Top - 1e-6 ? T("Top") : T("Floor");
            return new StockPick(name, hit.Point, null, null, null);
        }
        var surface = StockMeasure.Probe(probe, map, hit, direction);
        string kind = surface.Kind switch { ProbeKind.Wall => T("Wall"), ProbeKind.Top => T("Top"), _ => T("Floor") };
        return new StockPick(kind, surface.Point, surface.Kind == ProbeKind.Wall ? surface.Normal : null, null, surface);
    }

    private Point? NearestOnSegment(Vec3 a, Vec3 b, Point mouse, Matrix4 vp, float w, float h, out double t)
    {
        t = 0;
        if (ToScreen(a, vp, w, h) is not Point sa || ToScreen(b, vp, w, h) is not Point sb)
            return null;
        var ab = sb - sa;
        t = ab.LengthSquared < 1e-9 ? 0 : Math.Clamp(Vector.Multiply(mouse - sa, ab) / ab.LengthSquared, 0, 1);
        return sa + ab * t;
    }

    private Vec3 PointOnRun(StockSnap snap, Point mouse, Matrix4 vp, float w, float h)
    {
        NearestOnSegment(snap.RunA, snap.RunB, mouse, vp, w, h, out double t);
        return Vec3.Lerp(snap.RunA, snap.RunB, t);
    }

    private void UpdateStockHover(Point mouse)
    {
        var hover = MeasureButton.IsChecked == true && !MeasuringProgram ? FindStockPick(mouse, exact: false) : null;
        bool same = hover is null ? _stockHover is null
            : _stockHover is not null && hover.Name == _stockHover.Name && hover.Point.ApproximatelyEquals(_stockHover.Point, 1e-6);
        if (same)
            return;
        _stockHover = hover;
        View.InvalidateVisual();
    }

    private void MeasureStockAt(Point mouse)
    {
        if (_renderer.StockMap is null && _renderer.Turned is null)
        {
            MeasureText.Text = "";
            MeasureNote.Text = _stock is null ? T("This program has no feed moves, so there is no stock to measure.") : T("The stock is still being cut…");
            return;
        }
        if (FindStockPick(mouse, exact: true) is not { } pick)
        {
            MeasureNote.Text = T("Nothing to pick here: move onto the stock until an edge, a corner or a surface shows. Right click or Esc to stop.");
            return;
        }
        if (_stockPicks.Count >= 2)
            _stockPicks.Clear();
        _stockPicks.Add(pick);
        _stockPickedAt = StockMoment;
        UpdateMeasure();
    }

    private double _stockPickedAt;

    /// <summary>Which stock is shown: that of a moment of the simulation, or the finished part.</summary>
    private double StockMoment => _simActive ? _simTime : -1;

    /// <summary>What was picked on the stock of another moment is not its size now.</summary>
    private void ForgetOldPicks()
    {
        if (_stockPicks.Count > 0 && _stockPickedAt != StockMoment)
            ClearMeasure();
    }

    private void UpdateMeasure()
    {
        _renderer.SetMeasure([], []); // drawn over the view now
        if (_toolpath.IsTurning)
        {
            UpdateTurnedMeasure();
            return;
        }
        var map = _renderer.StockMap;
        var lines = new List<string>();
        var dims = new List<MeasureDimension>();
        var values = new List<MeasureValue>(); // the names of the dimensions, for keeping them
        switch (_stockPicks.Count)
        {
            case 0:
                MeasureText.Text = T("Stock") + " · " + UnitName;
                MeasureNote.Text = T("Move onto the stock: the edge or corner of a wall lights up (□ corner, ◇ edge); elsewhere the surface "
                    + "(wall, floor, top) is taken. A floor gives the pocket size, a wall the gap in front and the wall behind. Right click or Esc to stop.");
                _measured = null;
                UpdateKeepChoices();
                View.InvalidateVisual();
                return;
            case 1:
            {
                var p = _stockPicks[0];
                if (p.Surface is { } surface)
                {
                    lines.Add(Describe(surface, map));
                    foreach (var d in surface.Dimensions)
                    {
                        dims.Add(new MeasureDimension(DimensionKind.Linear, d.Span.A, d.Span.B, d.Span.B, d.Span.Length));
                        values.Add(new MeasureValue(d.Label, d.Span.Length));
                    }
                }
                else
                {
                    lines.Add($"{p.Name} · {UnitName}");
                    lines.Add($"{"X",-24}{L(p.Point.X),12}");
                    lines.Add($"{"Y",-24}{L(p.Point.Y),12}");
                    lines.Add($"{"Z",-24}{L(p.Point.Z),12}");
                    if (double.IsFinite(p.High) && double.IsFinite(p.Low))
                    {
                        lines.Add($"{T("Wall height"),-24}{L(p.High - p.Low),12}");
                        var top = p.Point with { Z = p.High };
                        var bottom = p.Point with { Z = p.Low };
                        dims.Add(new MeasureDimension(DimensionKind.Linear, bottom, top, top, p.High - p.Low));
                        values.Add(new MeasureValue("Wall height", p.High - p.Low));
                    }
                }
                MeasureNote.Text = T("Pick a second edge, corner or surface to measure between them.");
                break;
            }
            default:
            {
                var a = _stockPicks[0];
                var b = _stockPicks[1];
                var delta = b.Point - a.Point;
                lines.Add($"1  {a.Name}");
                lines.Add($"2  {b.Name}");
                lines.Add(T($"Between · {UnitName}"));
                // Across walls: the size a caliper would read, along the wall's normal.
                if ((a.Normal ?? b.Normal) is (double nx, double ny))
                {
                    double across = Math.Abs(delta.X * nx + delta.Y * ny);
                    lines.Add($"{T("Across the wall"),-24}{L(across),12}");
                    var from = a.Normal is null ? b.Point : a.Point;
                    double sign = a.Normal is null ? -1 : 1;
                    double signed = (delta.X * nx + delta.Y * ny) * sign;
                    var to = new Vec3(from.X + nx * signed, from.Y + ny * signed, from.Z);
                    dims.Add(new MeasureDimension(DimensionKind.Linear, from, to, to, across));
                    values.Add(new MeasureValue("Across the wall", across));
                }
                else if (a.Snap is null && b.Snap is null)
                {
                    lines.Add($"{T("Step in Z"),-24}{L(delta.Z),12}");
                }
                double plan = Math.Sqrt(delta.X * delta.X + delta.Y * delta.Y);
                lines.Add($"{T("Distance"),-24}{L(delta.Length),12}");
                lines.Add($"{T("Distance XY"),-24}{L(plan),12}");
                lines.Add($"{"ΔX",-24}{L(delta.X),12}");
                lines.Add($"{"ΔY",-24}{L(delta.Y),12}");
                lines.Add($"{"ΔZ",-24}{L(delta.Z),12}");
                if (dims.Count == 0)
                {
                    dims.Add(new MeasureDimension(DimensionKind.Linear, a.Point, b.Point, b.Point, delta.Length));
                    values.AddRange([new("Distance", delta.Length), new("ΔX", delta.X), new("ΔY", delta.Y), new("ΔZ", delta.Z)]);
                }
                MeasureNote.Text = T("Click again to start a new measurement. Right click or Esc clears.");
                break;
            }
        }
        MeasureText.Text = string.Join(Environment.NewLine, lines);
        _measured = new PathMeasureResult("", values, dims);
        UpdateKeepChoices();
        View.InvalidateVisual();
    }

    private void DrawStockOverlay(Matrix4 vp, float w, float h)
    {
        foreach (var pick in _stockPicks)
        {
            if (pick.Turned is { Kind: not PickKind.Point } surface)
            {
                Element(surface.Move, vp, w, h, PickBrush, 3);
                continue;
            }
            if (pick.Snap is { IsCorner: false } edge)
                DrawRun(edge, vp, w, h, PickBrush, 3);
            if (ToScreen(pick.Point, vp, w, h) is Point p)
                Marker(p, PointBrush);
        }
        if (_measured is not null)
        {
            foreach (var d in _measured.Dimensions)
                DrawDimension(d, vp, w, h, DimensionBrush);
        }
        if (_stockHover is { } hover && ToScreen(hover.Point, vp, w, h) is Point s)
        {
            if (hover.Snap is { IsCorner: false } run)
                DrawRun(run, vp, w, h, HoverBrush, 3);
            if (hover.Turned is { Kind: not PickKind.Point } surface)
                Element(surface.Move, vp, w, h, HoverBrush, 3);
            Glyph(hover.Snap is { IsCorner: true } || hover.Turned is { Snap: SnapKind.End } ? SnapKind.End : SnapKind.Nearest, s);
            Label(new Point(s.X + 14, s.Y + 14), hover.Name, SnapBrush, centred: false);
        }
    }

    private void DrawRun(StockSnap edge, Matrix4 vp, float w, float h, System.Windows.Media.Brush brush, double thickness)
    {
        if (ToScreen(edge.RunA, vp, w, h) is Point a && ToScreen(edge.RunB, vp, w, h) is Point b)
            Segment(a, b, brush, thickness);
    }
}
