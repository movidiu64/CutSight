using System.Windows;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Measure;
using CutSight.Core.Toolpaths;

namespace CutSight.App;

/// <summary>The stock of a lathe: a bar that turns.</summary>
public partial class ViewerControl
{
    private TurnedRun? _turnedRun;
    private TurnedSimulation? _turnedSimulation;

    /// <summary>The stock is there, but what is left of it is still being worked out.</summary>
    private bool StockIsPending => _stock is not null && (_toolpath.IsTurning ? _turnedRun is null : _finalStock is null);

    /// <summary>With the section on, a quarter of the part is cut away, so that its inside, the path and the tool are seen.</summary>
    private bool PartIsCutAway => SectionButton.IsChecked == true;

    /// <summary>The bar set in the viewer for this program: diameter, hole, and from where to where along Z.</summary>
    private StockBox? ManualBar()
    {
        if (KeptStock?.Size is not { Length: 4 } v)
            return null;
        var bar = StockBox.Cylinder(0, 0, v[0], v[2], v[3]) with { Bore = v[1] };
        return bar.IsValid ? bar : null;
    }

    private async void RunTurned(Toolpath toolpath, StockBox bar)
    {
        var cancel = new CancellationTokenSource();
        _stockCancel = cancel;
        try
        {
            var run = await Task.Run(() => TurnedSimulation.Run(toolpath, bar, cancel.Token));
            if (cancel.IsCancellationRequested || !ReferenceEquals(toolpath, _toolpath))
                return;
            _turnedRun = run;
            bool estimated = StockIsEstimated(toolpath);
            List<Diagnostic> messages = [.. run.Collisions.Select(DescribeCollision), .. TurningCheck.Find(run)];
            if (estimated && run.Collisions.FirstOrDefault(c => c.Kind == CollisionKind.Rapid) is { Depth: > 0 } rapid)
            {
                messages.Insert(0, new Diagnostic(rapid.Line, DiagnosticSeverity.Info,
                    $"Rapid checks use an estimated bar, Ø{L(bar.Diameter)}, Z{L(bar.Min.Z)} to Z{L(bar.Max.Z)} {UnitName}. Give the real one in Setup or in a comment, such as (CUTSIGHT STOCK D50 Z-100 Z1)."));
            }
            _stockMessages = messages;
            _stockContacts = run.Contacts;
            ShowContacts();
            ShowMessages();
            UpdateStockView();
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static LocalText OnlyIfXAndZ(LocalText message) =>
        $"{message} That is if X and Z rapid each at its own speed, as on most lathes; in a straight line this move is clear.";

    /// <summary>What ran into the bar, in words.</summary>
    private Diagnostic DescribeInBar(Collision c)
    {
        var tool = _toolpath.Tools.GetValueOrDefault(c.Tool);
        LocalText message = c.Kind switch
        {
            CollisionKind.Rapid => (LocalText)$"Rapid move cuts {c.Depth:0.##} mm into the stock.",
            CollisionKind.Shank => (LocalText)$"T{c.Tool}: what holds the insert (SH in its comment) runs into the part, {c.Depth:0.##} mm deep.",
            _ when tool?.Turning is not null => (LocalText)$"T{c.Tool}: the bar is too short: what it is clamped in runs into the part, {c.Depth:0.##} mm deep (SO in its comment).",
            _ => (LocalText)$"T{c.Tool}: the holder hits the material, {c.Depth:0.##} mm deep (stick-out {(tool?.EffectiveStickOut ?? 0):0.#} mm{(tool is { StickOut: > 0 } ? (LocalText)"" : ", assumed")}; SO in its comment).",
        };
        if (c.IfEachAxis)
            return new Diagnostic(c.Line, DiagnosticSeverity.Warning, OnlyIfXAndZ(message));
        if (c.Assumed)
            return new Diagnostic(c.Line, DiagnosticSeverity.Warning, $"T{c.Tool}: what holds the insert would run into the part, {c.Depth:0.##} mm deep, as it is drawn. Its size is not given: write it in the comment of the tool (SH25, or the code of the holder).");
        return new Diagnostic(c.Line, c.Kind == CollisionKind.Holder && IsAssumed(tool, ToolPart.Holder) ? DiagnosticSeverity.Warning : DiagnosticSeverity.Error, message);
    }

    private static Diagnostic DescribeInChuck(FixtureHit h)
    {
        LocalText message = (h.Tailstock, h.Part) switch
        {
            _ when h.SecondChuck => h.Part == ToolPart.Cutter ? (LocalText)$"T{h.Tool} runs into the chuck of the second spindle, {h.Depth:0.##} mm deep."
                : (LocalText)$"T{h.Tool}: what holds the tool runs into the chuck of the second spindle, {h.Depth:0.##} mm deep.",
            (false, ToolPart.Cutter) => (LocalText)$"T{h.Tool} runs into the chuck, {h.Depth:0.##} mm deep.",
            (false, _) => (LocalText)$"T{h.Tool}: what holds the tool runs into the chuck, {h.Depth:0.##} mm deep.",
            (true, ToolPart.Cutter) => (LocalText)$"T{h.Tool} runs into the tailstock, {h.Depth:0.##} mm deep.",
            _ => (LocalText)$"T{h.Tool}: what holds the tool runs into the tailstock, {h.Depth:0.##} mm deep.",
        };
        if (h.Assumed)
            message = $"{message} That is with a holder of a common size, as it is drawn: the tool does not say its own (SH25, or the code of the holder, in its comment).";
        if (h is { Assumed: true, IfEachAxis: false })
            return new Diagnostic(h.Line, DiagnosticSeverity.Warning, message);
        return h.IfEachAxis ? new Diagnostic(h.Line, DiagnosticSeverity.Warning, h.Chuck ? OnlyIfEachAxis(message) : OnlyIfXAndZ(message)) : new Diagnostic(h.Line, DiagnosticSeverity.Error, message);
    }

    /// <summary>The part shown: cut up to the tool while simulating, otherwise finished.</summary>
    private void UpdateTurnedView()
    {
        TurnedStock? shown = null, rest = null;
        if (StockCheck.IsChecked == true && _stock is not null)
        {
            if (_simActive && _timeline.MoveCount > 0)
            {
                _turnedSimulation ??= new TurnedSimulation(_toolpath, _stock);
                var position = _timeline.Locate(_simTime);
                _turnedSimulation.AdvanceTo(position.MoveIndex, position.Fraction);
                (shown, rest) = (_turnedSimulation.Current, _turnedSimulation.Rest);
            }
            else
            {
                shown = _turnedRun?.Result;
            }
        }
        var comparison = CompareTurned(shown);
        _renderer.SetTurned(shown, PartIsCutAway, comparison, CompareToleranceMm());
        _renderer.Rest = rest;
        View.InvalidateVisual();
    }

    /// <summary>A click on a turned part: its diameter there, and the line that cut it.</summary>
    private void PickTurned(Point p, TurnedStock part, Vec3 origin, Vec3 direction)
    {
        var away = new Vec3(0, 0, _renderer.Places.Part); // with the second spindle
        var hit = TurnedSurface.Raycast(part, origin - away, direction, PartIsCutAway);
        var (vp, w, h) = Screen();
        double behind = 12 * _camera.ViewHeight / Math.Max(1, h) + 2 * part.Step;
        int? index = _renderer.Pick(vp, (float)p.X, (float)p.Y, w, h, hit is null ? 8 : 4,
            hides: hit is { } solid && _renderer.StockOpacity >= 0.999f ? (solid.Point + away + Unit(direction) * behind, direction) : null);
        if (index is int i)
        {
            PickMove(i);
            return;
        }
        if (hit is not { } at)
            return;
        double radius = Math.Sqrt(at.Point.X * at.Point.X + at.Point.Y * at.Point.Y);
        string place = $"Ø{L(2 * radius)} Z{L(at.Point.Z)}" + (part.Milled is null ? "" : FormattableString.Invariant($" C{Lathe.AngleOf(at.Point):0.#}°"));
        if (at.OnSection)
        {
            SelectionStatus.Text = place + "  " + T("This is the face of the section, not a surface that was cut.");
            return;
        }
        if (at.By < 0)
        {
            SelectionStatus.Text = place + "  " + T("This surface is of the blank: no move of the program cut it.");
            return;
        }
        Pause();
        GoToCut(at.By, 1);
        SelectionStatus.Text = place + "  " + T($"This surface was cut by {$"T{_toolpath.Moves[at.By].Tool}"}.") + " " + SelectionStatus.Text;
    }

    // ---------------------------------------------------------------- measuring the part

    private TurnedPicks? _turnedPicks;

    /// <summary>What a click here would take on the part: a corner near the cursor, else the surface.</summary>
    private StockPick? FindTurnedPick(Point mouse)
    {
        var (vp, w, h) = Screen();
        // While the second spindle is away with the part, its lines are not on it.
        if (_renderer.Turned is not { } part || w < 1 || h < 1 || _renderer.Places.Part != 0)
            return null;
        var (origin, direction) = RayAt(mouse);
        if (TurnedSurface.Raycast(part, origin, direction, PartIsCutAway) is not { } hit)
            return null;
        if (_turnedPicks?.AreOf(part) != true)
            _turnedPicks = new TurnedPicks(part, _toolpath);
        if (_turnedPicks.Milled(hit) is { } milled)
        {
            string name = TurnedPicks.Name(milled).Local;
            if (milled.Snap == SnapKind.Hole)
                name += $" Ø{L(_toolpath.ToolFor(_toolpath.Moves[hit.By]).Diameter)}";
            return new StockPick(name, milled.Kind == PickKind.Point && milled.Snap != SnapKind.Hole ? milled.Position : hit.Point, null, null, null) { Turned = milled };
        }
        double radius = Math.Sqrt(hit.Point.X * hit.Point.X + hit.Point.Y * hit.Point.Y);
        double near = SnapPixels * _camera.ViewHeight / Math.Max(1, h);
        // On the face of the section only its edge is a surface that was cut.
        if (_turnedPicks.At(hit.Point.Z, radius, hit.OnSection ? near : double.PositiveInfinity) is not { } pick)
            return null;

        // An end of it is a circle round the part: near the cursor where the ray met the part.
        double best = SnapPixels;
        var picked = pick;
        foreach (var end in new[] { pick.Move.Start, pick.Move.End })
        {
            var there = radius < 1e-6 ? end : new Vec3(hit.Point.X / radius * end.X, hit.Point.Y / radius * end.X, end.Z);
            if (pick.Kind == PickKind.Line && ToScreen(there, vp, w, h) is Point s && (s - mouse).Length < best)
                (best, picked) = ((s - mouse).Length, PathPick.Point(SnapKind.End, end, pick.Move));
        }
        return new StockPick(TurnedPicks.Name(picked).Local, picked.Position, null, null, null) { Turned = picked };
    }

    private void UpdateTurnedMeasure()
    {
        var picks = _stockPicks.Select(p => p.Turned).OfType<PathPick>().ToList();
        _measured = picks.Count switch
        {
            0 => null,
            1 => PathMeasure.Of(picks[0]) with { Title = TurnedPicks.Name(picks[0]) },
            _ => PathMeasure.Between(picks[0], picks[1]),
        };
        var lines = new List<string>();
        if (picks.Count > 1)
            lines.AddRange(_stockPicks.Select((p, i) => $"{i + 1}  {p.Name}"));
        lines.Add((_measured is null ? T("Stock") : picks.Count == 1 ? _stockPicks[0].Name : _measured.Title.Local) + " · " + UnitName);
        foreach (var v in _measured?.Values ?? [])
            lines.Add($"{v.Label.Local,-24}{(v.IsAngle ? Angle(v.Value) : L(v.Value)),12}");
        MeasureText.Text = string.Join(Environment.NewLine, lines);
        MeasureNote.Text = _measured is null
            ? T("Move onto the part: a cylinder, a face or a cone lights up, and its corners (□). Right click or Esc to stop.")
                + (_renderer.Turned?.Milled is null ? "" : " " + T("What driven tools cut is taken as holes and walls."))
            : T($"The part is worked out in slices {L(_turnedPicks?.Stock.Step ?? 0)} {UnitName} thick: Z is as exact as that.")
                + " " + (picks.Count == 1 ? T("Pick a second surface or corner to measure between them.") : T("Click again to start a new measurement. Right click or Esc clears."));
        UpdateKeepChoices();
        View.InvalidateVisual();
    }
}
