using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using CutSight.Core.Editing;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Setup;
using CutSight.Core.Toolpaths;
using Microsoft.Win32;

namespace CutSight.App;

/// <summary>
/// The stock, what holds it and the zero points while they are changed on their page: shown in the view and checked at once, and written with
/// Apply. Until then nothing of the program or of the settings changes.
/// </summary>
public partial class ViewerControl
{
    private readonly SetupPage _setup = new();
    private SetupReview? _review;
    private CancellationTokenSource? _reviewCancel;

    /// <summary>What held when the page was opened: only what was changed since is written.</summary>
    private (SetupDraft Draft, string? Stl, IReadOnlyDictionary<int, Vec3> Offsets) _setupBefore;

    /// <summary>The draft is in the view instead of what holds.</summary>
    private bool _draftShown;

    private bool SetupIsOpen => _side == SidePageKind.Setup;

    private void SetUpSetupPage()
    {
        _setup.Writes = step => HoldsInProgram(step) ? (CanWrite, WriteChoice.OverCam) : OwnInProgram(step) ? (CanWrite, WriteChoice.OverComment) : (WritesInProgram, CanWrite ? WriteChoice.Free : WriteChoice.None);
        _setup.HoldsInstead = HeldByProgram;
        _setup.Lines = () => [.. SetupTexts(_setup.Step).Select(t => $"(CUTSIGHT {t.Text})")];
        _setup.Changed += pageOnly =>
        {
            if (!pageOnly)
                ReviewSetup();
            UpdateViewCursor();
            View.InvalidateVisual();
        };
        _setup.Cancelled += () => CloseSide();
        _setup.TemplatesShown += ShowTemplates;
        _setup.Applied += ApplySetupPage;
        _setup.LineChosen += line => HighlightLine(line, fromEditor: false);
        _setup.StlWanted += ChooseSetupStl;
        _setup.RepairChosen += Repair;
        _setup.Opacity.ValueChanged += StockOpacity_Changed;
        _setup.Quality.SelectionChanged += (_, _) =>
        {
            if (_setup.Quality.SelectedItem is not ComboBoxItem { Tag: int cells } || cells == _settings.StockCells)
                return;
            _settings.StockCells = cells;
            SaveSettings();
            RecomputeStock();
        };
    }

    private void StockSetup_Click(object sender, RoutedEventArgs e)
    {
        if (SetupIsOpen)
            CloseSide();
        else
            OpenSetup(SetupStep.Stock);
        ViewHost.Focus();
    }

    private void OpenSetup(SetupStep step)
    {
        if (_toolpath.LineCount == 0)
        {
            UpdateSideButtons();
            return;
        }
        if (SetupIsOpen)
        {
            _setup.Show(step);
            ShowPage(PanelPage.Properties);
            return;
        }
        StopSimulation();
        BeginSetup();
        var context = SetupContextNow();
        _review = null;
        UpdateWriteChecks();
        FillStockQuality();
        _setup.UsualChuck = _settings.TableChuck;
        _setup.Open(context, _setupBefore.Draft, WholeBlank, KeptStock?.Model, _setupBefore.Stl, step);
        OpenSide(SidePageKind.Setup);
        SelectionStatus.Text = _toolpath.InchUnits ? T("Pull an arrow: in steps of 0.02 in; with Alt, 0.005.") : T("Pull an arrow: in steps of 0.5 mm; with Alt, 0.1.");
        ReviewSetup();
        // The arrows are of no use beside the view.
        var (vp, w, h) = Screen();
        if (_stock is { } stock && new[] { stock.Min, stock.Max, new Vec3(stock.Min.X, stock.Max.Y, stock.Min.Z), new Vec3(stock.Max.X, stock.Min.Y, stock.Min.Z) }
            .Any(p => OnScreen(p, vp, w, h) is not Point at || at.X < 20 || at.Y < 20 || at.X > w - 20 || at.Y > h - 20))
            Fit(FitTarget.Stock);
    }

    private StockSource StockSourceNow()
    {
        if (_toolpath.Settings?.Stock is { } own)
            return own.IsRound ? StockSource.Round : StockSource.Block;
        if (!StockIsManual)
            return StockSource.Automatic;
        return KeptStock!.Source;
    }

    /// <summary>The stock without the comment of the program and without the settings of the viewer.</summary>
    private StockBox? StockByItself(bool whole) => (_toolpath.IsTurning ? null : Cam?.Stock) ?? StockBox.WithoutComment(_toolpath, whole);

    private bool StockByItselfIsEstimated(bool whole) => (_toolpath.IsTurning || Cam?.Stock is null) && StockBox.IsEstimatedWithoutComment(_toolpath, whole);

    private SetupContext SetupContextNow()
    {
        bool lathe = _toolpath.IsTurning, wire = _toolpath.IsWireEdm;
        string automatic = Cam?.Stock is not null && !lathe ? T($"The stock from {Cam.Name}, which CAM wrote beside the program")
            : lathe ? T("A bar a little larger than what is cut, estimated from the program")
            : StockByItselfIsEstimated(false) ? T("Around what the program cuts, with its top at Z0 or at the highest cut") : T("The blank written in the program");
        string? blank = null;
        if (!lathe && Cam?.Stock is null && _path is not null && _toolpath.Settings?.Stock is null && StockBox.Fitted(_toolpath) is not null && StockBox.FromProgram(_toolpath) is { } whole)
            blank = T($"The whole blank of the program ({L(whole.Size.X)} × {L(whole.Size.Y)} × {L(whole.Size.Z)} {UnitName})");
        var used = _toolpath.Modes.Select(m => m.WorkCode).Distinct().ToHashSet();
        return new(_toolpath, StockByItself, automatic, blank, HasStl: !lathe, HasFixture: !wire || CanWrite, Cam?.Stock is not null, Cam?.Fixture is not null ? Cam.Name : null, WorkOffsetsNow(), used);
    }

    /// <summary>G54 to G59 as they hold for this program, mm; X of a lathe as a radius.</summary>
    private Dictionary<int, Vec3> WorkOffsetsNow()
    {
        var table = new Dictionary<int, Vec3>();
        // The offsets in the viewer are those of a mill or a wire machine.
        foreach (var (code, v) in _toolpath.IsTurning ? [] : _settings.WorkOffsets ?? [])
        {
            if (v is { Length: 3 } && code is >= 54 and <= 59)
                table[code] = new Vec3(v[0], v[1], v[2]);
        }
        foreach (var (code, offset) in _toolpath.Settings?.WorkOffsets ?? new Dictionary<int, Vec3>())
        {
            if (code is >= 54 and <= 59)
                table[code] = offset;
        }
        return table;
    }

    /// <summary>The program was read again: its own cuts are checked with what is on the page.</summary>
    private void FollowSetup(bool newFile)
    {
        if (!SetupIsOpen)
            return;
        if (newFile || _toolpath.LineCount == 0)
        {
            CloseSide();
            return;
        }
        if (_setup.Step == SetupStep.Template && SetupChanges() is (false, false, { Count: 0 }))
        {
            // The program was read again because of a template: nothing was begun here, so the other parts show what holds now.
            BeginSetup();
            _setup.Take(_setupBefore.Draft, _setupBefore.Stl, WholeBlank, _setupBefore.Offsets);
        }
        _setup.Follow(SetupContextNow());
        ReviewSetup();
    }

    /// <summary>What holds for the program now, to know later what was changed.</summary>
    private void BeginSetup() =>
        _setupBefore = (SetupDraft.Of(StockSourceNow(), _stock, Clamping) with { FromCam = CamFixture is not null }, FixtureStlPath, WorkOffsetsNow());

    /// <summary>What was changed on the page since it was opened.</summary>
    private (bool Stock, bool Fixture, List<int> Offsets) SetupChanges()
    {
        if (_setup.Draft is not { } draft)
            return (false, false, []);
        var before = _setupBefore;
        bool inch = _toolpath.InchUnits;
        return (draft.Source != before.Draft.Source || draft.Stock != before.Draft.Stock || _setup.WholeBlank != WholeBlank,
            _setup.FixtureStl != before.Stl || draft.FromCam != before.Draft.FromCam || !SettingsComments.For(draft.Fixture, inch).SequenceEqual(SettingsComments.For(before.Draft.Fixture, inch)),
            [.. Enumerable.Range(54, 6).Where(c => _setup.Offsets.TryGetValue(c, out var now) != before.Offsets.TryGetValue(c, out var then) || now != then)]);
    }

    private void CloseSetup()
    {
        _reviewCancel?.Cancel();
        _reviewCancel = null;
        _review = null;
        _handles = [];
        _pull = null;
        UpdateStockView();
        HighlightLine(_highlightLine, fromEditor: true); // the line of help goes from the bar below
    }

    // ---------------------------------------------------------------- checked while it is changed

    /// <summary>Checks the draft in the background; the last one asked for counts.</summary>
    private async void ReviewSetup()
    {
        _reviewCancel?.Cancel();
        if (_setup.Draft is not { } draft)
            return;
        var cancel = new CancellationTokenSource();
        _reviewCancel = cancel;
        try
        {
            await Task.Delay(40, cancel.Token);
            var (path, before) = (_toolpath, _review);
            bool estimated = draft.Source == StockSource.Automatic && StockByItselfIsEstimated(_setup.WholeBlank);
            var stl = _setup.FixtureStl is { } file ? ReadFixture(file) : draft.FromCam ? CamFixtureAt(draft.Stock) : null;
            var review = await Task.Run(() => SetupReview.Find(path, draft, estimated, stl, before, cancel.Token), cancel.Token);
            if (cancel.IsCancellationRequested || !SetupIsOpen || !ReferenceEquals(path, _toolpath))
                return;
            _review = review;
            _setup.Say(review);
            if (!_simActive)
                ShowDraft();
        }
        catch (OperationCanceledException)
        {
        }
    }

    private (string Path, DateTime Written, StlMesh? Mesh) _draftFixture;

    private StlMesh? ReadFixture(string file)
    {
        var written = WrittenAt(file);
        if (_draftFixture.Path == file && _draftFixture.Written == written)
            return _draftFixture.Mesh;
        if (!ModelIsReady(file, out var why))
        {
            _setup.Fail(T($"The fixture {Path.GetFileName(file)} is not checked: {why}"));
            return null;
        }
        StlMesh? mesh = null;
        try
        {
            mesh = ModelFile.Load(file);
        }
        catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException or ArgumentException)
        {
            _setup.Fail(T($"The fixture {Path.GetFileName(file)} could not be read: {ex.Reason()}"));
        }
        _draftFixture = (file, written, mesh);
        return mesh;
    }

    private void ShowDraft()
    {
        if (_review is null)
            return;
        _draftShown = true;
        (_renderer.Rest, _renderer.Places) = (null, default);
        if (_toolpath.IsTurning)
        {
            _renderer.SetStock(null);
            _renderer.SetTurned(_review.Turned?.Result, PartIsCutAway);
        }
        else
        {
            _renderer.SetTurned(null, false);
            _renderer.SetComparison(null, 0);
            _renderer.SetStock(_review.Cut?.Result);
        }
        _renderer.SetFixture(_review.Mesh, _review.Struck);
        View.InvalidateVisual();
    }

    /// <summary>True when the draft is what the view shows; otherwise what holds is put back, once.</summary>
    private bool KeepsDraft()
    {
        if (SetupIsOpen && _review is not null && !_simActive)
        {
            ShowDraft();
            return true;
        }
        if (_draftShown)
        {
            _draftShown = false;
            DrawFixture();
        }
        return false;
    }

    /// <summary>A repair may try many places: it is looked for in the background.</summary>
    private async void Repair(SetupRepair repair)
    {
        var draft = _setup.Draft;
        var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Mouse_Busy(true);
        try
        {
            var found = await Task.Run(() => repair.Find(cancel.Token), cancel.Token);
            if (!SetupIsOpen || _setup.Draft != draft)
                return; // changed meanwhile
            if (found is null)
                _setup.Fail(T("No way was found that keeps it clear. Move it by hand, or change the program."));
            else // the automatic one is that of CAM where there is one
                _setup.Use(found.Source == StockSource.Automatic ? found.WithStock(StockSource.Automatic, StockByItself(_setup.WholeBlank)) : found);
        }
        catch (OperationCanceledException)
        {
            _setup.Fail(T("No way was found that keeps it clear. Move it by hand, or change the program."));
        }
        finally
        {
            Mouse_Busy(false);
        }

        static void Mouse_Busy(bool on) => System.Windows.Input.Mouse.OverrideCursor = on ? System.Windows.Input.Cursors.Wait : null;
    }

    private async void ChooseSetupStl(bool stock)
    {
        if (HoldsInProgram(stock ? SetupStep.Stock : SetupStep.Fixture) && _toolpath.Settings is { } own && (stock ? own.StockFromTemplate : own.FixtureFromTemplate))
        {
            _setup.Fail(T($"The template \"{own.Template}\" gives one, and a model cannot be written into the program. Take the TEMPLATE comment out of the program to use a model."));
            return;
        }
        if (stock && Cam?.Stock is not null)
        {
            _setup.Fail(T($"The stock of {Cam!.Name} is used, and a model cannot be written into the program. Take the folder away to use another one."));
            return;
        }
        var dialog = new OpenFileDialog { Title = stock ? T("Stock (STEP, STL)") : T("Fixture (STEP, STL)"), Filter = ModelFilter };
        if (dialog.ShowDialog() != true)
            return;
        string? program = _path;
        IReadOnlyList<LocalText>? problems;
        try
        {
            problems = await PrepareModel(dialog.FileName);
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            _setup.Fail(T($"{Path.GetFileName(dialog.FileName)} could not be read: {ex.Reason()}"));
            return;
        }
        if (problems is null || !SetupIsOpen || !SamePath(program, _path))
            return;
        var shape = stock ? StlStock(dialog.FileName) : null;
        if (stock && shape is null)
        {
            _setup.Fail(T("This model could not be read as a stock."));
            return;
        }
        _setup.UseStl(stock, dialog.FileName, shape);
        TellProblems(dialog.FileName, problems);
    }

    // ---------------------------------------------------------------- Apply

    private static IReadOnlyList<SettingText> StockTexts(SetupDraft draft, bool inch) =>
        draft.Source is StockSource.Block or StockSource.Round && draft.Stock is { } stock && SettingsComments.For(stock, inch) is { } text ? [text] : [];

    private List<SettingText> SetupTexts(SetupStep step)
    {
        if (_setup.Draft is not { } draft)
            return [];
        bool inch = _toolpath.InchUnits, lathe = _toolpath.IsTurning;
        return step switch
        {
            SetupStep.Stock => [.. StockTexts(draft, inch)],
            SetupStep.Fixture => [.. draft.FixtureTexts(inch, HoldsInProgram(step))],
            _ => [.. _setup.Offsets.OrderBy(o => o.Key).Select(o => SettingsComments.For(o.Key, o.Value, inch, lathe))],
        };
    }

    private void ApplySetupPage()
    {
        if (_setup.Draft is not { } draft)
            return;
        bool inch = _toolpath.InchUnits, lathe = _toolpath.IsTurning, writes = WritesInProgram;
        var (stockChanged, fixtureChanged, offsets) = SetupChanges();
        if (!stockChanged && !fixtureChanged && offsets.Count == 0)
            (stockChanged, fixtureChanged) = (true, _setup.Step == SetupStep.Fixture); // what is shown is what is wanted
        if (draft.Source == StockSource.Mesh && stockChanged && StlStock(_setup.StockStl) is null)
        {
            _setup.Fail(T("This model could not be read as a stock."));
            return;
        }
        bool InProgram(SetupStep step) => HoldsInProgram(step) || OwnInProgram(step);
        bool OwnOffset(int code) => _toolpath.Settings?.WorkOffsets.ContainsKey(code) == true;
        bool stockHeld = stockChanged && InProgram(SetupStep.Stock);
        if (!CanWrite && (stockHeld || (fixtureChanged && InProgram(SetupStep.Fixture)) || offsets.Any(OwnOffset)))
        {
            _setup.Fail(T($"What differs from {HolderOf(stockHeld ? SetupStep.Stock : fixtureChanged && InProgram(SetupStep.Fixture) ? SetupStep.Fixture : SetupStep.Zero)} can only stand in the program, and it cannot be written into now."));
            return;
        }
        if (stockChanged && draft.Source == StockSource.Automatic && _toolpath.Settings is { StockFromTemplate: true, Template: { } template })
        {
            _setup.Fail(T($"The stock is that of the template \"{template}\". Give this program another one, or take the TEMPLATE comment out of it."));
            return;
        }

        var (texts, keys) = (new List<SettingText>(), new List<string>());
        if (stockChanged)
        {
            // The stock of the CAM program, and that of a comment, win over the settings of the viewer: another one can only go into the program.
            bool cam = HoldsInProgram(SetupStep.Stock), write = writes || InProgram(SetupStep.Stock);
            var text = StockTexts(draft, inch);
            if (write)
            {
                texts.AddRange(text);
                keys.Add(SettingsComments.Stock);
            }
            if (write && text.Count > 0)
                KeepStockOfFile(null); // or it would come back when the comment is taken out
            else if (!cam)
                KeepStock(draft);
            KeepWholeBlank(_setup.WholeBlank);
            StockCheck.IsChecked = true;
        }
        if (fixtureChanged)
        {
            var fixture = draft.Fixture;
            if (fixture.Chuck is { AlongX: true } own)
                _settings.TableChuck = own;
            bool cam = HoldsInProgram(SetupStep.Fixture), write = writes || InProgram(SetupStep.Fixture);
            if (write)
            {
                texts.AddRange(draft.FixtureTexts(inch, cam));
                keys.AddRange(lathe ? [SettingsComments.Fixture, SettingsComments.Chuck, SettingsComments.SecondChuck, SettingsComments.Tailstock] : [SettingsComments.Fixture, SettingsComments.Vise, SettingsComments.Clamp, SettingsComments.Chuck]);
            }
            // Beside a CAM folder the vise and the STL of the viewer do not count, and stay for the other programs.
            // On a mill they are those of this program alone: once written in it, none are left here to come back when the comment is taken out.
            if ((!write || !lathe || fixture.IsEmpty) && !cam)
                KeepFixture(write ? SimpleFixture.None : fixture);
            if (!lathe && !cam)
                KeepFixtureOfFile((KeptFixture ?? new()) with { Stl = _setup.FixtureStl });
        }
        bool reload = false;
        foreach (int code in offsets)
        {
            bool given = _setup.Offsets.TryGetValue(code, out var at);
            if (writes || lathe || OwnOffset(code))
            {
                keys.Add(SettingsComments.OffsetKey(code));
                if (given)
                    texts.Add(SettingsComments.For(code, at, inch, lathe));
                else if (!lathe)
                    _settings.WorkOffsets?.Remove(code);
                continue;
            }
            reload = true;
            var table = _settings.WorkOffsets ??= [];
            table.Remove(code);
            if (given)
                table[code] = [at.X, at.Y, at.Z];
        }
        if (offsets.Count > 0)
            _shopStale.Add(ShopPage.Setup);

        CloseSide();
        SaveSettings();
        if (keys.Count > 0 && WriteSettings(texts, [.. keys]))
            return; // the changed program is read again
        if (reload)
        {
            Reload();
            return;
        }
        RecomputeStock();
        CheckFixture();
    }

    private void KeepStock(SetupDraft draft)
    {
        var stock = draft.Stock;
        KeepStockOfFile(draft.Source switch
        {
            StockSource.Automatic => null,
            StockSource.Mesh => new() { Source = StockSource.Mesh, Model = _setup.StockStl },
            _ when stock is null => null,
            _ when _toolpath.IsTurning => new() { Source = StockSource.Round, Size = [stock.Diameter, stock.Bore, stock.Min.Z, stock.Max.Z] },
            StockSource.Round when stock.Shape == StockShape.Bar => new() { Source = StockSource.Round, Lying = true, Size = [stock.CentreY, stock.CentreZ, stock.Diameter, stock.Min.X, stock.Max.X] },
            StockSource.Round => new() { Source = StockSource.Round, Size = [stock.CentreX, stock.CentreY, stock.Diameter, stock.Min.Z, stock.Max.Z] },
            _ => new() { Source = StockSource.Block, Size = [stock.Min.X, stock.Min.Y, stock.Min.Z, stock.Max.X, stock.Max.Y, stock.Max.Z] },
        });
    }

    private void KeepFixture(SimpleFixture fixture)
    {
        if (_toolpath.IsTurning)
        {
            (_settings.Chuck, _settings.Tailstock) = (fixture.Chuck, fixture.Tailstock);
            if (_toolpath.Stages.Count > 0)
                _settings.SecondChuck = fixture.SecondChuck;
        }
        else
            KeepFixtureOfFile((KeptFixture ?? new()) with { Vise = fixture.Vise, Chuck = fixture.Chuck, Clamps = [.. fixture.Clamps.Select(c => new[] { c.Min.X, c.Min.Y, c.Min.Z, c.Max.X, c.Max.Y, c.Max.Z })] });
    }

    private void KeepWholeBlank(bool whole)
    {
        if (_path is null || whole == WholeBlank)
            return;
        var files = _settings.WholeBlankFiles ??= [];
        string key = ControlChoice.Key(_path);
        files.Remove(key);
        if (whole)
            files.Add(key); // added last: the oldest go first when there are many
        if (files.Count > 300)
            files.RemoveAt(0);
    }

    /// <summary>The levels of quality, with the size of a cell each gives on this stock.</summary>
    private void FillStockQuality()
    {
        var levels = new (string Name, int Cells)[] { (T("Automatic"), 0), (T("Draft"), StockGrid.Draft), (T("Normal"), StockGrid.Normal), (T("Fine"), StockGrid.Fine), (T("Very fine"), StockGrid.VeryFine) };
        int chosen = levels.Skip(1).Count(l => _settings.StockCells > l.Cells) + 1;
        _setup.Quality.Items.Clear();
        for (int i = 0; i < levels.Length; i++)
        {
            var (name, cells) = levels[i];
            string text = name;
            if (_stock is { } stock)
                text += $" · {L(StockGrid.CellSize(stock, cells > 0 ? cells : StockGrid.Automatic(_toolpath, stock)))} {UnitName}";
            bool on = i == (_settings.StockCells <= 0 ? 0 : Math.Min(chosen, 4));
            _setup.Quality.Items.Add(new ComboBoxItem { Content = text, Tag = on ? _settings.StockCells : cells, IsSelected = on });
        }
    }
}
