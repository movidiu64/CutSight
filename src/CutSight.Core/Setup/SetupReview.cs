using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Setup;

public enum NoteState
{
    Good,
    Info,
    Warning,
    Error,
}

/// <summary>A way out of a problem, with the text of its button.</summary>
/// <param name="Find">Looks for it, which can take a moment; null when there is none.</param>
public sealed record SetupRepair(LocalText Name, Func<CancellationToken, SetupDraft?> Find);

/// <summary>One thing that was checked in the setup.</summary>
/// <param name="Line">The zero-based line that it is about; -1 for none.</param>
public sealed record SetupNote(NoteState State, LocalText Text, LocalText? Detail = null, int Line = -1, SetupRepair? Repair = null);

/// <summary>A tool that runs into a piece of the fixture, with the place for its label in the view.</summary>
public sealed record SetupHit(LocalText Text, Vec3 Place);

/// <summary>
/// The setup checked while it is changed: the program is run on the stock, coarsely, and its tools go past what holds it. The full check
/// comes with the setup that is applied.
/// </summary>
public sealed class SetupReview
{
    /// <summary>Cells along the longer side of the stock: enough to see and to judge, and quick.</summary>
    private const int Cells = 260;

    /// <summary>How far a repair keeps the tools from the fixture, mm.</summary>
    private const double Clear = 2;

    /// <summary>What a stock and a fixture may be in each other by their rounded sizes, mm.</summary>
    public const double Touching = 0.1;

    private readonly Toolpath _path;
    private readonly bool _inch;

    private SetupReview(Toolpath path, SetupDraft draft) => (_path, _inch, Draft) = (path, path.InchUnits, draft);

    public SetupDraft Draft { get; }

    /// <summary>The stock as the program leaves it: for a mill, or for a lathe.</summary>
    public StockRun? Cut { get; private set; }
    public TurnedRun? Turned { get; private set; }

    public IReadOnlyList<SetupNote> StockNotes { get; private set; } = [];
    public IReadOnlyList<SetupNote> FixtureNotes { get; private set; } = [];
    public IReadOnlyList<SetupHit> Hits { get; private set; } = [];

    /// <summary>For each clamp the number of the tool that runs into it, or null.</summary>
    public IReadOnlyList<int?> ClampHits { get; private set; } = [];

    /// <summary>What holds the part, and the triangles of the pieces that a tool runs into.</summary>
    public StlMesh? Mesh { get; private set; }
    public IReadOnlySet<int> Struck { get; private set; } = new HashSet<int>();

    /// <param name="estimated">The automatic stock is only round what is cut.</param>
    /// <param name="stl">A fixture from an STL, beside the vise and the clamps.</param>
    /// <param name="before">The review before, whose stock is taken when it is the same.</param>
    public static SetupReview Find(Toolpath path, SetupDraft draft, bool estimated, StlMesh? stl = null, SetupReview? before = null, CancellationToken cancel = default)
    {
        var review = new SetupReview(path, draft);
        if (draft.Stock is { IsValid: true } stock)
        {
            bool same = before is not null && ReferenceEquals(before._path, path) && before.Draft.Stock == stock;
            if (path.IsTurning)
                review.Turned = same ? before!.Turned : TurnedSimulation.Run(path, stock, cancel);
            else
                review.Cut = same ? before!.Cut : MaterialSimulation.Run(path, stock, Cells, cancel);
            review.StockNotes = path.IsTurning ? review.OfBar(estimated) : review.OfStock(estimated, cancel);
        }
        cancel.ThrowIfCancellationRequested();
        review.FixtureNotes = path.IsTurning ? review.OfChuck(cancel) : review.OfFixture(stl, estimated, cancel);
        return review;
    }

    // ---------------------------------------------------------------- the stock

    private List<SetupNote> OfStock(bool estimated, CancellationToken cancel)
    {
        var (run, stock) = (Cut!, Draft.Stock!);
        var notes = new List<SetupNote>();
        if (estimated)
            notes.Add(new(NoteState.Warning, "Estimated from what the program cuts", "Only you know its real size: choose Block or Round."));
        if (_path.IsWireEdm)
            return notes;
        var cuts = Enumerable.Range(0, _path.Moves.Count).Where(i => run.Cuts[i] && !_path.Moves[i].IsRapid).Select(i => _path.Moves[i]).ToList();
        if (cuts.Count == 0)
        {
            notes.Add(new(NoteState.Error, "The program cuts nothing of this stock", stock.Part is null ? "It does not lie where the tools work." : "The tools work beside it, or where the programs before have cut already.",
                Repair: new("Take the automatic one", _ => Draft.WithStock(StockSource.Automatic, StockBox.WithoutComment(_path)))));
            return notes;
        }

        // The deepest rapid tells how much of the top is too much.
        if (run.Collisions.Where(c => c.Kind == CollisionKind.Rapid).OrderByDescending(c => c.Depth).ToList() is [var rapid, ..])
        {
            double free = Math.Min(_path.Moves[rapid.MoveIndex].Start.Z, _path.Moves[rapid.MoveIndex].End.Z);
            notes.Add(new(NoteState.Error, $"T{rapid.Tool} goes {L(rapid.Depth)} into the stock with a rapid", $"line {rapid.Line + 1}", rapid.Line,
                stock.Shape is StockShape.Box or StockShape.Cylinder && _path.Moves[rapid.MoveIndex].Frame is null && free < stock.Max.Z - 1e-6 && free > stock.Min.Z + StockEdit.Least ? new("Lower the top", c => LowerTop(free, c)) : null));
        }

        // On a rotary table every side has its turn on top: what is faced and how deep the cuts go says nothing about the stock.
        if (_path.TurnedTable is not null || _path.Moves.Any(m => m.Axes is not null && m.Frame is not null))
            return notes;
        double left = stock.Max.Z - TopLeft(run.Result);
        if (left <= 1e-6 && stock.Max.Z > 1e-6)
            notes.Add(new(NoteState.Info, $"{L(stock.Max.Z)} stay on the top, above Z0", "No tool faces it."));
        else if (left > 1e-6)
            notes.Add(new(NoteState.Good, $"The top is faced, {L(left)} deep"));

        double deepest = cuts.Min(m => Math.Min(m.Start.Z, m.End.Z)), under = deepest - stock.Min.Z;
        var deep = cuts.First(m => Math.Min(m.Start.Z, m.End.Z) <= deepest + 1e-9);
        notes.Add(under > 1e-6 ? new(NoteState.Info, $"{L(under)} stay under the deepest cut", $"T{deep.Tool} goes down to Z{N(deepest)}", deep.Line)
            : new(NoteState.Good, "The deepest cut goes through", $"T{deep.Tool} goes down to Z{N(deepest)}", deep.Line));

        // A hole beside the stock is a wrong size or a wrong zero; a mill starts and ends beside it.
        var beside = _path.Moves.Where(m => !m.IsRapid && !m.NotCutting && m.Frame is null && m.End.Z < stock.Max.Z - 1e-6 && m.Start.Z > m.End.Z + 1e-6
            && Math.Abs(m.End.X - m.Start.X) < 1e-6 && Math.Abs(m.End.Y - m.Start.Y) < 1e-6 && _path.ToolFor(m).Shape == ToolShape.Drill && !stock.ContainsXY(m.End.X, m.End.Y))
            .DistinctBy(m => (Math.Round(m.End.X, 2), Math.Round(m.End.Y, 2))).ToList();
        if (beside.Count > 0)
            notes.Add(new(NoteState.Error, $"{beside.Count} {beside.Count:hole is|holes are} beside the stock", "Make it larger, or move the zero point.", beside[0].Line));
        cancel.ThrowIfCancellationRequested();
        return notes;
    }

    /// <summary>The height that most of the top still has, or that of the highest material when it was faced.</summary>
    private static double TopLeft(Heightmap map)
    {
        int whole = 0, all = 0;
        float highest = float.NegativeInfinity, top = (float)map.Top;
        for (int j = 0; j < map.Ny; j++)
        {
            for (int i = 0; i < map.Nx; i++)
            {
                if (map.IsOutside(i, j))
                    continue;
                all++;
                highest = Math.Max(highest, map[i, j]);
                if (map[i, j] >= top - 1e-4f)
                    whole++;
            }
        }
        return all == 0 || whole * 50 > all ? map.Top : highest;
    }

    private SetupDraft? LowerTop(double free, CancellationToken cancel)
    {
        var stock = Draft.Stock!;
        for (int i = 0; i < 6; i++)
        {
            var lower = StockEdit.MoveFace(stock, 2, true, free);
            var run = MaterialSimulation.Run(_path, lower, Cells, cancel);
            var rapids = run.Collisions.Where(c => c.Kind == CollisionKind.Rapid).ToList();
            if (rapids.Count == 0)
                return run.Cuts.Contains(true) ? Draft.WithStock(Kind(stock), lower) : null;
            double next = rapids.Min(c => Math.Min(_path.Moves[c.MoveIndex].Start.Z, _path.Moves[c.MoveIndex].End.Z));
            if (next >= free - 1e-6 || next <= stock.Min.Z + StockEdit.Least)
                return null;
            free = next;
        }
        return null;
    }

    private static StockSource Kind(StockBox stock) => stock.IsRound ? StockSource.Round : StockSource.Block;

    private List<SetupNote> OfBar(bool estimated)
    {
        var (run, bar) = (Turned!, Draft.Stock!);
        var notes = new List<SetupNote>();
        if (estimated)
            notes.Add(new(NoteState.Warning, "Estimated from what the program cuts", "Only you know the real bar: choose Bar or Tube."));
        if (!run.Cuts.Contains(true))
        {
            notes.Add(new(NoteState.Error, "The program cuts nothing of this bar", "It does not lie where the tools work.",
                Repair: new("Take the automatic one", _ => Draft.WithStock(StockSource.Automatic, StockBox.WithoutComment(_path)))));
            return notes;
        }
        if (run.Collisions.Where(c => c.Kind == CollisionKind.Rapid && !c.IfEachAxis).OrderByDescending(c => c.Depth).ToList() is [var rapid, ..])
            notes.Add(new(NoteState.Error, $"T{rapid.Tool} goes {L(rapid.Depth)} into the bar with a rapid", $"line {rapid.Line + 1}", rapid.Line));

        // The first tool that goes along the bar at the outside.
        var along = _path.Moves.FirstOrDefault(m => run.Cuts[m.Index] && !m.IsRapid && m.Driven is null && _path.ToolFor(m).Turning is { Inside: false }
            && Math.Abs(m.End.Z - m.Start.Z) > Math.Abs(m.End.X - m.Start.X));
        if (along is not null)
        {
            double deep = bar.Diameter / 2 - Math.Min(Math.Abs(along.Start.X), Math.Abs(along.End.X));
            if (deep > 1e-6)
                notes.Add(new(NoteState.Info, $"The first pass takes {L(deep)} from the radius", $"T{along.Tool}, line {along.Line + 1}", along.Line));
        }
        double face = bar.Max.Z;
        notes.Add(face > 1e-6 ? new(NoteState.Info, $"{L(face)} stand in front of Z0")
            : face < -1e-6 ? new(NoteState.Warning, $"The bar begins {L(-face)} behind Z0", "The face of the part is missing.") : new(NoteState.Warning, "Nothing is left for facing", "The bar begins right at Z0."));
        return notes;
    }

    // ---------------------------------------------------------------- what holds it on a mill

    private List<SetupNote> OfFixture(StlMesh? stl, bool estimated, CancellationToken cancel)
    {
        var fixture = Draft.Fixture;
        Mesh = SimpleFixture.OnDisc(fixture.Mesh(Draft.Stock, stl, _path.TurnedTable), _path.TableDisc);
        if (Mesh is null)
            return [new(NoteState.Info, "Nothing holds the part", "The tools are not checked against a fixture.")];

        var notes = new List<SetupNote>();
        var hits = new List<SetupHit>();
        int triangles = 0; // before the piece, in the whole
        var struck = new HashSet<int>();
        if (stl is not null)
            Check(stl, "the fixture", null);
        if (Draft.Vise is { } vise && Draft.Stock is { } held && new SimpleFixture(vise, []).Mesh(held) is { } jaws)
            Check(jaws, "the vise", new("Lower the jaws", LowerJaws));
        if (Draft.Stock is { } inside && !estimated && fixture.OnTable.Mesh(inside, stl) is { } beside && FixtureFit.Overlap(beside, inside) is > Touching and var deep)
            notes.Add(new(NoteState.Error, $"The stock stands {L(deep)} in the fixture", "One of them has a wrong size or place."));
        var clampHits = new List<int?>();
        for (int k = 0; k < Draft.Clamps.Count; k++)
        {
            int index = k;
            var item = Draft.Clamps[k];
            clampHits.Add(new SimpleFixture(null, item.Pieces).Mesh(null) is { } mesh
                ? Check(mesh, $"clamp {k + 1}", item.Strap is null ? null : new("Move it to where it is free", c => FreePlace(index, c))) : null);
        }
        if (Draft.Chuck is { } chuck)
            Report(TableChuck.Run(_path, chuck, Draft.Stock, cancel), "the chuck", Draft.Stock is null ? null : new(PullOutName, PullOutOfTable));
        (ClampHits, Hits, Struck) = (clampHits, hits, struck);

        if (hits.Count == 0 && FixtureClearance.Find(_path, fixture, Draft.Stock, stl, cancel) is { Count: > 0 } passes)
        {
            var near = passes.MinBy(p => p.Distance)!;
            notes.Add(new(near.Distance < Clear ? NoteState.Warning : NoteState.Good, $"Closest is T{near.Tool}, {L(near.Distance)} away", $"line {near.Line + 1}", near.Line));
        }
        if (hits.Count == 0 && !_path.IsWireEdm && fixture.OnTable.Mesh(Draft.Stock, stl) is not null && _path.Moves.FirstOrDefault(FixtureClearance.LeavesOut) is { } leaning)
            notes.Add(new(NoteState.Info, "How near a leaning tool passes is not measured", "Only contact is checked there.", leaning.Line));
        if (Draft.Vise is { } v && Draft.Stock is { } stock)
        {
            double hold = Math.Min(v.Top, stock.Max.Z) - stock.Min.Z;
            if (hold <= 1e-6)
                notes.Add(new(NoteState.Error, "The jaws are below the stock", $"Their top is at Z{N(v.Top)}, its bottom at Z{N(stock.Min.Z)}."));
            else if (v.Misplaced(stock) is not null)
                notes.Add(new(NoteState.Warning, "The jaws stand beside the stock", "Is their middle right?", Repair: new("To the middle", _ => Draft with { Vise = v with { Centre = null } })));
            else
                notes.Add(new(hold < 3 ? NoteState.Warning : NoteState.Good, $"The vise holds {L(hold)}", $"The jaws go up to Z{N(v.Top)}."));
        }
        if (Draft.Chuck is { } round && Draft.Stock is { } bar)
        {
            double hold = TableChuck.Hold(round, bar), times = TableChuck.StandsOut(round, bar) / Math.Max(bar.Shape == StockShape.Bar ? bar.Diameter : Math.Min(bar.Size.Y, bar.Size.Z), 1e-6);
            notes.Add(hold <= 1e-6 ? new(NoteState.Error, "The jaws do not reach the bar", $"It ends at X{N(round.AtRight ? bar.Max.X : bar.Min.X)}, the jaws at X{N(round.Face)}.")
                : new(hold < 5 ? NoteState.Warning : NoteState.Good, $"The jaws hold {L(hold)} of the bar"));
            if (times > 3)
                notes.Add(new(NoteState.Info, $"The bar stands out {times:0.#} times its diameter", "Without a centre at its free end it can bend or chatter."));
            if (TableChuck.LeavesOut(_path))
                notes.Add(new(NoteState.Warning, "The chuck is not checked where the tool is tilted towards X"));
        }
        if (Draft.Clamps is [{ Strap: not null }] && Draft.Vise is null)
            notes.Add(new(NoteState.Warning, "Only one clamp", "The part can turn under it."));
        return notes;

        // The number of the tool that hits it deepest, or null.
        int? Check(StlMesh piece, LocalText name, SetupRepair? repair)
        {
            int? tool = Report(FixtureCheck.Run(_path, piece, cancel), name, repair);
            triangles += piece.Triangles.Count;
            return tool;
        }

        int? Report(FixtureRun run, LocalText name, SetupRepair? repair)
        {
            struck.UnionWith(run.Struck.Select(t => t + triangles));
            if (run.Hits.FirstOrDefault(h => h is { IfEachAxis: false, Assumed: true }) is { } spindle && _path.ToolFor(_path.Moves[spindle.MoveIndex]).Nose is var (wide, _))
                notes.Add(new(NoteState.Warning, $"T{spindle.Tool}: the spindle would run into {name}", $"line {spindle.Line + 1}, with a nose of Ø{N(2 * wide)}, as is usual.", spindle.Line));
            foreach (var hit in run.Hits.Where(h => h is { IfEachAxis: false, Assumed: false }).GroupBy(h => h.Tool).Select(g => g.MaxBy(h => h.Depth)!).Take(3))
            {
                var move = _path.Moves[hit.MoveIndex];
                notes.Add(new(NoteState.Error, $"T{hit.Tool} runs into {name}", Where(move), hit.Line, repair));
                hits.Add(new($"T{hit.Tool} runs into {name}", Place(run, hit, move)));
                repair = null; // one button is enough
            }
            return run.Hits.Where(h => h is { IfEachAxis: false, Assumed: false }).MaxBy(h => h.Depth)?.Tool;
        }
    }

    private LocalText Where(Move move)
    {
        double z = Math.Min(move.Start.Z, move.End.Z);
        return move.IsRapid ? (LocalText)$"line {move.Line + 1}, with a rapid, at Z{N(z)}" : $"line {move.Line + 1}, cutting, at Z{N(z)}";
    }

    private static Vec3 Place(FixtureRun run, FixtureHit hit, Move move) =>
        run.Contacts.FirstOrDefault(c => c.MoveIndex == hit.MoveIndex) is { } contact ? ToolpathTimeline.PointAt(move, (contact.From + contact.To) / 2) : move.End;

    private static readonly LocalText PullOutName = "Pull the bar out";

    /// <summary>The jaws of the table away from the tools, and the stock as much longer as they still have to hold.</summary>
    private SetupDraft? PullOutOfTable(CancellationToken cancel)
    {
        var (chuck, stock) = (Draft.Chuck!, Draft.Stock!);
        int out_ = chuck.AtRight ? 1 : -1; // where the chuck goes
        double far = 5, near = 0;
        while (Hit(far))
        {
            (near, far) = (far, far * 2);
            if (far > 5000)
                return null;
        }
        while (far - near > 0.25)
        {
            double middle = (far + near) / 2;
            if (Hit(middle))
                near = middle;
            else
                far = middle;
        }
        double way = Math.Ceiling(far + Clear), hold = Math.Clamp(TableChuck.Hold(chuck, stock), 1, 1000), face = chuck.Face + out_ * way;
        var longer = StockEdit.MoveFace(stock, 0, chuck.AtRight, chuck.AtRight ? Math.Max(stock.Max.X, face + hold) : Math.Min(stock.Min.X, face - hold));
        return Draft.WithStock(Kind(stock), longer) with { Chuck = chuck with { Face = face } };

        bool Hit(double way) => TableChuck.Run(_path, chuck with { Face = chuck.Face + out_ * way }, stock, cancel).Hits.Any(h => h is { IfEachAxis: false, Assumed: false });
    }

    /// <summary>The jaws as high as they can be with room under the tools.</summary>
    private SetupDraft? LowerJaws(CancellationToken cancel)
    {
        var (vise, stock) = (Draft.Vise!, Draft.Stock!);
        double low = stock.Min.Z + StockEdit.Least, high = vise.Top;
        if (Hit(low))
            return null;
        while (high - low > 0.25)
        {
            double middle = (low + high) / 2;
            if (Hit(middle))
                high = middle;
            else
                low = middle;
        }
        double top = Math.Floor((low - Clear) * 2) / 2;
        return Draft with { Vise = vise with { Top = top > stock.Min.Z + StockEdit.Least ? top : low } };

        bool Hit(double top) => new SimpleFixture(vise with { Top = top }, []).Mesh(stock) is { } mesh && FixtureCheck.Run(_path, mesh, cancel).Hits.Any(h => !h.Assumed);
    }

    /// <summary>The nearest place along the sides of the stock where no tool comes near the clamp.</summary>
    private SetupDraft? FreePlace(int index, CancellationToken cancel)
    {
        var stock = Draft.Stock!;
        var clamp = Draft.Clamps[index].Strap!;
        var others = Draft.Clamps.Where((_, i) => i != index).Select(c => c.Bounds).Concat((Draft.Vise?.Jaws(stock) ?? []).Select(j => new Bounds3(j.Min, j.Max))).ToList();
        foreach (double over in new[] { clamp.Over, Math.Round(clamp.Over / 2, 1) }.Where(o => o >= 3))
        {
            var places = Enum.GetValues<ClampSide>().SelectMany(side =>
            {
                var there = clamp with { Side = side, Over = over };
                double from = there.Within(stock, double.NegativeInfinity), to = there.Within(stock, double.PositiveInfinity);
                int steps = Math.Clamp((int)Math.Ceiling((to - from) / 5), 1, 24);
                return Enumerable.Range(0, steps + 1).Select(k => there with { At = Math.Round(from + (to - from) * k / steps, 1) })
                    .Select(c => (Clamp: c, Way: side == clamp.Side ? Math.Abs(c.At - clamp.At) : 1000 + Math.Abs(c.At - (from + to) / 2)));
            });
            foreach (var (place, _) in places.OrderBy(p => p.Way))
            {
                cancel.ThrowIfCancellationRequested();
                var item = ClampItem.Of(place, stock);
                var bounds = item.Bounds;
                if (others.Exists(o => Meets(o, bounds)) || new SimpleFixture(null, item.Pieces).Mesh(null) is not { } mesh || FixtureCheck.Run(_path, mesh, cancel).Hits.Count > 0)
                    continue;
                if (FixtureClearance.Find(_path, mesh, cancel).Any(p => p.Distance < Clear))
                    continue;
                return Draft.WithClamp(index, item);
            }
        }
        return null;

        static bool Meets(Bounds3 a, Bounds3 b) => a.Min.X < b.Max.X && b.Min.X < a.Max.X && a.Min.Y < b.Max.Y && b.Min.Y < a.Max.Y;
    }

    // ---------------------------------------------------------------- what holds it on a lathe

    private List<SetupNote> OfChuck(CancellationToken cancel)
    {
        var (fixture, bar) = (Draft.Fixture.On(_path, Draft.Stock), Draft.Stock);
        Mesh = fixture.Mesh(bar);
        if (Mesh is null)
            return [new(NoteState.Info, "Nothing holds the bar", "The tools are not checked against the chuck.")];
        var notes = new List<SetupNote>();
        var run = LatheFixtureCheck.Run(_path, fixture, bar, cancel);
        Struck = run.Struck;
        var sure = run.Hits.Where(h => h is { IfEachAxis: false, Assumed: false }).ToList();
        var hits = new List<SetupHit>();
        if (sure.Where(h => !h.Tailstock && !h.SecondChuck).ToList() is { Count: > 0 } inChuck)
        {
            var deepest = inChuck.MaxBy(h => h.Depth)!;
            var move = _path.Moves[deepest.MoveIndex];
            string tools = string.Join(", ", inChuck.Select(h => h.Tool).Distinct().Order().Select(t => $"T{t}"));
            LocalText text = $"{tools} {inChuck.Select(h => h.Tool).Distinct().Count():runs|run} into the jaws, {L(deepest.Depth)} deep";
            notes.Add(new(NoteState.Error, text, $"line {move.Line + 1}, at Z{N(Math.Min(move.Start.Z, move.End.Z))}", move.Line, bar is null ? null : new(PullOutName, PullOut)));
            hits.Add(new(text, Place(run, deepest, move)));
        }
        if (sure.Where(h => h.SecondChuck).ToList() is { Count: > 0 } inSecond)
        {
            var deepest = inSecond.MaxBy(h => h.Depth)!;
            var move = _path.Moves[deepest.MoveIndex];
            var tools = inSecond.Select(h => h.Tool).Distinct().Order().ToList();
            LocalText text = $"{string.Join(", ", tools.Select(t => $"T{t}"))} {tools.Count:runs|run} into the chuck of the second spindle, {L(deepest.Depth)} deep";
            double z = Math.Min(move.Start.Z, move.End.Z);
            notes.Add(new(NoteState.Error, text, $"line {move.Line + 1}, at Z{N(move.Second?.InProgram(z) ?? z)}", move.Line, Repair: bar is null ? null : new("Hold less of the part", HoldLess)));
            hits.Add(new(text, Place(run, deepest, move)));
        }
        foreach (var hit in sure.Where(h => h.Tailstock).GroupBy(h => h.Tool).Select(g => g.MaxBy(h => h.Depth)!).Take(2))
        {
            var move = _path.Moves[hit.MoveIndex];
            LocalText text = $"T{hit.Tool} runs into the tailstock";
            notes.Add(new(NoteState.Error, text, $"line {move.Line + 1}", move.Line, notes.Exists(n => n.Repair?.Name.English == "Without the tailstock") ? null
                : new("Without the tailstock", _ => Draft with { Tailstock = null })));
            hits.Add(new(text, Place(run, hit, move)));
        }
        // The shanks are drawn in a common size when the tools do not say theirs.
        if (run.Hits.Where(h => h is { IfEachAxis: false, Assumed: true } && sure.TrueForAll(s => s.Tool != h.Tool)).ToList() is { Count: > 0 } drawn)
        {
            string tools = string.Join(", ", drawn.Select(h => h.Tool).Distinct().Order().Select(t => $"T{t}"));
            notes.Add(new(NoteState.Warning, $"{tools}: as drawn, what holds the insert runs into the chuck or the tailstock", $"line {drawn[0].Line + 1}. Its size is not given: SH in the comment of the tool.", drawn[0].Line));
        }
        Hits = hits;
        if (Draft.SecondChuck is { } second && bar is not null)
        {
            double holds = Math.Min(bar.Max.Z - second.Face, second.JawLength ?? double.PositiveInfinity);
            if (_path.Stages.Count == 0)
                notes.Add(new(NoteState.Info, "The program does not use the second spindle", "Its chuck is not shown while it runs."));
            else if (holds <= 1e-6)
                notes.Add(new(NoteState.Error, "The jaws of the second spindle do not reach the part", $"It begins at Z{N(bar.Max.Z)}, the jaws end at Z{N(second.Face)}."));
            else
                notes.Add(new(holds < 5 ? NoteState.Warning : NoteState.Good, $"The jaws of the second spindle hold {L(holds)} of the part"));
        }
        if (Draft.Chuck is { } chuck && bar is not null)
        {
            double hold = Math.Min(chuck.Face - bar.Min.Z, chuck.JawLength ?? double.PositiveInfinity), stands = bar.Max.Z - chuck.Face;
            if (hold <= 1e-6)
                notes.Add(new(NoteState.Error, "The jaws do not reach the bar", $"It ends at Z{N(bar.Min.Z)}, the jaws at Z{N(chuck.Face)}."));
            else
                notes.Add(new(hold < 5 ? NoteState.Warning : NoteState.Good, $"The jaws hold {L(hold)} of the bar"));
            double times = stands / bar.Diameter;
            if (Draft.Tailstock is null && times > 3)
                notes.Add(new(NoteState.Warning, $"The bar stands out {times:0.#} times its diameter", "Without a tailstock it can bend or chatter.",
                    Repair: new("With a tailstock", _ => Draft with { Tailstock = SetupDraft.NewTailstock() })));
        }
        return notes;
    }

    /// <summary>The bar further out of the chuck, as far as the tools need, and as long as what the jaws held.</summary>
    private SetupDraft? PullOut(CancellationToken cancel)
    {
        var (chuck, bar) = (Draft.Chuck!, Draft.Stock!);
        double high = chuck.Face, step = 5, low = high - step;
        while (Hit(low))
        {
            step *= 2;
            (high, low) = (low, low - step);
            if (chuck.Face - low > 5000)
                return null;
        }
        while (high - low > 0.25)
        {
            double middle = (low + high) / 2;
            if (Hit(middle))
                high = middle;
            else
                low = middle;
        }
        double face = Math.Floor(low - Clear), hold = Math.Max(1, chuck.Face - bar.Min.Z);
        var longer = StockEdit.MoveFace(bar, 2, false, Math.Min(bar.Min.Z, face - hold));
        return Draft.WithStock(StockSource.Round, longer) with { Chuck = chuck with { Face = face } };

        bool Hit(double at) => LatheFixtureCheck.Run(_path, SimpleFixture.None with { Chuck = chuck with { Face = at } }, bar, cancel).Hits.Any(h => h is { IfEachAxis: false, Assumed: false });
    }

    /// <summary>The jaws of the second spindle further back on the part, until the tools are free of them; null when that leaves nothing to hold.</summary>
    private SetupDraft? HoldLess(CancellationToken cancel)
    {
        var (chuck, bar) = (Draft.SecondChuck!, Draft.Stock!);
        for (double face = Math.Floor(chuck.Face + 1); face < bar.Max.Z - 3; face++)
        {
            if (!LatheFixtureCheck.Run(_path, SimpleFixture.None with { SecondChuck = chuck with { Face = face } }, bar, cancel).Hits.Any(h => h is { IfEachAxis: false, Assumed: false }))
                return Draft with { SecondChuck = chuck with { Face = Math.Min(face + Clear, bar.Max.Z - 3) } };
        }
        return null;
    }

    // ---------------------------------------------------------------- numbers in the units of the program

    private string N(double mm) => (_inch ? mm / 25.4 : mm).ToString(_inch ? "0.###" : "0.##", System.Globalization.CultureInfo.InvariantCulture);

    private string L(double mm) => N(mm) + (_inch ? " in" : " mm");
}
