using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machines;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;

namespace CutSight.Core.Analysis;

/// <summary>How a check of a program went.</summary>
public enum CheckState
{
    /// <summary>Checked, nothing found.</summary>
    InOrder,

    /// <summary>Checked and nothing found, but with a value that is assumed or without a part of it: the note says which.</summary>
    Limited,

    /// <summary>Something was found, at least a warning.</summary>
    Warning,

    /// <summary>Something was found, an error among it.</summary>
    Error,

    /// <summary>Not checked: the note says why.</summary>
    NotChecked,

    /// <summary>Still being worked out.</summary>
    Running,
}

/// <summary>One check of a program and how it went.</summary>
/// <param name="Note">What was found, with which data it was checked, or what was missing for it.</param>
/// <param name="Lines">The lines with the problems, or those that the note is about, in their order.</param>
public sealed record ProgramCheck(LocalText Name, CheckState State, LocalText? Note, IReadOnlyList<int> Lines)
{
    public ProgramCheck(LocalText name, CheckState state, LocalText? note = null, int? line = null)
        : this(name, state, note, line is { } at ? [at] : [])
    {
    }

    internal ProgramCheck(LocalText name, Finding finding)
        : this(name, finding.State, finding.Note, [.. (finding.Lines ?? []).Distinct().Order()])
    {
    }

    public int? Line => Lines.Count > 0 ? Lines[0] : null;
}

/// <summary>How a check went, before it has its name.</summary>
internal readonly record struct Finding(CheckState State, LocalText? Note = null, IEnumerable<int>? Lines = null);

/// <summary>What the checks need beside the program.</summary>
public sealed record CheckInput
{
    /// <summary>The finished run of the stock; null when there is none (yet).</summary>
    public StockRun? Stock { get; init; }

    /// <summary>The same for a lathe.</summary>
    public TurnedRun? Turned { get; init; }

    /// <summary>The run is on its way.</summary>
    public bool StockRunning { get; init; }

    /// <summary>The stock is a guess from the path.</summary>
    public bool StockEstimated { get; init; }

    /// <summary>A fixture was chosen, whether it could be read or not.</summary>
    public bool FixtureChosen { get; init; }

    /// <summary>The chuck of the second spindle of a lathe is part of it.</summary>
    public bool SecondChuckGiven { get; init; }

    /// <summary>What the check of the fixture found; null when it is on its way or the fixture could not be read.</summary>
    public IReadOnlyList<FixtureHit>? FixtureHits { get; init; }

    /// <summary>How close each tool passes to it (<see cref="FixtureClearance"/>).</summary>
    public IReadOnlyList<FixturePass> FixturePasses { get; init; } = [];

    /// <summary>There is more to pass than the chuck of a rotary table: how near a leaning tool comes to that is not in <see cref="FixturePasses"/>.</summary>
    public bool FixtureOnTable { get; init; } = true;

    /// <summary>The check of the fixture is on its way.</summary>
    public bool FixtureRunning { get; init; }

    /// <summary>What the programs of the clampings before run into by themselves (<see cref="EarlierCheck"/>); null when that is not known (yet).</summary>
    public IReadOnlyList<EarlierContacts>? Before { get; init; }

    /// <summary>They are still being checked.</summary>
    public bool BeforeRunning { get; init; }
}

/// <summary>
/// The short list of what was checked for a program and what was not, and why. It makes no checks of its own: it says how
/// those of the interpreter, the stock, the fixture, the machine and the wire went. No message is not the same as checked.
/// </summary>
public static class ProgramChecks
{
    public static IReadOnlyList<ProgramCheck> Find(Toolpath toolpath, CheckInput input)
    {
        var checks = new List<ProgramCheck>();
        if (toolpath.LineCount == 0)
            return checks;
        checks.Add(Reading(toolpath));
        if (toolpath.Moves.Count == 0)
            return checks;
        // A run of the program before an edit says nothing about this one.
        var run = ReferenceEquals(input.Stock?.Toolpath, toolpath) ? input.Stock : null;
        if (toolpath.IsWireEdm)
        {
            checks.Add(Passes(toolpath));
            if (toolpath.ProgrammedMoves.Any(m => m.Leans))
                checks.Add(Lean(toolpath));
            checks.Add(Fixture(toolpath, input));
            // A wire cuts right through, so that the size of the stock does not matter.
            checks.Add(InStock("Rapid moves through the stock", toolpath, run, input, r => Rapids(r, input with { StockEstimated = false })));
        }
        else if (toolpath.IsTurning)
        {
            checks.Add(Tools(toolpath));
            var turned = ReferenceEquals(input.Turned?.Toolpath, toolpath) ? input.Turned : null;
            checks.Add(InBar("Rapid moves through the stock", turned, input, r => Turned(r, CollisionKind.Rapid) ?? Estimated(input, "no contact, in a straight line or with each axis at its own speed")));
            checks.Add(InBar("Back edge of the insert against the contour", turned, input, BackEdge));
            checks.Add(InBar("Shanks, bars and holders against the stock", turned, input, r => TurnedReach(r, input)));
            checks.Add(Fixture(toolpath, input));
            checks.Add(InBar("Tool changes beside the bar", turned, input, r => Found(TurningCheck.ToolChanges(r)) ?? (toolpath.Stages.Count > 0
                ? new(CheckState.Limited, "none in the main spindle; those of the second one are not looked at") : new(CheckState.InOrder, $"none nearer than {TurningCheck.ChangeRoom:0} mm; how far the other tools of the turret stand out is not known"))));
            checks.Add(InBar("Spindle turning (M03, S)", turned, input, r => Spindle(toolpath, TurningCheck.Spindle(r))));
        }
        else
        {
            checks.Add(Tools(toolpath));
            checks.Add(InStock("Rapid moves through the stock", toolpath, run, input, r => Rapids(r, input)));
            checks.Add(InStock("Shank against the stock", toolpath, run, input, r => Reach(r, CollisionKind.Shank, input)));
            checks.Add(InStock("Holder against the stock", toolpath, run, input, r => Reach(r, CollisionKind.Holder, input)));
            checks.Add(Fixture(toolpath, input));
            checks.Add(InStock("Tools below the part", toolpath, run, input, r => Under(r, input)));
            checks.Add(InStock("Spindle turning (M03, S)", toolpath, run, input, Spindle));
            checks.Add(InStock("Tool length (G43, H)", toolpath, run, input, Length));
            if (toolpath.Settings?.Before is { Problem: null })
                checks.Add(Before(toolpath, input));
            checks.Add(InStock("Operations that cut nothing", toolpath, run, input, r => Found(CutCheck.Heights(r, input.StockEstimated)) ?? Estimated(input)));
        }
        checks.AddRange(Machine(toolpath));
        // After a line that was not understood the rest may be wrong too: nothing below is in order for the whole program.
        return checks[0].State != CheckState.Error ? checks
            : [.. checks.Select(c => c.State == CheckState.InOrder ? c with { State = CheckState.Limited, Note = "only for what could be read of the program" } : c)];
    }

    private static ProgramCheck Reading(Toolpath toolpath)
    {
        LocalText name = "Reading the program";
        if (Found(toolpath.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)) is { } errors)
            return new(name, errors);
        var lines = toolpath.Diagnostics.Where(d => d.Kind == DiagnosticKind.NotSimulated).Select(d => d.Line).Distinct().ToList();
        return lines.Count == 0 ? new(name, CheckState.InOrder)
            : new(name, new Finding(CheckState.Limited, $"codes not simulated on {lines.Count} {lines.Count:line|lines}: see Messages", lines));
    }

    private static ProgramCheck Tools(Toolpath toolpath)
    {
        LocalText name = "Tool sizes";
        var unknown = toolpath.Moves.Where(m => !m.IsRapid && !m.NotCutting && (toolpath.Tools.GetValueOrDefault(m.Tool) is not { } known || (toolpath.IsTurning && known is { Description: "assumed" } or { Turning.ShapeUnknown: true })))
            .DistinctBy(m => m.Tool).ToList();
        return unknown.Count == 0 ? new(name, CheckState.InOrder)
            : new(name, new Finding(CheckState.Limited, unknown is [{ Tool: 0 }] ? "not given in the program, assumed" : (LocalText)$"not given for {Numbers(unknown.Select(m => m.Tool))}, assumed", unknown.Select(m => m.Line)));
    }

    /// <summary>A check that needs the stock to be cut.</summary>
    private static ProgramCheck InStock(LocalText name, Toolpath toolpath, StockRun? run, CheckInput input, Func<StockRun, Finding> check)
    {
        if (run is null)
            return input.StockRunning ? new(name, CheckState.Running) : new(name, CheckState.NotChecked, "the stock is off or not set");
        return new(name, check(run));
    }

    /// <summary>The same for the bar of a lathe.</summary>
    private static ProgramCheck InBar(LocalText name, TurnedRun? run, CheckInput input, Func<TurnedRun, Finding> check) =>
        run is not null ? new(name, check(run)) : input.StockRunning ? new(name, CheckState.Running) : new(name, CheckState.NotChecked, "the stock is off or not set");

    private static Finding? Turned(TurnedRun run, CollisionKind kind)
    {
        var hits = run.Collisions.Where(c => c.Kind == kind).ToList();
        if (hits.Count > 0 && hits.TrueForAll(c => c.IfEachAxis))
            return new Finding(CheckState.Warning, "contact if each axis rapids at its own speed", hits.Select(c => c.Line));
        hits.RemoveAll(c => c.IfEachAxis);
        if (hits.Count > 0 && hits.TrueForAll(c => c.Assumed))
        {
            return kind == CollisionKind.Rapid
                ? new(CheckState.Warning, $"contact with the insert of {Numbers(hits.Select(c => c.Tool).Distinct())} beside its thread: its width is assumed", hits.Select(c => c.Line))
                : Drawn(hits.Select(c => c.Tool), hits.Select(c => c.Line));
        }
        hits.RemoveAll(c => c.Assumed);
        return hits.Count == 0 ? null : Problem(hits.Exists(c => kind == CollisionKind.Rapid || SizeKnown(run.Toolpath, c.Tool)), hits.Select(c => c.Line));
    }

    /// <summary>Only shanks run into something whose size is not given: they are checked as they are drawn.</summary>
    private static Finding Drawn(IEnumerable<int> tools, IEnumerable<int> lines) =>
        new(CheckState.Warning, $"contact with the shank of {Numbers(tools.Distinct())} as it is drawn: its size is not given (SH)", lines);

    /// <summary>The program says what holds the insert (SH), or how far a drill stands out (SO).</summary>
    private static bool SizeKnown(Toolpath toolpath, int tool) =>
        toolpath.Tools.GetValueOrDefault(tool) is { } known && (known.Turning is { } insert ? insert.Shank is not null : known.StickOut > 0);

    private static Finding TurnedReach(TurnedRun run, CheckInput input)
    {
        if ((Turned(run, CollisionKind.Shank) ?? Turned(run, CollisionKind.Holder)) is { } hits)
            return hits;
        var unknown = UnknownSizes(run.Toolpath);
        if (run.BesideAxis.Count > 0)
            return new(CheckState.Limited, "no contact, but a drill beside the axis is not checked: it needs a driven tool", run.BesideAxis);
        return unknown.Count == 0 ? Estimated(input, "no contact")
            : new(CheckState.Limited, $"no contact, but the size is not given for {Numbers(unknown.Select(m => m.Tool))} (SH for a shank or a bar, SO how far it stands out)", unknown.Select(m => m.Line));
    }

    private static List<Move> UnknownSizes(Toolpath toolpath) =>
        [.. toolpath.Moves.Where(m => !m.IsRapid && !m.NotCutting && !SizeKnown(toolpath, m.Tool)).DistinctBy(m => m.Tool)];

    private static Finding BackEdge(TurnedRun run)
    {
        if (Found([.. TurningCheck.BackEdge(run)]) is { } found)
            return found;
        var unknown = run.Toolpath.Moves.Where(m => !m.IsRapid && !m.NotCutting && run.Toolpath.ToolFor(m).Turning is { Kind: TurningToolKind.Insert, ShapeUnknown: true }).DistinctBy(m => m.Tool).ToList();
        return unknown.Count > 0
            ? new(CheckState.Limited, $"the insert is not known for {Numbers(unknown.Select(m => m.Tool))}", unknown.Select(m => m.Line))
            : new(CheckState.InOrder, "with the usual position of the insert in its holder");
    }

    private static Finding Rapids(StockRun run, CheckInput input) =>
        Hits(run, CollisionKind.Rapid) ?? IfEachAxis(run, CollisionKind.Rapid)
            ?? (Turning(run.Toolpath) is { Count: > 0 } turning ? new(CheckState.Limited, "no contact, but how the axes run while a rapid turns the table too is not known", turning) : null as Finding?)
            ?? Estimated(input, HasOtherRapids(run.Toolpath) ? "no contact, in a straight line or with each axis at its own speed" : "no contact");

    /// <summary>The rapids that go somewhere and turn the table meanwhile, on a machine that does not say how its axes run.</summary>
    private static List<int> Turning(Toolpath toolpath) => toolpath.Rapids != RapidShape.NotKnown ? [] :
        [.. toolpath.Moves.Where(m => m is { IsRapid: true, NotCutting: false } && (m.Rotary is { Turns: true } table ? Vec3.Distance(table.OnMachine(m.Start, 0).Point, table.OnMachine(m.End, 1).Point)
            : m.Axes is { Turns: true } axes ? Vec3.Distance(axes.OnMachine(m.Start, 0).Point, axes.OnMachine(m.End, 1).Point) : 0) > 0.01).Select(m => m.Line).Distinct()];

    /// <summary>Contact only if the axes run each at its own speed, which is not known for this machine: a warning.</summary>
    private static Finding? IfEachAxis(StockRun run, CollisionKind kind) =>
        run.RapidCollisions.Where(c => c.Kind == kind).Select(c => c.Line).ToList() is { Count: > 0 } lines ? IfEachAxis(lines) : null;

    private static Finding IfEachAxis(IReadOnlyList<int> lines) =>
        new(CheckState.Warning, "contact if each axis rapids at its own speed: set it in Machines", lines);

    private static bool HasOtherRapids(Toolpath toolpath) => Enumerable.Range(0, toolpath.Moves.Count).Any(i => toolpath.OtherRapid(i) is not null);

    private static Finding Reach(StockRun run, CollisionKind kind, CheckInput input)
    {
        bool holder = kind == CollisionKind.Holder;
        var assumed = run.Toolpath.Moves.Where(m => !m.IsRapid && !m.NotCutting && !LengthKnown(m.Tool)).DistinctBy(m => m.Tool).ToList();
        if (Hits(run, kind, c => !LengthKnown(c.Tool)) is { } hits)
            return hits;
        if (IfEachAxis(run, kind) is { } possible)
            return possible;
        if (holder && run.Collisions.Where(c => c.Kind == CollisionKind.Spindle).Select(c => c.Line).ToList() is { Count: > 0 } nose)
            return new(CheckState.Warning, "the holder is clear, but the spindle above it is not, with the usual size of its nose", nose);
        if (!holder && run.TightShanks.Count > 0)
            return new(CheckState.Warning, "no contact, but next to no room beside the stock", run.TightShanks.Select(t => t.Line));
        if (assumed.Count == 0)
            return Estimated(input, holder ? "no contact, stick-out given for all tools" : "no contact, flute length given for all tools");
        string tools = Numbers(assumed.Select(m => m.Tool));
        return new(CheckState.Limited, holder ? (LocalText)$"no contact, but stick-out assumed for {tools}" : $"no contact, but flute length assumed for {tools}", assumed.Select(m => m.Line));

        bool LengthKnown(int tool) => run.Toolpath.Tools.GetValueOrDefault(tool) is { } known && (holder ? known.StickOut : known.FluteLength) > 0;
    }

    private static Finding Under(StockRun run, CheckInput input) =>
        input.StockEstimated ? new(CheckState.NotChecked, "the stock is estimated: where the part ends is not known")
            : run.Toolpath.TurnedTable is not null ? new(CheckState.NotChecked, "the table turns the part")
            : Found(CutCheck.Under(run, false)) ?? (run.Toolpath.Moves.Any(m => m.Frame is not null) ? new Finding(CheckState.Limited, "not where the working plane is tilted")
                : new(CheckState.InOrder, $"none goes more than {CutCheck.Through:0} mm below the stock"));

    private static Finding? Hits(StockRun run, CollisionKind kind, Func<Collision, bool>? assumed = null)
    {
        var hits = run.Collisions.Where(c => c.Kind == kind).ToList();
        if (hits.Count == 0)
            return null;
        // With lengths that are only assumed it may well be all right: a warning, as in the messages.
        return Problem(assumed is null || hits.Exists(c => !assumed(c)), hits.Select(c => c.Line));
    }

    private static Finding Estimated(CheckInput input, LocalText? inOrder = null) =>
        input.StockEstimated ? new(CheckState.Limited, "nothing found, but with a stock estimated from the path") : new(CheckState.InOrder, inOrder);

    private static Finding Spindle(StockRun run) => Spindle(run.Toolpath, CutCheck.Spindle(run));

    private static Finding Spindle(Toolpath toolpath, IReadOnlyList<Diagnostic> found)
    {
        if (toolpath.Modes.Count != toolpath.ProgrammedMoves.Count)
            return new(CheckState.NotChecked, "not known for this program");
        return Found(found) ?? (found.Count > 0 ? new Finding(CheckState.NotChecked, "the program never starts it", [found[0].Line]) : new Finding(CheckState.InOrder));
    }

    private static Finding Length(StockRun run)
    {
        if (run.Toolpath.Dialect is { HeidenhainCycles: true } or { PhilipsCycles: true })
            return new(CheckState.NotChecked, "this control takes the length with the tool call");
        if (!CutCheck.UsesLengths(run.Toolpath))
            return new(CheckState.NotChecked, "the program never turns it on (G43 H)");
        var found = CutCheck.Lengths(run);
        return Found(found) ?? (found.Count > 0
            ? new Finding(CheckState.Limited, "H of another number than the tool: see Messages", found.Select(d => d.Line))
            : new Finding(CheckState.InOrder, "H of the same number as the tool; its value is not known"));
    }

    /// <summary>Whether all that can be hit was checked and found in order: rapids, shanks and holders against the stock, and all of it against the fixture.</summary>
    internal static bool ContactsAreInOrder(StockRun run, CheckInput input) =>
        Rapids(run, input).State == CheckState.InOrder && Reach(run, CollisionKind.Shank, input).State == CheckState.InOrder && Reach(run, CollisionKind.Holder, input).State == CheckState.InOrder
        && ((run.Toolpath.Settings?.NoFixture == true && run.Toolpath.TableDisc is null) || Fixture(run.Toolpath, input).State == CheckState.InOrder);

    private static ProgramCheck Before(Toolpath toolpath, CheckInput input)
    {
        LocalText name = "Programs of the clampings before";
        if (input.Before is not { } before)
            return input.StockRunning || input.BeforeRunning ? new(name, CheckState.Running) : new(name, CheckState.NotChecked, "the stock is off or not set");
        int line = toolpath.Settings!.StockLine;
        if (before.Where(b => b is { First: not null, IsCertain: true }).Select(b => b.Name).ToList() is { Count: > 0 } hit)
            return new(name, CheckState.Warning, $"collisions of their own: {string.Join(", ", hit)}", line);
        if (before.Where(b => b.First is not null).Select(b => b.Name).ToList() is { Count: > 0 } possible)
            return new(name, CheckState.Limited, $"possible collisions of their own, with something assumed: {string.Join(", ", possible)}", line);
        return before.Where(b => !b.IsWhole).Select(b => b.Name).ToList() is { Count: > 0 } open
            ? new(name, CheckState.Limited, $"no collision, but not all is given in {string.Join(", ", open)}: its own list of checks says what", line)
            : new(name, CheckState.InOrder, "no collision with the stock or the fixture", line);
    }

    private static ProgramCheck Fixture(Toolpath toolpath, CheckInput input)
    {
        LocalText name = toolpath.IsWireEdm ? "Wire against the fixture" : toolpath.IsTurning ? "Tools against the chuck and the tailstock" : "Tool and holder against the fixture";
        bool table = toolpath.TableDisc is not null;
        if (!input.FixtureChosen && !table)
            return new(name, CheckState.NotChecked, toolpath.IsTurning ? "no chuck given (Setup)" : "no fixture chosen (Setup)");
        if (input.FixtureRunning)
            return new(name, CheckState.Running);
        if (input.FixtureHits is not { } hits)
            return new(name, CheckState.NotChecked, "the fixture could not be used: see Messages");
        if (hits.Any(h => h.IsCertain))
            return new(name, Problem(true, hits.Where(h => h.IsCertain).Select(h => h.Line)));
        if (hits.Where(h => h.IfProbeGoesOn).Select(h => h.Line).ToList() is { Count: > 0 } probing)
            return new(name, new Finding(CheckState.Warning, "contact in a probing move, if the probe does not touch anything before", probing));
        if (!toolpath.IsTurning && hits.Any(h => h.Assumed))
            return new(name, new Finding(CheckState.Warning, "the holder is clear, but the spindle above it is not, with the usual size of its nose", hits.Select(h => h.Line)));
        if (hits.Any(h => h.Assumed))
            return new(name, Drawn(hits.Where(h => h.Assumed).Select(h => h.Tool), hits.Select(h => h.Line)));
        if (hits.Count > 0)
            return new(name, toolpath.IsTurning ? new Finding(CheckState.Warning, "contact if each axis rapids at its own speed", hits.Select(h => h.Line)) : IfEachAxis([.. hits.Select(h => h.Line)]));
        if (toolpath.IsWireEdm && toolpath.TaperPath is null && toolpath.Moves.FirstOrDefault(m => m is { Taper: not 0, NotCutting: false }) is { } leans)
            return new(name, new Finding(CheckState.Limited, "no contact of the wire as it is drawn, upright: how it leans is not known without the heights of the faces (TP, TN)", [leans.Line]));
        if (toolpath.IsWireEdm && FixtureClearance.TightPasses(input.FixturePasses, hits).MinBy(p => p.Distance) is { } near)
        {
            double distance = toolpath.InchUnits ? near.Distance / 25.4 : near.Distance;
            return new(name, new Finding(CheckState.Warning, $"no contact, but the wire passes only {distance:0.0##} {(toolpath.InchUnits ? "in" : "mm")} from the fixture on line {near.Line + 1}", [near.Line]));
        }
        if (toolpath.IsWireEdm)
            return new(name, CheckState.Limited, "no contact of the wire; its two heads are not checked, their size is not known");
        if (toolpath.IsTurning)
        {
            LocalText clear = toolpath.Stages.Count > 0 && !input.SecondChuckGiven ? "no contact; the chuck of the second spindle is not given (Setup)"
                : toolpath.Settings?.Fixture.Tailstock is null && toolpath.Stages.Count == 0 ? "no contact; no tailstock is given" : "no contact";
            var unknown = UnknownSizes(toolpath);
            return new(name, unknown.Count == 0 ? new Finding(CheckState.InOrder, clear)
                : new Finding(CheckState.Limited, $"{clear}; only the insert of {Numbers(unknown.Select(m => m.Tool))}, its shank is not given (SH)", unknown.Select(m => m.Line)));
        }
        var assumed = toolpath.Moves.Where(m => !m.IsRapid && !m.NotCutting && !(toolpath.Tools.GetValueOrDefault(m.Tool) is { StickOut: > 0 })).DistinctBy(m => m.Tool).ToList();
        LocalText no = "no contact";
        if (!input.FixtureChosen)
            return new(name, CheckState.Limited, "no contact with the table, but no fixture is chosen (Setup)");
        if (!table && toolpath.TurnsAxes && toolpath.Moves.Any(m => m.Axes?.Axes.Turn is { Head: false }))
            return new(name, CheckState.Limited, "no contact, but the table is not checked: its size is not given (Z and D after C TABLE)");
        IEnumerable<int> lines = assumed.Select(m => m.Line);
        bool tilted = input.FixtureOnTable && toolpath.Moves.Any(FixtureClearance.LeavesOut);
        LocalText Told(LocalText found) => tilted ? $"{found}; where the tool leans only contact is checked, not how near it passes" : found;
        if (input.FixturePasses.MinBy(p => p.Distance) is { } closest)
        {
            // The list then goes to that place: it is the one to look at.
            double distance = toolpath.InchUnits ? closest.Distance / 25.4 : closest.Distance;
            no = $"no contact, closest T{closest.Tool} at {distance:0.0##} {(toolpath.InchUnits ? "in" : "mm")} on line {closest.Line + 1}";
            lines = [closest.Line];
            if (FixtureClearance.TightPasses(input.FixturePasses, hits) is { Count: > 0 } tight)
            {
                LocalText limit = toolpath.InchUnits ? (LocalText)$"{FixtureClearance.Tight / 25.4:0.00} in" : $"{FixtureClearance.Tight:0.##} mm";
                return new(name, new Finding(CheckState.Warning,
                    Told($"no contact, but nearer than {limit}: T{closest.Tool} at {distance:0.0##} {(toolpath.InchUnits ? "in" : "mm")} on line {closest.Line + 1}"), tight.Select(p => p.Line)));
            }
        }
        if (toolpath.Settings?.Fixture.Chuck is not null && TableChuck.LeavesOut(toolpath))
            return new(name, new Finding(CheckState.Limited, $"{no}, but the chuck is not checked where the tool is tilted towards X", toolpath.Moves.Where(TableChuck.LeavesOut).Select(m => m.Line)));
        return assumed.Count == 0 ? new(name, new Finding(tilted ? CheckState.Limited : CheckState.InOrder, Told($"{no}, stick-out given for all tools"), lines))
            : new(name, new Finding(CheckState.Limited, Told($"{no}, but stick-out assumed for {Numbers(assumed.Select(m => m.Tool))}"), lines));
    }

    private static ProgramCheck Passes(Toolpath toolpath)
    {
        LocalText name = "Passes, offsets and start holes";
        var shapes = WirePasses.Find(toolpath);
        if (shapes.Count == 0)
            return new(name, CheckState.NotChecked, "no contour found");
        return Found(shapes.SelectMany(s => s.Notes)) is { } found ? new(name, found) : new(name, CheckState.InOrder);
    }

    private static ProgramCheck Lean(Toolpath toolpath)
    {
        LocalText name = "Lean of the wire, U and V";
        if (Found(WireLean.Check(toolpath)) is { } found)
            return new(name, found);
        var machine = toolpath.WireMachine;
        if (WireLean.Find(toolpath) is not { } lean)
            return new(name, CheckState.NotChecked, "the heights of the two faces are not known (TP, TN)");
        if (machine.MaxAngle is null && machine.Travel is null)
            return new(name, CheckState.NotChecked, "the travel of U / V and the largest angle are not set (Machines)", lean.Angle.Line);
        if (machine.Travel is null)
            return new(name, CheckState.Limited, "the angle only: the travel of U / V is not set (Machines)", lean.Angle.Line);
        if (machine.MaxAngle is null)
            return new(name, CheckState.Limited, "U / V only: the largest angle is not set (Machines)", lean.Angle.Line);
        return lean.Estimated ? new(name, CheckState.Limited, "with estimated heights of the guides (Machines)", lean.Angle.Line) : new(name, CheckState.InOrder);
    }

    private static IEnumerable<ProgramCheck> Machine(Toolpath toolpath)
    {
        LocalText travel = "Travel of the machine", speeds = "Spindle speed and feed of the machine";
        if (MachineCheck.Find(toolpath) is not { } fit)
        {
            yield return new(travel, CheckState.NotChecked, "no machine chosen (Machines)");
            yield break;
        }
        var machine = fit.Machine;
        string unknown = string.Join(", ", new[] { ("X", machine.X), ("Y", machine.Y), ("Z", machine.Z) }.Where(a => a.Item2 is null && !(machine.Lathe && a.Item1 == "Y")).Select(a => a.Item1));
        if (Found(fit.Travel) is { } outside)
            yield return new(travel, outside);
        else if (fit.Tilted)
            yield return new(travel, CheckState.NotChecked, "the program tilts its working plane");
        else if (fit.Axes.Count == 0)
            yield return new(travel, CheckState.NotChecked, $"not known for {machine.Name}");
        else if (unknown.Length > 0)
            yield return new(travel, CheckState.Limited, $"without {unknown}: not known for {machine.Name}");
        else if (!fit.AtItsPlace)
            yield return new(travel, CheckState.Limited, "by size only: where the zero is on the machine is not known");
        else
            yield return machine.Wire ? new(travel, CheckState.InOrder, $"with the data of {machine.Name}") : new(travel, CheckState.Limited, $"with the data of {machine.Name}, Z by its length only");

        if (machine.Wire)
            yield break;
        if (Found(fit.Speeds) is { } above)
            yield return new(speeds, above);
        else if (machine.Spindle is null && machine.Feed is null)
            yield return new(speeds, CheckState.NotChecked, $"not known for {machine.Name}");
        else if (machine.Spindle is null || machine.Feed is null)
            yield return new(speeds, CheckState.Limited, machine.Feed is null ? "the speed only: the highest feed is not set (Machines)" : "the feed only: the highest speed is not set (Machines)");
        else
            yield return new(speeds, CheckState.InOrder, $"with the data of {machine.Name}");
    }

    /// <summary>What was found, when there is a warning or an error in it.</summary>
    private static Finding? Found(IEnumerable<Diagnostic> messages)
    {
        var problems = messages.Where(d => d.Severity != DiagnosticSeverity.Info).ToList();
        if (problems.Count == 0)
            return null;
        return Problem(problems.Exists(d => d.Severity == DiagnosticSeverity.Error), problems.Select(d => d.Line));
    }

    private static Finding Problem(bool error, IEnumerable<int> at)
    {
        var lines = at.Distinct().ToList();
        return new(error ? CheckState.Error : CheckState.Warning,
            lines is [int only] ? $"line {only + 1}" : (LocalText)$"{lines.Count} {lines.Count:line|lines}, from line {lines.Min() + 1}", lines);
    }

    /// <summary>T1, T2, T5 and how many more.</summary>
    private static string Numbers(IEnumerable<int> tools)
    {
        var all = tools.Order().ToList();
        return string.Join(", ", all.Take(4).Select(t => $"T{t}")) + (all.Count > 4 ? $" + {all.Count - 4}" : "");
    }
}
