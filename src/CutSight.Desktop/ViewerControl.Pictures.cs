using System.IO;
using System.Text.RegularExpressions;
using Avalonia.Media.Imaging;
using CutSight.Core.Bridge;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Measure;
using CutSight.Core.Remote;
using CutSight.Core.Setup;
using CutSight.Core.Toolpaths;
using CutSight.Core.Updates;

namespace CutSight.Desktop;

/// <summary>
/// Pictures of the bar, the panels, the menus and the cards, without the 3D view: they need no graphics card, so a change
/// of the interface can be looked at from a build machine, and a mistake in the XAML shows there.
/// </summary>
public partial class ViewerControl
{
    internal static async void SavePictures(string? file, string folder, string? language)
    {
        int result = 1;
        try
        {
            Directory.CreateDirectory(folder);
            file = file is null ? null : Path.GetFullPath(file);
            var viewer = new ViewerControl(file, new ViewerSettings { Temporary = true, Language = language, ShowStock = true, LightTheme = Program.White },
                link: OperatingSystem.IsWindows() ? BridgeServer.ForCurrentSession() : null); // not started: it looks as in Notepad++
            ((Panel)viewer.View.Parent!).Children.Remove(viewer.View); // nothing is drawn in it here
            var window = new Window { Width = 1500, Height = 900, Content = viewer, WindowStartupLocation = WindowStartupLocation.CenterScreen };
            window.Show();
            await viewer.SavePictures(folder);
            if (file is not null)
                await viewer.TrySwitching(Path.GetDirectoryName(Path.GetFullPath(file))!);
            if (file is not null)
                await viewer.TryComments(file, folder);
            if (file is not null && viewer._toolpath.IsTurning)
                await viewer.TryDriven(Path.Combine(Path.GetDirectoryName(file)!, "turn-driven-tools-fanuc.nc"), folder);
            if (file is not null && viewer._toolpath.IsTurning)
                await viewer.TrySecondSpindle(Path.Combine(Path.GetDirectoryName(file)!, "turn-two-spindles-haas.nc"), folder);
            if (file is not null)
                await viewer.TryStockFile(file, folder);
            if (Core.Parts.CamJob.Beside(file) is not null)
                await viewer.TryCamFolder(file!, folder);
            if (file is not null && File.Exists(Path.ChangeExtension(file, ".step")) && File.Exists(Core.Parts.StepFile.Converter))
                await viewer.TryStep(file, Path.ChangeExtension(file, ".step"), folder);
            window.Close();
            await viewer.DisposeAsync();
            result = 0;
        }
        catch (Exception ex)
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "error.txt"), ex.ToString());
        }
        App.Shutdown(result);
    }

    /// <summary>What an open menu shows.</summary>
    private static Control InMenu(MenuFlyout menu) => ((Control)menu.Items[0]!).FindAncestorOfType<MenuFlyoutPresenter>()!;

    private async Task SavePictures(string folder)
    {
        for (int i = 0; i < 100 && (_parseCancel is not null || StockIsPending); i++)
            await Task.Delay(100);
        await Task.Delay(500);
        // A line is chosen only by the user or the editor: otherwise the caret jumps in Notepad++ while typing.
        if (_highlightLine >= 0 || DiagnosticsList.SelectedItem is not null)
            throw new InvalidOperationException($"line {_highlightLine + 1} was chosen by itself");
        DrawViewCube();
        await Save(this, "viewer");

        foreach (var (name, button) in new (string, Button)[]
            { ("file", FileMenuButton), ("edit", EditMenuButton), ("control", ControlMenuButton) })
        {
            var menu = (MenuFlyout)button.Flyout!;
            menu.ShowAt(button);
            await Save(InMenu(menu), "menu-" + name);
            menu.Hide();
        }
        ToolLibrary.FilePath = Path.Combine(folder, "tool-library.json");
        SettingsTemplates.Folder = Path.Combine(folder, "templates");
        SettingsTemplates.Save("Vise 150, HAAS VF-2", "G21\r\n(CUTSIGHT MACHINE HAAS VF-2)\r\n(CUTSIGHT VISE Y Z-10 W150 T40)\r\n(CUTSIGHT T1 D10 FL30 SO45)\r\n");
        SettingsTemplates.Save("Plate on clamps", "G21\r\n(CUTSIGHT CLAMP X-30 Y10 Z-20 X10 Y35 Z15)\r\n");
        DxfPopup.IsOpen = true;
        await Save((Control)DxfPopup.Child!, "card-dxf");
        DxfPopup.IsOpen = false;
        OpenStockFileCard();
        await Save((Control)StockFilePopup.Child!, "card-export-stock");
        StockFilePopup.IsOpen = false;
        foreach (var page in Enum.GetValues<SettingsPage>())
        {
            if (page == SettingsPage.Editor && !SettingsCard.HasEditor)
                continue;
            OpenSettings(page);
            await Save(SettingsCard, "settings-" + page.ToString().ToLowerInvariant());
        }
        _settingsWindow!.Close();
        await TrySetup(folder);
        await TryToolCard(Save);
        await TryMachines(Save);
        // The longest texts of an update, and a download half way.
        _update = new Release("", new Version(9, 9, 9), "", DateTimeOffset.Now, "", []);
        Fail("The folder of CutSight cannot be written without administrator rights. Download the version from its page and copy it there.");
        ShowUpdate();
        SettingsCard.UpdateProgress.IsVisible = true;
        SettingsCard.UpdateProgress.Value = 0.5;
        OpenSettings(SettingsPage.Updates);
        await Save(SettingsCard, "settings-updates-failed");
        _settingsWindow!.Close();
        if (_toolpath.IsWireEdm)
        {
            WireToggle.IsChecked = true;
            Wire_Click(this, new RoutedEventArgs());
            await Save(InfoPanel, "panel-wire");
        }
        MeasureButton.IsChecked = true;
        MeasureButton_Click(this, new RoutedEventArgs());
        await Save(InfoPanel, "panel-measure");
        foreach (var tool in Enum.GetValues<EditTool>())
        {
            OpenEdit(tool);
            _edit.Set(angle: 30, factor: 2, shift: new(20, 0, 0)); // so that there is something to see
            await Task.Delay(1500);
            await DrawOver();
            await Save(tool == EditTool.Shift ? this : InfoPanel, "edit-" + tool.ToString().ToLowerInvariant());
        }
        CloseSide();
        await TrySide(folder, Save);
        if (_stock is not null && _path is { } own && _text is { } text)
        {
            // Against a version of itself that cut higher and slower; on a lathe, with another corner and speed.
            CompareWithProgram(own, _toolpath.IsTurning ? text.Replace("X28. ", "X29. ").Replace("S260", "S240").Replace("G0 X40.\n", "G0 X41.\n").Replace("G0 X40.\r", "G0 X41.\r").Replace("S180", "S170")
                : Regex.Replace(Regex.Replace(text, @"(?<=\bF)(\d+)", m => (int.Parse(m.Value) + 1).ToString()), @"(?<=Z-)[1-9]", "1"), "another version");
            for (int i = 0; i < 200 && !_compare.ChangesShown; i++)
                await Task.Delay(50);
            if (!_compare.ChangesShown)
                throw new InvalidOperationException("what changed between two versions is not shown");
            if (_toolpath.IsTurning && _renderer.TurnedComparison is not { TooDeep: > 0, Same: > 0 })
                throw new InvalidOperationException("a turned part is not compared with that of another program");
            for (int i = 0; i < 100 && (_places.Count == 0 || _placesTimer.IsEnabled); i++)
                await Task.Delay(50);
            // Holes only: the other version can leave the same part.
            bool differs = _renderer.TurnedComparison is { } turned ? turned.TooDeep + turned.Left > 0
                : _renderer.StockMap is { } map && _renderer.Comparison?.Compare(map, CompareToleranceMm()) is { } found && found.Gouged + found.Left > 0;
            if (_places.Count == 0 && differs)
                throw new InvalidOperationException("the places out of tolerance are not listed");
            ShowPlace(0);
            await Task.Delay(1000);
            await DrawOver();
            await Save(this, "compare");
            StopComparing();
            (_otherPath, _otherText, _otherRun) = (null, null, null);
        }
        await TryOrigin();
        await File.WriteAllTextAsync(Path.Combine(folder, "tools.txt"), await TryTools());
        TimeSlider.Value = TimeSlider.Maximum * 0.55;
        await Save(SimBar, "time-bar");
        string readout = _readoutText;
        await Save(Status, "status");
        if (_readout.Select(r => r.Part.Tag).OfType<int>().FirstOrDefault(line => line >= 0 && line != _simLine, -1) is var set and >= 0)
        {
            ShowStateLine(set);
            if (_highlightLine != set || _readoutText != readout)
                throw new InvalidOperationException($"a click in the readout did not go to line {set + 1} and keep \"{readout}\"");
        }
        if (_toolpath.Moves.Count > 10)
        {
            // The same with places where the tool hits, a sure one and one that is not.
            int middle = _toolpath.Moves.Count / 2;
            _fixtureContacts = [new Contact(middle, 0, 1, ToolPart.Cutter), new Contact(middle / 2, 0, 1, ToolPart.Cutter, [default, default])];
            ShowContacts();
            await Save(SimBar, "time-bar-hits");
            await Save(InfoPanel, "panel-hits");
            // An error and a warning have to be seen at once, everywhere they are told.
            var (before, page) = (_fixtureMessages, _page);
            var (first, last) = (_toolpath.Moves[middle], _toolpath.Moves[^1]);
            _fixtureMessages = [new Diagnostic(first.Line, DiagnosticSeverity.Error, $"T{first.Tool}: the holder runs into the fixture, {2.5:0.##} mm deep."),
                new Diagnostic(last.Line, DiagnosticSeverity.Warning, $"T{last.Tool}: the holder passes only {0.4:0.0#} mm from the fixture.")];
            ShowMessages();
            ShowPage(PanelPage.Messages);
            await Save(this, "problems");
            _fixtureMessages = before;
            ShowMessages();
            ShowPage(page);
            _fixtureContacts = [];
            ShowContacts();
        }
        MeasureButton.IsChecked = false;
        MeasureButton_Click(this, new RoutedEventArgs());
        _update = null; // its dot on the gear
        ShowUpdate();
        await SaveWindow(folder);
        _settings.InterfaceScale = 1.3;
        ApplyScale();
        await Save(this, "viewer-130");

        async Task Save(Control what, string name)
        {
            await Task.Delay(300);
            what.UpdateLayout();
            if (what.Bounds.Width == 0 || what.Bounds.Height == 0)
                throw new InvalidOperationException($"{name} has no size");
            await File.WriteAllBytesAsync(Path.Combine(folder, name + ".png"), Png(PictureOf(what)));
        }
    }

    /// <summary>
    /// From each program of a folder to the next, as when another document is chosen in Notepad++: at the end of its
    /// simulation, with its last operation chosen. Nothing may still look for the program before. A mistake ends the run (see App).
    /// </summary>
    /// <summary>A click from above on a cell that the program cut goes to a line of the operation that cut it.</summary>
    private async Task TryOrigin()
    {
        if (_finalStock is not { } map || _lastStockRun?.IsOf(_toolpath) != true || _toolpath.IsWireEdm)
            return;
        for (int k = map.Nx * map.Ny / 3; k < map.Nx * map.Ny; k++)
        {
            var (i, j) = (k % map.Nx, k / map.Nx);
            if (map.CutBy(i, j) == 0 || map[i, j] < map.Bottom + 0.1)
                continue;
            var down = new Vec3(0, 0, -1);
            HighlightLine(-1, fromEditor: true);
            ShowOrigin(map, map.Raycast(new Vec3(map.CellX(i), map.CellY(j), map.Top + 10), down)!.Value, down, onSection: false);
            for (int wait = 0; wait < 200 && _highlightLine < 0; wait++)
                await Task.Delay(50);
            int at = _highlightLine;
            if (!_toolpath.Operations.Any(o => o.Number == map.CutBy(i, j) && _toolpath.MovesOnLine(at).Any(m => m >= o.FirstMove && m <= o.LastMove)))
                throw new InvalidOperationException($"a click on the stock went to line {at + 1}, not to operation {map.CutBy(i, j)}");
            return;
        }
    }

    private async Task TrySwitching(string folder)
    {
        var programs = Directory.GetFiles(folder, "*.nc").Order(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (bool playing in new[] { true, false })
        {
            foreach (string program in programs.Concat(programs.AsEnumerable().Reverse()))
            {
                if (playing)
                    JumpTo(_timeline.TotalSeconds);
                else if (_toolpath.Operations.Count > 0)
                    HighlightLine(_toolpath.Operations[^1].StartLine, fromEditor: true);
                await OpenAndWait(program);
            }
        }

        async Task OpenAndWait(string program)
        {
            OpenProgram(program);
            _editorRevision = 1; // as if it came from the editor
            for (int i = 0; i < 100 && _parseCancel is not null; i++)
                await Task.Delay(50);
            await Task.Delay(50);
            if (_path != program || OperationsList.Items.Count != _toolpath.Operations.Count || _currentOperation >= _toolpath.Operations.Count
                || Math.Abs(TimeSlider.Value - (_simActive ? _simTime : 0)) > 1e-3) // the bar as the clock says
                throw new InvalidOperationException($"{Path.GetFileName(program)} is not shown after the program before it");
        }
    }

    /// <summary>
    /// A program with the folder of its CAM program beside it: what is taken over, over settings of the viewer that say something else, what a
    /// comment does to it, and that nothing of it is left at the next program.
    /// </summary>
    private async Task TryCamFolder(string file, string folder)
    {
        void Check(bool good, string what)
        {
            if (!good)
                throw new InvalidOperationException("the CAM folder: " + what + Environment.NewLine + string.Join(Environment.NewLine, AllMessages().Select(m => m.Message)));
        }

        string copy = Path.Combine(folder, Path.GetFileName(file)), beside = Core.Parts.CamJob.Beside(file)!, copied = Path.ChangeExtension(copy, ".sim");
        foreach (string source in Directory.GetFiles(beside, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(copied, Path.GetRelativePath(beside, source));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target, overwrite: true);
        }
        File.Copy(file, copy, overwrite: true);
        string alone = Path.Combine(folder, "alone.nc");
        _settings.StockByFile = new() { [ControlChoice.Key(copy)] = new() { Source = StockSource.Block, Size = [0, 0, -5, 10, 10, 0] }, [ControlChoice.Key(alone)] = new() { Source = StockSource.Block, Size = [0, 0, -5, 10, 10, 0] } };
        OpenProgram(copy);
        await Read();
        Check(Cam is { Part: not null, Stock: not null, Fixtures: > 0 } && _stock == Cam.Stock && ReferenceEquals(_fixture, Cam.Fixture) && ReferenceEquals(_part, Cam.Part), "it is not taken over");
        Check(CompareButton.IsChecked != true && !AllMessages().Any(m => m.Severity != Core.GCode.DiagnosticSeverity.Info), "something is wrong with it");
        Check(Cam!.Tools.All(t => _toolpath.Tools[t.Key].Holder == t.Value.Holder && InCam(t.Key)), "its tools are not used");
        using (var json = System.Text.Json.JsonDocument.Parse("{}"))
        {
            var answer = await RunTool(new RemoteRequest(ViewerTools.Compare, json.RootElement.Clone()));
            Check(!answer.Failed && CompareButton.IsChecked == true, "it is not compared with: " + answer.Text);
            await File.WriteAllTextAsync(Path.Combine(folder, "compare.txt"), answer.Text);
        }
        await Picture(this, "viewer-cam");
        await Picture(InfoPanel, "compare-cam");
        foreach (var step in new[] { SetupStep.Stock, SetupStep.Fixture })
        {
            OpenSetup(step);
            await Reviewed();
            Check(_setup.Draft is { FromCam: true, Source: StockSource.Automatic } && _setup.WriteCheck is { IsChecked: true, IsEnabled: false }, "the page does not say that it is from CAM");
            await Picture(InfoPanel, $"setup-{step.ToString().ToLowerInvariant()}-cam");
        }
        CloseSide();
        OpenCompareMenu(CompareButton);
        await Picture(InMenu(_compareMenu), "menu-compare-cam");
        _compareMenu.Hide();
        OpenShop(ShopPage.Tools, Cam.Tools.Keys.Max());
        await Picture(_shop, "card-tools-cam");
        _shopWindow?.Close();

        // Wider at the front: the jaw there goes along, the one at the back stays.
        OpenSetup(SetupStep.Stock);
        var (own, made) = (Cam.Stock!, Cam.Fixture!.Bounds);
        _setup.Use(_setup.Draft!.WithStock(StockSource.Block, own with { Min = own.Min - new Vec3(0, 14, 0) }));
        await Reviewed();
        Check(_review?.Mesh is { } moved && Math.Abs(moved.Bounds.Min.Y - made.Min.Y + 14) < 1e-6 && Math.Abs(moved.Bounds.Max.Y - made.Max.Y) < 1e-6, "the jaw does not go with the stock");
        Check(!_review!.FixtureNotes.Any(n => n.State == NoteState.Error), "the stock stands in the jaws");
        await Picture(this, "setup-wider-cam");
        CloseSide();

        // Another stock typed in goes into the program, whose comment wins; the rest of the folder stays.
        bool writes = _settings.WriteInProgram;
        _settings.WriteInProgram = false;
        OpenSetup(SetupStep.Stock);
        Check(_setup.Draft is { Source: StockSource.Automatic }, "the stock is not shown as its own");
        _setup.Use(_setup.Draft!.WithStock(StockSource.Block, new StockBox(Cam.Stock!.Min, Cam.Stock.Max + new Vec3(0, 0, 1))));
        ApplySetupPage();
        await Read();
        Check(_toolpath.Settings?.Stock is not null && CamStock is null && _stock?.Max.Z == Cam.Stock.Max.Z + 1, "a stock typed in did not go into the program");
        Check(CompareButton.IsChecked == true && ReferenceEquals(_part, Cam.Part) && CamFixture is not null, "the rest of it is gone after a change");
        // Its fixtures are left out, and brought back, without a word in the settings.
        var kept = KeptFixture;
        OpenSetup(SetupStep.Fixture);
        _setup.Use(_setup.Draft!.Held(null));
        await Reviewed();
        Check(_review?.Mesh is null, "the fixtures are still drawn");
        await Picture(this, "setup-none-cam");
        ApplySetupPage();
        await Read();
        Check(_toolpath.Settings?.NoFixture == true && CamFixture is null && !HasFixture && _fixture is null, "the fixtures were not left out");
        OpenSetup(SetupStep.Fixture);
        Check(_setup.Draft is { FromCam: false, Vise: null }, "the page does not say that nothing holds the part");
        _setup.Use(_setup.Draft!.HeldByCam());
        ApplySetupPage();
        await Read();
        Check(_toolpath.Settings?.NoFixture != true && CamFixture is not null && _fixture is not null, "the fixtures did not come back");
        Check(KeptFixture == kept, "the vise of the viewer was changed");
        _settings.WriteInProgram = writes;

        File.Copy(file, alone, overwrite: true);
        OpenProgram(alone);
        await Read();
        Check(Cam is null && _part is null && CompareButton.IsChecked != true && StockIsManual && _fixture is null, "something of it is left at the next program");

        // What is set without writing it in the program: the vise and a tool that the program describes itself are for this one alone.
        _settings.WriteInProgram = false;
        OpenSetup(SetupStep.Stock);
        _setup.Use(_setup.Draft!.WithStock(StockSource.Block, new StockBox(_toolpath.Bounds.Min, _toolpath.Bounds.Max)));
        ApplySetupPage();
        OpenSetup(SetupStep.Fixture);
        _setup.Use(_setup.Draft! with { Vise = SetupDraft.NewVise(_setup.Draft!.Stock!) });
        ApplySetupPage();
        var (number, said) = _toolpath.SaidTools.First();
        UseTool(new ToolDefinition(number, ToolShape.Ball, said.Diameter + 2), number);
        await Read();
        Check(StockIsManual && Clamping.Vise is not null && _toolpath.Tools[number].Diameter == said.Diameter + 2 && InFileTools(number) && _toolTable.Tools.Count == 0, "the stock, the vise or the tool of this program was not taken");
        string next = Path.Combine(folder, "next.nc");
        File.Copy(alone, next, overwrite: true);
        OpenProgram(next);
        await Read();
        Check(!StockIsManual && !HasFixture && _toolpath.Tools[number].Diameter == said.Diameter, "the next program has the stock, the vise or the tool of the one before");
        OpenProgram(alone);
        await Read();
        Check(StockIsManual && HasFixture && _toolpath.Tools[number].Diameter == said.Diameter + 2, "the program has lost its stock, its vise or its tool");

        // Nothing of it stands in the program, and a template takes it from the screen; the next program only names the template.
        const string Screen = "From the screen";
        OpenSetup(SetupStep.Template);
        _templates.OpenSave(Screen);
        await Picture(_setup, "templates-screen");
        Check(_templates.Press(), "the setup on the screen cannot be saved as a template");
        await Picture(_setup, "templates-saved");
        string saved = SettingsTemplates.Read(Screen) ?? "";
        Check(saved.Contains("CUTSIGHT STOCK") && saved.Contains("CUTSIGHT VISE") && !saved.Contains("CUTSIGHT T"), "the template does not have what is on the screen");
        var (block, vise) = (_stock, Clamping.Vise);
        OpenProgram(next);
        await Read();
        OpenSetup(SetupStep.Template);
        _templates.OpenImport(Screen, onlyName: true);
        await Picture(_setup, "templates-name");
        Check(_templates.Press(), "the name of a template cannot be put into the program");
        await Read();
        Check(_toolpath.Settings is { StockFromTemplate: true, FixtureFromTemplate: true } && _stock is { } same && block is { } first && (same.Max - first.Max).Length < 0.01
            && Clamping.Vise?.Width == vise?.Width && _toolpath.Tools[number].Diameter == said.Diameter, "the program did not take its setup from the template it names");
        // The template is changed, and the program that names it follows.
        OpenSetup(SetupStep.Template);
        _templates.OpenEdit(Screen);
        string wide = SettingsComments.Of(saved).First(s => s.Key == SettingsComments.Vise).Text;
        _templates.Type(SettingsComments.Vise, "VISE what");
        await Picture(_setup, "templates-edit");
        Check(!_templates.Press(), "a template can be saved with a vise that cannot be read");
        _templates.Type("VISE what", System.Text.RegularExpressions.Regex.Replace(wide, @" W[\d.]+", " W77"));
        Check(_templates.Press(), "a template cannot be changed");
        await Read();
        Check(Clamping.Vise?.Width == 77 && _setup.Draft?.Vise?.Width == 77, "the program does not follow the template that it names");
        // All its values in the place of the name.
        _templates.OpenImport(Screen, onlyName: false);
        await Picture(_setup, "templates-values");
        Check(_templates.Press(), "the values of a template cannot be put into the program");
        await Read();
        Check(_text!.Contains("CUTSIGHT VISE") && !_text.Contains("CUTSIGHT TEMPLATE") && Clamping.Vise?.Width == 77, "the values of the template are not in the place of its name");
        OpenSetup(SetupStep.Template);
        _templates.OpenImport(Screen, onlyName: true);
        await Picture(_setup, "templates-wins");
        CloseSide();
        File.Copy(alone, next, overwrite: true);
        OpenProgram(next);
        WriteSettings([SettingsComments.ForTemplate(Screen)!.Value], SettingsComments.FromTemplate);
        await Read();
        OpenSetup(SetupStep.Fixture);
        _setup.Use(_setup.Draft!.Held(null));
        ApplySetupPage();
        await Read();
        Check(!HasFixture && _toolpath.Settings is { NoFixture: true, StockFromTemplate: true }, "the vise of the template was not left out");
        SettingsTemplates.Delete(Screen);
        OpenProgram(alone);
        await Read();
        _toolTable.RemoveForFile(alone, number);
        _settings.WriteInProgram = writes;

        async Task Read()
        {
            await Task.Delay(200);
            for (int i = 0; i < 100 && (_parseCancel is not null || StockIsPending); i++)
                await Task.Delay(100);
        }

        async Task Picture(Control what, string name)
        {
            await Task.Delay(300);
            what.UpdateLayout();
            await File.WriteAllBytesAsync(Path.Combine(folder, name + ".png"), Png(PictureOf(what)));
        }
    }

    /// <summary>The stock of a program written as a STEP file, while the window stays usable.</summary>
    private async Task TryStockFile(string file, string folder)
    {
        void Check(bool good, string what)
        {
            if (!good)
                throw new InvalidOperationException("the export of the stock: " + what);
        }

        OpenProgram(file);
        for (int i = 0; i < 100 && (_parseCancel is not null || StockIsPending); i++)
            await Task.Delay(100);
        Check(StockFileItem.IsEnabled && _stock is not null, "it cannot be asked for");
        string path = Path.Combine(folder, Path.GetFileNameWithoutExtension(file) + "-stock.step");
        var writing = ExportStock(path, Core.Export.StockFormat.Step, "STEP", "part", StockOfNow(_stock!));
        Check(StockFileBusy.IsVisible && !StockFileItem.IsEnabled, "nothing says that it is being written");
        await Task.Delay(700);
        await File.WriteAllBytesAsync(Path.Combine(folder, "export-stock-busy.png"), Png(PictureOf(this)));
        await writing;
        Check(File.Exists(path) && !StockFileBusy.IsVisible && StockFileItem.IsEnabled, "it is not written: " + SelectionStatus.Text);
        await File.WriteAllBytesAsync(Path.Combine(folder, "export-stock-done.png"), Png(PictureOf(this)));
        File.Delete(path);
    }

    /// <summary>A program compared with the STEP file of its part beside it, and that file as the stock and the fixture of the settings.</summary>
    private async Task TryStep(string file, string step, string folder)
    {
        void Check(bool good, string what)
        {
            if (!good)
                throw new InvalidOperationException("the STEP file: " + what);
        }

        Core.Parts.StepFile.Folder = Path.Combine(folder, "step"); // not from an earlier run
        OpenProgram(file);
        await Read();
        var reading = PrepareModel(step);
        Check(ModelBusy.IsVisible, "nothing says that it is being read");
        await Save("model-busy");
        var problems = await reading;
        Check(problems is { Count: 0 } && !ModelBusy.IsVisible, "it is not read whole");
        LoadPart(step, problems!);
        StartComparing();
        for (int i = 0; i < 200 && !CompareFigures.IsVisible; i++)
            await Task.Delay(50);
        for (int i = 0; i < 100 && _placesTimer.IsEnabled; i++)
            await Task.Delay(50);
        Check(_renderer.StockMap is { } map && _renderer.Comparison?.Compare(map, CompareToleranceMm()) is { Gouged: 0, Left: 0, InTolerance: > 0 }, "the program does not make its part: " + CompareGouge.Text + " " + CompareLeft.Text);
        await Save("compare-step");

        // Another program has a comparison of its own; this one is there again when its program is.
        string other = Path.Combine(folder, "other.nc");
        File.Copy(file, other, overwrite: true);
        OpenProgram(other);
        await Read();
        Check(CompareButton.IsChecked != true && _part is null && _side != SidePageKind.Compare && _renderer.Comparison is null, "the next program is compared with it too");
        await Save("compare-other-program");
        CompareWithProgram(file);
        for (int i = 0; i < 200 && _otherPart is null; i++)
            await Task.Delay(50);
        OpenProgram(file);
        await Read();
        Check(CompareButton.IsChecked == true && _part is not null && _otherPath is null && _side == SidePageKind.Compare && _renderer.Comparison is not null && CompareTitle.Text!.Contains(".step", StringComparison.Ordinal),
            "it is not compared again when its program is shown again");
        OpenProgram(other);
        await Read();
        Check(CompareButton.IsChecked == true && _part is null && SamePath(_otherPath, file), "the other program lost its comparison");
        StopComparing();
        OpenProgram(file);
        await Read();
        StopComparing();

        // Not read yet, as after a start with it in the settings: it comes by itself.
        Core.Parts.StepFile.Folder = Path.Combine(folder, "step-again");
        string alone = Path.Combine(folder, "step.nc");
        await File.WriteAllTextAsync(alone, string.Join('\n', (await File.ReadAllLinesAsync(file)).Where(l => !l.Contains("CUTSIGHT STOCK", StringComparison.Ordinal))));
        OpenProgram(alone);
        await Read();
        KeepStockOfFile(new() { Source = StockSource.Mesh, Model = step });
        RecomputeStock();
        for (int i = 0; i < 200 && (_modelsRead.Count > 0 || StockIsPending || _stock is not { Shape: StockShape.Mesh }); i++)
            await Task.Delay(50);
        Check(_stock is { Shape: StockShape.Mesh }, "it is not taken as the stock");
        KeepStockOfFile(null);

        async Task Read()
        {
            await Task.Delay(200);
            for (int i = 0; i < 100 && (_parseCancel is not null || StockIsPending); i++)
                await Task.Delay(100);
        }

        async Task Save(string name)
        {
            await Task.Delay(300);
            UpdateLayout();
            await File.WriteAllBytesAsync(Path.Combine(folder, name + ".png"), Png(PictureOf(this)));
        }
    }

    /// <summary>
    /// Two spindles of a lathe: while it plays the chucks that hold the part are drawn, the readout is that of the program on both sides, and the
    /// chuck of the second spindle is in the setup.
    /// </summary>
    private async Task TrySecondSpindle(string file, string folder)
    {
        MeasureButton.IsChecked = false;
        MeasureButton_Click(this, new RoutedEventArgs());
        OpenProgram(file);
        await Task.Delay(300);
        for (int i = 0; i < 200 && (_parseCancel is not null || StockIsPending || (_fixture is not null && _fixtureHits is null)); i++)
            await Task.Delay(100);
        void Check(bool good, string what)
        {
            if (!good)
                throw new InvalidOperationException("two spindles: " + what + Environment.NewLine + string.Join(Environment.NewLine, AllMessages().Select(m => m.Message)));
        }

        Check(_turnedRun is { Collisions.Count: 0 } && _fixtureHits is { Count: 0 }, "something is hit");
        Check(!AllMessages().Any(m => m.Severity != Core.GCode.DiagnosticSeverity.Info), "there are warnings");
        var all = _fixture!.Bounds;
        // The finished part, in the second chuck alone.
        bool Finished() => _renderer.Fixture is null && _renderer.SecondFixture!.Bounds is var held && held.Min.Z > -50 && held.Max.Z == all.Max.Z && _renderer is { Places: (0, 0, 0), Rest: null };
        Check(Finished(), "the finished part is not in the second chuck alone");
        int first = _toolpath.Moves.ToList().FindIndex(m => !m.IsRapid), second = _toolpath.Moves.ToList().FindIndex(m => m.Second is not null && !m.IsRapid && m.End.Z != m.Start.Z);
        JumpTo(_timeline.StartOf(first));
        Check(_renderer.SecondFixture is null && _renderer.Fixture!.Bounds is var main && main.Max.Z < -50 && main.Min.Z == all.Min.Z, "the second chuck is there from the start");
        // It goes away with the part, while the tool stands and the main chuck keeps the rest of the bar.
        int away = _toolpath.Moves.ToList().FindIndex(first, m => m is { Slides: > 0, Carried: false } && _toolpath.StageAt(m.Index) is { Taken: true });
        double half = (_timeline.StartOf(away) + _timeline.StartOf(away + 1)) / 2;
        JumpTo(half);
        Check(_renderer is { Fixture: not null, SecondFixture: not null, Rest: not null, Turned: not null } && _renderer.Places is { Main: 0, Second: > 50 and < 70 } places && places.Part == places.Second, "the part does not go with the second chuck: " + _renderer.Places);
        await Task.Delay(300);
        await File.WriteAllBytesAsync(Path.Combine(folder, "viewer-second-spindle-away.png"), Png(PictureOf(this)));
        JumpTo(_timeline.StartOf(second + 1) - 1e-6);
        Check(_renderer.SecondFixture is not null && _renderer.Places is { Main: < -300, Second: 0, Part: 0 }, "the main chuck is still at the part: " + _renderer.Places);
        Check(_readoutText.Contains("G01", StringComparison.Ordinal) && _readoutText.Contains("-14.8", StringComparison.Ordinal) && _readoutText.Contains(T("second spindle"), StringComparison.Ordinal), "the readout is " + _readoutText);
        await Task.Delay(300); // the texts are laid out first
        await File.WriteAllBytesAsync(Path.Combine(folder, "viewer-second-spindle.png"), Png(PictureOf(this)));
        StopSimulation();
        Check(Finished(), "the main chuck is beside the finished part");

        OpenSetup(SetupStep.Fixture);
        _setup.Use(_setup.Draft! with { SecondChuck = _setup.Draft!.SecondChuck! with { Face = -62 } });
        await Reviewed();
        var note = _review!.FixtureNotes.FirstOrDefault(n => n.State == NoteState.Error);
        await Task.Delay(300);
        await File.WriteAllBytesAsync(Path.Combine(folder, "setup-second-spindle-hit.png"), Png(PictureOf(this)));
        Check(note?.Repair is not null, "nothing runs into the second chuck");
        Check(note!.Repair!.Find(default) is { } found, "no place is found for the second chuck");
        _setup.Use(note.Repair.Find(default)!);
        await Reviewed();
        await Task.Delay(300);
        await File.WriteAllBytesAsync(Path.Combine(folder, "setup-second-spindle.png"), Png(PictureOf(this)));
        Check(_review!.FixtureNotes.All(n => n.State != NoteState.Error), "the chuck is still in the way");
        CloseSide();
    }

    /// <summary>Driven tools of a lathe: the readout has C while one works, and a hole and the width of a slot are measured on the part.</summary>
    private async Task TryDriven(string file, string folder)
    {
        OpenProgram(file);
        await Task.Delay(300);
        for (int i = 0; i < 200 && (_parseCancel is not null || StockIsPending); i++)
            await Task.Delay(100);
        void Check(bool good, string what)
        {
            if (!good)
                throw new InvalidOperationException("driven tools: " + what + Environment.NewLine + string.Join(Environment.NewLine, AllMessages().Select(m => m.Message)));
        }

        Check(_turnedRun is { Collisions.Count: 0, Result.Milled: not null }, "nothing is milled, or something is hit");
        Check(!AllMessages().Any(m => m.Severity != Core.GCode.DiagnosticSeverity.Info), "there are warnings");
        int slot = _toolpath.Moves.ToList().FindLastIndex(m => m.Driven is { Radial: true } d && d.StartC != d.EndC && !m.IsRapid);
        JumpTo(_timeline.StartOf(slot));
        Check(_readoutText.Contains(" C", StringComparison.Ordinal) && _renderer.Turned?.Milled is not null, "the readout is " + _readoutText);
        await Task.Delay(300); // the texts are laid out first
        await File.WriteAllBytesAsync(Path.Combine(folder, "viewer-driven.png"), Png(PictureOf(this)));

        JumpTo(_timeline.TotalSeconds);
        MeasureButton.IsChecked = true;
        MeasureButton_Click(this, new RoutedEventArgs());
        var picks = new TurnedPicks(_renderer.Turned!, _toolpath);
        PathPick Pick(Vec3 from, Vec3 way) => picks.Milled(TurnedSurface.Raycast(_renderer.Turned!, from, way, false)!.Value) ?? throw new InvalidOperationException("driven tools: nothing to measure at " + from);
        foreach (var (name, taken) in new[] { ("hole", new[] { Pick(new Vec3(27, 0, 20), new Vec3(0, 0, -1)) }), ("keyway", new[] { 1, -1 }.Select(side =>
            Pick(Lathe.Turned(new Vec3(33, 0, -24), 30), Lathe.Turned(new Vec3(0, side, 0), 30))).ToArray()) })
        {
            _stockPicks.Clear();
            _stockPicks.AddRange(taken.Select(p => new PartPick(TurnedPicks.Name(p).Local, p.Position) { Turned = p }));
            UpdateTurnedMeasure();
            await Task.Delay(300);
            await File.WriteAllBytesAsync(Path.Combine(folder, $"panel-measure-{name}.png"), Png(PictureOf(InfoPanel)));
        }
        Check(MeasureText.Text!.Contains(L(8), StringComparison.Ordinal), "the keyway is not 8 wide: " + MeasureText.Text);
        MeasureButton.IsChecked = false;
        MeasureButton_Click(this, new RoutedEventArgs());

        // Against a version of itself with a keyway that is 1 mm higher.
        CompareWithProgram(file, _text!.Replace("C150.\nG1 X62.", "C150.\nG1 X64.").Replace("C150.\r\nG1 X62.", "C150.\r\nG1 X64."), "another version");
        for (int i = 0; i < 200 && _renderer.TurnedComparison is null; i++)
            await Task.Delay(50);
        Check(_renderer.TurnedComparison is { Patches: not null, Left: 0, Deepest: > 0.9 and < 1.2 }, "a keyway that is deeper is not found: " + CompareGouge.Text + " " + CompareLeft.Text);
        for (int i = 0; i < 100 && (_places.Count == 0 || _placesTimer.IsEnabled); i++)
            await Task.Delay(50);
        Check(_places is [{ C: not null, Off: < -0.9 }, ..], "the keyway is not listed");
        ShowPlace(0);
        await Task.Delay(300);
        await DrawOver();
        await File.WriteAllBytesAsync(Path.Combine(folder, "compare-driven.png"), Png(PictureOf(this)));
        StopComparing();
        (_otherPath, _otherText, _otherRun) = (null, null, null);
    }

    /// <summary>Apply in the cards on a copy of the program, without Notepad++: the values go into its file as comments and are read from there.</summary>
    private async Task TryComments(string file, string folder)
    {
        string copy = Path.Combine(folder, "comments.nc");
        File.Copy(file, copy, overwrite: true);
        OpenProgram(copy);
        await Read();
        var (stock, wire) = (_stock ?? throw new InvalidOperationException("there is no stock to write"), _toolpath.IsWireEdm);
        OpenSetup(SetupStep.Stock);
        bool lathe = _toolpath.IsTurning;
        _setup.Use(lathe ? _setup.Draft!.WithStock(StockSource.Round, StockEdit.WithDiameter(stock, 50) with { Bore = 4 })
            : _setup.Draft!.WithStock(StockSource.Block, new StockBox(stock.Min, stock.Max + new Core.Geometry.Vec3(1, 2, 0.5))));
        ApplySetupPage();
        await Read();
        if (_toolpath.Settings?.Stock is null || StockIsManual)
            throw new InvalidOperationException("the stock is not in the program");
        ToggleHelp();
        _help.PutIn(lathe ? "G56 X0 Z-100" : "G54.1 P2 X50");
        await Read();
        if (_toolpath.Settings?.WorkOffsets.ContainsKey(lathe ? 56 : 1002) != true || _side != SidePageKind.Help)
            throw new InvalidOperationException("an example of the help does not go into the program");
        ToggleHelp();
        if (lathe)
        {
            await TryLatheTool(folder, copy, Read);
            await GiveZero(new Core.Geometry.Vec3(1.5, 0, -150));
            if (_toolpath.Settings?.WorkOffsets.GetValueOrDefault(55) is not { X: 1.5, Z: -150 })
                throw new InvalidOperationException("the work offset of a lathe is not in the program");
            return;
        }
        await GiveZero(new Core.Geometry.Vec3(150, 0, 0));
        if (!wire)
        {
            OpenSetup(SetupStep.Fixture);
            _setup.Use(_setup.Draft! with { Vise = new Vise(false, stock.Min.Z + 5, 60, 25) });
            ApplySetupPage();
            await Read();
            if (OperationsList.Items.Count > 0)
            {
                OperationEdit_Click(new Button { Tag = OperationsList.Items[0] }, new RoutedEventArgs());
                await Task.Delay(500);
                ToolCard.StickOutBox.Text = "55";
                await File.WriteAllBytesAsync(Path.Combine(folder, "card-tool.png"), Png(PictureOf(_shop)));
                ToolCard.Use_Click(this, new RoutedEventArgs());
                await Read();
            }
        }
        WriteAllItem_Click(this, new RoutedEventArgs());
        await Read();
        string text = await File.ReadAllTextAsync(copy);
        foreach (string setting in wire ? new[] { "STOCK", "G55" } : ["STOCK", "G55", "VISE", "SO55"])
        {
            if (!text.Contains(setting, StringComparison.Ordinal))
                throw new InvalidOperationException($"{setting} is not in the program");
        }
        await File.WriteAllBytesAsync(Path.Combine(folder, "viewer-comments.png"), Png(PictureOf(this)));

        async Task GiveZero(Core.Geometry.Vec3 at)
        {
            OpenSetup(SetupStep.Zero);
            _setup.Offsets[55] = at;
            _setup.Refresh();
            ApplySetupPage();
            await Read();
        }

        async Task Read()
        {
            await Task.Delay(200);
            for (int i = 0; i < 100 && (_parseCancel is not null || StockIsPending); i++)
                await Task.Delay(100);
        }
    }

    /// <summary>The pages that change only what is seen: the section, the display, the templates.</summary>
    private async Task TrySide(string folder, Func<Control, string, Task> save)
    {
        static void Check(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException("the pages on the right: " + what);
        }

        if (!_toolpath.IsTurning)
        {
            SectionButton.IsChecked = true;
            Section_Click(this, new RoutedEventArgs());
            Check(_side == SidePageKind.Section && SectionLevel is not null, "the section has no page");
            StopSimulation();
            MoveSection(1, null, false);
            Fit(FitTarget.Stock);
            await DrawOver();
            await save(this, "section");
            Check(_handles.Count == 1, "the section has no arrow in the view");
            var arrow = _handles[0];
            arrow.Pull(arrow.Start + 1);
            Check(SectionLevel == arrow.Start + 1, "its arrow does not move the section");
            CloseSide();
            Check(SectionButton.IsChecked == true, "the section goes when its page is closed");
            SectionButton.IsChecked = false;
            Section_Click(this, new RoutedEventArgs());
        }
        Display_Click(this, new RoutedEventArgs());
        await save(this, "display");
        var all = DisplayNow();
        UseDisplay(all with { Cuts = false, Rapids = false, Grid = !all.Grid });
        Check(!_renderer.ShowCuts && !_renderer.ShowRapids && _renderer.ShowGrid != all.Grid, "the display does not follow its page");
        UseDisplay(all);
        CloseSide();
        OpenSetup(SetupStep.Template);
        await save(InfoPanel, "templates");
        CloseSide();
        ToggleHelp();
        Check(_side == SidePageKind.Help && HelpButton.IsChecked == true, "the help does not open");
        await save(InfoPanel, "help");
        foreach (var kind in Enum.GetValues<SettingsKind>().Where(k => (k == SettingsKind.Wire) == _toolpath.IsWireEdm || k is SettingsKind.Stock or SettingsKind.Machine))
        {
            _help.Go(kind);
            await save(InfoPanel, "help-" + kind.ToString().ToLowerInvariant());
        }
        _help.ShowMore(written: true);
        await save(InfoPanel, "help-written");
        _help.ShowMore(written: false);
        await save(InfoPanel, "help-keys");
        _help.GoBack();
        Check(_side == SidePageKind.Help, "a chapter of the help does not go back to its first page");
        await save(this, "help-window");
        _help.GoBack();
        Check(_side == SidePageKind.None && HelpButton.IsChecked != true, "the help does not close");
    }

    /// <summary>
    /// The card of the tools with every tool that it offers: each is read, drawn and written as the same text. One is saved by name, found again and
    /// taken out, and one of another kind cannot be used in this program.
    /// </summary>
    private async Task TryToolCard(Func<Control, string, Task> save)
    {
        static void Check(bool good, string what)
        {
            if (!good)
                throw new InvalidOperationException("the tools: " + what);
        }

        var program = SavedTool.UseOf(_toolpath);
        ToolsButton_Click(this, new RoutedEventArgs());
        Check(_shopWindow is not null && ToolsButton.IsChecked == true, "their window is not open");
        await Task.Delay(300);
        await save(_shop, "card-tools");
        foreach (var (use, radio) in new[] { (ToolUse.Milling, ToolCard.MillRadio), (ToolUse.Turning, ToolCard.TurnRadio), (ToolUse.Wire, ToolCard.WireRadio) })
        {
            radio.IsChecked = true;
            ToolCard.Use_Chosen(radio, new RoutedEventArgs());
            foreach (var item in ToolCard.ToolList.Items.OfType<ToolCard.Item>().Where(i => i is { IsTool: true, InProgram: null }).ToList())
            {
                ToolCard.ToolList.SelectedItem = item;
                Check(ToolCard.CodeBox.Written().Length > 0 && ToolCard.Drawing.Children.Count > 0, $"{item.Text} is not shown");
                Check(ToolCard.UseButton.IsEnabled == SavedTool.Fits(item.Tool!, use, program), $"{item.Text} in a program for {program}");
                string text = ToolCard.CodeBox.Written();
                ToolCard.CodeBox.Text = "";
                ToolCard.CodeBox.Text = text;
                Check(ToolCard.CodeBox.Text == text && !ToolCard.ErrorText.IsVisible, $"{text} is not read again");
            }
            if (program == ToolUse.Turning && use == ToolUse.Turning)
            {
                foreach (var (name, text) in new[] { ("bar", "DCMT11T304 A20S-SDUCR11 SO60"), ("facing", "CNMG120408 PCKNR2525M12"), ("groove", "GROOVE W3 R0.2 SH20 SO15"), ("thread", "THREAD 60DEG SH20"), ("drill", "D8.5 DRILL"), ("driven", "D8 FL19 SO30 RADIAL") })
                {
                    ToolCard.CodeBox.Text = text;
                    await save(_shop, "card-tools-" + name);
                }
            }
            else if (program == ToolUse.Milling && use == ToolUse.Milling)
            {
                foreach (var (name, text) in new[] { ("collet", "D10 FL22 SO35 HOLDER BT40-ER32-70"), ("shrink", "D6 FL13 SO30 SH8 HOLDER HSK-A63-SHRINK8-80"), ("arbor", "D50 FL10 HOLDER SK40-ARBOR22-50"), ("steps", "D12 FL26 SO50 HOLDER D27/34 L45 D34 L20 D63 L26") })
                {
                    ToolCard.CodeBox.Text = "";
                    ToolCard.CodeBox.Text = text;
                    Check(ToolCard.HolderBox.IsEffectivelyVisible == (name == "steps") && ToolCard.GaugeBox.IsEffectivelyVisible == (name != "steps"), $"the fields of the holder in {text}");
                    await save(_shop, "card-tools-" + name);
                }
                // A shape of its own: no diameter and no shank to type, and its width follows from what cuts.
                ToolCard.CodeBox.Text = "FORM D8 L10 D8/14 L3 D14 L12 D10 L40 FL10 SO50";
                Check(ToolCard is { FluteBox.IsEffectivelyVisible: true, StickOutBox.IsEffectivelyVisible: true, DiameterBox.IsEffectivelyVisible: false, ShankBox.IsEffectivelyVisible: false, ModelPanel.IsEffectivelyVisible: true, TurnOverButton.IsEffectivelyVisible: false }, "the fields of a custom shape");
                Check(!ToolCard.AbilitiesText.Text!.Contains("14", StringComparison.Ordinal), "what a custom shape cuts: " + ToolCard.AbilitiesText.Text);
                ToolCard.FluteBox.Text = (25 / (_toolpath.InchUnits ? 25.4 : 1)).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
                Check(_toolpath.InchUnits || ToolCard.AbilitiesText.Text.Contains("14", StringComparison.Ordinal), "a longer cut of a custom shape: " + ToolCard.AbilitiesText.Text);
                if (_path is not null && Path.Combine(Path.GetDirectoryName(_path)!, "t-slot-cutter.step") is var cutter && File.Exists(cutter) && File.Exists(Core.Parts.StepFile.Converter))
                {
                    await ReadToolModel(cutter);
                    Check(SavedTool.Read(ToolUse.Milling, ToolCard.CodeBox.Written(), _toolpath.InchUnits) is { Shape: ToolShape.Form } read && Math.Abs(read.Diameter - 25) < 0.05 && Math.Abs(read.FluteLength - 8) < 0.05,
                        "the tool of a model: " + ToolCard.CodeBox.Text + " " + ToolCard.ErrorText.Text);
                    Check(ToolCard.NameBox.Text == "t-slot-cutter" && ToolCard.TurnOverButton.IsEffectivelyVisible, "the name of the model");
                    await save(_shop, "card-tools-model");
                    string text = ToolCard.CodeBox.Written();
                    ToolCard.TurnOver_Click(this, new RoutedEventArgs());
                    Check(ToolCard.CodeBox.Text != text, "turned over");
                    ToolCard.TurnOver_Click(this, new RoutedEventArgs());
                    Check(ToolCard.CodeBox.Text == text, "turned back");
                    ToolCard.Save_Click(this, new RoutedEventArgs());
                    Check(ToolCard.ToolList.SelectedItem is ToolCard.Item { Name: "t-slot-cutter", Tool.Form: not null }, "a custom shape under Your tools");
                    await save(_shop, "card-tools-model-saved");
                    ToolCard.Delete_Click(this, new RoutedEventArgs());
                    await ReadToolModel(Path.Combine(Path.GetDirectoryName(cutter)!, "guide-plate.step"));
                    Check(ToolCard.ErrorText.IsEffectivelyVisible, "a plate is taken as a tool");
                    await save(_shop, "card-tools-model-refused");
                }
                // Through all tapers and kinds by the lists, with a shank that must go in.
                ToolCard.CodeBox.Text = "D10 FL22 SO35 SH12";
                for (int i = 2; i < ToolCard.TaperList.Items.Count; i++)
                {
                    ToolCard.TaperList.SelectedIndex = i;
                    for (int k = 0; k < ToolCard.KindList.Items.Count; k++)
                    {
                        ToolCard.KindList.SelectedIndex = k;
                        Check(ToolCard.CodeBox.Text.Contains($"HOLDER {ToolCard.TaperList.SelectedItem}-", StringComparison.Ordinal) && !ToolCard.ErrorText.IsEffectivelyVisible
                            && SavedTool.Read(ToolUse.Milling, ToolCard.CodeBox.Written(), _toolpath.InchUnits) is { ShankDoesNotFit: false, Holder.Standard: not null }, $"holder {i}, {k}: {ToolCard.CodeBox.Text}");
                    }
                }
                ToolCard.GaugeBox.Text = "1";
                Check(ToolCard.ErrorText.IsEffectivelyVisible, "a holder shorter than its flange");
                ToolCard.GaugeBox.Text = "200";
                Check(ToolCard.CodeBox.Text.EndsWith("-200", StringComparison.Ordinal) && !ToolCard.ErrorText.IsEffectivelyVisible, "the length of a holder");
                ToolCard.TaperList.SelectedIndex = 1;
                Check(ToolCard.HolderBox.IsEffectivelyVisible && ToolCard.HolderBox.Text!.Length > 0, "a holder made into steps");
                ToolCard.TaperList.SelectedIndex = 0;
                Check(!ToolCard.CodeBox.Text.Contains("HOLDER", StringComparison.Ordinal), "a holder taken off");
            }
            else if (use != program)
            {
                await save(_shop, "card-tools-other-" + use.ToString().ToLowerInvariant());
            }
        }
        int before = ToolCard.ToolList.Items.Count;
        ToolCard.NameBox.Text = "Wire of the shop";
        ToolCard.WireBox.Text = "0.33";
        ToolCard.Save_Click(this, new RoutedEventArgs());
        Check(ToolCard.ToolList.SelectedItem is ToolCard.Item { Name: "Wire of the shop" } && ToolLibrary.Load().Any(t => t.Text.StartsWith("D0.33", StringComparison.Ordinal) || t.Inch), "the saved one is not in the list");
        await save(_shop, "card-tools-saved");
        ToolCard.Delete_Click(this, new RoutedEventArgs());
        Check(ToolCard.ToolList.Items.Count == before && ToolLibrary.Load().Count == 0, "the deleted one is still there");
    }

    /// <summary>The machines of each kind and the setup, on their pages of the same window: every template is used once, and what is typed stays when the program is read again.</summary>
    private async Task TryMachines(Func<Control, string, Task> save)
    {
        static void Check(bool good, string what)
        {
            if (!good)
                throw new InvalidOperationException("the machines: " + what);
        }

        var program = SavedTool.UseOf(_toolpath);
        bool writes = _settings.WriteInProgram;
        _settings.WriteInProgram = false; // this is the program itself, not a copy
        MachinesButton_Click(this, new RoutedEventArgs());
        Check(_shop.Page == ShopPage.Machines && MachinesButton.IsChecked == true && ToolsButton.IsChecked != true, "their page is not open");
        await save(_shop, "card-machines");
        foreach (var use in new[] { ToolUse.Milling, ToolUse.Turning, ToolUse.Wire })
        {
            foreach (var template in Core.Machines.MachineTemplates.All.Where(m => m.Use == use).Take(3))
            {
                UseMachine(use, template.Name);
                ShowMachines(use);
                Check(MachineCard.NameBox.Text == template.Name, $"{template.Name} is not shown");
                MachineCard.Use_Click(this, new RoutedEventArgs());
                Check(Chosen(use) == template && _settings.Machines is null or [], $"{template.Name} is not the same after its card");
                await Wait();
            }
            if (use == program)
                Check(_toolpath.Machine?.Use == use, "the program is not checked against its machine");
            ShowMachines(use);
            await save(_shop, "card-machines-" + use.ToString().ToLowerInvariant());
        }
        ShowMachines(program);
        MachineCard.NameBox.Text = "Machine of the shop";
        Reload();
        await Wait();
        Check(MachineCard.NameBox.Text == "Machine of the shop", "a name that was typed is gone when the program is read again");
        MachineCard.Use_Click(this, new RoutedEventArgs());
        await Wait();
        Check(_settings.Machines is [{ Name: "Machine of the shop" }] && _toolpath.Machine?.Name == "Machine of the shop", "a machine is not saved by its name");
        await save(_shop, "card-machines-saved");
        MachineCard.Delete_Click(this, new RoutedEventArgs());
        await Wait();
        Check(_settings.Machines is null or [] && _toolpath.Machine is null, "the deleted one is still there");
        OpenShop(ShopPage.Setup);
        await save(_shop, "card-machine");
        MachinesButton_Click(this, new RoutedEventArgs()); // the page of this button is open: it closes the window
        Check(_shopWindow is null && MachinesButton.IsChecked != true, "the window does not close");
        _settings.WriteInProgram = writes;

        async Task Wait()
        {
            await Task.Delay(100);
            for (int i = 0; i < 100 && _parseCancel is not null; i++)
                await Task.Delay(50);
        }
    }

    /// <summary>The checks of the setup page have come.</summary>
    private async Task Reviewed()
    {
        for (int i = 0; i < 200 && SetupIsOpen && (_review is null || _review.Draft != _setup.Draft); i++)
            await Task.Delay(50);
        await DrawOver();
    }

    /// <summary>Nothing is drawn in the 3D view here, but the arrows, the sizes and the marks stand over it.</summary>
    private async Task DrawOver()
    {
        await Task.Delay(50);
        FitPending((float)(ViewHost.Bounds.Width / Math.Max(1, ViewHost.Bounds.Height)));
        var (vp, w, h) = Screen();
        DrawHandles(vp, w, h);
        await Task.Delay(50); // the layer is drawn with the next pass
    }

    /// <summary>Every step of the setup page, with what can be chosen in it; and an arrow that is pulled.</summary>
    private async Task TrySetup(string folder)
    {
        bool lathe = _toolpath.IsTurning, wire = _toolpath.IsWireEdm;
        async Task Save(string name, bool whole = false)
        {
            await Reviewed();
            await Task.Delay(50);
            await File.WriteAllBytesAsync(Path.Combine(folder, $"setup-{name}.png"), Png(PictureOf(whole ? this : InfoPanel)));
        }
        static void Check(bool right, string wrong)
        {
            if (!right)
                throw new InvalidOperationException("setup page: " + wrong);
        }

        var before = (_stock, _text);
        OpenSetup(SetupStep.Stock);
        Check(SetupIsOpen && SideHost.IsVisible && StockSetupButton.IsChecked == true, "it does not open");
        if (_setup.Draft is not { Stock: { } stock })
        {
            CloseSide();
            return;
        }
        await Save("stock-automatic");
        _setup.Use(_setup.Draft.WithStock(lathe ? StockSource.Round : StockSource.Block, lathe ? stock : StockEdit.AsBlock(stock)));
        await Save("stock", whole: true);

        // An arrow pulled by 20 pixels: the face goes along, and the others stay.
        var (handle, at, way, pixels) = _handlePlaces.First(p => p.Handle.Axis == 0);
        Check(TakeHandle(at), "the arrow is not under the mouse");
        PullHandle(at + way * 20);
        _pull = null;
        var pulled = _setup.Draft.Stock!;
        Check(Math.Abs(pulled.Max.X - stock.Max.X - 20 / pixels) < 0.6 && pulled.Max.Z == stock.Max.Z, $"the arrow of {handle.Id} pulled the face to {pulled.Max.X} from {stock.Max.X}");

        if (!lathe)
        {
            _setup.Use(_setup.Draft.WithStock(StockSource.Round, stock.AsCylinder()));
            await Save("stock-round", whole: true);
            if (_toolpath.TurnedTable is { } table)
            {
                _setup.Use(_setup.Draft.WithStock(StockSource.Round, stock.AsLyingBar(table)));
                await Save("stock-bar", whole: true);
            }
            _setup.Use(_setup.Draft.WithStock(StockSource.Block, StockEdit.AsBlock(stock)));
        }
        if (!wire)
        {
            _setup.Show(SetupStep.Fixture);
            await Save("fixture-none");
            _setup.Use(lathe ? _setup.Draft with { Chuck = SetupDraft.NewChuck(stock), Tailstock = SetupDraft.NewTailstock() } : _setup.Draft with { Vise = SetupDraft.NewVise(stock) });
            await Save(lathe ? "chuck" : "vise", whole: true);
            if (_review?.FixtureNotes.FirstOrDefault(n => n.Repair is not null)?.Repair is { } repair && repair.Find(default) is { } found)
            {
                _setup.Use(found);
                await Save("repaired");
            }
        }
        if (_toolpath.TurnedTable is not null)
        {
            // The bar in the chuck of the table, kept for this program alone.
            _setup.Use(_setup.Draft.WithStock(StockSource.Round, stock.AsLyingBar(_toolpath.TurnedTable)));
            _setup.Use(_setup.Draft.HeldBy(SetupDraft.NewTableChuck(_setup.Draft.Stock!, _toolpath)));
            await Save("table-chuck", whole: true);
            Check(_review is { Mesh: not null } && _review.Draft.Chuck is { AlongX: true }, "the chuck of the table is not checked");
            if (_review?.FixtureNotes.FirstOrDefault(n => n.Repair is not null)?.Repair is { } pull && pull.Find(default) is { } free)
            {
                _setup.Use(free);
                await Save("table-chuck-repaired", whole: true);
                Check(_review.FixtureNotes.All(n => n.State != NoteState.Error), "the chuck is still in the way");
            }
            _setup.Use(_setup.Draft.Held(null).WithStock(StockSource.Block, StockEdit.AsBlock(stock)));
        }
        if (!lathe && !wire)
        {
            _setup.Use((_setup.Draft with { Vise = null }).WithClamps(ClampSide.Left, ClampSide.Right));
            _setup.Choose(1);
            await Save("clamps", whole: true);
        }
        _setup.Show(SetupStep.Zero);
        _setup.Offsets[54] = new Core.Geometry.Vec3(-320, lathe ? 0 : -210, -415);
        _setup.Offsets[55] = new Core.Geometry.Vec3(-120, lathe ? 0 : -210, -415);
        _setup.Refresh();
        await Save("zero", whole: true);
        CloseSide();
        Check(_stock == before._stock && _text == before._text && !SetupIsOpen && PropertiesPage.IsVisible, "Cancel leaves something behind");
        await Save("closed", whole: true);
    }

    /// <summary>The tool of an operation of a lathe, changed in its card and read again from the program.</summary>
    private async Task TryLatheTool(string folder, string copy, Func<Task> read)
    {
        OpenSetup(SetupStep.Fixture);
        _setup.Use(_setup.Draft! with { Chuck = new Chuck(160, -90, 30, 110), Tailstock = SetupDraft.NewTailstock() });
        await Reviewed();
        await File.WriteAllBytesAsync(Path.Combine(folder, "setup-chuck-comments.png"), Png(PictureOf(InfoPanel)));
        ApplySetupPage();
        await read();
        OperationEdit_Click(new Button { Tag = OperationsList.Items[0] }, new RoutedEventArgs());
        await Task.Delay(500);
        ToolCard.CodeBox.Text = "DNMG150608 DDJNR2525M15";
        await File.WriteAllBytesAsync(Path.Combine(folder, "card-tool.png"), Png(PictureOf(_shop)));
        ToolCard.Use_Click(this, new RoutedEventArgs());
        await read();
        string text = await File.ReadAllTextAsync(copy);
        foreach (string setting in new[] { "STOCK D50 B4", "DNMG150608 DDJNR2525M15", "CHUCK D160 Z-90", "TAILSTOCK D60" })
        {
            if (!text.Contains(setting, StringComparison.Ordinal))
                throw new InvalidOperationException($"{setting} is not in the program");
        }
        await File.WriteAllBytesAsync(Path.Combine(folder, "viewer-comments.png"), Png(PictureOf(this)));
    }

    /// <summary>
    /// The whole window during the simulation, twice as large and clear where the 3D view is: the pictures of the window in
    /// the README and in the guide are made from it, with the 3D view behind it.
    /// </summary>
    private async Task SaveWindow(string folder)
    {
        var window = (Window)TopLevel.GetTopLevel(this)!;
        var (width, height, background, view) = (window.Width, window.Height, Background, ViewHost.Background);
        window.Width += 1240 - Bounds.Width;
        window.Height += 760 - Bounds.Height;
        TimeSlider.Value = TimeSlider.Maximum * 0.64;
        using (var direction = System.Text.Json.JsonDocument.Parse("""{"turn":-60,"tilt":42}"""))
            await RunTool(new RemoteRequest(ViewerTools.Show, direction.RootElement.Clone()));
        Background = ViewHost.Background = Brushes.Transparent;
        await Task.Delay(1500);
        await DrawOver();
        UpdateLayout();
        await File.WriteAllBytesAsync(Path.Combine(folder, "window.png"), Png(PictureOf(this, 2, clear: true)));
        (window.Width, window.Height, Background, ViewHost.Background) = (width, height, background, view);
        await Task.Delay(300);
    }

    /// <summary>What the tools for AI programs answer about this program; they have no 3D view here to take a picture of.</summary>
    private async Task<string> TryTools()
    {
        int line = _toolpath.Moves[_toolpath.Moves.Count / 2].Line + 1;
        var answers = new System.Text.StringBuilder();
        foreach (var (tool, arguments) in new[]
        {
            (ViewerTools.Status, "{}"), (ViewerTools.Messages, """{"least":"warning"}"""), (ViewerTools.Operations, "{}"),
            (ViewerTools.Lines, """{"first":1,"last":5}"""), (ViewerTools.Simulate, $$"""{"line":{{line}}}"""),
            (ViewerTools.Simulate, """{"to":"previous"}"""), (ViewerTools.Show, """{"view":"left","stock":true}"""), (ViewerTools.Simulate, """{"to":"off"}"""),
        })
        {
            using var json = System.Text.Json.JsonDocument.Parse(arguments);
            var answer = await RunTool(new RemoteRequest(tool, json.RootElement.Clone()));
            if (answer.Failed)
                throw new InvalidOperationException($"{tool} {arguments}: {answer.Text}");
            answers.Append($"==== {tool} {arguments}\n{answer.Text}\n");
        }
        return answers.ToString();
    }

    /// <summary>What a control shows, without what the graphics card draws in it.</summary>
    private static RenderTargetBitmap PictureOf(Control what, double scale = 1, bool clear = false)
    {
        var size = new PixelSize((int)Math.Ceiling(what.Bounds.Width * scale), (int)Math.Ceiling(what.Bounds.Height * scale));
        var picture = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
        // Drawn through a brush: a control keeps its place in its parent otherwise.
        using var context = picture.CreateDrawingContext();
        var area = new Rect(what.Bounds.Size);
        if (!clear)
            context.FillRectangle(PageParts.Brush("#1E222A"), area);
        context.FillRectangle(new VisualBrush(what) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, area);
        return picture;
    }

    private static byte[] Png(Bitmap picture)
    {
        using var file = new MemoryStream();
        picture.Save(file, new PngBitmapEncoderOptions());
        GC.KeepAlive(picture); // else its pixels may be given back to the system while they are still being written
        return file.ToArray();
    }
}
