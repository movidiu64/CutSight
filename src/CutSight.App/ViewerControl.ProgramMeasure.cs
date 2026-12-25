using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using CutSight.App.Rendering;
using CutSight.Core.Geometry;
using CutSight.Core.Measure;
using CutSight.Core.Toolpaths;
using OpenTK.Mathematics;

namespace CutSight.App;

/// <summary>
/// Measuring the programmed path the way a CAD program does: the element under the cursor lights up,
/// the snap point near it is marked (end, middle, centre, intersection, hole, perpendicular), a click
/// takes either that point or the whole line or arc, and the result is drawn as a dimension in the view.
/// </summary>
public partial class ViewerControl
{
    private readonly List<PathPick> _picks = new(2);
    private PathPick? _hover;
    private PathMeasureResult? _measured;
    private IReadOnlyList<SnapPoint>? _programHoles;
    private readonly List<Move> _recentArcs = new(); // their centres stay snap points after the cursor moves on
    private PathMode? _pathBeforeMeasure;
    private bool _overlayDrawn;

    private const float NearPixels = 14;
    private const double SnapPixels = 10;
    private const double ElementPixels = 8;

    private static readonly Brush HoverBrush = Frozen(Color.FromArgb(150, 255, 255, 255));
    private static readonly Brush PickBrush = Frozen(Color.FromRgb(79, 195, 247));
    private static readonly Brush SnapBrush = Frozen(Color.FromRgb(255, 213, 79));
    private static readonly Brush DimensionBrush = Frozen(Color.FromRgb(255, 213, 79));
    private static readonly Brush LabelBackground = Frozen(Color.FromArgb(230, 24, 28, 36));
    private static readonly Brush CentreBrush = Frozen(Color.FromArgb(140, 200, 200, 210));
    private static readonly Brush PointBrush = Frozen(Color.FromRgb(255, 102, 217));
    private static readonly FontFamily Mono = new("Consolas");

    private static Brush Frozen(Color colour)
    {
        var brush = new SolidColorBrush(colour);
        brush.Freeze();
        return brush;
    }

    private bool MeasuringProgram => MeasureButton.IsChecked == true && ProgramSource.IsChecked == true;

    private void MeasureSource_Click(object sender, RoutedEventArgs e)
    {
        // The programmed path is what gets measured: show it while measuring, then put back the path shown before.
        bool program = MeasuringProgram;
        if (program)
            _pathBeforeMeasure ??= _renderer.Mode;
        var mode = program ? PathMode.Programmed : _pathBeforeMeasure ?? _renderer.Mode;
        if (!program)
            _pathBeforeMeasure = null;
        if (mode != _renderer.Mode)
        {
            _renderer.Mode = mode;
            RebuildPath();
        }

        if (!program && MeasureButton.IsChecked == true && StockCheck.IsChecked != true)
        {
            StockCheck.IsChecked = true;
            StockCheck_Click(this, e);
        }
        _hover = null;
        _stockHover = null;
        ClearMeasure();
        ViewHost.Focus();
    }

    /// <summary>Right click or Esc in a tool: first clear what was picked, then leave the tool. False if no tool is on.</summary>
    private bool CancelTool()
    {
        if (_pull is { } pull)
        {
            _pull = null;
            pull.Handle.Pull(pull.Handle.Start); // back to where it was
            return true;
        }
        if (SetupIsOpen && _setup.StopAdding())
            return true;
        if (_side == SidePageKind.Help && _page == PanelPage.Properties)
        {
            _help.GoBack();
            return true;
        }
        if (SetupIsOpen && _page == PanelPage.Properties && _setup.Step == SetupStep.Template)
        {
            _setup.Templates.GoBack();
            return true;
        }
        if (_side == SidePageKind.Edit)
        {
            CloseSide();
            return true;
        }
        if (MeasureButton.IsChecked == true)
        {
            if (_picks.Count > 0 || _stockPicks.Count > 0)
            {
                ClearMeasure();
            }
            else
            {
                MeasureButton.IsChecked = false;
                MeasureButton_Click(this, new RoutedEventArgs());
            }
            return true;
        }
        if (PieceButton.IsChecked == true)
        {
            StopTakingOut(); // the pieces out stay out
            return true;
        }
        return false;
    }

    private void UpdateHover(Point mouse)
    {
        var hover = MeasuringProgram && _parseCancel is null ? FindPick(mouse) : null;
        if (SamePick(hover, _hover))
            return;
        _hover = hover;
        View.InvalidateVisual();
    }

    private void View_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_hover is null && _stockHover is null)
            return;
        _hover = null;
        _stockHover = null;
        View.InvalidateVisual();
    }

    private static bool SamePick(PathPick? a, PathPick? b) =>
        a is null ? b is null
        : b is not null && a.Kind == b.Kind && a.Snap == b.Snap && ReferenceEquals(a.Move, b.Move)
          && a.Position.ApproximatelyEquals(b.Position, 1e-9);

    private (Matrix4 Vp, float W, float H) Screen()
    {
        float w = (float)ViewHost.ActualWidth, h = (float)ViewHost.ActualHeight;
        return (_camera.ViewProjection(w / Math.Max(1, h)), w, h);
    }

    // Null for a point cut away by the section, or that does not project (a view with no size, behind the eye).
    private Point? ToScreen(Vec3 p, Matrix4 vp, float w, float h) =>
        w >= 1 && h >= 1 && !_renderer.IsCutAway(p) && ToolpathRenderer.Project(_renderer.ToLocal(p), vp, w, h, out var s)
        && float.IsFinite(s.X) && float.IsFinite(s.Y) && Math.Abs(s.X) < 1e6 && Math.Abs(s.Y) < 1e6
            ? new Point(s.X, s.Y) : null;

    /// <summary>What a click at this point would pick: a snap point near it, else the line or arc under it.</summary>
    private PathPick? FindPick(Point mouse)
    {
        var (vp, w, h) = Screen();
        if (w < 1 || h < 1)
            return null;
        var near = _renderer.PickNear(vp, (float)mouse.X, (float)mouse.Y, w, h, NearPixels, cuttingOnly: true)
            .Where(n => _renderer.IsMoveVisible(n.Move)).Take(8).ToList();
        foreach (var (index, _) in near)
        {
            var arc = _renderer.MoveAt(index);
            if (arc.IsArc && !_recentArcs.Contains(arc))
            {
                _recentArcs.Insert(0, arc);
                if (_recentArcs.Count > 4)
                    _recentArcs.RemoveAt(4);
            }
        }

        PathPick? best = null;
        double bestDistance = SnapPixels;
        int bestRank = int.MaxValue;
        void Consider(SnapKind kind, Vec3 p, Move move)
        {
            if (ToScreen(p, vp, w, h) is not Point s)
                return;
            double d = (s - mouse).Length;
            int rank = kind switch
            {
                SnapKind.End or SnapKind.Intersection => 0,
                SnapKind.Centre or SnapKind.Hole => 1,
                _ => 2,
            };
            // A nearer point wins; at about the same place the stronger snap wins.
            if (d < bestDistance - 1 || (d <= bestDistance + 1 && rank < bestRank))
            {
                best = PathPick.Point(kind, p, move);
                bestDistance = Math.Min(d, bestDistance);
                bestRank = rank;
            }
        }

        _programHoles ??= GeometryMeasure.Holes(_toolpath);
        foreach (var hole in _programHoles)
        {
            var drill = _toolpath.ProgrammedMoves[hole.MoveIndex];
            if (_renderer.IsMoveVisible(hole.MoveIndex) && !drill.NotCutting)
                Consider(SnapKind.Hole, hole.Position, drill);
        }
        foreach (var arc in _recentArcs)
            Consider(SnapKind.Centre, arc.Center, arc);
        foreach (var (index, _) in near)
        {
            var m = _renderer.MoveAt(index);
            Consider(SnapKind.End, m.Start, m);
            Consider(SnapKind.End, m.End, m);
            Consider(SnapKind.Middle, m.IsArc ? ArcMath.PointAt(m, 0.5) : (m.Start + m.End) * 0.5, m);
        }
        for (int i = 0; i < Math.Min(near.Count, 6); i++)
        {
            for (int j = i + 1; j < Math.Min(near.Count, 6); j++)
            {
                var a = _renderer.MoveAt(near[i].Move);
                var b = _renderer.MoveAt(near[j].Move);
                if (_renderer.FaceOf(a) != _renderer.FaceOf(b))
                    continue; // the upper and the lower profile only cross on the screen
                foreach (var p in PathMeasure.Intersections(a, b))
                {
                    // Consecutive moves meet at their common end: that is an endpoint, not an intersection.
                    if (!p.ApproximatelyEquals(a.Start, 1e-6) && !p.ApproximatelyEquals(a.End, 1e-6))
                        Consider(SnapKind.Intersection, p, a);
                }
            }
        }
        if (_picks.Count == 1 && _picks[0].Kind == PickKind.Point && near.Count > 0)
        {
            var m = _renderer.MoveAt(near[0].Move);
            var foot = PathMeasure.ClosestOnElement(m, _picks[0].Position);
            if (!foot.ApproximatelyEquals(m.Start, 1e-6) && !foot.ApproximatelyEquals(m.End, 1e-6))
                Consider(SnapKind.Perpendicular, foot, m);
        }
        if (best is not null)
            return best;

        if (near.Count > 0 && near[0].Distance <= ElementPixels)
        {
            var m = _renderer.MoveAt(near[0].Move);
            return PathPick.Element(m, NearestOnScreen(m, mouse, vp, w, h));
        }
        return null;
    }

    /// <summary>The point of a move under the cursor (the move is cut in short chords and projected).</summary>
    private Vec3 NearestOnScreen(Move m, Point mouse, Matrix4 vp, float w, float h)
    {
        var points = ArcMath.Tessellate(m, 0.01);
        var best = points[0];
        double bestDistance = double.MaxValue;
        for (int i = 1; i < points.Count; i++)
        {
            if (ToScreen(points[i - 1], vp, w, h) is not Point a || ToScreen(points[i], vp, w, h) is not Point b)
                continue;
            var ab = b - a;
            double t = ab.LengthSquared < 1e-9 ? 0 : Math.Clamp(Vector.Multiply(mouse - a, ab) / ab.LengthSquared, 0, 1);
            double d = (a + ab * t - mouse).Length;
            if (d < bestDistance)
            {
                bestDistance = d;
                best = Vec3.Lerp(points[i - 1], points[i], t);
            }
        }
        return best;
    }

    private void MeasureProgramAt(Point mouse)
    {
        if (_parseCancel is not null)
            return;
        var pick = FindPick(mouse);
        if (pick is null)
        {
            MeasureNote.Text = T("Nothing to pick here: move onto a cut until it lights up. Right click or Esc to stop.");
            return;
        }
        if (_picks.Count == 2)
            _picks.Clear();
        _picks.Add(pick);
        ShowProgramMeasure();
    }

    private void ShowProgramMeasure()
    {
        _renderer.SetMeasure([], []); // the program's measures are drawn over the view, not as stock markers
        _measured = _picks.Count switch
        {
            0 => null,
            1 => PathMeasure.Of(_picks[0]),
            _ => PathMeasure.Between(_picks[0], _picks[1]),
        };
        MeasureText.Text = _measured is null ? T("Program geometry") + " · " + UnitName : Format(_measured, _picks);
        MeasureNote.Text = _picks.Count switch
        {
            0 => T("Move onto a cut: it lights up and the snap shows (□ end, △ middle, ○ centre, × intersection, ⊕ hole). "
                 + "Click a snap for a point, or the line or arc itself. Right click or Esc to stop."),
            1 => T("Pick a second point, line or arc to measure between them (⊥ snaps square to the first point)."),
            _ => T("Click again to start a new measurement. Right click or Esc clears."),
        };
        UpdateKeepChoices();
        View.InvalidateVisual();
    }

    private string Format(PathMeasureResult result, IReadOnlyList<PathPick> picks)
    {
        var lines = new List<string>();
        if (picks.Count == 1 && _renderer.FaceOf(picks[0].Move) is not null)
            lines.Add(PickName(picks[0]));
        if (picks.Count == 2)
        {
            lines.Add($"1  {PickName(picks[0])}");
            lines.Add($"2  {PickName(picks[1])}");
        }
        lines.Add($"{result.Title.Local} · {UnitName}");
        foreach (var v in result.Values)
            lines.Add($"{v.Label.Local,-24}{(v.IsAngle ? Angle(v.Value) : L(v.Value)),12}");
        return string.Join(Environment.NewLine, lines);
    }

    private string PickName(PathPick p) => p.Kind switch
    {
        PickKind.Line => T("Line"),
        PickKind.Arc => T("Arc"),
        _ => PathMeasure.SnapName(p.Snap).Local,
    } + $" L{p.Move.Line + 1}" + (_renderer.FaceOf(p.Move) is { } face ? ", " + face.Local : "");

    private static string Angle(double degrees) => degrees.ToString("0.000", CultureInfo.InvariantCulture) + "°";

    // ---------------------------------------------------------------- drawing over the view

    /// <summary>Redrawn with every frame: the hovered element and snap, the picks and the dimensions.</summary>
    private void DrawMeasureOverlay(Matrix4 vp, float w, float h)
    {
        // Minimised or hidden, the view has no size: nothing can be placed (it would be NaN).
        bool measuring = MeasureButton.IsChecked == true;
        if ((!measuring && _kept.Count == 0) || w < 1 || h < 1)
        {
            if (_overlayDrawn)
            {
                MeasureOverlay.Children.Clear();
                _overlayDrawn = false;
            }
            return;
        }
        MeasureOverlay.Children.Clear();
        _overlayDrawn = true;
        DrawKept(vp, w, h);
        if (!measuring)
            return;
        if (!MeasuringProgram)
        {
            DrawStockOverlay(vp, w, h);
            return;
        }

        foreach (var arc in _recentArcs)
        {
            if (ToScreen(arc.Center, vp, w, h) is Point c)
                Cross(c, 4, CentreBrush, 1);
        }
        foreach (var pick in _picks)
        {
            if (pick.Kind == PickKind.Point)
            {
                if (ToScreen(pick.Position, vp, w, h) is Point p)
                    Marker(p, PointBrush);
            }
            else
            {
                Element(pick.Move, vp, w, h, PickBrush, 3);
            }
        }
        if (_measured is not null)
        {
            foreach (var d in _measured.Dimensions)
                DrawDimension(d, vp, w, h, DimensionBrush);
        }
        if (_hover is { } hover)
        {
            Element(hover.Move, vp, w, h, HoverBrush, hover.Kind == PickKind.Point ? 1.5 : 3);
            if (hover.Kind == PickKind.Point && ToScreen(hover.Position, vp, w, h) is Point s)
            {
                Glyph(hover.Snap, s);
                Label(new Point(s.X + 14, s.Y + 14), $"{PathMeasure.SnapName(hover.Snap).Local} · L{hover.Move.Line + 1}" + (_renderer.FaceOf(hover.Move) is { } face ? $" · {face.Local}" : ""), SnapBrush, centred: false);
            }
        }
    }

    private void Element(Move m, Matrix4 vp, float w, float h, Brush brush, double thickness)
    {
        var line = new Polyline { Stroke = brush, StrokeThickness = thickness, StrokeLineJoin = PenLineJoin.Round };
        foreach (var p in ArcMath.Tessellate(m, 0.02))
        {
            if (ToScreen(p, vp, w, h) is Point s)
                line.Points.Add(s);
        }
        MeasureOverlay.Children.Add(line);
    }

    private void DrawDimension(Dimension d, Matrix4 vp, float w, float h, Brush brush, string before = "", string after = "")
    {
        if (ToScreen(d.A, vp, w, h) is not Point a || ToScreen(d.B, vp, w, h) is not Point b)
            return;
        switch (d.Kind)
        {
            case DimensionKind.Linear:
                Segment(a, b, brush, 1.5);
                Arrow(b, a, brush);
                Arrow(a, b, brush);
                Label(Offset(a, b), before + L(d.Value) + after, brush);
                break;
            case DimensionKind.Radius:
                Segment(a, b, brush, 1.5);
                Arrow(a, b, brush);
                Cross(a, 5, brush, 1.5);
                Label(Offset(a, b), before + "R" + L(d.Value) + after, brush);
                break;
            case DimensionKind.Diameter:
                Segment(a, b, brush, 1.5);
                Arrow(b, a, brush);
                Arrow(a, b, brush);
                Label(Offset(a, b), before + "Ø" + L(d.Value) + after, brush);
                break;
            case DimensionKind.Angle when ToScreen(d.C, vp, w, h) is Point c:
            {
                // An arc between the two legs on screen, at a radius that fits the shorter leg.
                double r = Math.Clamp(Math.Min((b - a).Length, (c - a).Length) * 0.6, 24, 90);
                double ab = Math.Atan2(b.Y - a.Y, b.X - a.X), ac = Math.Atan2(c.Y - a.Y, c.X - a.X);
                double span = ac - ab;
                while (span > Math.PI) span -= 2 * Math.PI;
                while (span < -Math.PI) span += 2 * Math.PI;
                Segment(a, a + (b - a) * Math.Min(1, (r + 12) / Math.Max(1, (b - a).Length)), brush, 1);
                Segment(a, a + (c - a) * Math.Min(1, (r + 12) / Math.Max(1, (c - a).Length)), brush, 1);
                var arc = new Polyline { Stroke = brush, StrokeThickness = 1.5 };
                for (int k = 0; k <= 32; k++)
                {
                    double t = ab + span * k / 32;
                    arc.Points.Add(new Point(a.X + r * Math.Cos(t), a.Y + r * Math.Sin(t)));
                }
                MeasureOverlay.Children.Add(arc);
                double mid = ab + span / 2;
                Label(new Point(a.X + (r + 18) * Math.Cos(mid), a.Y + (r + 18) * Math.Sin(mid)), before + Angle(d.Value) + after, brush);
                break;
            }
        }
    }

    /// <summary>Where the value of a dimension from a to b goes: at its middle, a little off the line.</summary>
    private static Point Offset(Point a, Point b)
    {
        var mid = new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2);
        var along = b - a;
        if (along.Length < 1e-6)
            return mid + new Vector(0, -14);
        var normal = new Vector(-along.Y, along.X);
        normal.Normalize();
        if (normal.Y > 0)
            normal = -normal; // above the line
        return mid + normal * 14;
    }

    private void Segment(Point a, Point b, Brush brush, double thickness) =>
        MeasureOverlay.Children.Add(new Line { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, Stroke = brush, StrokeThickness = thickness });

    /// <summary>An arrowhead at <paramref name="tip"/>, pointing away from <paramref name="from"/>.</summary>
    private void Arrow(Point from, Point tip, Brush brush)
    {
        var dir = tip - from;
        if (dir.Length < 12)
            return;
        dir.Normalize();
        var side = new Vector(-dir.Y, dir.X);
        var head = new Polygon { Fill = brush };
        head.Points.Add(tip);
        head.Points.Add(tip - dir * 9 + side * 3.5);
        head.Points.Add(tip - dir * 9 - side * 3.5);
        MeasureOverlay.Children.Add(head);
    }

    private void Cross(Point c, double size, Brush brush, double thickness)
    {
        Segment(new Point(c.X - size, c.Y), new Point(c.X + size, c.Y), brush, thickness);
        Segment(new Point(c.X, c.Y - size), new Point(c.X, c.Y + size), brush, thickness);
    }

    private void Marker(Point p, Brush brush)
    {
        var square = new Rectangle { Width = 7, Height = 7, Fill = brush };
        Canvas.SetLeft(square, p.X - 3.5);
        Canvas.SetTop(square, p.Y - 3.5);
        MeasureOverlay.Children.Add(square);
    }

    /// <summary>The snap mark, as in CAD programs: □ end, △ middle, ○ centre, × intersection, ⊕ hole, ⊥ perpendicular.</summary>
    private void Glyph(SnapKind kind, Point p)
    {
        const double s = 6;
        Shape shape;
        switch (kind)
        {
            case SnapKind.End:
                shape = new Rectangle { Width = 2 * s, Height = 2 * s };
                Canvas.SetLeft(shape, p.X - s);
                Canvas.SetTop(shape, p.Y - s);
                break;
            case SnapKind.Middle:
                var triangle = new Polygon();
                triangle.Points.Add(new Point(p.X, p.Y - s - 1));
                triangle.Points.Add(new Point(p.X + s + 1, p.Y + s));
                triangle.Points.Add(new Point(p.X - s - 1, p.Y + s));
                shape = triangle;
                break;
            case SnapKind.Centre or SnapKind.Hole:
                shape = new Ellipse { Width = 2 * s + 2, Height = 2 * s + 2 };
                Canvas.SetLeft(shape, p.X - s - 1);
                Canvas.SetTop(shape, p.Y - s - 1);
                if (kind == SnapKind.Hole)
                    Cross(p, s + 3, SnapBrush, 1.5);
                break;
            case SnapKind.Intersection:
                Segment(new Point(p.X - s, p.Y - s), new Point(p.X + s, p.Y + s), SnapBrush, 2);
                Segment(new Point(p.X - s, p.Y + s), new Point(p.X + s, p.Y - s), SnapBrush, 2);
                return;
            case SnapKind.Perpendicular:
                Segment(new Point(p.X - s, p.Y + s), new Point(p.X + s, p.Y + s), SnapBrush, 2);
                Segment(new Point(p.X, p.Y + s), new Point(p.X, p.Y - s), SnapBrush, 2);
                return;
            default:
                var diamond = new Polygon();
                diamond.Points.Add(new Point(p.X, p.Y - s));
                diamond.Points.Add(new Point(p.X + s, p.Y));
                diamond.Points.Add(new Point(p.X, p.Y + s));
                diamond.Points.Add(new Point(p.X - s, p.Y));
                shape = diamond;
                break;
        }
        shape.Stroke = SnapBrush;
        shape.StrokeThickness = 2;
        MeasureOverlay.Children.Add(shape);
    }

    private void Label(Point at, string text, Brush foreground, bool centred = true)
    {
        var label = new Border
        {
            Background = LabelBackground,
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(4, 1, 4, 1),
            Child = new TextBlock { Text = text, Foreground = foreground, FontFamily = Mono, FontSize = 12 },
        };
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(label, centred ? at.X - label.DesiredSize.Width / 2 : at.X);
        Canvas.SetTop(label, centred ? at.Y - label.DesiredSize.Height / 2 : at.Y);
        MeasureOverlay.Children.Add(label);
    }
}
