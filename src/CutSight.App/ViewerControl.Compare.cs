using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CutSight.Core.GCode;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;
using Microsoft.Win32;

namespace CutSight.App;

/// <summary>Compare: the stock against a part (STL), or against the stock another program leaves.</summary>
public partial class ViewerControl
{
    private const int ProgramsRemembered = 12;

    private StlMesh? _part;
    private string? _partName;
    private PartTop? _partTop;
    private Heightmap? _partGrid; // the stock grid the part was laid on

    /// <summary>The program compared with, instead of a part; its stock is cut in the background from this program's stock.</summary>
    private string? _otherPath;
    private ProgramPart? _otherPart;
    private Toolpath? _otherToolpath;
    private StockRun? _otherRun; // kept: after an edit only what changed is cut again
    private LocalText? _otherProblem;
    private CancellationTokenSource? _otherCancel;

    /// <summary>Programs shown in this session, the latest first, with their text (it may not be saved yet).</summary>
    private readonly List<(string Path, string Text, DateTime SeenAt)> _programs = [];

    private readonly ContextMenu _compareMenu = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };

    private readonly Stopwatch _compareClock = Stopwatch.StartNew();

    private void RememberProgram(string? path, string? text)
    {
        if (path is null)
            return;
        _programs.RemoveAll(p => SamePath(p.Path, path));
        if (text is null)
            return;
        _programs.Insert(0, (path, text, DateTime.UtcNow));
        if (_programs.Count > ProgramsRemembered)
            _programs.RemoveAt(_programs.Count - 1);
    }

    private static bool SamePath(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private void CompareButton_Click(object sender, RoutedEventArgs e)
    {
        bool on = CompareButton.IsChecked == true;
        if (on && _part is null && _otherPath is null)
        {
            CompareButton.IsChecked = false;
            OpenCompareMenu(CompareButton);
            return;
        }
        CompareCard.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on && StockCheck.IsChecked != true)
        {
            StockCheck.IsChecked = true; // the comparison is on the stock
            StockCheck_Click(this, e);
        }
        _partTop = null;
        ForgetOtherPart();
        UpdateStockView();
    }

    private void CompareWith_Click(object sender, RoutedEventArgs e) => OpenCompareMenu((UIElement)sender);

    /// <summary>What to compare with: a part or a program from a file, or a program shown before (another tab of Notepad++).</summary>
    private void OpenCompareMenu(UIElement at)
    {
        var menu = _compareMenu;
        menu.Style = (Style)FindResource("BarMenuStyle");
        menu.PlacementTarget = at;
        menu.Items.Clear();
        Add(T("Part (STL)…"), "IconPart", T("The model, in program coordinates"), null, false, () => { if (OpenPart()) StartComparing(); });
        Add(T("Another program…"), "IconProgram", T("The stock it leaves"), null, false, () =>
        {
            var dialog = new OpenFileDialog { Title = T("Program to compare with"), Filter = ProgramFilter };
            if (dialog.ShowDialog() == true)
                CompareWithProgram(dialog.FileName);
        });
        var others = _programs.Where(p => !SamePath(p.Path, _path)).ToList();
        if (others.Count > 0)
        {
            menu.Items.Add(new Separator { Style = (Style)FindResource("BarMenuSeparator") });
            menu.Items.Add(new MenuItem { Header = T("Shown before"), Style = (Style)FindResource("BarMenuHeader") });
        }
        foreach (var (path, _, _) in others)
            Add(Path.GetFileName(path), "IconProgram", null, path, _otherPath is not null && SamePath(path, _otherPath), () => CompareWithProgram(path));
        menu.IsOpen = true;

        void Add(string text, string icon, string? detail, string? tip, bool isChecked, Action action)
        {
            // As a text block: an underscore in a file name is not an access key.
            var item = new MenuItem { Header = new TextBlock { Text = text }, ToolTip = tip, IsChecked = isChecked, Style = (Style)FindResource("BarMenuItem") };
            BarMenu.SetIcon(item, (System.Windows.Media.Geometry)FindResource(icon));
            BarMenu.SetDetail(item, detail);
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
    }

    private void CompareWithProgram(string path)
    {
        _otherPath = path;
        _otherRun = null;
        _part = null;
        CompareTitle.Text = T($"Compare with {Path.GetFileName(path)}");
        CompareTitle.ToolTip = path;
        StartComparing();
    }

    private void StartComparing()
    {
        CompareButton.IsChecked = true;
        CompareButton_Click(this, new RoutedEventArgs());
    }

    private bool OpenPart()
    {
        var dialog = new OpenFileDialog { Title = T("Part to compare with"), Filter = StlFilter };
        if (dialog.ShowDialog() != true)
            return false;
        try
        {
            LoadPart(dialog.FileName);
            return true;
        }
        catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException or ArgumentException)
        {
            MessageBox.Show(T($"The part could not be read: {ex.Reason()}"), "CutSight", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    /// <summary>Reads the part to compare with, instead of the one or the program there was.</summary>
    private void LoadPart(string path)
    {
        _part = StlMesh.Load(path);
        _partName = Path.GetFileName(path);
        _partTop = null;
        _otherPath = null;
        _otherRun = null;
        CompareTitle.Text = T($"Compare with {_partName}");
        CompareTitle.ToolTip = path;
    }

    private void CompareClose_Click(object sender, RoutedEventArgs e)
    {
        CompareButton.IsChecked = false;
        CompareButton_Click(this, e);
    }

    private double CompareToleranceMm()
    {
        if (!double.TryParse(CompareTolerance.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double t) || !double.IsFinite(t) || t < 0)
            t = 0.05;
        return _toolpath.InchUnits ? t * 25.4 : t;
    }

    private void CompareTolerance_Changed(object sender, RoutedEventArgs e) => UpdateStockView(); // coloured again with the new tolerance

    private void CompareTolerance_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            CompareTolerance_Changed(sender, e);
    }

    // ---------------------------------------------------------------- the other program

    /// <summary>The other program's stock no longer holds: this program, the stock or the settings changed.</summary>
    private void ForgetOtherPart()
    {
        _otherCancel?.Cancel();
        _otherCancel = null;
        _otherPart = null;
        _otherProblem = null;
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
        try
        {
            var (toolpath, run) = await Task.Run(() =>
            {
                // As last shown (perhaps not saved yet), unless the file was written since.
                bool fromFile = seen is null || (File.Exists(path) && File.GetLastWriteTimeUtc(path) > seenAt);
                var read = Interpreter.Run(fromFile ? File.ReadAllText(path) : seen!, options);
                return (read, MaterialSimulation.Run(read, stock, cells, cancel.Token, previous));
            }, cancel.Token);
            if (cancel.IsCancellationRequested)
                return;
            _otherRun = run;
            _otherToolpath = toolpath;
            _otherPart = new ProgramPart(run.Result);
            foreach (var at in _piecesOut)
                TakeOutOfOther(at);
            int errors = toolpath.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error);
            _otherProblem = toolpath.Moves.Count == 0 ? (LocalText)"There are no moves in it."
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
            return;
        }
        double tolerance = CompareToleranceMm();
        if (!ReferenceEquals(_renderer.Comparison, with) || Math.Abs(_renderer.ComparisonTolerance - tolerance) > 1e-12)
            _renderer.SetComparison(with, tolerance);
        else if (_compareClock.ElapsedMilliseconds <= 300 && _playing)
            return;
        ShowComparison(shown, with, tolerance);
        _compareClock.Restart();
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
        if (_otherProblem is null)
        {
            if (_otherCancel is null)
                RunOther(_otherPath, shown.Stock);
            CompareFigures.Visibility = Visibility.Collapsed;
            CompareNote.Text = T($"Cutting the stock with {Path.GetFileName(_otherPath)}…");
        }
        else
        {
            CompareFigures.Visibility = Visibility.Collapsed;
            CompareNote.Text = _otherProblem.Local;
        }
        return null;
    }

    private void ShowComparison(Heightmap shown, StockReference with, double tolerance)
    {
        var s = with.Compare(shown, tolerance);
        bool program = with is ProgramPart;
        double unit = _toolpath.InchUnits ? 25.4 : 1;
        string name = _toolpath.InchUnits ? "in" : "mm";
        double Percent(int n) => s.Cells == 0 ? 0 : 100.0 * n / s.Cells;
        string Most(double depth, (double X, double Y)? at) => at is not var (x, y) ? ""
            : " " + T($"(max {depth / unit:0.###} {name} at X{x / unit:0.##} Y{y / unit:0.##})");
        string Share(int n, string what) => string.Format(CultureInfo.InvariantCulture, n > 0 && Percent(n) < 0.05 ? "< 0.1 % {1}" : "{0:0.#} % {1}", Percent(n), what);

        CompareUnit.Text = name;
        CompareOk.Text = Share(s.InTolerance, program ? T("the same") : T("in tolerance"));
        CompareGouge.Text = Share(s.Gouged, program ? T("cut deeper here") : T("gouged")) + Most(s.DeepestGouge, s.GougeAt);
        CompareLeft.Text = Share(s.Left, program ? T("left higher here") : T("left")) + Most(s.MostLeft, s.LeftAt);
        CompareFigures.Visibility = Visibility.Visible;
        CompareNote.Text = program
            ? T($"The stock of this program against the one {Path.GetFileName(_otherPath)} leaves, both cut from this program's stock with the same zero. Walls are compared to within a grid cell ({shown.Cell / unit:0.###} {name}).")
                + (_otherProblem is null ? "" : $" {Path.GetFileName(_otherPath)}: {_otherProblem.Local}")
            : T("Seen from above, cell by cell: the part in program coordinates (as exported from CAM). Undercuts are not compared.");
    }
}
