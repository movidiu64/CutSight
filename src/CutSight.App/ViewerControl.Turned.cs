using System.Windows;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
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

    /// <summary>The bar set in the viewer for lathes: diameter, hole, and from where to where along Z.</summary>
    private StockBox? ManualBar()
    {
        if (_settings.StockLathe is not { Length: 4 } v)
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
                    $"Rapid checks use an estimated bar, Ø{L(bar.Diameter)}, Z{L(bar.Min.Z)} to Z{L(bar.Max.Z)} {UnitName}. Give the real one in Stock setup or in a comment, such as (CUTSIGHT STOCK D50 Z-100 Z1)."));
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
        return new Diagnostic(c.Line, c.Kind == CollisionKind.Holder && IsAssumed(tool, ToolPart.Holder) ? DiagnosticSeverity.Warning : DiagnosticSeverity.Error, message);
    }

    private static Diagnostic DescribeInChuck(FixtureHit h)
    {
        LocalText message = (h.Tailstock, h.Part) switch
        {
            (false, ToolPart.Cutter) => (LocalText)$"T{h.Tool} runs into the chuck, {h.Depth:0.##} mm deep.",
            (false, _) => (LocalText)$"T{h.Tool}: what holds the tool runs into the chuck, {h.Depth:0.##} mm deep.",
            (true, ToolPart.Cutter) => (LocalText)$"T{h.Tool} runs into the tailstock, {h.Depth:0.##} mm deep.",
            _ => (LocalText)$"T{h.Tool}: what holds the tool runs into the tailstock, {h.Depth:0.##} mm deep.",
        };
        return h.IfEachAxis ? new Diagnostic(h.Line, DiagnosticSeverity.Warning, OnlyIfXAndZ(message)) : new Diagnostic(h.Line, DiagnosticSeverity.Error, message);
    }

    /// <summary>The part shown: cut up to the tool while simulating, otherwise finished.</summary>
    private void UpdateTurnedView()
    {
        TurnedStock? shown = null;
        if (StockCheck.IsChecked == true && _stock is not null)
        {
            if (_simActive && _timeline.MoveCount > 0)
            {
                _turnedSimulation ??= new TurnedSimulation(_toolpath, _stock);
                var position = _timeline.Locate(_simTime);
                _turnedSimulation.AdvanceTo(position.MoveIndex, position.Fraction);
                shown = _turnedSimulation.Current;
            }
            else
            {
                shown = _turnedRun?.Result;
            }
        }
        _renderer.SetTurned(shown, PartIsCutAway);
        View.InvalidateVisual();
    }

    /// <summary>A click on a turned part: its diameter there, and the line that cut it.</summary>
    private void PickTurned(Point p, TurnedStock part, Vec3 origin, Vec3 direction)
    {
        var hit = TurnedSurface.Raycast(part, origin, direction, PartIsCutAway);
        var (vp, w, h) = Screen();
        double behind = 12 * _camera.ViewHeight / Math.Max(1, h) + 2 * part.Step;
        int? index = _renderer.Pick(vp, (float)p.X, (float)p.Y, w, h, hit is null ? 8 : 4,
            hides: hit is { } solid && _renderer.StockOpacity >= 0.999f ? (solid.Point + Unit(direction) * behind, direction) : null);
        if (index is int i)
        {
            PickMove(i);
            return;
        }
        if (hit is not { } at)
            return;
        double radius = Math.Sqrt(at.Point.X * at.Point.X + at.Point.Y * at.Point.Y);
        string place = $"Ø{L(2 * radius)} Z{L(at.Point.Z)}";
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
}
