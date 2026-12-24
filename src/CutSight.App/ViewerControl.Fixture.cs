using System.IO;
using System.Windows;
using CutSight.Core;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;
using Microsoft.Win32;

namespace CutSight.App;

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

    /// <summary>The vise and the clamps set in the viewer.</summary>
    private SimpleFixture OwnFixture => _toolpath.IsTurning ? SimpleFixture.None with { Chuck = _settings.Chuck, Tailstock = _settings.Tailstock } : new(_settings.Vise,
        [.. (_settings.Clamps ?? []).Where(c => c is { Length: 6 }).Select(c => new StockBox(new Vec3(c[0], c[1], c[2]), new Vec3(c[3], c[4], c[5]))).Where(c => c.IsValid)]);

    private bool FixtureFromProgram => _toolpath.Settings?.Fixture.IsEmpty == false;

    /// <summary>The vise and the clamps that hold for this program. On a wire machine only those that the program gives, and none beside those of the CAM program.</summary>
    private SimpleFixture Clamping => FixtureFromProgram ? _toolpath.Settings!.Fixture : _toolpath.IsWireEdm || CamFixture is not null ? SimpleFixture.None : OwnFixture;

    /// <summary>The STL that holds for this program: one with a fixture of its own needs no other.</summary>
    private string? FixtureStlPath => FixtureFromProgram || CamFixture is not null || _toolpath.IsTurning ? null : _settings.FixtureStl;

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

    private void SetUpFixture()
    {
        FixtureCard.Applied += fixture =>
        {
            FixturePopup.IsOpen = false;
            // The fixtures of the CAM program win over the settings of the viewer: others can only go into the program.
            bool write = WritesInProgram || (CamFixture is not null && CanWrite && !fixture.IsEmpty);
            if (!write || fixture.IsEmpty) // none in the program: those set here would come back
            {
                if (_toolpath.IsTurning)
                    (_settings.Chuck, _settings.Tailstock) = (fixture.Chuck, fixture.Tailstock);
                else
                    (_settings.Vise, _settings.Clamps) = (fixture.Vise, [.. fixture.Clamps.Select(c => new[] { c.Min.X, c.Min.Y, c.Min.Z, c.Max.X, c.Max.Y, c.Max.Z })]);
                _settings.Save();
            }
            if (!write || !WriteSettings(SettingsComments.For(fixture, _toolpath.InchUnits),
                _toolpath.IsTurning ? [SettingsComments.Chuck, SettingsComments.Tailstock] : [SettingsComments.Vise, SettingsComments.Clamp]))
                CheckFixture();
        };
        FixtureCard.StlChanged += choose =>
        {
            string? path = null;
            if (choose)
            {
                var dialog = new OpenFileDialog { Title = T("Fixture (STL)"), Filter = StlFilter };
                if (dialog.ShowDialog() != true)
                    return;
                path = dialog.FileName;
            }
            _settings.FixtureStl = path;
            _settings.Save();
            FixtureCard.ShowStl(path);
            CheckFixture();
        };
    }

    private void FixtureOpen_Click(object sender, RoutedEventArgs e)
    {
        StockSetupButton.IsChecked = false;
        // After the click: otherwise the mouse button going up closes it again.
        Dispatcher.BeginInvoke(() => FixturePopup.IsOpen = true, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void Fixture_Opened(object? sender, EventArgs e) => 
        FixtureCard.Show(WritesInProgram && FixtureFromProgram ? _toolpath.Settings!.Fixture : OwnFixture, _settings.FixtureStl, _stock, _toolpath.IsTurning);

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
        _fixture = CamFixture ?? clamping.Mesh(_stock, _fixtureStl);
        _renderer.SetFixture(_fixture);
        View.InvalidateVisual();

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
        _fixtureMessages = notes;
        ShowMessages();
        if (_fixture is null)
        {
            UpdateChanges();
            return;
        }

        var toolpath = _toolpath;
        var (fixture, bar) = (_fixture, _stock);
        var cancel = new CancellationTokenSource();
        _fixtureCancel = cancel;
        try
        {
            var (run, passes) = await Task.Run(() => toolpath.IsTurning ? (LatheFixtureCheck.Run(toolpath, clamping, bar, cancel.Token), [])
                : (FixtureCheck.Run(toolpath, fixture, cancel.Token), FixtureClearance.Find(toolpath, fixture, cancel.Token)));
            if (cancel.IsCancellationRequested || !ReferenceEquals(toolpath, _toolpath))
                return;
            _fixtureHits = run.Hits;
            _fixtureContacts = run.Contacts;
            _renderer.SetFixture(fixture, run.Struck);
            ShowContacts();
            _fixturePasses = passes;
            _fixtureMessages = [.. notes, .. run.Hits.Select(Describe), .. FixtureClearance.TightPasses(passes, run.Hits).Select(Near)];
            ShowMessages();
            UpdateChanges();
        }
        catch (OperationCanceledException)
        {
        }

        static Diagnostic Near(FixturePass p)
        {
            LocalText message = p.Distance < 0.05
                ? p.Part switch
                {
                    ToolPart.Cutter => (LocalText)$"T{p.Tool}: the cutter touches the fixture.",
                    ToolPart.Shank => (LocalText)$"T{p.Tool}: the shank touches the fixture.",
                    _ => (LocalText)$"T{p.Tool}: the holder touches the fixture.",
                }
                : p.Part switch
                {
                    ToolPart.Cutter => (LocalText)$"T{p.Tool}: the cutter passes only {p.Distance:0.0#} mm from the fixture.",
                    ToolPart.Shank => (LocalText)$"T{p.Tool}: the shank passes only {p.Distance:0.0#} mm from the fixture.",
                    _ => (LocalText)$"T{p.Tool}: the holder passes only {p.Distance:0.0#} mm from the fixture.",
                };
            return new Diagnostic(p.Line, DiagnosticSeverity.Warning, p.IfEachAxis ? NearerIfEachAxis(message) : message);
        }

        Diagnostic Describe(FixtureHit h)
        {
            if (_toolpath.IsTurning)
                return DescribeInChuck(h);
            LocalText message = h.Part switch
            {
                ToolPart.Cutter => (LocalText)$"T{h.Tool}: the cutter runs into the fixture, {h.Depth:0.##} mm deep.",
                ToolPart.Shank => (LocalText)$"T{h.Tool}: the shank runs into the fixture, {h.Depth:0.##} mm deep.",
                _ => (LocalText)$"T{h.Tool}: the holder runs into the fixture, {h.Depth:0.##} mm deep.",
            };
            return h.IfEachAxis ? new Diagnostic(h.Line, DiagnosticSeverity.Warning, OnlyIfEachAxis(message))
                : new Diagnostic(h.Line, DiagnosticSeverity.Error, message);
        }
    }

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
            _fixtureStl = StlMesh.Load(path);
        }
        catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException or ArgumentException)
        {
            _fixtureStlError = new Diagnostic(0, DiagnosticSeverity.Warning, $"The fixture {Path.GetFileName(path)} could not be read: {ex.Reason()}");
        }
    }
}
