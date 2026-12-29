using System.Diagnostics;
using Avalonia.Controls.Shapes;
using CutSight.Core.Geometry;
using CutSight.Core.Languages;
using CutSight.Core.Machining;
using CutSight.Core.Measure;
using CutSight.Core.Toolpaths;
using OpenTK.Mathematics;

namespace CutSight.Desktop;

/// <summary>
/// Measuring the stock: the face under the mouse lights up, or the edge or corner of it that is near, with its radius or length. A click takes
/// it. Faces are found in the background, exact from the tool paths; the sizes are drawn as dimensions in the view.
/// </summary>
public partial class ViewerControl
{
    /// <summary>A pick on the part: a face, an edge or a corner of the cut stock, or an element of a turned part.</summary>
    private sealed record PartPick(string Name, Vec3 Point)
    {
        /// <summary>On a turned part: the surface or corner, measured as an element of the program is.</summary>
        public PathPick? Turned { get; init; }

        public StockPick? Cut { get; init; }

        /// <summary>The sizes of <see cref="Cut"/> by itself.</summary>
        public PathMeasureResult? Own { get; init; }
    }

    /// <summary>Finds what is under the mouse on the stock of one moment. Not for two threads at once.</summary>
    private sealed class PartFinder(Toolpath toolpath, Heightmap shown, bool changes, (int Moves, double Partial, double Swing) at, int piecesOut)
    {
        private readonly Heightmap _map = changes ? shown.Clone() : shown; // the simulation goes on cutting its own
        private StockProbe? _probe;
        private StockFaces? _faces;
        private (IReadOnlyList<FaceLoop>? Of, IReadOnlyList<StockEdge> Edges) _edges = (null, []);

        public bool IsOf(Toolpath path, Heightmap map, (int, double, double) moment, int pieces) =>
            ReferenceEquals(path, toolpath) && ReferenceEquals(map, shown) && moment == at && pieces == piecesOut;

        /// <param name="nearest">How far a stretch of an edge is from the mouse on the screen, and where on it.</param>
        public (StockPick Pick, LocalText Name, PathMeasureResult? Own)? Find(Vec3 origin, Vec3 direction, Func<Vec3, Vec3, (double Away, Vec3 At)?> nearest, bool take, CancellationToken cancel)
        {
            _probe ??= new StockProbe(toolpath, _map, at.Moves, at.Partial, at.Swing);
            _faces ??= new StockFaces(_probe);
            if (_faces.At(origin, direction, cancel) is not { } face)
                return null;
            var pick = EdgeOf(face, nearest) ?? new StockPick(face.Point, face);
            if (!take)
                return (pick, pick.Name(_probe.Highest), null);
            // What is taken is measured: its ends then are where it touches the next faces.
            if (_faces.Refined(face, cancel) is var exact && !ReferenceEquals(exact, face))
                pick = pick.Edge is null ? pick with { Face = exact } : EdgeOf(exact, nearest) ?? pick;
            return (pick, pick.Name(_probe.Highest), StockFaceMeasure.Of(pick, _probe));
        }

        private StockPick? EdgeOf(StockFace face, Func<Vec3, Vec3, (double Away, Vec3 At)?> nearest)
        {
            if (!ReferenceEquals(_edges.Of, face.Loops))
                _edges = (face.Loops, StockEdges.Of(face, _map.Cell));
            (StockEdge Edge, double Away, Vec3 At)? best = null;
            foreach (var edge in _edges.Edges)
            {
                double limit = edge.IsCorner ? SnapPixels : best is { Edge.IsCorner: true } ? 0 : EdgePixels;
                if (edge.IsCorner)
                {
                    if (nearest(edge.A, edge.A) is { } corner && corner.Away < limit && (best is not { Edge.IsCorner: true } known || corner.Away < known.Away))
                        best = (edge, corner.Away, edge.A);
                    continue;
                }
                for (int k = 1; k < edge.Points.Count; k++)
                {
                    if (nearest(edge.Points[k - 1], edge.Points[k]) is { } on && on.Away < limit && (best is null || on.Away < best.Value.Away))
                        best = (edge, on.Away, edge.Nearest(on.At));
                }
            }
            return best is { } b ? new StockPick(b.At, face, b.Edge) : null;
        }
    }

    /// <summary>Nearer than this to an edge, the edge is meant and not the face.</summary>
    private const double EdgePixels = 6;

    private readonly List<PartPick> _stockPicks = new(2);
    private PartPick? _stockHover;
    private PartFinder? _finder;
    private (Point Mouse, bool Take)? _wantedPick; // the last one asked for, while another is being found
    private (Point Mouse, bool Take, long Since, CancellationTokenSource Cancel)? _findingPick;

    private Point? _searchedAt;

    private bool MeasuringStock => MeasureButton.IsChecked == true && !MeasuringProgram;

    /// <summary>Which stock is shown: that of a moment of the simulation, or the finished part.</summary>
    private (int Moves, double Partial, double Swing) MomentOf(Heightmap map)
    {
        if (!_simActive || !ReferenceEquals(map, _material?.Current))
            return (_toolpath.Moves.Count, 0, 1);
        var position = _timeline.Locate(_simTime);
        return position.IsDone ? (position.MoveIndex + 1, 0, 1) : (position.MoveIndex, position.Fraction, position.Swing);
    }

    private void AskForPick(Point mouse, bool take)
    {
        if (_wantedPick is { Take: true } && !take)
            return; // the click goes first
        _wantedPick = (mouse, take);
        if (_findingPick is not { } now)
            _ = FindPicks();
        else if (!now.Take && Stopwatch.GetElapsedTime(now.Since).TotalMilliseconds > 250 && (take || Far(now.Mouse, mouse)))
            now.Cancel.Cancel(); // a face that takes long, and the mouse has gone on
    }

    private async Task FindPicks()
    {
        while (_wantedPick is { } wanted)
        {
            _wantedPick = null;
            var (vp, w, h) = Screen();
            if (!MeasuringStock || _toolpath.IsTurning || _playing || ReadyStock is not { } map || w < 1 || h < 1)
            {
                Hover(null);
                continue;
            }
            var (ray, direction) = RayAt(wanted.Mouse);
            if (_renderer.ToSection(ray, direction) is not { } origin)
            {
                Hover(null);
                continue;
            }
            var moment = MomentOf(map);
            if (_finder?.IsOf(_toolpath, map, moment, _piecesOut.Count) != true)
                _finder = new PartFinder(_toolpath, map, _simActive && ReferenceEquals(map, _material?.Current), moment, _piecesOut.Count);
            var finder = _finder;
            using var cancel = new CancellationTokenSource();
            _findingPick = (wanted.Mouse, wanted.Take, Stopwatch.GetTimestamp(), cancel);
            if (wanted.Take)
                MeasureNote.Text = T("Measuring…");
            (StockPick Pick, LocalText Name, PathMeasureResult? Own)? found = null;
            bool done = false;
            try
            {
                var search = Task.Run(() => finder.Find(origin, direction, Nearest, wanted.Take, cancel.Token));
                if (await Task.WhenAny(search, Task.Delay(300)) != search)
                {
                    _searchedAt = wanted.Mouse; // it takes long: something shows that it is on its way
                    View.Draw();
                }
                found = await search;
                done = true;
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Log.Error("while measuring the stock", ex);
                done = true; // as where there is nothing
            }
            finally
            {
                _findingPick = null;
                if (_searchedAt is not null)
                {
                    _searchedAt = null;
                    View.Draw();
                }
            }
            if (!done || !ReferenceEquals(finder, _finder) || !MeasuringStock)
                continue;
            var pick = found is { } f ? new PartPick(f.Name.Local, f.Pick.Point) { Cut = f.Pick, Own = f.Own } : null;
            if (wanted.Take)
                Take(pick);
            else
                Hover(pick);

            (double, Vec3)? Nearest(Vec3 a, Vec3 b)
            {
                if (ToScreen(a, vp, w, h) is not Point sa || ToScreen(b, vp, w, h) is not Point sb)
                    return null;
                var ab = sa.To(sb);
                double t = ab.SquaredLength < 1e-9 ? 0 : Math.Clamp(Vector.Dot(sa.To(wanted.Mouse), ab) / ab.SquaredLength, 0, 1);
                return ((sa + ab * t).DistanceTo(wanted.Mouse), Vec3.Lerp(a, b, t));
            }
        }
    }

    private void UpdateStockHover(Point mouse)
    {
        if (_toolpath.IsTurning)
            Hover(FindTurnedPick(mouse));
        else
            AskForPick(mouse, take: false);
    }

    private void Hover(PartPick? hover)
    {
        bool same = hover is null ? _stockHover is null
            : _stockHover is not null && hover.Name == _stockHover.Name && hover.Point.ApproximatelyEquals(_stockHover.Point, 1e-6);
        if (same)
            return;
        _stockHover = hover;
        _renderer.SetFaceUnderMouse(hover?.Cut is { Edge: null } cut && !_stockPicks.Any(p => ReferenceEquals(p.Cut?.Face.Corners, cut.Face.Corners)) ? cut.Face : null);
        View.Draw();
    }

    private void MeasureStockAt(Point mouse)
    {
        if (ReadyStock is null && ReadyTurned is null)
        {
            MeasureText.Text = "";
            MeasureNote.Text = _stock is null ? T("This program has no feed moves, so there is no stock to measure.") : T("The stock is still being cut…");
            return;
        }
        if (_toolpath.IsTurning)
            Take(FindTurnedPick(mouse));
        else
            AskForPick(mouse, take: true);
    }

    private void Take(PartPick? pick)
    {
        if (pick is null)
        {
            MeasureNote.Text = T("Nothing to pick here: move onto the stock until an edge, a corner or a surface shows. Right click or Esc to stop.");
            return;
        }
        if (_stockPicks.Count >= 2)
            _stockPicks.Clear();
        _stockPicks.Add(pick);
        _stockPickedAt = StockMoment;
        Hover(null);
        UpdateMeasure();
    }

    private double _stockPickedAt;

    /// <summary>The time in the simulation of the stock that is shown; −1 for the finished part.</summary>
    private double StockMoment => _simActive ? _simTime : -1;

    /// <summary>What was picked on the stock of another moment is not its size now.</summary>
    private void ForgetOldPicks()
    {
        if (_stockPicks.Count > 0 && _stockPickedAt != StockMoment)
            ClearMeasure();
        if (_finder is not null && !(ReadyStock is { } map && _finder.IsOf(_toolpath, map, MomentOf(map), _piecesOut.Count)))
            ForgetFaces();
    }

    /// <summary>The faces found, and what they were found with, are not needed any more.</summary>
    private void ForgetFaces()
    {
        _finder = null;
        _wantedPick = null;
        _findingPick?.Cancel.Cancel();
        if (_stockHover?.Cut is not null)
            Hover(null);
    }

    private void UpdateMeasure()
    {
        _renderer.SetMeasure([], []); // drawn over the view now
        _renderer.SetPickedFaces(_stockPicks.Select(p => p.Cut).OfType<StockPick>().Where(p => p.Edge is null).Select(p => p.Face));
        if (_toolpath.IsTurning)
        {
            UpdateTurnedMeasure();
            return;
        }
        if (_stockPicks.Count == 0)
        {
            MeasureText.Text = T("Stock") + " · " + UnitName;
            MeasureNote.Text = T("Move onto the stock: the surface under the mouse lights up, near an edge (◇) or a corner (□) that one is taken. "
                + "Click for its radius, sizes and depth; click a second one for what is between the two. Right click or Esc to stop.");
            _measured = null;
        }
        else
        {
            bool one = _stockPicks.Count == 1;
            _measured = one ? _stockPicks[0].Own : StockFaceMeasure.Between(_stockPicks[0].Cut!, _stockPicks[1].Cut!);
            var lines = new List<string>();
            if (!one)
                lines.AddRange(_stockPicks.Select((p, i) => $"{i + 1}  {WithSize(p)}"));
            lines.Add($"{(one ? _stockPicks[0].Name : _measured!.Title.Local)} · {UnitName}");
            foreach (var v in _measured!.Values)
                lines.Add($"{v.Label.Local,-24}{(v.IsAngle ? Angle(v.Value) : L(v.Value)),12}");
            MeasureText.Text = string.Join(Environment.NewLine, lines);
            MeasureNote.Text = (_measured.Values.Any(v => v.Label == "Deviation") ? T("Deviation: how far the surface that was cut is from the shape it is measured as.") + " " : "")
                + (one ? T("Pick a second edge, corner or surface to measure between them.") : T("Click again to start a new measurement. Right click or Esc clears."));
        }
        UpdateKeepChoices();
        View.Draw();
    }

    /// <summary>What it is called, with its radius, diameter or length.</summary>
    private string WithSize(PartPick pick) => pick.Cut?.Size is { } size ? $"{pick.Name} {size.Sign}{L(size.Value)}" : pick.Name;

    private void DrawStockOverlay(Matrix4 vp, float w, float h)
    {
        foreach (var pick in _stockPicks)
        {
            if (pick.Turned is { Kind: not PickKind.Point } surface)
            {
                Element(surface.Move, vp, w, h, PickBrush, 3);
                continue;
            }
            if (pick.Cut?.Edge is { IsCorner: false } edge)
                DrawEdge(edge, vp, w, h, PickBrush);
            if (ToScreen(pick.Point, vp, w, h) is Point p)
                Marker(p, PointBrush);
        }
        if (_measured is not null)
        {
            foreach (var d in _measured.Dimensions)
                DrawDimension(d, vp, w, h, DimensionBrush);
        }
        if (_searchedAt is { } wait)
            Label(new Point(wait.X + 14, wait.Y + 14), "…", SnapBrush, centred: false);
        else if (_stockHover is { } hover && ToScreen(hover.Point, vp, w, h) is Point s)
        {
            if (hover.Cut?.Edge is { IsCorner: false } run)
                DrawEdge(run, vp, w, h, HoverBrush);
            if (hover.Turned is { Kind: not PickKind.Point } surface)
                Element(surface.Move, vp, w, h, HoverBrush, 3);
            if (hover.Cut?.Edge is not null || hover.Turned is not null)
                Glyph(hover.Cut?.Edge is { IsCorner: true } || hover.Turned is { Snap: SnapKind.End } ? SnapKind.End : SnapKind.Nearest, s);
            Label(new Point(s.X + 14, s.Y + 14), WithSize(hover), SnapBrush, centred: false);
        }
    }

    private void DrawEdge(StockEdge edge, Matrix4 vp, float w, float h, IBrush brush)
    {
        var line = new Polyline { Stroke = brush, StrokeThickness = 3, StrokeJoin = PenLineJoin.Round };
        foreach (var p in edge.Points)
        {
            if (ToScreen(p, vp, w, h) is Point s)
                line.Points.Add(s);
        }
        MeasureOverlay.Children.Add(line);
    }
}
