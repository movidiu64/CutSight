using System.IO;
using CutSight.Core;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Setup;
using CutSight.Core.Toolpaths;

namespace CutSight.Desktop;

/// <summary>The fixture: a vise and clamps from a few sizes, or an STL; drawn and checked against the tool.</summary>
public partial class ViewerControl
{
    /// <summary>All of the fixture as it is drawn and checked.</summary>
    private StlMesh? _fixture;

    /// <summary>The one from the STL file.</summary>
    private StlMesh? _fixtureStl;
    private (string? Path, DateTime Written) _fixtureLoaded;
    private Diagnostic? _fixtureStlError;

    /// <summary>The stock that the vise holds.</summary>
    private StockBox? _fixtureStock;
    private List<Diagnostic> _fixtureMessages = [];
    private CancellationTokenSource? _fixtureCancel;

    /// <summary>The triangles of it that a tool runs into.</summary>
    private IReadOnlySet<int>? _fixtureStruck;

    /// <summary>What the viewer keeps for the program shown: a vise set for another part has no place on this one.</summary>
    private FixtureOfFile? KeptFixture => _settings.FixtureByFile?.GetValueOrDefault(ControlChoice.Key(_path ?? ""));

    private void KeepFixtureOfFile(FixtureOfFile fixture) => KeepOfFile(_settings.FixtureByFile ??= [], fixture.IsEmpty ? null : fixture);

    /// <summary>The stock that the viewer keeps for the program shown; null for the automatic one.</summary>
    private StockOfFile? KeptStock => _settings.StockByFile?.GetValueOrDefault(ControlChoice.Key(_path ?? "")) is { } kept && kept.OfLathe == _toolpath.IsTurning ? kept : null;

    private void KeepStockOfFile(StockOfFile? stock) => KeepOfFile(_settings.StockByFile ??= [], stock);

    /// <summary>Keeps something for the program shown, or nothing more of it.</summary>
    private void KeepOfFile<T>(Dictionary<string, T> files, T? value) where T : class
    {
        string key = ControlChoice.Key(_path ?? "");
        files.Remove(key);
        if (value is null)
            return;
        if (files.Count >= 300)
            files.Remove(files.Keys.First());
        files[key] = value;
    }

    /// <summary>The vise and the clamps set in the viewer: for this program on a mill, for every program on a lathe, whose chuck stays.</summary>
    private SimpleFixture OwnFixture => _toolpath.IsTurning ? SimpleFixture.None with { Chuck = _settings.Chuck, Tailstock = _settings.Tailstock, SecondChuck = _toolpath.Stages.Count > 0 ? _settings.SecondChuck : null } : OnMill(KeptFixture);

    private static SimpleFixture OnMill(FixtureOfFile? kept) => new(kept?.Vise,
        [.. (kept?.Clamps ?? []).Where(c => c is { Length: 6 }).Select(c => new StockBox(new Vec3(c[0], c[1], c[2]), new Vec3(c[3], c[4], c[5]))).Where(c => c.IsValid)]) { Chuck = kept?.Chuck };

    private bool FixtureFromProgram => _toolpath.Settings?.SetsFixture == true;

    /// <summary>The vise and the clamps that hold for this program. On a wire machine only those that the program gives, and none beside those of the CAM program.</summary>
    private SimpleFixture Clamping => FixtureFromProgram ? _toolpath.Settings!.Fixture : _toolpath.IsWireEdm || CamFixture is not null ? SimpleFixture.None : OwnFixture;

    /// <summary>The STL that holds for this program: one with a fixture of its own needs no other.</summary>
    private string? FixtureStlPath => FixtureFromProgram || CamFixture is not null || _toolpath.IsTurning ? null : KeptFixture?.Stl;

    private bool HasFixture => CamFixture is not null || !Clamping.IsEmpty || !string.IsNullOrEmpty(FixtureStlPath);

    /// <summary>The fixture in a few words, or null without one.</summary>
    private string? FixtureText()
    {
        var parts = Clamping.Describe(_toolpath.InchUnits).Select(p => p.Local).ToList();
        if (CamFixture is not null)
            parts.Add(T($"{Cam!.Fixtures} {Cam.Fixtures:fixture|fixtures} from {Cam.Name}"));
        if (!string.IsNullOrEmpty(FixtureStlPath))
            parts.Add(Path.GetFileName(FixtureStlPath));
        return parts.Count > 0 ? string.Join(", ", parts) : null;
    }

    /// <summary>What of the fixture has a shape of its own: that of CAM, or of an STL.</summary>
    private StlMesh? FixtureShape => CamFixture ?? _fixtureStl;

    private void ShowFixture(IReadOnlySet<int>? struck)
    {
        _fixtureStruck = struck;
        _fixtureAt.Clear();
        if (!_draftShown)
            DrawFixture();
    }

    /// <summary>With a second spindle, what stands at the main one and at the second one, for each stage that was shown.</summary>
    private readonly Dictionary<SpindleStage, ((StlMesh? Mesh, IReadOnlySet<int> Struck) Main, (StlMesh? Mesh, IReadOnlySet<int> Struck) Second)> _fixtureAt = [];

    /// <summary>
    /// All of the fixture; with a second spindle both chucks where they stand by then, and while no simulation runs those that hold the finished part.
    /// Then one that a tool runs into is shown as well.
    /// </summary>
    private void DrawFixture()
    {
        var at = _simActive && _timeline.MoveCount > 0 ? _timeline.Locate(_simTime) : new TimelinePosition(-1, 0, default);
        if (at.MoveIndex >= 0 && _toolpath.StageAt(at.MoveIndex) is { } now)
        {
            var (main, second) = _toolpath.PlacesAt(at.MoveIndex, at.Fraction);
            _renderer.Places = (main, second, now.Taken ? second : 0);
        }
        else
        {
            _renderer.Places = default;
        }
        if (_fixture is null || _timeline.MoveCount == 0 || !_toolpath.IsTurning || (!_simActive && _fixtureStruck is { Count: > 0 })
            || (_simActive ? _toolpath.StageAt(at.MoveIndex) : _toolpath.LastStage) is not { } stage)
        {
            _renderer.SetFixture(_fixture, _fixtureStruck);
            return;
        }
        if (!_fixtureAt.TryGetValue(stage, out var there))
        {
            var clamping = Clamping.On(_toolpath, _fixtureStock);
            _fixtureAt[stage] = there = (clamping.MeshAt(stage, false, _fixtureStock, _fixtureStruck), clamping.MeshAt(stage, true, _fixtureStock, _fixtureStruck));
        }
        // Beside the finished part a chuck that does not hold it would only be in the way.
        var held = _simActive || stage.Main ? there.Main : default;
        _renderer.SetFixture(held.Mesh, held.Struck, there.Second.Mesh, there.Second.Struck);
    }

    /// <summary>Loads the fixture when it changed, draws it and checks the program against it in the background.</summary>
    private async void CheckFixture()
    {
        _fixtureCancel?.Cancel();
        _fixtureCancel = null;
        _fixtureHits = null;
        _fixturePasses = [];
        _fixtureContacts = [];
        ShowContacts();
        _fixtureStock = _stock;
        LoadFixtureStl(FixtureStlPath);
        var clamping = Clamping;
        var held = CamFixture ?? clamping.On(_toolpath, _stock).Mesh(_stock, _fixtureStl, _toolpath.TurnedTable);
        _fixture = SimpleFixture.OnDisc(held, _toolpath.TableDisc);
        ShowFixture(null);
        View.Draw();

        List<Diagnostic> notes = _fixtureStlError is null ? [] : [_fixtureStlError];
        if (clamping.Vise is { } vise && (_stock is null || vise.Jaws(_stock).Count == 0))
        {
            notes.Add(new Diagnostic(0, DiagnosticSeverity.Warning, _stock is null ? "The vise is not checked: it is placed by the stock, and there is none."
                : (LocalText)$"The vise is not checked: the top of its jaws, Z{vise.Top:0.###} mm, is not above the bottom of the stock, Z{_stock.Min.Z:0.###} mm."));
        }
        else if (_stock is not null && clamping.Vise?.Misplaced(_stock) is { } misplaced)
        {
            notes.Add(new Diagnostic(0, DiagnosticSeverity.Warning, misplaced));
        }
        if (CamFixture is { } placed && !ReferenceEquals(placed, Cam!.Fixture))
            notes.Add(new Diagnostic(0, DiagnosticSeverity.Info, $"The fixtures from {Cam.Name} were moved with the sides of the stock, which is not the one of that folder.", DiagnosticKind.Assumption));
        if (clamping.Chuck is { AlongX: true } chuck)
        {
            if (_stock is not null && TableChuck.Hold(chuck, _stock) <= 1e-6)
                notes.Add(new Diagnostic(0, DiagnosticSeverity.Warning, $"The jaws of the chuck do not reach the stock: they end at X{chuck.Face:0.###} mm. Is it at the right end of the bar?"));
            if (TableChuck.LeavesOut(_toolpath))
                notes.Add(new Diagnostic(0, DiagnosticSeverity.Warning, "The tools are not checked against the chuck where they are tilted towards X."));
        }
        // The jaws of a chuck are opened to what they hold.
        var beside = clamping.Chuck is null ? held : (clamping with { Chuck = null }).Mesh(_stock, _fixtureStl);
        if (beside is not null && _stock is not null && !_toolpath.IsTurning && !_toolpath.IsWireEdm && !StockIsEstimated(_toolpath)
            && FixtureFit.Overlap(beside, _stock) is > SetupReview.Touching and var deep)
        {
            notes.Add(new Diagnostic(0, DiagnosticSeverity.Warning, $"The stock stands {deep:0.##} mm in the fixture: one of them has a wrong size or place."));
        }
        if (_toolpath.TableDisc is { } disc && _stock is not null && !StockIsEstimated(_toolpath) && disc.Max.Z - _stock.Min.Z is > SetupReview.Touching and var under)
            notes.Add(new Diagnostic(0, DiagnosticSeverity.Warning, $"The stock stands {under:0.##} mm in the table: the height of the table (Z after C TABLE in the CUTSIGHT AXES comment) or of the stock is wrong."));
        _fixtureMessages = notes;
        ShowMessages();
        if (_fixture is null)
        {
            UpdateChanges();
            return;
        }

        var toolpath = _toolpath;
        var (more, bar) = (FixtureShape, _stock);
        var cancel = new CancellationTokenSource();
        _fixtureCancel = cancel;
        try
        {
            var (run, passes) = await Task.Run(() => toolpath.IsTurning ? (LatheFixtureCheck.Run(toolpath, clamping, bar, cancel.Token), [])
                : (FixtureCheck.Run(toolpath, clamping, bar, more, cancel.Token), FixtureClearance.Find(toolpath, clamping, bar, more, cancel.Token)));
            if (cancel.IsCancellationRequested || !ReferenceEquals(toolpath, _toolpath))
                return;
            _fixtureHits = run.Hits;
            _fixtureContacts = run.Contacts;
            ShowFixture(run.Struck);
            ShowContacts();
            _fixturePasses = passes;
            _fixtureMessages = [.. notes, .. Told(run.Hits), .. FixtureClearance.TightPasses(passes, run.Hits).Select(Near)];
            ShowMessages();
            UpdateChanges();
        }
        catch (OperationCanceledException)
        {
        }

        // Of a clamp in a wrong place every line can tell: the first ones, the errors by themselves, and how many more there are.
        IEnumerable<Diagnostic> Told(IReadOnlyList<FixtureHit> hits)
        {
            foreach (var same in hits.Select(Describe).GroupBy(d => d.Severity).OrderBy(g => g.Key == DiagnosticSeverity.Error ? 0 : 1))
            {
                var all = same.ToList();
                foreach (var one in all.Take(MostTold))
                    yield return one;
                if (all.Count > MostTold)
                    yield return new Diagnostic(all[MostTold].Line, same.Key, $"{all.Count - MostTold} more {all.Count - MostTold:line|lines} with a contact, the last one is line {all.Max(d => d.Line) + 1}.", DiagnosticKind.Check);
            }
        }

        Diagnostic Near(FixturePass p)
        {
            LocalText message = p.Distance < 0.05
                ? p.Part switch
                {
                    _ when toolpath.IsWireEdm => (LocalText)$"The wire touches the fixture.",
                    ToolPart.Cutter => (LocalText)$"T{p.Tool}: the cutter touches the fixture.",
                    ToolPart.Shank => (LocalText)$"T{p.Tool}: the shank touches the fixture.",
                    _ => (LocalText)$"T{p.Tool}: the holder touches the fixture.",
                }
                : p.Part switch
                {
                    _ when toolpath.IsWireEdm => (LocalText)$"The wire passes only {p.Distance:0.0#} mm from the fixture.",
                    ToolPart.Cutter => (LocalText)$"T{p.Tool}: the cutter passes only {p.Distance:0.0#} mm from the fixture.",
                    ToolPart.Shank => (LocalText)$"T{p.Tool}: the shank passes only {p.Distance:0.0#} mm from the fixture.",
                    _ => (LocalText)$"T{p.Tool}: the holder passes only {p.Distance:0.0#} mm from the fixture.",
                };
            return new Diagnostic(p.Line, DiagnosticSeverity.Warning, p.IfEachAxis ? NearerIfEachAxis(message) : message, DiagnosticKind.Check);
        }

        Diagnostic Describe(FixtureHit h)
        {
            if (_toolpath.IsTurning || h is { Chuck: true, Assumed: false })
                return DescribeInChuck(h);
            LocalText message = h.Part switch
            {
                ToolPart.Spindle when h.Table => (LocalText)$"T{h.Tool}: the holder is clear, but the spindle above it would hit the table, {h.Depth:0.##} mm deep, with a nose of Ø{2 * (_toolpath.Tools.GetValueOrDefault(h.Tool)?.Nose?.Radius ?? 0):0.#} mm as is usual. How large yours is, is not known here.",
                ToolPart.Cutter when h.Table => (LocalText)$"T{h.Tool}: the cutter runs into the table, {h.Depth:0.##} mm deep.",
                ToolPart.Shank when h.Table => (LocalText)$"T{h.Tool}: the shank runs into the table, {h.Depth:0.##} mm deep.",
                _ when h.Table => (LocalText)$"T{h.Tool}: the holder runs into the table, {h.Depth:0.##} mm deep.",
                _ when _toolpath.IsWireEdm => (LocalText)$"The wire runs through the fixture.",
                ToolPart.Spindle => (LocalText)$"T{h.Tool}: the holder is clear, but the spindle above it would hit the fixture, {h.Depth:0.##} mm deep, with a nose of Ø{2 * (_toolpath.Tools.GetValueOrDefault(h.Tool)?.Nose?.Radius ?? 0):0.#} mm as is usual. How large yours is, is not known here.",
                ToolPart.Cutter => (LocalText)$"T{h.Tool}: the cutter runs into the fixture, {h.Depth:0.##} mm deep.",
                ToolPart.Shank => (LocalText)$"T{h.Tool}: the shank runs into the fixture, {h.Depth:0.##} mm deep.",
                _ => (LocalText)$"T{h.Tool}: the holder runs into the fixture, {h.Depth:0.##} mm deep.",
            };
            if (h.IfProbeGoesOn)
                return new Diagnostic(h.Line, DiagnosticSeverity.Warning, OnlyIfProbeGoesOn(message), DiagnosticKind.Check);
            return h.IfEachAxis ? new Diagnostic(h.Line, DiagnosticSeverity.Warning, OnlyIfEachAxis(message), DiagnosticKind.Check)
                : new Diagnostic(h.Line, h.Assumed ? DiagnosticSeverity.Warning : DiagnosticSeverity.Error, message, DiagnosticKind.Check);
        }
    }

    /// <summary>Messages about contacts with the fixture, errors and warnings each; a last one says how many more there are.</summary>
    private const int MostTold = 200;

    /// <summary>Reads the STL again when another file is chosen or the file was saved again (as for an STL stock).</summary>
    private void LoadFixtureStl(string? path)
    {
        var file = (path, WrittenAt(path));
        if (file == _fixtureLoaded)
            return;
        (_fixtureLoaded, _fixtureStl, _fixtureStlError) = (file, null, null);
        if (string.IsNullOrEmpty(path))
            return;
        try
        {
            if (!ModelIsReady(path, out var why))
            {
                _fixtureLoaded = default; // looked at again when it is there
                _fixtureStlError = new Diagnostic(0, DiagnosticSeverity.Warning, $"The fixture {Path.GetFileName(path)} is not checked: {why}");
                return;
            }
            _fixtureStl = ModelFile.Load(path);
        }
        catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException or ArgumentException)
        {
            _fixtureStlError = new Diagnostic(0, DiagnosticSeverity.Warning, $"The fixture {Path.GetFileName(path)} could not be read: {ex.Reason()}");
        }
    }
}
