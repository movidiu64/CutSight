using Avalonia.Styling;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using CutSight.Core.Analysis;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Desktop;

/// <summary>Compare: the stock against a part (STEP or STL), or against the stock another program leaves.</summary>
public partial class ViewerControl
{
    private const int ProgramsRemembered = 12;

    private StlMesh? _part;
    private string? _partName;

    /// <summary>What is missing in it: said under the figures, for the comparison is wrong there.</summary>
    private IReadOnlyList<LocalText> _partProblems = [];

    private string PartProblems => string.Concat(_partProblems.Select(p => " " + p.Local));

    private PartTop? _partTop;
    private Heightmap? _partGrid; // the stock grid the part was laid on

    /// <summary>The program compared with, instead of a part; its stock is cut in the background from this program's stock.</summary>
    private string? _otherPath;

    /// <summary>Its text, when it is an earlier version of the program shown; null for the file as it was last seen.</summary>
    private string? _otherText;

    /// <summary>What that version is called.</summary>
    private LocalText? _otherVersion;

    /// <summary>What the other program is called where the comparison speaks of it.</summary>
    private string OtherName => _otherVersion?.Local ?? Path.GetFileName(_otherPath) ?? "";
    private ProgramPart? _otherPart;
    private Toolpath? _otherToolpath;

    internal Toolpath? OtherToolpath => _otherToolpath;
    private StockRun? _otherRun; // kept: after an edit only what changed is cut again
    private LocalText? _otherProblem;
    private CancellationTokenSource? _otherCancel;

    /// <summary>Programs shown in this session, the latest first, with their text (it may not be saved yet).</summary>
    private readonly List<(string Path, string Text, DateTime SeenAt)> _programs = [];

    /// <summary>The text each of them had when it was first shown: the version before what was changed since, in the editor or by CAM.</summary>
    private readonly Dictionary<string, string> _firstTexts = new(ProgramHistory.PathComparer);

    /// <summary>What a program is compared with, kept while another one is shown.</summary>
    /// <param name="On">The comparison was shown.</param>
    /// <param name="Page">Its page was open.</param>
    /// <param name="Part">The model as it is in its file, or in the folder of CAM.</param>
    /// <param name="Place">Where it lies in the program; null when it has the same zero.</param>
    /// <param name="CamPart">The part that CAM offered for it: the same as <paramref name="Part"/> unless another was chosen.</param>
    private sealed record KeptComparison(bool On, bool Page, StlMesh? Part, string? PartName, string? PartFile, IReadOnlyList<LocalText> Problems, StlMesh? CamPart,
        string? OtherPath, string? OtherText, LocalText? OtherVersion, PartPlace? Place = null);

    private readonly Dictionary<string, KeptComparison> _comparisons = new(ProgramHistory.PathComparer);

    private int _changesVersion;

    private readonly MenuFlyout _compareMenu = new() { Placement = PlacementMode.BottomEdgeAlignedLeft };

    private readonly Stopwatch _compareClock = Stopwatch.StartNew();

    private void RememberProgram(string? path, string? text)
    {
        if (path is null)
            return;
        _programs.RemoveAll(p => SamePath(p.Path, path));
        if (text is null)
            return;
        _programs.Insert(0, (path, text, DateTime.UtcNow));
        _firstTexts.TryAdd(path, text);
        if (_programs.Count > ProgramsRemembered)
        {
            _firstTexts.Remove(_programs[^1].Path);
            _comparisons.Remove(_programs[^1].Path);
            _programs.RemoveAt(_programs.Count - 1);
        }
    }

    /// <summary>Another program is shown: the comparison of the one before is kept for it, and the one that this program had comes back.</summary>
    private void SwitchComparison(string? from, string? to)
    {
        if (from is not null)
        {
            _comparisons.Remove(from);
            if (_part is not null || _otherPath is not null)
                _comparisons[from] = new(CompareButton.IsChecked == true, _side == SidePageKind.Compare, _model, _partName, _modelFile, _partProblems, _camPart, _otherPath, _otherText, _otherVersion, _modelPlace);
        }
        var kept = to is null ? null : _comparisons.GetValueOrDefault(to);
        (_model, _modelFile, _modelPlace) = (kept?.Part, kept?.PartFile, kept?.Place);
        (_part, _partName, _partProblems, _camPart) = (_model is null ? null : ModelPlace.Placed(_model, _modelPlace), kept?.PartName, kept?.Problems ?? [], kept?.CamPart);
        StopPlacing();
        (_otherPath, _otherText, _otherVersion, _otherRun) = (kept?.OtherPath, kept?.OtherText, kept?.OtherVersion, null);
        (_partTop, _turnedReference) = (null, null);
        CompareTitle.Text = kept is null ? "" : T($"Compare with {(_part is null ? OtherName : _partName)}");
        ToolTip.SetTip(CompareTitle, kept is null ? null : kept.OtherPath ?? kept.PartFile);
        CompareButton.IsChecked = kept is { On: true };
        ForgetOtherPart();
        if (kept is { On: true, Page: true } && _side == SidePageKind.None)
        {
            var page = _page;
            OpenSide(SidePageKind.Compare);
            ShowPage(page);
        }
        else if (kept is not { On: true } && _side == SidePageKind.Compare)
        {
            CloseSide();
        }
    }

    private static bool SamePath(string? a, string? b) => ProgramHistory.Same(a, b);

    private void CompareButton_Click(object sender, RoutedEventArgs e)
    {
        bool on = CompareButton.IsChecked == true;
        if (!on && _side != SidePageKind.Compare && ReferenceEquals(sender, CompareButton))
        {
            // Another page came in its place: first the page again, then the end of the comparison.
            CompareButton.IsChecked = true;
            OpenSide(SidePageKind.Compare);
            return;
        }
        if (on && _part is null && _otherPath is null)
        {
            CompareButton.IsChecked = false;
            OpenCompareMenu(CompareButton);
            return;
        }
        if (!on)
            StopPlacing();
        if (on)
            OpenSide(SidePageKind.Compare);
        else if (_side == SidePageKind.Compare)
            CloseSide();
        if (on && StockCheck.IsChecked != true)
        {
            StockCheck.IsChecked = true; // the comparison is on the stock
            StockCheck_Click(this, e);
        }
        _partTop = null;
        _turnedReference = null;
        ForgetOtherPart();
        UpdateStockView();
    }

    /// <summary>What to compare with: a part or a program from a file, or a program shown before (another tab of Notepad++).</summary>
    private void OpenCompareMenu(Control at)
    {
        var menu = _compareMenu;
        menu.FlyoutPresenterTheme = Found<ControlTheme>("BarMenuStyle");
        menu.Items.Clear();
        if (Cam is { Part: { } model } cam)
            Add(T($"The part of {cam.Name}"), "IconPart", T("The model the program was made from, written by CAM"), cam.Folder, ReferenceEquals(_model, model), () => { UsePart(model, cam.Name, cam.Folder); StartComparing(); });
        foreach (var (file, from) in ModelsOfPart())
            Add(Path.GetFileName(file), "IconPart", from is null ? T("As this program was compared before") : T($"Placed as in {from}"), file, _model is not null && SamePath(file, _modelFile), async () => { if (await OpenPart(file)) StartComparing(); });
        Add(T("Part (STEP, STL)…"), "IconPart", T("The model; it can have another zero"), null, false, async () => { if (await Dialogs.Open(this, T("Part to compare with"), ModelFilter) is { } file && await OpenPart(file)) StartComparing(); });
        Add(T("Another program…"), "IconProgram", T("The stock it leaves"), null, false, async () =>
        {
            if (await Dialogs.Open(this, T("Program to compare with"), ProgramFilter) is { } file)
                CompareWithProgram(file);
        });
        AddVersions();
        var others = _programs.Where(p => !SamePath(p.Path, _path)).ToList();
        if (others.Count > 0)
        {
            menu.Items.Add(new Separator { Theme = Found<ControlTheme>("BarMenuSeparator") });
            menu.Items.Add(new MenuItem { Header = T("Shown before"), Theme = Found<ControlTheme>("BarMenuHeader") });
        }
        foreach (var (path, _, _) in others)
            Add(Path.GetFileName(path), "IconProgram", null, path, _otherPath is not null && _otherText is null && SamePath(path, _otherPath), () => CompareWithProgram(path));
        menu.ShowAt(at);

        // Earlier versions of this program, where they are not what is shown.
        void AddVersions()
        {
            if (_path is not { } own || _text is not { } text)
                return;
            string? saved = null;
            try
            {
                saved = File.Exists(own) ? ProgramFile.Read(File.ReadAllBytes(own)).Text : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
            if (saved is not null && !SameText(saved, text))
                Add(T("This program as it is saved"), "IconProgram", T("What you changed since"), own, _otherText == saved, () => CompareWithProgram(own, saved, $"{Path.GetFileName(own)}, as saved"));
            if (_firstTexts.TryGetValue(own, out var first) && !SameText(first, text) && (saved is null || !SameText(first, saved)))
                Add(T("This program as it was first shown"), "IconProgram", T("Before the changes made or loaded since"), own, _otherText == first, () => CompareWithProgram(own, first, $"{Path.GetFileName(own)}, as first shown"));
        }

        // Accents in comments can come differently from the editor and from the file.
        static bool SameText(string a, string b) => Plain(a) == Plain(b);
        static string Plain(string text) => string.Concat(text.ReplaceLineEndings("\n").Where(char.IsAscii));

        void Add(string text, string icon, string? detail, string? tip, bool isChecked, Action action)
        {
            // As a text block: an underscore in a file name is not an access key.
            var item = new MenuItem { Header = new TextBlock { Text = text }, [ToolTip.TipProperty] = tip, ToggleType = isChecked ? MenuItemToggleType.CheckBox : MenuItemToggleType.None, IsChecked = isChecked, Theme = Found<ControlTheme>("BarMenuItem") };
            BarMenu.SetIcon(item, Found<Geometry>(icon));
            BarMenu.SetDetail(item, detail);
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
    }

    /// <param name="text">An earlier version of it; null for the file, or as it was last shown.</param>
    internal void CompareWithProgram(string path, string? text = null, LocalText? version = null)
    {
        _otherPath = path;
        _otherText = text;
        _otherVersion = version;
        _otherRun = null;
        (_part, _model, _modelFile, _modelPlace) = (null, null, null, null);
        StopPlacing();
        CompareTitle.Text = T($"Compare with {OtherName}");
        ToolTip.SetTip(CompareTitle, path);
        StartComparing();
    }

    private void StartComparing()
    {
        CompareButton.IsChecked = true;
        CompareButton_Click(this, new RoutedEventArgs());
    }

    private async Task<bool> OpenPart(string file)
    {
        string? program = _path;
        try
        {
            if (await PrepareModel(file) is not { } problems)
                return false;
            bool shown = SamePath(program, _path);
            if (shown)
                LoadPart(file, problems);
            else if (program is not null) // another program is shown meanwhile: it is there when this one comes back
                _comparisons[program] = new(true, true, ModelFile.Load(file), Path.GetFileName(file), file, problems, _comparisons.GetValueOrDefault(program)?.CamPart, null, null, null, KeptPlace(program, file));
            TellProblems(file, problems);
            return shown;
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            Dialogs.Show(this, T($"The part could not be read: {ex.Reason()}"));
            return false;
        }
    }

    /// <summary>Reads the part to compare with, instead of the one or the program there was.</summary>
    /// <param name="problems">From <see cref="PrepareModel"/>, which comes first.</param>
    private void LoadPart(string path, IReadOnlyList<LocalText> problems)
    {
        // In the file it stands in the frame of the setup; the one taken over is at the zero of the program.
        if (Cam is { Part: { } model } cam && SamePath(Path.GetFullPath(path), cam.PartFile))
            UsePart(model, cam.Name, cam.Folder);
        else
            UsePart(ModelFile.Load(path), Path.GetFileName(path), path);
        _partProblems = problems;
        KeepModelPlace();
    }

    private void UsePart(StlMesh part, string name, string tip)
    {
        (_model, _modelFile) = (part, tip);
        _modelPlace = PlaceFor(part, tip);
        _part = ModelPlace.Placed(part, _modelPlace);
        StopPlacing();
        _partProblems = [];
        _partName = name;
        _partTop = null;
        _turnedReference = null;
        _otherPath = null;
        _otherRun = null;
        CompareTitle.Text = T($"Compare with {_partName}");
        ToolTip.SetTip(CompareTitle, tip);
    }

    private void StopComparing()
    {
        CompareButton.IsChecked = false;
        CompareButton_Click(this, new RoutedEventArgs());
    }

    private double CompareToleranceMm() => _compare.Tolerance;

    // ---------------------------------------------------------------- the other program

    /// <summary>The other program's stock no longer holds: this program, the stock or the settings changed.</summary>
    private void ForgetOtherPart()
    {
        _otherCancel?.Cancel();
        _otherCancel = null;
        _otherPart = null;
        _otherProblem = null;
        _otherToolpath = null;
        if (_part is null)
            _turnedReference = null;
        UpdateChanges();
    }

    /// <summary>Cuts the other program from this program's stock, in the background.</summary>
    private async void RunOther(string path, StockBox stock)
    {
        var cancel = new CancellationTokenSource();
        _otherCancel = cancel;
        int cells = StockCells;
        var options = OptionsFor(path, cancel.Token);
        var (_, seen, seenAt) = _programs.FirstOrDefault(p => SamePath(p.Path, path));
        var previous = _otherRun;
        var version = _otherText;
        bool lathe = _toolpath.IsTurning;
        try
        {
            var (toolpath, run, turned) = await Task.Run(() =>
            {
                // As last shown (perhaps not saved yet), unless the file was written since.
                bool fromFile = seen is null || (File.Exists(path) && File.GetLastWriteTimeUtc(path) > seenAt);
                var read = Interpreter.Run(version ?? (fromFile ? ProgramFile.Read(File.ReadAllBytes(path)).Text : seen!), options);
                return read.IsTurning != lathe ? (read, null, null)
                    : lathe ? (read, null, TurnedReference.Of(TurnedSimulation.Run(read, stock, cancel.Token).Result, read))
                    : (read, MaterialSimulation.Run(read, stock, cells, cancel.Token, previous), (TurnedReference?)null);
            }, cancel.Token);
            if (cancel.IsCancellationRequested)
                return;
            _otherRun = run;
            _otherToolpath = toolpath;
            _otherPart = run is null ? null : new ProgramPart(run.Result);
            _turnedReference = turned;
            foreach (var at in _piecesOut)
                TakeOutOfOther(at);
            int errors = toolpath.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error);
            _otherProblem = toolpath.IsTurning != lathe ? lathe ? (LocalText)"It is not a program for a lathe." : (LocalText)"It is a program for a lathe."
                : toolpath.Moves.Count == 0 ? (LocalText)"There are no moves in it."
                : errors > 0 ? (LocalText)$"It has {errors} {errors:error|errors}: open it to see them." : null;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (cancel.IsCancellationRequested)
                return;
            _otherProblem = $"The program could not be read: {ex.Reason()}";
        }
        UpdateStockView();
        UpdateChanges();
    }

    /// <summary>A piece taken out of this program's stock is taken out of the other's too.</summary>
    private void TakeOutOfOther((double X, double Y) at)
    {
        if (_otherPart is not null && _otherToolpath is not null && TakeOut(_otherPart.Other, at))
            WireTaperCut.Apply(_otherPart.Other, _otherToolpath);
    }

    // ---------------------------------------------------------------- the comparison shown

    /// <summary>The comparison for the stock being shown: laid on its grid once, the figures refreshed a few times a second.</summary>
    private void UpdateComparison(Heightmap? shown)
    {
        var with = CompareButton.IsChecked == true && shown is not null ? ReferenceFor(shown) : null;
        if (with is null || shown is null)
        {
            if (_renderer.Comparison is not null)
                _renderer.SetComparison(null, 0);
            FollowPlaces();
            return;
        }
        double tolerance = CompareToleranceMm();
        if (!ReferenceEquals(_renderer.Comparison, with) || Math.Abs(_renderer.ComparisonTolerance - tolerance) > 1e-12)
            _renderer.SetComparison(with, tolerance);
        else if (_compareClock.ElapsedMilliseconds <= 300 && _playing)
            return;
        ShowComparison(shown, with, tolerance);
        FollowPlaces();
        _compareClock.Restart();
    }

    private TurnedReference? _turnedReference;
    private TurnedComparison? _turnedComparison;
    private (TurnedStock Stock, int Version, TurnedReference With, double Tolerance) _turnedCompared;

    private long _turnedCompareTook; // ms: all round, with driven tools, it is more work

    /// <summary>The comparison of the turned part shown; while it plays, made again only a few times a second.</summary>
    private TurnedComparison? CompareTurned(TurnedStock? shown)
    {
        var with = CompareButton.IsChecked == true && shown is not null ? TurnedReferenceFor(shown) : null;
        if (with is null || shown is null)
            return _turnedComparison = null;
        double tolerance = CompareToleranceMm();
        var now = (shown, shown.Version, with, tolerance);
        if (_turnedComparison is not null && (_turnedCompared == now
            || (_playing && ReferenceEquals(_turnedCompared.Stock, shown) && ReferenceEquals(_turnedCompared.With, with) && _compareClock.ElapsedMilliseconds < Math.Max(100, 4 * _turnedCompareTook))))
            return _turnedComparison;
        _turnedCompared = now;
        long started = Environment.TickCount64;
        _turnedComparison = with.Compare(shown, _toolpath, tolerance, LeftOutOf(with));
        _turnedCompareTook = Environment.TickCount64 - started;
        ShowComparison(_turnedComparison, with, tolerance);
        FollowPlaces();
        _compareClock.Restart();
        return _turnedComparison;
    }

    /// <summary>A model has a plain cylinder where a thread is.</summary>
    private Func<int, bool>? LeftOutOf(TurnedReference with)
    {
        var moves = _toolpath.Moves;
        return with.IsPart ? by => by >= 0 && by < moves.Count && moves[by].Turning is { IsThread: true } : null;
    }

    private TurnedReference? TurnedReferenceFor(TurnedStock shown)
    {
        if (_part is not null)
        {
            if (_turnedReference?.Fits(shown) != true)
                _turnedReference = TurnedReference.Of(_part, shown);
            if (_turnedReference.IsThere)
                return _turnedReference;
            CompareFigures.IsVisible = false;
            CompareNote.Text = _modelPlace is null ? T("The part is not in the bar. It is turned about Z, with its zero where the program has it.") : T("The part is not in the bar where it was put.");
            return null;
        }
        if (_otherPath is null)
            return null;
        if (_turnedReference is not null)
            return _turnedReference.Fits(shown) ? _turnedReference : null;
        CutOther(shown.Bar);
        return null;
    }

    private void ShowComparison(TurnedComparison s, TurnedReference with, double tolerance)
    {
        double unit = _toolpath.InchUnits ? 25.4 : 1;
        string name = _toolpath.InchUnits ? "in" : "mm";
        string Most(double off, TurnPoint? at, double? angle) => at is not { } p ? ""
            : angle is double c ? " " + T($"(max {off / unit:0.###} {name} at Ø{2 * p.R / unit:0.##} Z{p.Z / unit:0.##} C{c:0.#}°)")
            : " " + T($"(max {off / unit:0.###} {name} at Ø{2 * p.R / unit:0.##} Z{p.Z / unit:0.##})");
        CompareOk.Text = Share(s.Same, s.Surface, with.IsPart ? T("in tolerance") : T("the same"));
        CompareGouge.Text = Share(s.TooDeep, s.Surface, with.IsPart ? T("gouged") : T("cut deeper here")) + Most(s.Deepest, s.DeepestAt, s.DeepestC);
        CompareLeft.Text = Share(s.Left, s.Surface, with.IsPart ? T("left") : T("left higher here")) + Most(s.Most, s.MostAt, s.MostC);
        CompareFigures.IsVisible = true;
        CompareNote.Text = with.IsPart
            ? T("Measured square to the surface, outside and inside: the part in program coordinates, turned about Z. Threads and the bar behind the part are not compared.")
                + (s.Patches is not null ? " " + T("With driven tools the angle counts too: C0 of the program is the X axis of the model.") : with.IsRound ? "" : " " + T("The part is not the same all round: its largest circle is compared, as a lathe leaves it.")) + PartProblems
            : T($"The part of this program against the one {OtherName} leaves, both cut from this program's bar with the same zero, measured square to the surface.")
                + (_otherProblem is null ? "" : $" {OtherName}: {_otherProblem.Local}");
    }

    private static string Share(double part, double whole, string what)
    {
        double percent = whole <= 0 ? 0 : 100 * part / whole;
        return string.Format(CultureInfo.InvariantCulture, part > 0 && percent < 0.05 ? "< 0.1 % {1}" : "{0:0.#} % {1}", percent, what);
    }

    /// <summary>Cuts the other program if that is not done yet, and says so.</summary>
    private void CutOther(StockBox stock)
    {
        if (_otherPath is null)
            return;
        if (_otherProblem is null && _otherCancel is null)
            RunOther(_otherPath, stock);
        CompareFigures.IsVisible = false;
        CompareNote.Text = _otherProblem?.Local ?? T($"Cutting the stock with {OtherName}…");
    }

    private StockReference? ReferenceFor(Heightmap shown)
    {
        if (_part is not null)
        {
            if (_partTop is null || _partGrid is null || _partGrid.Nx != shown.Nx || _partGrid.Ny != shown.Ny || _partGrid.Stock != shown.Stock)
            {
                _partTop = PartTop.Build(_part, shown);
                _partGrid = shown;
            }
            return _partTop;
        }
        if (_otherPath is null)
            return null;
        if (_otherPart is not null)
            return _otherPart.Other.Stock == shown.Stock && _otherPart.Nx == shown.Nx && _otherPart.Ny == shown.Ny ? _otherPart : null;
        CutOther(shown.Stock);
        return null;
    }

    private void ShowComparison(Heightmap shown, StockReference with, double tolerance)
    {
        var s = with.Compare(shown, tolerance);
        bool program = with is ProgramPart;
        double unit = _toolpath.InchUnits ? 25.4 : 1;
        string name = _toolpath.InchUnits ? "in" : "mm";
        string Most(double depth, (double X, double Y)? at) => at is not var (x, y) ? ""
            : " " + T($"(max {depth / unit:0.###} {name} at X{x / unit:0.##} Y{y / unit:0.##})");

        CompareOk.Text = Share(s.InTolerance, s.Cells, program ? T("the same") : T("in tolerance"));
        CompareGouge.Text = Share(s.Gouged, s.Cells, program ? T("cut deeper here") : T("gouged")) + Most(s.DeepestGouge, s.GougeAt);
        CompareLeft.Text = Share(s.Left, s.Cells, program ? T("left higher here") : T("left")) + Most(s.MostLeft, s.LeftAt);
        CompareFigures.IsVisible = true;
        CompareNote.Text = program
            ? T($"The stock of this program against the one {OtherName} leaves, both cut from this program's stock with the same zero. Walls are compared to within a grid cell ({shown.Cell / unit:0.###} {name}).")
                + (_otherProblem is null ? "" : $" {OtherName}: {_otherProblem.Local}")
            : (_modelPlace is null ? T("Seen from above, cell by cell: the part in program coordinates (as exported from CAM). Undercuts are not compared.")
                : T("Seen from above, cell by cell: the model where it was put. Undercuts are not compared.")) + PartProblems;
    }

    // ---------------------------------------------------------------- what changed, tool by tool

    /// <summary>What changed from the other program to this one, for each tool; hidden without another program.</summary>
    private async void UpdateChanges()
    {
        int version = ++_changesVersion;
        _compare.ShowChanges(null);
        if (_otherPath is null || _otherToolpath is not { } before || CompareButton.IsChecked != true || _parseCancel is not null)
            return;
        var (now, fixture, more, stock, passes, held) = (_toolpath, Clamping, FixtureShape, _stock, _fixturePasses, _fixture is not null);
        if (held && _fixtureHits is null)
            return; // comes back when the fixture is checked
        IReadOnlyList<ToolChanges> changes;
        try
        {
            changes = await Task.Run(() => ProgramChanges.Find(before, now, !held || now.IsTurning ? null : FixtureClearance.Find(before, fixture, stock, more), passes));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return; // nothing to show; the comparison of the stock stays
        }
        if (version != _changesVersion)
            return;
        _compare.ShowChanges(ChangeRow.For(changes));
    }
}

/// <summary>A tool in the list of what changed, with its changes one after the other.</summary>
internal sealed record ChangeRow(string Name, IReadOnlyList<ChangeItem> Changes)
{
    /// <summary>The tools that changed, and on one row at the end those that did not.</summary>
    public static List<ChangeRow> For(IReadOnlyList<ToolChanges> changes)
    {
        var rows = changes.Where(c => c.Changes.Count > 0).Select(c => new ChangeRow(c.Name ?? T("Program"), [.. c.Changes.Select(x => new ChangeItem(x.Text.Local, x.Look, x.Line))])).ToList();
        var same = changes.Where(c => c.Changes.Count == 0).Select(c => c.Name).ToList();
        if (rows.Count == 0)
            rows.Add(new ChangeRow("", [new ChangeItem(T("Nothing: every tool makes the same moves with the same feeds and speeds."), false, null)]));
        else if (same.Count > 0)
            rows.Add(new ChangeRow("", [new ChangeItem(T($"The same as before: {string.Join(", ", same)}"), false, null)]));
        return rows;
    }
}

internal sealed record ChangeItem(string Text, bool Look, int? Line)
{
    private static readonly IBrush Amber = Frozen(Color.FromRgb(0xFF, 0xC8, 0x57)), Plain = Frozen(Color.FromRgb(0xE2, 0xE6, 0xEC));

    public IBrush Colour => Look ? Amber : Plain;

    public Cursor? Hand => Line is null ? null : Cursors.Hand;

    public string? Tip => Line is null ? null : T("Click: go to the line");

    private static IBrush Frozen(Color colour) => Palette.Brush(colour);
}
