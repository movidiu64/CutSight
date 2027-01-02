using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Setup;
using CutSight.Core.Toolpaths;

namespace CutSight.Desktop;

/// <summary>
/// A part that is made in several clampings: the programs that come before this one, whose part is its stock, and the list of all of them. The
/// STOCK FROM comments of the programs are all there is of it.
/// </summary>
public partial class ViewerControl
{
    private readonly EarlierPrograms _earlier;
    private readonly PartPrograms _partPrograms = new();

    /// <summary>Goes up when settings change that programs are read with.</summary>
    private volatile int _settingsAt;

    /// <summary>The programs of the part shown, in the order they cut it; empty when it is one alone.</summary>
    private IReadOnlyList<PartProgram> _clampings = [];

    /// <summary>The comment that this program had, when it is gone.</summary>
    private string? _lostLine;

    private DispatcherTimer? _partWatch;
    private bool _partIsLookedAt;

    /// <summary>What to say once the program is read again: a program before it was changed.</summary>
    private string? _partChange;

    private bool PartIsListed => _clampings.Count > 0 || _lostLine is not null;

    private void SetUpClampings()
    {
        _partWatch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _partWatch.Tick += (_, _) => LookForChangeBefore();
    }

    // ---------------------------------------------------------------- reading the programs before

    /// <summary>How a program is read that comes before the one shown: as if it were opened. Called in the background.</summary>
    private ProgramReading ReadingOf(string path, CancellationToken cancel)
    {
        var (options, kept, whole, fixture) = Dispatcher.UIThread.Invoke(() => (OptionsWithoutCam(path, cancel), _settings.StockByFile?.GetValueOrDefault(ControlChoice.Key(path)),
            _settings.WholeBlankFiles?.Contains(ControlChoice.Key(path)) == true, _settings.FixtureByFile?.GetValueOrDefault(ControlChoice.Key(path))), DispatcherPriority.Send, cancel);
        var cam = CamJob.Beside(path) is { } folder ? CamJob.Load(folder) : null;
        return new(cam?.Apply(options) ?? options, toolpath =>
        {
            if (toolpath.Settings?.SetsStock == true || toolpath.IsTurning || toolpath.IsWireEdm)
                return ProgramReading.Own(toolpath);
            if (cam?.At(toolpath.WorkPlaces.GetValueOrDefault(cam.WorkCode)).Stock is { } ofCam)
                return (ofCam, false);
            if (kept is { OfLathe: false })
                return ((kept.Source == StockSource.Mesh ? ModelStock(kept.Model) : SimpleStock(kept)) ?? throw new IOException(T("the stock that was set for it in Setup cannot be read")), false);
            return whole && StockBox.Automatic(toolpath, true) is { } blank ? (blank, StockBox.FromProgram(toolpath) is null) : ProgramReading.Own(toolpath);
        })
        {
            Held = (toolpath, stock) =>
            {
                if (toolpath.Settings?.SetsFixture == true)
                    return PartHold.Own(toolpath);
                if (cam?.At(toolpath.WorkPlaces.GetValueOrDefault(cam.WorkCode)) is { Fixture: { } made } placed)
                    return new(SimpleFixture.None, placed.Stock is { } its && stock is not null ? FixtureFit.Follow(made, its, stock) : made);
                var shape = FixtureModel(fixture?.Stl);
                return new(OnMill(fixture), shape, shape is null && !string.IsNullOrEmpty(fixture?.Stl));
            },
        };
    }

    /// <summary>The model that was read last for the fixture of a program before: those are read again with every change of the settings.</summary>
    private (string Path, DateTime Written, StlMesh? Mesh)? _heldBefore;

    private StlMesh? FixtureModel(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return null;
        var written = WrittenAt(path);
        lock (_partPrograms)
        {
            if (_heldBefore is { } kept && kept.Path == path && kept.Written == written)
                return kept.Mesh;
            StlMesh? mesh = null;
            try
            {
                mesh = ModelFile.Load(path);
            }
            catch (Exception ex) when (IsReadError(ex))
            {
                Log.Error("while reading the fixture of a program before", ex);
            }
            _heldBefore = (path, written, mesh);
            return mesh;
        }
    }

    private static StockBox? ModelStock(string? model)
    {
        try
        {
            return File.Exists(model) && StockBox.FromMesh(ModelFile.Load(model)) is { IsValid: true } stock ? stock : null;
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            return null;
        }
    }

    /// <summary>What counts for reading a program beside its text and the settings: the folder of CAM, and a model that is its stock.</summary>
    private string StampOf(string path)
    {
        string cam = CamJob.Beside(path) is { } folder ? CamJob.Stamp(folder) : "";
        return $"{_settingsAt} {cam}";
    }

    // ---------------------------------------------------------------- on the page of the setup

    private CancellationTokenSource? _earlierCancel;

    /// <summary>Finds the part as it is asked for on the page. The first time the earlier programs are read and cut.</summary>
    private async void TakeEarlier(PartPlace place)
    {
        _earlierCancel?.Cancel();
        var cancel = _earlierCancel = new CancellationTokenSource();
        var source = _earlier.For(_path, cancel.Token);
        try
        {
            var (program, stock, problem) = await Task.Run(() =>
            {
                var found = source?.Invoke(place.File);
                return (found, found?.Placed(place), found is null ? T($"There is no program \"{place.File}\" beside this one.") : found.Problem?.Local);
            }, cancel.Token);
            if (!cancel.IsCancellationRequested && SetupIsOpen)
            {
                _setup.UseEarlier(place, program, stock, problem);
                FitIfBeside(stock, InfoPanel.IsVisible ? InfoPanel.Bounds.Width * InterfaceScale : 0);
                if (stock is not null)
                    SelectionStatus.Text = PartHint;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static string PartHint => T("Click a point of the part to put the zero there, or a side of it to bring that side up.");

    private async void ChooseEarlier()
    {
        if (_path is not { } program || !ProgramFolder.Exists(program))
            return;
        if (await Dialogs.Open(this, T("The program of the clamping before"), ProgramFilter, Path.GetDirectoryName(program)) is not { } file || !SetupIsOpen || !SamePath(program, _path))
            return;
        if (ProgramFolder.Same(file, program))
            _setup.Fail(T("That is this program itself."));
        else if (!ProgramFolder.InSameFolder(file, program))
            _setup.Fail(T($"{Path.GetFileName(file)} is in another folder. The programs of a part stand beside each other: put it into the folder of this one."));
        else
            _setup.UseProgram(ProgramFolder.NameFor(program, file));
    }

    /// <summary>What Apply writes. The zero is always said, also when it is where it would be without a word.</summary>
    private static SettingText? PartText(PartPlace? place, bool inch) =>
        place is null ? null : SettingsComments.For(place.IsSame || place.Zero is not null ? place : place with { Zero = ZeroPoint.Usual }, inch);

    private string? PartProblem(PartPlace? place) => place is null ? T("Choose the program that the part comes from.")
        : PartText(place, false) is null ? T($"A comment cannot carry the name \"{place.File}\". Give that file a name without brackets, quotes and semicolons.") : null;

    // ---------------------------------------------------------------- what the programs before run into by themselves

    /// <summary>What was found for the program shown; null until it is known.</summary>
    private IReadOnlyList<EarlierContacts>? _before;
    private IReadOnlyList<Diagnostic> _beforeMessages = [];

    /// <summary>The check that was started last, for which program before. While only this one is edited it stays good, and goes on.</summary>
    private (EarlierProgram Program, Task<IReadOnlyList<EarlierContacts>> Found, CancellationTokenSource Cancel)? _beforeCheck;

    private bool BeforeIsPending => _before is null && StockCheck.IsChecked == true && _toolpath.Settings?.Before is { Problem: null };

    /// <summary>With a program that is read anew: what is known of those before it still holds as long as they are the same.</summary>
    private void FollowBefore()
    {
        (_before, _beforeMessages) = (null, []);
        if (_beforeCheck is not { } check)
            return;
        if (!ReferenceEquals(check.Program, _toolpath.Settings?.Before) || StockCheck.IsChecked != true)
        {
            check.Cancel.Cancel();
            _beforeCheck = null;
        }
        else if (check.Found.IsCompletedSuccessfully)
        {
            TakeBefore(check.Found.Result);
        }
    }

    private void TakeBefore(IReadOnlyList<EarlierContacts> found) => (_before, _beforeMessages) = (found, [.. EarlierCheck.Tell(_toolpath, found)]);

    /// <summary>Checks the programs before, once the one shown is done: they take as long as if each of them were opened.</summary>
    private async void CheckBefore()
    {
        var toolpath = _toolpath;
        if (!BeforeIsPending || toolpath.Settings?.Before is not { } program)
            return;
        if (_beforeCheck is not { } check)
        {
            var cancel = new CancellationTokenSource();
            _beforeCheck = check = (program, Task.Run(() => EarlierCheck.Run(toolpath, cancel.Token)), cancel);
        }
        try
        {
            var found = await check.Found;
            if (!ReferenceEquals(toolpath, _toolpath) || !BeforeIsPending || check.Cancel.IsCancellationRequested)
                return;
            TakeBefore(found);
            TidyMemory();
            ShowMessages();
        }
        catch (OperationCanceledException)
        {
        }
    }

    // ---------------------------------------------------------------- when a program before it changes

    /// <summary>The programs before this one are looked at now and then: saved in Notepad++ or by CAM, they leave another part.</summary>
    private async void LookForChangeBefore()
    {
        if (_partIsLookedAt || _parseCancel is not null || _toolpath.Settings is not { StockFrom: { } place } settings || _earlier.For(_path, CancellationToken.None, glance: true) is not { } source)
            return;
        _partIsLookedAt = true;
        try
        {
            var toolpath = _toolpath;
            var (now, other) = await Task.Run(() =>
            {
                var found = source(place.File);
                return (found, !ReferenceEquals(found, settings.Before) && (found is null || settings.Before is null || found.Problem is null || !found.Problem.Equals(settings.Before.Problem)));
            });
            if (!other || !ReferenceEquals(toolpath, _toolpath) || _parseCancel is not null)
                return;
            _partChange = now is null ? T($"{place.File} is not there any more.") : T($"{now.Name} was changed: this program starts from its new part.");
            Load(_text ?? "", _textPath);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
        {
        }
        finally
        {
            _partIsLookedAt = false;
        }
    }

    /// <summary>Long programs before this one take a few seconds: then the line below says what it waits for, until the part is there.</summary>
    private async void TellPartIsCut(string? path)
    {
        await Task.Delay(400);
        string text = T("The programs of the clampings before are being cut…");
        string usual = T("Click a move or a cut surface to find its line.");
        while (Waits())
        {
            if (SelectionStatus.Text == usual)
                SelectionStatus.Text = text; // again too, once the program is read
            await Task.Delay(100);
        }
        if (SelectionStatus.Text == text)
            SelectionStatus.Text = usual;

        bool Waits() => SamePath(path, _textPath) && (_parseCancel is not null || StockIsPending);
    }

    /// <summary>The whole part is to be seen once the program is read again.</summary>
    private bool _fitPart;

    private void TellPartChanged()
    {
        if (_fitPart)
            Fit(FitTarget.Stock);
        _fitPart = false;
        if (_partChange is not { } text)
            return;
        _partChange = null;
        ToolTip.SetTip(SelectionStatus, SelectionStatus.Text = text);
    }

    // ---------------------------------------------------------------- the list

    /// <summary>With every program that is read: which others cut the same part, and whether its comment is still there.</summary>
    private async void FollowPart(string text, bool tooLarge)
    {
        if (_toolpath.Settings?.StockFrom is null || tooLarge)
            _partWatch?.Stop();
        else
            _partWatch?.Start();
        var (path, toolpath) = (_path, _toolpath);
        FollowPartLine(text, tooLarge);
        var part = tooLarge || path is null ? [] : await Task.Run(() => _partPrograms.Of(path, text));
        if (!ReferenceEquals(toolpath, _toolpath))
            return;
        if (!part.SequenceEqual(_clampings) || PartList.Children.Count == 0 || !SamePath(path, _partListPath))
        {
            (_clampings, _partListPath) = (part, path);
            ShowPart();
        }
    }

    private string? _partListPath;

    /// <summary>
    /// The comment is kept beside the program. Written anew by CAM, the program does not have it any more: then it is offered back, unless the
    /// program has another stock by now.
    /// </summary>
    private void FollowPartLine(string text, bool tooLarge)
    {
        string? before = _lostLine;
        _lostLine = null;
        if (_path is not null && !tooLarge && !_toolpath.IsTurning && !_toolpath.IsWireEdm && ProgramFolder.Exists(_path))
        {
            string key = ControlChoice.Key(_path);
            string? kept = _settings.PartLineByFile?.GetValueOrDefault(key);
            if (_toolpath.Settings is { StockFrom: { } place, StockFromTemplate: false })
            {
                if (SettingsComments.For(place, _toolpath.InchUnits)?.Text is { } line && line != kept)
                {
                    KeepOfFile(_settings.PartLineByFile ??= [], line);
                    _saveTimer.Stop();
                    _saveTimer.Start();
                }
            }
            else if (_toolpath.Settings?.SetsStock != true && text.Length > 0)
            {
                _lostLine = kept;
            }
        }
        if (before != _lostLine)
            ShowPart();
    }

    private void ForgetPartLine()
    {
        if (_path is null || _settings.PartLineByFile?.Remove(ControlChoice.Key(_path)) != true)
            return;
        SaveSettings();
        _lostLine = null;
        ShowPart();
    }

    private void ShowPart()
    {
        PartList.Children.Clear();
        PartPanel.IsVisible = PartIsListed;
        int clampings = _clampings.Count > 0 ? _clampings.Max(p => p.Clamping) : 0;
        PartHeader.Text = clampings == 0 ? T("Part") : T($"Part ({clampings} {clampings:clamping|clampings})");
        foreach (var program in _clampings)
            PartList.Children.Add(PartRow(program));
        if (_lostLine is { } line)
            PartList.Children.Add(LostLine(line));
        UpdateInfoSize();
    }

    private Control PartRow(PartProgram program)
    {
        bool own = _path is not null && !program.IsMissing && ProgramFolder.Same(program.File, _path);
        var number = new Border
        {
            Width = 20, Height = 20, CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Background = PageParts.Brush(own ? "#4FC3F7" : "#40FFFFFF"),
            Child = new TextBlock
            {
                Text = $"{program.Clamping}", FontSize = 11, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Foreground = PageParts.Brush(own ? "#0C1622" : "#F2F2F2"),
            },
        };
        DockPanel.SetDock(number, Dock.Left);
        var words = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = program.Name, FontSize = 12, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock
                {
                    Text = Standing(program), FontSize = 11, Opacity = program.IsMissing ? 1 : 0.7, TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = PageParts.Brush(program.IsMissing ? PageParts.Red : "#F2F2F2"),
                },
            },
        };
        var row = new Button
        {
            Content = new DockPanel { Children = { number, words } }, Background = own ? PageParts.Brush("#404FC3F7") : Brushes.Transparent, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 3), MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, IsEnabled = !program.IsMissing,
        };
        ToolTip.SetTip(row, program.IsMissing ? null : own ? program.File : T($"Open {program.Name}"));
        ToolTip.SetShowOnDisabled(row, true);
        Avalonia.Automation.AutomationProperties.SetName(row, $"{program.Clamping} {program.Name}");
        if (!own)
            row.Click += (_, _) => OpenFile(program.File);
        return row;
    }

    /// <summary>In a few words how the part stands there.</summary>
    private static string Standing(PartProgram program)
    {
        if (program.IsMissing)
            return T("not in this folder");
        if (program.Place is not { } place)
            return T("first clamping");
        if (place.IsSame)
            return T("same clamping, goes on");
        string side = place.Up switch
        {
            PartFace.Bottom => T("turned over"), PartFace.Front => T("front side up"), PartFace.Back => T("back side up"), PartFace.Left => T("left side up"), PartFace.Right => T("right side up"),
            _ => T("same side up"),
        };
        return place.Turn == 0 ? side : T($"{side}, turned {place.Turn}°");
    }

    private Control LostLine(string line)
    {
        var words = PageParts.Text(T("This program started from the part of another one, and the line that says so is gone:"), 11.5);
        words.Foreground = PageParts.Brush(PageParts.Amber);
        return new StackPanel
        {
            Margin = new Thickness(6, 2, 6, 4),
            Children =
            {
                words, PageParts.Code([$"(CUTSIGHT {line})"]),
                PageParts.Buttons(PageParts.Button(T("Put it back"), () => PutLineBack(line)), PageParts.Button(T("Leave it out"), ForgetPartLine, T("The program has another stock now, and this is not asked again"))),
            },
        };
    }

    private void PutLineBack(string line)
    {
        if (!CanWrite)
            SelectionStatus.Text = T("The program cannot be written into now.");
        else if (WriteSettings([new SettingText(SettingsComments.Stock, line)], SettingsComments.Stock))
            _fitPart = true;
    }
}
