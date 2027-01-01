using CutSight.Core.Analysis;
using CutSight.Core.GCode;
using CutSight.Core.Languages;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>What holds the part while a program runs.</summary>
/// <param name="Shape">That of a model, or what CAM wrote.</param>
/// <param name="IsMissing">There is more of it, but it could not be read or placed.</param>
public sealed record PartHold(SimpleFixture Fixture, StlMesh? Shape = null, bool IsMissing = false)
{
    /// <summary>What the program says itself.</summary>
    public static PartHold Own(Toolpath path) => new(path.Settings?.Fixture ?? SimpleFixture.None);

    public bool IsEmpty => Fixture.IsEmpty && Shape is null && !IsMissing;

    internal bool IsSame(PartHold other) => IsMissing == other.IsMissing && Fixture with { Clamps = other.Fixture.Clamps } == other.Fixture && Fixture.Clamps.SequenceEqual(other.Fixture.Clamps)
        && (ReferenceEquals(Shape, other.Shape) || (Shape is not null && other.Shape is not null && Shape.Triangles.SequenceEqual(other.Shape.Triangles)));
}

/// <summary>What a program of a clamping before runs into by itself, in its own stock and its own fixture.</summary>
/// <param name="Name">Its file.</param>
/// <param name="Lines">Its lines that do, zero-based, in their order.</param>
/// <param name="First">What happens on the first line to look at, and that line; null when nothing does.</param>
/// <param name="IsCertain">No only with a size that is assumed, or if a rapid does not go straight. Lines that are less sure are then left out.</param>
/// <param name="IsWhole">All was checked, with sizes that are given.</param>
public sealed record EarlierContacts(string Name, IReadOnlyList<int> Lines, (int Line, LocalText What)? First, bool IsCertain, bool IsWhole);

/// <summary>
/// The programs that have cut the part before, checked as if they were opened. A later program takes over their part as if nothing had happened:
/// so it says when one of them does not get that far on the machine.
/// </summary>
public static class EarlierCheck
{
    /// <summary>Checks each of them, the first clamping first. What was found is kept with the program as long as it stays as it is.</summary>
    public static IReadOnlyList<EarlierContacts> Run(Toolpath toolpath, CancellationToken cancel = default)
    {
        var found = new List<EarlierContacts>();
        for (var program = toolpath.Settings?.Before; program is { Problem: null }; program = program.Path.Settings?.Before)
            found.Insert(0, program.Contacts(cancel));
        return found;
    }

    /// <summary>The same as messages on the line of the later program that names the one before.</summary>
    public static IEnumerable<Diagnostic> Tell(Toolpath toolpath, IReadOnlyList<EarlierContacts> found)
    {
        int line = toolpath.Settings?.StockLine ?? 0;
        foreach (var of in found)
        {
            if (of.First is not var (at, what))
                continue;
            yield return of.IsCertain
                ? new Diagnostic(line, DiagnosticSeverity.Warning,
                    $"{of.Name} has a collision of its own on {of.Lines.Count} {of.Lines.Count:line|lines}, the first on line {at + 1}: {what}. Correct that program first: its part is taken over here as if nothing had been hit.", DiagnosticKind.Check)
                : new Diagnostic(line, DiagnosticSeverity.Info,
                    $"{of.Name} may have a collision of its own on {of.Lines.Count} {of.Lines.Count:line|lines}, the first on line {at + 1}: {what}. Something in that is only assumed: open that program to see what.", DiagnosticKind.Check);
        }
    }

    internal static EarlierContacts Of(EarlierProgram program, CancellationToken cancel)
    {
        var (path, stock, held) = (program.Path, program.Stock!, program.Held);
        var run = MaterialSimulation.Run(path, stock, StockGrid.Automatic(path, stock), cancel);
        var hits = FixtureCheck.Run(path, held.Fixture, stock, held.Shape, cancel).Hits;
        var all = run.Collisions.Concat(run.RapidCollisions).Select(c => (Move: c.MoveIndex, c.Line, Certain: c.SeverityIn(path) == DiagnosticSeverity.Error, What: InStock(c)))
            .Concat(hits.Select(h => (Move: h.MoveIndex, h.Line, Certain: !h.IfEachAxis && !h.Assumed, What: InFixture(h)))).OrderBy(h => h.Move).ToList();
        bool certain = all.Exists(h => h.Certain);
        if (certain)
            all.RemoveAll(h => !h.Certain);
        var input = new CheckInput
        {
            Stock = run, StockEstimated = program.IsEstimated, FixtureChosen = !held.IsEmpty, FixtureHits = held.IsMissing || held.Fixture.Vise?.Jaws(stock).Count == 0 ? null : hits,
            FixtureOnTable = held.Shape is not null || !(held.Fixture with { Chuck = null }).IsEmpty,
        };
        return new(program.Name, [.. all.Select(h => h.Line).Distinct().Order()], all.Count == 0 ? null : (all[0].Line, all[0].What), certain, ProgramChecks.ContactsAreInOrder(run, input));
    }

    private static LocalText InStock(Collision c) => c.Kind switch
    {
        CollisionKind.Rapid => (LocalText)$"T{c.Tool} goes {c.Depth:0.##} mm deep into the stock at rapid",
        CollisionKind.Shank => (LocalText)$"the shank of T{c.Tool} goes {c.Depth:0.##} mm deep into the stock",
        CollisionKind.Spindle => (LocalText)$"the spindle above T{c.Tool} goes {c.Depth:0.##} mm deep into the stock",
        _ => (LocalText)$"the holder of T{c.Tool} goes {c.Depth:0.##} mm deep into the stock",
    };

    private static LocalText InFixture(FixtureHit h) => h.Part switch
    {
        ToolPart.Cutter when h.Table => (LocalText)$"T{h.Tool} goes {h.Depth:0.##} mm deep into the table",
        ToolPart.Shank when h.Table => (LocalText)$"the shank of T{h.Tool} goes {h.Depth:0.##} mm deep into the table",
        ToolPart.Spindle when h.Table => (LocalText)$"the spindle above T{h.Tool} goes {h.Depth:0.##} mm deep into the table",
        _ when h.Table => (LocalText)$"the holder of T{h.Tool} goes {h.Depth:0.##} mm deep into the table",
        ToolPart.Cutter => (LocalText)$"T{h.Tool} goes {h.Depth:0.##} mm deep into the fixture",
        ToolPart.Shank => (LocalText)$"the shank of T{h.Tool} goes {h.Depth:0.##} mm deep into the fixture",
        ToolPart.Spindle => (LocalText)$"the spindle above T{h.Tool} goes {h.Depth:0.##} mm deep into the fixture",
        _ => (LocalText)$"the holder of T{h.Tool} goes {h.Depth:0.##} mm deep into the fixture",
    };
}
