using Avalonia.Controls.Shapes;
using CutSight.Desktop.Rendering;
using CutSight.Core.Geometry;
using CutSight.Core.Measure;
using OpenTK.Mathematics;

namespace CutSight.Desktop;

public partial class ViewerControl
{
    private readonly SectionPage _sectionPage = new();
    private int _sectionAxis;
    private bool _sectionOther;

    /// <summary>Where it was put on each axis, mm; null for the middle.</summary>
    private readonly double?[] _sectionAt = new double?[3];

    private void SetUpSectionPage()
    {
        _sectionPage.Moved += (axis, at) => MoveSection(axis, at ?? _sectionAt[axis], _sectionOther);
        _sectionPage.Turned += () => MoveSection(_sectionAxis, _sectionAt[_sectionAxis], !_sectionOther);
    }

    private void Section_Click(object sender, RoutedEventArgs e)
    {
        // A lathe has nothing to choose: the quarter towards the viewer is cut away.
        if (SectionButton.IsChecked == true && !_toolpath.IsTurning)
            OpenSide(SidePageKind.Section);
        else if (_side == SidePageKind.Section)
            CloseSide();
        RefreshSection();
        View.Draw();
        ViewHost.Focus();
    }

    private void MoveSection(int axis, double? at, bool other)
    {
        (_sectionAxis, _sectionAt[axis], _sectionOther) = (axis, at, other);
        RefreshSection();
        View.Draw();
    }

    /// <summary>The place of the section on its axis, inside what there is to cut.</summary>
    private double? SectionLevel => SectionSpan(_sectionAxis) is var (min, max) ? Math.Clamp(_sectionAt[_sectionAxis] ?? (min + max) / 2, min, max) : null;

    private void RefreshSection()
    {
        bool on = SectionButton.IsChecked == true;
        if (_toolpath.IsTurning)
        {
            // The quarter towards the viewer is cut away, instead of a plane that moves.
            if (_side == SidePageKind.Section)
                CloseSide();
            _renderer.SetSection(-1, 0, false);
            UpdateStockView();
            return;
        }
        double? level = on ? SectionLevel : null;
        _renderer.SetSection(level is null ? -1 : _sectionAxis, level ?? 0, _sectionOther);
        if (_side == SidePageKind.Section)
            ShowSection();
    }

    private void ShowSection()
    {
        double On(Vec3 p) => _sectionAxis switch { 0 => p.X, 1 => p.Y, _ => p.Z };
        IReadOnlyList<double> holes = _sectionAxis == 2 ? [] : [.. (_sectionHoles.Of == _toolpath ? _sectionHoles.Holes : (_sectionHoles = (_toolpath, GeometryMeasure.Holes(_toolpath))).Holes)
            .Select(h => Math.Round(On(h.Position), 3)).Distinct().Order()];
        var deepest = _toolpath.ProgrammedMoves.Where(m => !m.IsRapid).MinBy(m => m.End.Z);
        _sectionPage.Show(new(_sectionAxis, SectionLevel ?? 0, _sectionOther, SectionSpan(_sectionAxis), holes, _sectionAxis == 2 || deepest is null ? null : On(deepest.End), _toolpath.InchUnits));
    }

    private (CutSight.Core.Toolpaths.Toolpath? Of, IReadOnlyList<SnapPoint> Holes) _sectionHoles = (null, []);

    /// <summary>A click on the part puts the section there.</summary>
    private bool ClickSection(Point mouse)
    {
        if (_side != SidePageKind.Section || _simActive || MeasureButton.IsChecked == true)
            return false;
        var (origin, direction) = RayAt(mouse);
        var map = StockCheck.IsChecked == true ? ReadyStock : null;
        if (map is null || _renderer.ToSection(origin, direction) is not { } from || map.Raycast(from, direction) is not { } hit)
            return false;
        MoveSection(_sectionAxis, Math.Round(_sectionAxis switch { 0 => hit.Point.X, 1 => hit.Point.Y, _ => hit.Point.Z }, 2), _sectionOther);
        return true;
    }

    /// <summary>From where to where the section can go along an axis (0 X, 1 Y, 2 Z): over the path and the stock shown.</summary>
    private (double Min, double Max)? SectionSpan(int axis)
    {
        var bounds = _toolpath.Bounds;
        if (StockCheck.IsChecked == true && _stock is { } stock)
            bounds = bounds.Union(new Bounds3(stock.Min, stock.Max));
        if (bounds.IsEmpty)
            return null;
        double Coordinate(Vec3 p) => axis switch { 0 => p.X, 1 => p.Y, _ => p.Z };
        double min = Coordinate(bounds.Min), max = Coordinate(bounds.Max);
        return max > min ? (min, max) : null;
    }

    private (float Yaw, float Pitch, bool Lathe)? _cubeView;
    private static readonly Dictionary<string, IBrush> CubeBrushes = new();
    private Point? _cubeDown;
    private Point _cubeLast;
    private bool _cubeDragged;

    // The cube is redrawn on every turn of the view: one frozen brush per colour, not one per tile and frame.
    private static IBrush CubeBrush(string colour) => CubeBrushes.TryGetValue(colour, out var brush) ? brush : CubeBrushes[colour] = PageParts.Fixed(colour);

    private const double CubeSize = 128;  // the canvas
    private const double CubeScale = 30;  // pixels per unit of the cube (it spans -1 … 1)
    private const float CubeBevel = 0.62f; // faces span ±0.62; the rest is the bevel of the edges and corners

    private static readonly Color CubeBase = Color.FromRgb(178, 186, 198);
    private static readonly Color CubeHot = Color.FromRgb(79, 195, 247);

    /// <summary>
    /// The view cube, bevelled as in CAD programs: 6 faces, 12 edges and 8 corners, each one place to
    /// click (26 directions); shaded by how it faces the viewer, labels lying on the faces. Arrows around
    /// it turn the view by 90°, the house goes back to the isometric view; dragging the cube turns the view.
    /// </summary>
    private void DrawViewCube()
    {
        var orientation = (_camera.Yaw, _camera.Pitch, _camera.Lathe);
        if (_cubeView == orientation)
            return;
        _cubeView = orientation;
        ViewCube.Children.Clear();
        // The cube is drawn in the camera's own axes: its front is where the operator stands, also at a lathe.
        var right = _camera.FromProgram(_camera.Right);
        var up = _camera.FromProgram(_camera.Up);
        var eye = -_camera.FromProgram(_camera.Forward);
        const double c = CubeSize / 2;
        Point Screen(Vector3 v) => new(c + CubeScale * Vector3.Dot(v, right), c - CubeScale * Vector3.Dot(v, up));
        float a = CubeBevel;

        // The axes at the cube's lower corner, behind it (X red, Y green, Z blue).
        var corner = _camera.FromProgram(new Vector3(-1.05f, -1.05f, -1.05f));
        foreach (var (programAxis, colour) in new[] { (Vector3.UnitX, "#E05050"), (Vector3.UnitY, "#50C060"), (Vector3.UnitZ, "#4A7FE0") })
        {
            var axis = _camera.FromProgram(programAxis);
            var p0 = Screen(corner);
            var p1 = Screen(corner + axis * 2.6f);
            ViewCube.Children.Add(new Line
            {
                StartPoint = p0, EndPoint = p1, Stroke = CubeBrush(colour), StrokeThickness = 1.5, IsHitTestVisible = false,
            });
        }

        void Region(Vector3 direction, Vector3[] corners)
        {
            var normal = Vector3.Normalize(direction);
            float facing = Vector3.Dot(normal, eye);
            if (facing < 0.01f)
                return;
            // Lit from the viewer: the more it faces you, the lighter.
            double light = 0.45 + 0.55 * facing;
            var fill = new SolidColorBrush(Color.FromRgb(
                (byte)(CubeBase.R * light), (byte)(CubeBase.G * light), (byte)(CubeBase.B * light)));
            var region = new Polygon
            {
                Fill = fill,
                Stroke = CubeBrush("#55303540"),
                StrokeThickness = 0.8,
                StrokeJoin = PenLineJoin.Round,
                Cursor = Cursors.Hand,
                [ToolTip.TipProperty] = CubeTip(direction),
                Tag = direction,
            };
            foreach (var p in corners)
                region.Points.Add(Screen(p));
            var hot = new SolidColorBrush(Color.FromRgb(
                (byte)(CubeHot.R * light), (byte)(CubeHot.G * light), (byte)(CubeHot.B * light)));
            region.PointerEntered += (_, _) => region.Fill = hot;
            region.PointerExited += (_, _) => region.Fill = fill;
            ViewCube.Children.Add(region);
        }

        var axes = new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ };
        Vector3 V(int k, float sk, int l, float sl, int m, float sm)
        {
            var v = new Vector3();
            v[k] = sk;
            v[l] = sl;
            v[m] = sm;
            return v;
        }
        // Faces: |x| = 1, the other two within ±a.
        for (int k = 0; k < 3; k++)
        {
            int l = (k + 1) % 3, m = (k + 2) % 3;
            foreach (float s in new[] { 1f, -1f })
                Region(axes[k] * s, [V(k, s, l, -a, m, -a), V(k, s, l, a, m, -a), V(k, s, l, a, m, a), V(k, s, l, -a, m, a)]);
        }
        // Edges: between two faces, along the third axis.
        for (int k = 0; k < 3; k++)
        {
            int l = (k + 1) % 3, m = (k + 2) % 3; // the edge runs along m
            foreach (float sk in new[] { 1f, -1f })
                foreach (float sl in new[] { 1f, -1f })
                    Region(axes[k] * sk + axes[l] * sl,
                        [V(k, sk, l, sl * a, m, -a), V(k, sk, l, sl * a, m, a), V(k, sk * a, l, sl, m, a), V(k, sk * a, l, sl, m, -a)]);
        }
        // Corners: a triangle between three faces.
        foreach (float sx in new[] { 1f, -1f })
            foreach (float sy in new[] { 1f, -1f })
                foreach (float sz in new[] { 1f, -1f })
                    Region(new Vector3(sx, sy, sz),
                        [new Vector3(sx, sy * a, sz * a), new Vector3(sx * a, sy, sz * a), new Vector3(sx * a, sy * a, sz)]);

        // The labels, drawn on their faces (an affine map of the text onto the face as seen).
        void FaceLabel(Vector3 normal, Vector3 textRight, Vector3 textUp, string text)
        {
            float facing = Vector3.Dot(normal, eye);
            if (facing < 0.2f)
                return;
            var block = new TextBlock { Text = text, FontSize = 20, FontWeight = FontWeight.Bold,
                Foreground = CubeBrush("#1C2028"), IsHitTestVisible = false };
            block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double width = block.DesiredSize.Width, height = block.DesiredSize.Height;
            float half = a * 0.9f;
            float halfUp = half * (float)(height / width);
            var origin = Screen(normal - textRight * half + textUp * halfUp);
            var along = Screen(normal + textRight * half + textUp * halfUp);
            var down = Screen(normal - textRight * half - textUp * halfUp);
            block.RenderTransform = new MatrixTransform(new Matrix(
                (along.X - origin.X) / width, (along.Y - origin.Y) / width,
                (down.X - origin.X) / height, (down.Y - origin.Y) / height, origin.X, origin.Y));
            block.RenderTransformOrigin = RelativePoint.TopLeft;
            block.Opacity = Math.Clamp((facing - 0.2) / 0.3, 0, 1);
            ViewCube.Children.Add(block);
        }
        FaceLabel(-Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ, T("FRONT"));
        FaceLabel(Vector3.UnitY, -Vector3.UnitX, Vector3.UnitZ, T("BACK"));
        FaceLabel(Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, T("RIGHT"));
        FaceLabel(-Vector3.UnitX, -Vector3.UnitY, Vector3.UnitZ, T("LEFT"));
        FaceLabel(Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, T("TOP"));
        FaceLabel(-Vector3.UnitZ, Vector3.UnitX, -Vector3.UnitY, T("BOTTOM"));

        // Arrows: turn the view by 90° (left / right about Z, up / down over the top), and the house.
        void Arrow(string tag, string tip, params Point[] points)
        {
            var arrow = new Polygon
            {
                Fill = CubeBrush("#8C9AA6B4"), Cursor = Cursors.Hand, [ToolTip.TipProperty] = tip, Tag = tag,
            };
            foreach (var p in points)
                arrow.Points.Add(p);
            arrow.PointerEntered += (_, _) => arrow.Fill = CubeBrush(CubeHover);
            arrow.PointerExited += (_, _) => arrow.Fill = CubeBrush("#8C9AA6B4");
            ViewCube.Children.Add(arrow);
        }
        const double e = CubeSize - 2;
        Arrow("up", T("Turn the view up by 90°"), new Point(c - 8, 10), new Point(c + 8, 10), new Point(c, 2));
        Arrow("down", T("Turn the view down by 90°"), new Point(c - 8, e - 8), new Point(c + 8, e - 8), new Point(c, e));
        Arrow("left", T("Turn the view left by 90°"), new Point(10, c - 8), new Point(10, c + 8), new Point(2, c));
        Arrow("right", T("Turn the view right by 90°"), new Point(e - 8, c - 8), new Point(e - 8, c + 8), new Point(e, c));
        Arrow("home", T("Isometric view (1)"), new Point(e - 16, 10), new Point(e - 9, 3), new Point(e - 2, 10), new Point(e - 4, 10),
            new Point(e - 4, 17), new Point(e - 14, 17), new Point(e - 14, 10));
    }

    private const string CubeHover = "#4FC3F7";

    private static string CubeTip(Vector3 d)
    {
        var parts = new List<string>();
        if (d.Z > 0) parts.Add(T("above"));
        if (d.Z < 0) parts.Add(T("below"));
        if (d.Y < 0) parts.Add(T("the front"));
        if (d.Y > 0) parts.Add(T("the back"));
        if (d.X > 0) parts.Add(T("the right"));
        if (d.X < 0) parts.Add(T("the left"));
        return T($"View from {string.Join(", ", parts)} · drag to turn");
    }

    private void ViewCube_MouseDown(object? sender, PointerPressedEventArgs e)
    {
        if (e.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
            return;
        _cubeDown = _cubeLast = e.GetPosition(ViewCube);
        _cubeDragged = false;
        _camera.BeginOrbit();
        e.Pointer.Capture(ViewCube);
        e.Handled = true;
    }

    private void ViewCube_MouseMove(object? sender, PointerEventArgs e)
    {
        if (_cubeDown is not Point down)
            return;
        var p = e.GetPosition(ViewCube);
        if (Far(p, down))
            _cubeDragged = true;
        if (_cubeDragged)
        {
            _camera.Orbit((float)(p.X - _cubeLast.X) * 2, (float)(p.Y - _cubeLast.Y) * 2, TurnsAbout());
            View.Draw();
        }
        _cubeLast = p;
    }

    private void ViewCube_MouseUp(object? sender, PointerReleasedEventArgs e)
    {
        if (_cubeDown is null || e.InitialPressMouseButton != MouseButton.Left)
            return;
        _cubeDown = null;
        e.Pointer.Capture(null);
        e.Handled = true;
        if (_cubeDragged)
            return;
        // A click: the tile under the mouse (hit-tested, as the capture sends every event to the canvas).
        switch (ViewCube.InputHitTest(e.GetPosition(ViewCube)))
        {
            case Control { Tag: Vector3 direction }:
                LookFrom(Keyboard.Modifiers.HasFlag(KeyModifiers.Shift) ? -direction : direction);
                break;
            case Control { Tag: string turn }:
                TurnView(turn);
                break;
        }
    }

    /// <summary>
    /// What the view turns about: the middle of the stock, as long as that is in the view. A path with high retracts has its middle elsewhere,
    /// and in each clamping somewhere else.
    /// </summary>
    private Vector3? TurnsAbout()
    {
        double w = ViewHost.Bounds.Width, h = ViewHost.Bounds.Height;
        if (_stock is not { } stock || _toolpath.IsTurning || w < 1 || h < 1)
            return null;
        var middle = _renderer.ToLocal((stock.Min + stock.Max) * 0.5);
        var away = middle - _camera.Target;
        float half = _camera.ViewHeight / 2;
        return Math.Abs(Vector3.Dot(away, _camera.Up)) < half && Math.Abs(Vector3.Dot(away, _camera.Right)) < half * w / h ? middle : null;
    }

    /// <summary>The arrows around the cube: 90° about Z (left, right), or 90° over the top (up, down).</summary>
    private void TurnView(string turn)
    {
        const float quarter = MathF.PI / 2;
        switch (turn)
        {
            case "home":
                SetView(StandardView.Isometric);
                return;
            case "left" or "right":
                _camera.Yaw = MathF.Round(_camera.Yaw / quarter) * quarter + (turn == "left" == MathF.Cos(_camera.Pitch) > -1e-3f ? quarter : -quarter);
                break;
            default:
                float pitch = MathF.Round(_camera.Pitch / quarter) * quarter + (turn == "up" ? quarter : -quarter);
                _camera.Pitch = MathF.IEEERemainder(pitch, 2 * MathF.PI);
                break;
        }
        View.Draw();
        ViewHost.Focus();
    }

    private void LookFrom(Vector3 direction)
    {
        direction = Vector3.Normalize(direction);
        bool vertical = MathF.Abs(direction.X) < 1e-4f && MathF.Abs(direction.Y) < 1e-4f;
        _camera.Yaw = vertical ? -MathF.PI / 2 : MathF.Atan2(direction.Y, direction.X);
        _camera.Pitch = Math.Clamp(MathF.Asin(direction.Z), -89.9f * MathF.PI / 180f, 89.9f * MathF.PI / 180f);
        View.Draw();
        ViewHost.Focus();
    }
}
