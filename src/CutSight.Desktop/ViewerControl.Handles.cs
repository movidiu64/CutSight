using System.Globalization;
using CutSight.Desktop.Rendering;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Setup;
using OpenTK.Mathematics;

namespace CutSight.Desktop;

/// <summary>
/// Arrows in the 3D view: pulling one changes the size, the place or the level it stands for, and the page beside it follows. With them the
/// dimensions, the names of the zero points and what is hit.
/// </summary>
public partial class ViewerControl
{
    /// <summary>An arrow in the view.</summary>
    /// <param name="Id">The field of the page that shows the same size.</param>
    /// <param name="Axis">0 X, 1 Y, 2 Z.</param>
    /// <param name="Start">The value when it is taken hold of.</param>
    /// <param name="Pull">Gets the new value: the start and the way pulled along the axis.</param>
    private sealed record Handle(string Id, Vec3 At, int Axis, double Start, Action<double> Pull);

    private sealed record Dimension3(string Id, Vec3 A, Vec3 B, Vec3 Out, string Text);

    private static readonly IBrush[] HandleColours = [PageParts.Brush("#FF7F7F"), PageParts.Brush("#6FDC86"), PageParts.Brush("#7FA6FF")];
    private static readonly Pen SizeLine = Line("#B0E6EDF6", 1), HotLine = Line("#4FC3F7", 1.4), EdgeLine = Line("#804FC3F7", 1), GhostLine = Line("#90C9D2DE", 1), ModelLine = Line("#D0FFC857", 1.2);

    private static readonly IBrush DeepDot = PageParts.Fixed("#EB4D47"), LeftDot = PageParts.Fixed("#5994F2"), ZeroDot = PageParts.Fixed("#4FC3F7"), FreeDot = PageParts.Fixed("#F2F2F2");

    private IReadOnlyList<Handle> _handles = [];
    private List<(Handle Handle, Point At, Vector Way, double PixelsPerMm)> _handlePlaces = [];
    private List<(string Id, Rect Place)> _sizeLabels = [];
    private string? _handleHover;

    /// <summary>The points of the part that its zero can be on, and where they are on the screen.</summary>
    private List<(ZeroPoint Point, Point At)> _partPoints = [];

    /// <summary>The arrow being pulled: where the mouse took it, and how the screen moves along its axis.</summary>
    private (Handle Handle, Point From, Vector Way, double PixelsPerMm)? _pull;

    private static Pen Line(string colour, double width)
    {
        var pen = new Pen(PageParts.Brush(colour), width);
        return pen;
    }

    private static Vec3 Unit(int axis) => StockEdit.With(default, axis, 1);

    /// <summary>A point on the screen, also of what the section cuts away; null when it cannot be shown.</summary>
    private Point? OnScreen(Vec3 p, Matrix4 vp, float w, float h) =>
        ToolpathRenderer.Project(_renderer.ToLocal(p), vp, w, h, out var s) && Math.Abs(s.X) < 1e5 && Math.Abs(s.Y) < 1e5 ? new Point(s.X, s.Y) : null;

    // ---------------------------------------------------------------- drawing

    /// <summary>With every frame: the camera may have turned.</summary>
    private void DrawHandles(Matrix4 vp, float w, float h)
    {
        var strokes = new List<HandleLayer.Stroke>();
        var arrows = new List<HandleLayer.Arrow>();
        var labels = new List<HandleLayer.Label>();
        var dots = new List<HandleLayer.Dot>();
        (_handlePlaces, _sizeLabels, _handles, _partPoints) = ([], [], [], []);
        if (w >= 1 && h >= 1 && !_simActive)
        {
            if (SetupIsOpen && _setup.Draft is { } draft)
                DrawSetup(draft);
            else if (_side == SidePageKind.Section && !_toolpath.IsTurning && SectionLevel is double level)
                DrawSection(level);
            else if (_side == SidePageKind.Edit && _edit.Tool == EditTool.Shift && !_toolpath.Bounds.IsEmpty)
                DrawShift(_edit.Shift);
        }
        if (_side == SidePageKind.Compare && PlacesModel && w >= 1 && h >= 1)
            DrawModel();
        else if (_side == SidePageKind.Compare)
            DrawPlaces();
        HandleOverlay.Show(strokes, arrows, labels, dots);

        // At the corner of the part that is best in sight, beside the panels.
        void DrawSection(double level)
        {
            var bounds = _toolpath.Bounds;
            if (StockCheck.IsChecked == true && _stock is { } stock)
                bounds = bounds.Union(new Bounds3(stock.Min, stock.Max));
            var free = new Point((w - InfoPanel.Bounds.Width * InterfaceScale) / 2, h * 0.6);
            var corner = new[] { (0, 0), (0, 1), (1, 0), (1, 1) }.Select(c =>
            {
                int a = _sectionAxis == 0 ? 1 : 0, b = _sectionAxis == 2 ? 1 : 2;
                return StockEdit.With(StockEdit.With(StockEdit.With(default, _sectionAxis, level), a, StockEdit.On(c.Item1 == 0 ? bounds.Min : bounds.Max, a)), b, StockEdit.On(c.Item2 == 0 ? bounds.Min : bounds.Max, b));
            }).MinBy(c => OnScreen(c, vp, w, h) is Point p ? p.DistanceTo(free) : double.MaxValue);
            _handles = [new("cut", corner, _sectionAxis, level, v => MoveSection(_sectionAxis, v, _sectionOther))];
            Arrow(_handles[0]);
            if (OnScreen(corner, vp, w, h) is Point p)
                labels.Add(new($"{"XYZ"[_sectionAxis]}{Shown(level)}", p + new Vector(0, 34), HandleLayer.LabelKind.Size));
        }

        void DrawShift(Vec3 shift)
        {
            var middle = _toolpath.Bounds.Center + shift;
            _handles = [.. Enumerable.Range(0, 3).Select(axis => new Handle("shift", middle + Unit(axis) * (60 * _camera.ViewHeight / h), axis, StockEdit.On(shift, axis),
                v => _edit.Shift = StockEdit.With(_edit.Shift, axis, v)))];
            foreach (var handle in _handles)
                Arrow(handle);
            if (shift != default)
                Segment(_toolpath.Bounds.Center, middle, HotLine);
        }

        void DrawPlaces()
        {
            for (int i = Math.Min(_places.Count, ComparePage.Listed) - 1; i >= 0; i--)
            {
                var place = _places[i];
                if (i == _placeAt || OnScreen(place.At, vp, w, h) is not Point p)
                    continue;
                dots.Add(new(p, place.Off < 0 ? DeepDot : LeftDot, false));
            }
            if (_placeAt < 0 || _placeAt >= _places.Count || OnScreen(_places[_placeAt].At, vp, w, h) is not Point at)
                return;
            double off = _places[_placeAt].Off;
            dots.Add(new(at, off < 0 ? DeepDot : LeftDot, true));
            labels.Add(new($"{(off > 0 ? "+" : "−")}{Shown(Math.Round(Math.Abs(off), 3))} {UnitName}", at - new Vector(0, 24), off < 0 ? HandleLayer.LabelKind.Error : HandleLayer.LabelKind.Hot));
        }

        void DrawSetup(SetupDraft setup)
        {
            var sizes = new List<Dimension3>();
            switch (_setup.Step)
            {
                case SetupStep.Stock when setup is { Source: StockSource.Earlier, Place: { } place }:
                    if (setup.Stock is { Part: not null } part)
                        PartPoints(part, place);
                    break;
                case SetupStep.Stock when setup.Stock is { Shape: not (StockShape.Mesh or StockShape.Part) } stock:
                    Outline(stock, default, EdgeLine);
                    _handles = StockHandles(stock);
                    sizes.AddRange(SizesOf(stock));
                    break;
                case SetupStep.Fixture:
                    _handles = FixtureHandles(setup, sizes);
                    foreach (var hit in (_review?.Hits ?? []).Take(4))
                    {
                        if (OnScreen(hit.Place, vp, w, h) is not Point at)
                            continue;
                        at -= new Vector(0, 26);
                        while (labels.Exists(l => Math.Abs(l.At.Y - at.Y) < 22 && Math.Abs(l.At.X - at.X) < 170))
                            at -= new Vector(0, 23); // one above the other
                        labels.Add(new(hit.Text.Local, at, HandleLayer.LabelKind.Error));
                    }
                    break;
                case SetupStep.Zero:
                    Zeros(setup.Stock);
                    break;
            }
            foreach (var size in sizes)
                Size(size);
            foreach (var handle in _handles)
                Arrow(handle);
        }

        // The points that the zero can be on, on the box round what is left of the part.
        void PartPoints(StockBox part, PartPlace place)
        {
            Outline(part, default, EdgeLine);
            if (place.IsSame)
            {
                Mark(T("Zero"), default);
                return;
            }
            var box = new Bounds3(part.Min, part.Max);
            var zero = place.Zero ?? Core.Machining.ZeroPoint.Usual;
            foreach (var point in PartPlace.Points)
            {
                if (OnScreen(point.On(box), vp, w, h) is not Point at || (point == default && zero != default))
                    continue; // the one inside is chosen on the page
                _partPoints.Add((point, at));
                dots.Add(new(at, point == zero ? ZeroDot : FreeDot, point == zero));
            }
            Mark(T("Zero"), default);
        }

        // The model that is being put in its place: its edges, also through the stock, and the points that the zero can be on.
        void DrawModel()
        {
            if (_model is null || _part is null)
                return;
            var to = _modelPlace?.From(_model.Bounds) ?? Affine3.Identity;
            foreach (var (a, b) in ModelEdges())
                Segment(to.Apply(a), to.Apply(b), ModelLine);
            var box = new StockBox(_part.Bounds.Min, _part.Bounds.Max);
            if (_modelPlace is not { } place)
            {
                Outline(box, default, EdgeLine);
                Mark(T("Zero"), default);
                return;
            }
            PartPoints(box, place);
            if (_toolpath.IsTurning)
            {
                _partPoints.RemoveAll(p => (p.Point.X, p.Point.Y) != (0, 0)); // its axis is the axis of the lathe
                dots.RemoveAll(d => !_partPoints.Exists(p => p.At == d.At));
            }
        }

        void Segment(Vec3 a, Vec3 b, Pen pen)
        {
            if (OnScreen(a, vp, w, h) is Point p && OnScreen(b, vp, w, h) is Point q)
                strokes.Add(new(p, q, pen));
        }

        void Outline(StockBox stock, Vec3 by, Pen pen)
        {
            if (!stock.IsRound)
            {
                Box(stock.Min + by, stock.Max + by, pen);
                return;
            }
            const int Sides = 48;
            double r = stock.Diameter / 2;
            bool lying = stock.Shape == StockShape.Bar;
            var (low, high) = lying ? (stock.Min.X, stock.Max.X) : (stock.Min.Z, stock.Max.Z);
            Vec3 Rim(int k, double end)
            {
                var (sin, cos) = Math.SinCos(Math.Tau * k / Sides);
                return (lying ? new Vec3(end, stock.CentreY + r * cos, stock.CentreZ + r * sin) : new Vec3(stock.CentreX + r * cos, stock.CentreY + r * sin, end)) + by;
            }
            for (int k = 0; k < Sides; k++)
            {
                Segment(Rim(k, low), Rim(k + 1, low), pen);
                Segment(Rim(k, high), Rim(k + 1, high), pen);
                if (k % 12 == 0)
                    Segment(Rim(k, low), Rim(k, high), pen);
            }
        }

        void Box(Vec3 a, Vec3 b, Pen pen)
        {
            foreach (double z in new[] { a.Z, b.Z })
            {
                Segment(new(a.X, a.Y, z), new(b.X, a.Y, z), pen);
                Segment(new(b.X, a.Y, z), new(b.X, b.Y, z), pen);
                Segment(new(b.X, b.Y, z), new(a.X, b.Y, z), pen);
                Segment(new(a.X, b.Y, z), new(a.X, a.Y, z), pen);
            }
            foreach (var (x, y) in new[] { (a.X, a.Y), (b.X, a.Y), (b.X, b.Y), (a.X, b.Y) })
                Segment(new(x, y, a.Z), new(x, y, b.Z), pen);
        }

        void Size(Dimension3 size)
        {
            bool hot = size.Id == _setup.Hot || size.Id == _handleHover || size.Id == _pull?.Handle.Id;
            var pen = hot ? HotLine : SizeLine;
            var (a, b) = (size.A + size.Out, size.B + size.Out);
            Segment(size.A, a + size.Out * 0.15, pen);
            Segment(size.B, b + size.Out * 0.15, pen);
            Segment(a, b, pen);
            if (OnScreen((a + b) * 0.5, vp, w, h) is not Point middle || OnScreen(a, vp, w, h) is not Point p || OnScreen(b, vp, w, h) is not Point q || (p.DistanceTo(q) < 8 && size.A != size.B))
                return; // seen from its end
            labels.Add(new(size.Text, middle, hot ? HandleLayer.LabelKind.Hot : HandleLayer.LabelKind.Size));
            _sizeLabels.Add((size.Id, new Rect(middle.X - 24, middle.Y - 11, 48, 22)));
        }

        void Arrow(Handle handle)
        {
            if (OnScreen(handle.At, vp, w, h) is not Point at || OnScreen(handle.At + Unit(handle.Axis) * 10, vp, w, h) is not Point there)
                return;
            var way = at.To(there);
            double pixels = way.Length / 10;
            if (way.Length < 1e-6 || pixels * _camera.ViewHeight / h < 0.12)
                return; // the axis points at the eye
            way = way.Normalize();
            _handlePlaces.Add((handle, at, way, pixels));
            arrows.Add(new(at, way, HandleColours[handle.Axis], handle.Id + handle.Axis + handle.At == _handleHoverKey || handle.Id == _pull?.Handle.Id && handle.Axis == _pull?.Handle.Axis));
        }

        // The zeros at their places, from the first: the stock stands on each.
        void Zeros(StockBox? stock)
        {
            var offsets = _setup.Offsets;
            if (offsets.Count == 0)
            {
                Mark("G54", default);
                return;
            }
            var first = offsets.OrderBy(o => o.Key).First();
            foreach (var (code, place) in offsets.OrderBy(o => o.Key))
            {
                var at = place - first.Value;
                Mark($"G{code}", at);
                if (stock is not null && code != first.Key)
                    Outline(stock, at, GhostLine);
            }
        }

        void Mark(string name, Vec3 at)
        {
            double long3 = 45 * _camera.ViewHeight / h;
            for (int axis = 0; axis < 3; axis++)
                Segment(at, at + Unit(axis) * long3, AxisPens[axis]);
            if (OnScreen(at, vp, w, h) is Point p)
                labels.Add(new(name, p + new Vector(0, 14), HandleLayer.LabelKind.Name));
        }
    }

    private static readonly Pen[] AxisPens = [Line("#FF7F7F", 2), Line("#6FDC86", 2), Line("#7FA6FF", 2)];

    private string? _handleHoverKey;

    private static string KeyOf(Handle handle) => handle.Id + handle.Axis + handle.At;

    private string Shown(double mm) => _toolpath.InchUnits ? (mm / 25.4).ToString("0.####", CultureInfo.InvariantCulture) : mm.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>The face takes the way pulled; an automatic stock becomes one of its own.</summary>
    private void PullFace(int axis, bool upper, double to)
    {
        if (_setup.Draft is not { Stock: { } stock } draft)
            return;
        _setup.Use(draft.WithStock(stock.IsRound ? StockSource.Round : StockSource.Block, StockEdit.MoveFace(stock, axis, upper, to)));
    }

    private List<Handle> StockHandles(StockBox stock)
    {
        var (min, max, middle) = (stock.Min, stock.Max, (stock.Min + stock.Max) * 0.5);
        var handles = new List<Handle>();
        if (_toolpath.IsTurning)
        {
            handles.Add(new("d", middle with { X = max.X }, 0, max.X, v => PullFace(0, true, v)));
            handles.Add(new("top", middle with { Z = max.Z }, 2, max.Z, v => PullFace(2, true, v)));
            handles.Add(new("z", middle with { Z = min.Z }, 2, min.Z, v => PullFace(2, false, v)));
            return handles;
        }
        if (stock.Shape == StockShape.Bar)
        {
            handles.Add(new("x", middle with { X = max.X }, 0, max.X, v => PullFace(0, true, v)));
            handles.Add(new("x", middle with { X = min.X }, 0, min.X, v => PullFace(0, false, v)));
            handles.Add(new("d", middle with { Z = max.Z }, 2, max.Z, v => PullFace(2, true, v)));
            return handles;
        }
        bool round = stock.Shape == StockShape.Cylinder;
        handles.Add(new(round ? "d" : "x", middle with { X = max.X }, 0, max.X, v => PullFace(0, true, v)));
        if (!round)
        {
            handles.Add(new("x", middle with { X = min.X }, 0, min.X, v => PullFace(0, false, v)));
            handles.Add(new("y", middle with { Y = min.Y }, 1, min.Y, v => PullFace(1, false, v)));
            handles.Add(new("y", middle with { Y = max.Y }, 1, max.Y, v => PullFace(1, true, v)));
        }
        // At a corner: the middle of the top is where the cuts are.
        var corner = round ? middle : new Vec3(max.X, max.Y, 0);
        handles.Add(new("top", corner with { Z = max.Z }, 2, max.Z, v => PullFace(2, true, v)));
        handles.Add(new("z", new Vec3(round ? middle.X : min.X, min.Y, min.Z), 2, min.Z, v => PullFace(2, false, v)));
        return handles;
    }

    private IEnumerable<Dimension3> SizesOf(StockBox stock)
    {
        var (min, max, size) = (stock.Min, stock.Max, stock.Size);
        double off = Math.Max(size.X, Math.Max(size.Y, size.Z)) * 0.1;
        if (_toolpath.IsTurning)
        {
            off = size.X * 0.12;
            yield return new("z", new Vec3(min.X, 0, min.Z), new Vec3(min.X, 0, max.Z), new Vec3(-off, 0, 0), Shown(size.Z));
            yield return new("d", new Vec3(min.X, 0, min.Z), new Vec3(max.X, 0, min.Z), new Vec3(0, 0, -off), "Ø" + Shown(size.X));
            yield break;
        }
        if (stock.Shape == StockShape.Bar)
        {
            yield return new("x", new Vec3(min.X, min.Y, min.Z), new Vec3(max.X, min.Y, min.Z), new Vec3(0, -off, 0), Shown(size.X));
            yield return new("d", new Vec3(max.X, max.Y, min.Z), new Vec3(max.X, max.Y, max.Z), new Vec3(off, 0, 0), "Ø" + Shown(size.Z));
            yield break;
        }
        bool round = stock.Shape == StockShape.Cylinder;
        yield return new(round ? "d" : "x", new Vec3(min.X, min.Y, min.Z), new Vec3(max.X, min.Y, min.Z), new Vec3(0, -off, 0), (round ? "Ø" : "") + Shown(size.X));
        if (!round)
            yield return new("y", new Vec3(max.X, min.Y, min.Z), new Vec3(max.X, max.Y, min.Z), new Vec3(off, 0, 0), Shown(size.Y));
        yield return new("z", new Vec3(max.X, max.Y, min.Z), new Vec3(max.X, max.Y, max.Z), new Vec3(off, 0, 0), Shown(size.Z));
    }

    private List<Handle> FixtureHandles(SetupDraft draft, List<Dimension3> sizes)
    {
        var handles = new List<Handle>();
        if (draft.Stock is not { } stock)
            return handles;
        double off = Math.Max(stock.Size.X, stock.Size.Y) * 0.08;
        if (draft.Vise is { } vise && vise.Jaws(stock) is [var jaw, ..])
        {
            int along = vise.AlongX ? 1 : 0;
            var middle = (jaw.Min + jaw.Max) * 0.5;
            handles.Add(new("grip", middle with { Z = vise.Top }, 2, vise.Top, v => Vise(now => now with { Top = Math.Max(v, stock.Min.Z + StockEdit.Least) })));
            double end = StockEdit.On(jaw.Max, along), centre = StockEdit.On(middle, along);
            handles.Add(new("vw", StockEdit.With(middle with { Z = vise.Top }, along, end), along, end, v => Vise(now => now with { Width = Math.Max(2 * (v - centre), 5) })));
            var low = vise.AlongX ? jaw.Min : new Vec3(jaw.Min.X, jaw.Min.Y, jaw.Min.Z);
            sizes.Add(new("grip", low, low with { Z = vise.Top }, vise.AlongX ? new Vec3(0, -off, 0) : new Vec3(-off, 0, 0), T($"holds {Shown(Math.Min(vise.Top, stock.Max.Z) - stock.Min.Z)}")));
            sizes.Add(new("vw", low with { Z = vise.Top }, StockEdit.With(low with { Z = vise.Top }, along, end), vise.AlongX ? new Vec3(-off, 0, 0) : new Vec3(0, -off, 0), Shown(vise.Width)));
        }
        if (_setup.Clamp < draft.Clamps.Count && draft.Clamps[_setup.Clamp] is { } item)
        {
            int index = _setup.Clamp;
            if (item.Strap is { } strap)
            {
                var bar = item.Pieces[0];
                var middle = (bar.Min + bar.Max) * 0.5;
                int along = strap.AlongX ? 1 : 0, across = 1 - along;
                bool lower = strap.Side is ClampSide.Left or ClampSide.Front;
                double tip = lower ? StockEdit.On(bar.Max, across) : StockEdit.On(bar.Min, across), edge = strap.Edge(stock);
                handles.Add(new("at", middle with { Z = bar.Max.Z }, along, strap.At, v => Strap(index, c => c with { At = v })));
                handles.Add(new("over", StockEdit.With(middle with { Z = bar.Max.Z }, across, tip), across, tip, v => Strap(index, c => c with { Over = Math.Max(lower ? v - edge : edge - v, 0.5) })));
                var from = StockEdit.With(StockEdit.With(new Vec3(0, 0, bar.Max.Z), across, edge), along, strap.At + strap.Width / 2);
                sizes.Add(new("over", from, StockEdit.With(from, across, tip), StockEdit.With(default, along, off), Shown(strap.Over)));
            }
            else
            {
                var bounds = item.Bounds;
                var middle = (bounds.Min + bounds.Max) * 0.5;
                for (int k = 0; k < 3; k++)
                {
                    int axis = k;
                    var at = StockEdit.With(middle, axis, StockEdit.On(bounds.Max, axis));
                    double start = StockEdit.On(bounds.Min, axis);
                    handles.Add(new("XYZ"[k].ToString(), at, axis, start, v =>
                    {
                        if (_setup.Draft is { } now && index < now.Clamps.Count)
                            _setup.Use(now.WithClamp(index, now.Clamps[index].Moved(Unit(axis) * (v - StockEdit.On(now.Clamps[index].Bounds.Min, axis)))));
                    }));
                }
            }
        }
        double r = stock.Diameter / 2;
        if (draft.Chuck is { AlongX: true } lying)
        {
            var (y, z) = TableChuck.Axis(stock, _toolpath.TurnedTable);
            double top = z + (lying.JawDiameter ?? lying.Diameter) / 2, end = lying.AtRight ? stock.Min.X : stock.Max.X, high = stock.Size.Z / 2;
            handles.Add(new("out", new Vec3(lying.Face, y, top), 0, lying.Face, v => _setup.Use(_setup.Draft! with { Chuck = _setup.Draft!.Chuck! with { Face = v } })));
            sizes.Add(new("out", new Vec3(lying.Face, y, z + high), new Vec3(end, y, z + high), new Vec3(0, 0, high * 0.4), T($"stands out {Shown(TableChuck.StandsOut(lying, stock))}")));
        }
        else if (draft.Chuck is { } chuck)
        {
            handles.Add(new("out", new Vec3((chuck.JawDiameter ?? chuck.Diameter) / 2, 0, chuck.Face), 2, chuck.Face, v => _setup.Use(_setup.Draft! with { Chuck = _setup.Draft!.Chuck! with { Face = v } })));
            sizes.Add(new("out", new Vec3(-r, 0, chuck.Face), new Vec3(-r, 0, stock.Max.Z), new Vec3(-r * 0.2, 0, 0), T($"stands out {Shown(stock.Max.Z - chuck.Face)}")));
        }
        if (draft.SecondChuck is { } second)
        {
            handles.Add(new("hz", new Vec3((second.JawDiameter ?? second.Diameter) / 2, 0, second.Face), 2, second.Face, v => _setup.Use(_setup.Draft! with { SecondChuck = _setup.Draft!.SecondChuck! with { Face = v } })));
            sizes.Add(new("hz", new Vec3(-r, 0, second.Face), new Vec3(-r, 0, stock.Max.Z), new Vec3(-r * 0.5, 0, 0), T($"holds {Shown(stock.Max.Z - second.Face)}")));
        }
        if (draft.Tailstock is { } tail)
            handles.Add(new("tz", new Vec3(0, 0, tail.Rest), 2, tail.Rest, v => _setup.Use(_setup.Draft! with { Tailstock = _setup.Draft!.Tailstock! with { Rest = v } })));
        return handles;

        void Vise(Func<Vise, Vise> change)
        {
            if (_setup.Draft is { Vise: { } now } current)
                _setup.Use(current with { Vise = change(now) });
        }

        void Strap(int index, Func<StrapClamp, StrapClamp> change)
        {
            if (_setup.Draft is { } current && index < current.Clamps.Count && current.Clamps[index].Strap is { } now)
                _setup.Use(current.WithStrap(index, change(now)));
        }
    }

    // ---------------------------------------------------------------- the mouse

    /// <summary>The arrow under the mouse.</summary>
    private (Handle Handle, Point At, Vector Way, double PixelsPerMm)? HandleAt(Point mouse)
    {
        foreach (var place in Enumerable.Reverse(_handlePlaces))
        {
            var off = place.At.To(mouse);
            double along = Vector.Dot(off, place.Way);
            if (Math.Abs(along) <= HandleLayer.Reach + 3 && (off - place.Way * along).Length <= 9)
                return place;
        }
        return null;
    }

    private bool TakeHandle(Point mouse)
    {
        if (HandleAt(mouse) is not { } place)
            return false;
        _pull = (place.Handle, mouse, place.Way, place.PixelsPerMm);
        View.Draw();
        return true;
    }

    private void PullHandle(Point mouse)
    {
        if (_pull is not { } pull)
            return;
        double value = pull.Handle.Start + Vector.Dot(pull.From.To(mouse), pull.Way) / pull.PixelsPerMm;
        bool fine = Keyboard.Modifiers.HasFlag(KeyModifiers.Alt);
        double step = _toolpath.InchUnits ? (fine ? 0.005 : 0.02) * 25.4 : fine ? 0.1 : 0.5;
        pull.Handle.Pull(Math.Round(Math.Round(value / step) * step, 6));
        View.Draw();
    }

    private void HoverHandle(Point mouse)
    {
        var place = HandleAt(mouse);
        string? key = place is { } found ? KeyOf(found.Handle) : null;
        if (key == _handleHoverKey)
            return;
        (_handleHoverKey, _handleHover) = (key, place?.Handle.Id);
        UpdateViewCursor();
        View.Draw();
    }

    /// <summary>A click in the view while the setup is open: true when it meant the setup.</summary>
    private bool ClickSetup(Point mouse)
    {
        if (!SetupIsOpen || _simActive || _setup.Draft is not { } draft)
            return false;
        if (_sizeLabels.Find(l => l.Place.Contains(mouse)) is { Id: { } id } && _setup.Enter(id))
            return true;
        if (_setup.Step == SetupStep.Stock && draft is { Source: StockSource.Earlier, Stock: { } part })
            return ClickPart(mouse, part);
        if (_setup.Step != SetupStep.Fixture || draft.Stock is not { } stock)
            return false;
        var (origin, direction) = RayAt(mouse);
        if (_setup.Adding)
        {
            if (Math.Abs(direction.Z) > 1e-9)
            {
                var at = origin + direction * ((stock.Max.Z - origin.Z) / direction.Z);
                _setup.AddClamp(at.X, at.Y);
            }
            return true;
        }
        int clamp = Enumerable.Range(0, draft.Clamps.Count).Select(i => (Index: i, Way: draft.Clamps[i].Pieces.Min(p => Meets(p, origin, direction))))
            .Where(c => !double.IsInfinity(c.Way)).OrderBy(c => c.Way).Select(c => c.Index).DefaultIfEmpty(-1).First();
        if (clamp < 0)
            return false;
        _setup.Choose(clamp);
        return true;
    }

    /// <summary>On a point the zero goes there; on a side of the part that side comes up.</summary>
    private bool ClickPart(Point mouse, StockBox part) => ClickPart(mouse, part, _setup.PutZero, _setup.TurnUp);

    private bool ClickPart(Point mouse, StockBox part, Func<ZeroPoint, bool> putZero, Func<Vec3, bool> turnUp)
    {
        var near = _partPoints.Where(p => p.At.DistanceTo(mouse) <= 11).OrderBy(p => p.At.DistanceTo(mouse)).ToList();
        if (near.Count > 0)
            return putZero(near[0].Point);
        var (origin, direction) = RayAt(mouse);
        double way = Meets(part, origin, direction);
        if (double.IsInfinity(way))
            return false;
        // The side is the one that the ray comes in through.
        var at = origin + direction * way;
        var side = Enumerable.Range(0, 3).SelectMany(axis => new[] { (Way: Unit(axis) * -1, Off: Math.Abs(StockEdit.On(at, axis) - StockEdit.On(part.Min, axis))), (Way: Unit(axis), Off: Math.Abs(StockEdit.On(at, axis) - StockEdit.On(part.Max, axis))) })
            .Where(s => s.Way.X * direction.X + s.Way.Y * direction.Y + s.Way.Z * direction.Z < 0).MinBy(s => s.Off);
        return turnUp(side.Way);
    }

    /// <summary>How far along the ray it meets the block; infinity when it does not.</summary>
    private static double Meets(StockBox box, Vec3 origin, Vec3 direction)
    {
        double from = double.NegativeInfinity, to = double.PositiveInfinity;
        for (int axis = 0; axis < 3; axis++)
        {
            double o = StockEdit.On(origin, axis), d = StockEdit.On(direction, axis), a = StockEdit.On(box.Min, axis), b = StockEdit.On(box.Max, axis);
            if (Math.Abs(d) < 1e-12)
            {
                if (o < a || o > b)
                    return double.PositiveInfinity;
                continue;
            }
            var (t0, t1) = ((a - o) / d, (b - o) / d);
            (from, to) = (Math.Max(from, Math.Min(t0, t1)), Math.Min(to, Math.Max(t0, t1)));
        }
        return from <= to ? from : double.PositiveInfinity;
    }

    private void UpdateViewCursor() => ViewHost.Cursor = _pull is not null || _handleHoverKey is not null ? Cursors.SizeAll
        : SetupIsOpen && _setup.Adding || MeasureButton.IsChecked == true ? Cursors.Cross : PieceButton.IsChecked == true ? Cursors.Hand : null;
}
