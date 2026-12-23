using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CutSight.App.Rendering;
using CutSight.Core.Bridge;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;
using Microsoft.Win32;
using OpenTK.Mathematics;
using OpenTK.Wpf;

namespace CutSight.App;

/// <summary>
/// The whole viewer: toolbar, 3D view, program summary, messages and the Notepad++ link. Hosted
/// by <see cref="MainWindow"/> (stand-alone) or by <see cref="DockHost"/> (inside Notepad++).
/// </summary>
public partial class ViewerControl : UserControl, IAsyncDisposable
{
    private readonly ToolpathRenderer _renderer = new();
    private readonly OrbitCamera _camera = new();
    private readonly ToolTable _toolTable = ToolTable.Load();
    private InterpreterOptions _options = new();
    private string? _text;
    private bool _documentTooLarge;
    private readonly BridgeServer _bridge = BridgeServer.ForCurrentSession();
    private readonly ViewerSettings _settings;
    private bool _initializing = true;
    private Toolpath _toolpath = Toolpath.Empty;
    private string? _path;
    private CancellationTokenSource? _parseCancel;
    private int _highlightLine = -1;
    private int _selectedLast = -1;
    private enum FitTarget { None, Toolpath, Stock }
    private FitTarget _fitPending = FitTarget.Toolpath;

    // Simulation: the tool runs along the path in (scaled) machine time.
    private static readonly double[] SpeedStops = [0.1, 0.25, 0.5, 1, 2, 5, 10, 25, 50, 100, 250, 500, 1000, 2500, 5000, 10_000];
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private ToolpathTimeline _timeline = new(Toolpath.Empty);
    private readonly Stopwatch _clock = new();
    private TimeSpan _lastFrame;
    private double _simTime;
    private double _speed = 10;
    private bool _simActive;
    private bool _playing;
    private bool _settingSlider;
    private int _simLine = -1;
    private long _lastFollowTicks;

    private Point _mouseDown;
    private Point _mouseLast;
    private MouseButton? _dragButton;
    private bool _dragged;

    public ViewerControl(string? initialFile)
        : this(initialFile, ViewerSettings.Load())
    {
    }

    private ViewerControl(string? initialFile, ViewerSettings settings)
    {
        _settings = settings;
        CutSight.Core.Languages.Language.Use(_settings.Language); // before the first text is read
        InitializeComponent();
        CloseOnSecondClick(FileMenuButton, FileMenuButton.ContextMenu);
        CloseOnSecondClick(FileMenuButton, DxfPopup);
        CloseOnSecondClick(EditMenuButton, EditMenuButton.ContextMenu);
        CloseOnSecondClick(DisplayMenuButton, DisplayMenuButton.ContextMenu);
        CloseOnSecondClick(StockSetupButton, StockPopup);
        CloseOnSecondClick(ControlMenuButton, SetupPopup);
        CloseOnSecondClick(ControlMenuButton, MachinePopup);
        CloseOnSecondClick(ControlMenuButton, ControlMenuButton.ContextMenu);
        CloseOnSecondClick(CompareButton, _compareMenu);
        CloseOnSecondClick(SettingsButton, SettingsPopup);
        SetUpSettings();
        SetUpMachines();
        SetUpFixture();
        SetUpComments();
        if (!settings.Temporary)
            View.Start(new GLWpfControlSettings { MajorVersion = 3, MinorVersion = 3, RenderContinuously = false });

        _renderer.SetToolpath(_toolpath);
        KeyDown += OnKeyDown;
        Loaded += (_, _) => UpdateOnTopButton();
        AllowDrop = true;
        PreviewDragOver += OnDragOver;
        PreviewDrop += OnDrop;
        Body.SizeChanged += (_, _) => UpdateInfoSize();
        CommandBar.SizeChanged += (_, _) => UpdateInfoSize();
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SaveSettings();
        };
        UseSpeedOf(wire: false);
        SetInfoFolded(_settings.InfoFolded);
        SetOpsFolded(_settings.OpsFolded);
        StockCheck.IsChecked = _settings.ShowStock;
        ShowMessages();
        FollowEditor.IsChecked = _settings.FollowEditor;
        _renderer.Mode = _settings.PathMode;
        _renderer.Colouring = _settings.ColourMode;
        UpdateColourMenu();
        _renderer.ShowHolder = _settings.ShowHolder;
        _renderer.SeeThroughTool = _settings.SeeThroughTool;
        UpdatePathMenu();
        HolderBox.IsChecked = _settings.ShowHolder;
        SeeThroughBox.IsChecked = _settings.SeeThroughTool;
        double opacity = double.IsFinite(_settings.StockOpacity) ? Math.Clamp(_settings.StockOpacity, 0.1, 1) : 1;
        _renderer.StockOpacity = (float)opacity;
        StockOpacitySlider.Value = Math.Round(opacity * 100);
        StockOpacityText.Text = $"{StockOpacitySlider.Value:0} %";
        _initializing = false;
        UpdateClock();

        _bridge.ConnectionChanged += connected => Dispatcher.BeginInvoke(() =>
            ShowBridge(connected ? "Notepad++: connected" : "Notepad++: not connected"));
        _bridge.Faulted += ex => Dispatcher.BeginInvoke(() =>
            ShowBridge("Notepad++ link in use by another CutSight window; this one connects when it closes."));
        _bridge.MessageReceived += message => Dispatcher.BeginInvoke(() => OnBridgeMessage(message));
        if (!settings.Temporary)
        {
            _bridge.Start();
            LookForUpdateAtStart();
            _ = UpdateRemote();
        }

        if (initialFile is not null)
            OpenFile(initialFile);
    }

    /// <summary>"file.nc – CutSight", for the host window's title.</summary>
    public event Action<string>? TitleChanged;

    public async ValueTask DisposeAsync()
    {
        _parseCancel?.Cancel();
        Pause();
        if (_saveTimer.IsEnabled)
        {
            // A change made just before closing is still waiting for its save.
            _saveTimer.Stop();
            SaveSettings();
        }
        await EndUpdate();
        await EndRemote();
        await _bridge.DisposeAsync();
    }

    /// <summary>The floating panel takes at most about half of the view and never runs past its bottom.</summary>
    private void UpdateInfoSize()
    {
        // Sizes inside a panel are before its scaling (the size of the texts, in the settings), margins after it.
        double scale = InterfaceScale;
        // The wire tables need more room than the other pages.
        InfoPanel.Width = Math.Clamp(Body.ActualWidth * 0.45 / scale, 200, _page == PanelPage.Wire ? 480 : 340);
        OpsPanel.Width = Math.Clamp(Body.ActualWidth * 0.35 / scale, 180, 260);

        // The side panels go below the command bar where they would run into it.
        CommandBar.MaxWidth = Math.Max(120, (Body.ActualWidth - 20) / scale);
        double barRight = CommandBar.Margin.Left + CommandBar.ActualWidth * scale;
        double barBottom = CommandBar.Margin.Top + CommandBar.ActualHeight * scale + 8;
        double leftTop = barBottom;
        double rightTop = barRight > Body.ActualWidth - InfoPanel.Width * scale - 20 ? barBottom : 10;
        OpsPanel.Margin = new Thickness(10, leftTop, 10, 10);
        InfoPanel.Margin = new Thickness(10, rightTop, 10, 10);
        double room = Body.ActualHeight - Math.Max(leftTop, rightTop) - 10;
        OpsPanel.MaxHeight = Math.Max(80, room / scale);
        // The cube stays free under the panel, unless too little is left to read.
        double aboveCube = room - ViewCube.Height - 10;
        InfoPanel.MaxHeight = Math.Max(80, (aboveCube >= 280 ? aboveCube : room) / scale);
        EditCard.MaxHeight = Math.Max(160, Body.ActualHeight * 0.55 / scale);
    }

    // ---------------------------------------------------------------- operations

    private void UpdateOperations()
    {
        var rows = new List<OperationRow>(_toolpath.Operations.Count);
        foreach (var op in _toolpath.Operations)
        {
            var (start, end) = _timeline.SpanOf(op);
            var tool = _toolpath.Tools.GetValueOrDefault(op.Tool);
            if (tool is null && op.FirstMove >= 0)
                tool = _toolpath.ToolFor(_toolpath.Moves[op.FirstMove]);
            rows.Add(new OperationRow(op, tool, _renderer.ToolColour(op.Tool), end - start, _renderer.HiddenOperations.Contains(op.Number),
                !_toolpath.IsWireEdm && InToolTable(op.Tool), _toolpath.InchUnits, _toolpath.WireRegister(op.Tool)));
        }
        OperationsList.ItemsSource = rows;
        TimeStrip.Show(rows.Select(r => (_timeline.SpanOf(r.Operation), (Brush)r.Brush, r.Hidden)), TimeSlider);
        int hidden = rows.Count(r => r.Hidden);
        OpsHeader.Text = rows.Count == 0 ? T("Operations") : hidden > 0 ? T($"Operations ({rows.Count - hidden} of {rows.Count})") : T($"Operations ({rows.Count})");
        OpsPillText.Text = rows.Count == 0 ? T("Operations") : T($"{rows.Count} {rows.Count:operation|operations}");
        SelectCurrentOperation(force: true);
    }

    private int _currentOperation = -1;

    /// <summary>The row of the operation the tool is in is selected; without a simulation, the one of the line picked here or in the editor.</summary>
    private void SelectCurrentOperation(bool force = false)
    {
        int index = -1;
        SelectCurrentPass(force);
        if (_simActive && _timeline.MoveCount > 0)
        {
            int move = _timeline.Locate(_simTime).MoveIndex;
            var ops = _toolpath.Operations;
            for (int i = 0; i < ops.Count; i++)
            {
                if (move >= ops[i].FirstMove && move <= ops[i].LastMove)
                {
                    index = i;
                    break;
                }
            }
        }
        else if (_highlightLine >= 0)
        {
            index = Operation.AtLine(_toolpath.Operations, _highlightLine, _toolpath.ProgrammedMoves);
        }
        if (index == _currentOperation && !force)
            return;
        _currentOperation = index;
        OperationsList.SelectedIndex = index;
        if (index >= 0)
            OperationsList.ScrollIntoView(OperationsList.SelectedItem);
        PublishOperation();
    }

    private OperationMessage? _lastOperation;

    /// <summary>Marks the lines of the current operation in the editor.</summary>
    private void PublishOperation()
    {
        if (_editorRevision is not long revision || _parseCancel is not null)
            return;
        var message = new OperationMessage(_path ?? "", -1, -1, 0, "", revision);
        if (_currentOperation >= 0 && OperationsList.SelectedItem is OperationRow row)
        {
            var (first, last) = Operation.LinesOf(_toolpath.Operations, _currentOperation, _toolpath.ProgrammedMoves);
            message = message with
            {
                First = first,
                Last = last,
                Colour = (row.Brush.Color.R << 16) | (row.Brush.Color.G << 8) | row.Brush.Color.B,
                Text = T($"Operation {row.Operation.Number} of {_toolpath.Operations.Count}: {row.Title.Replace("  ", " ")}, {row.Time}"),
            };
        }
        if (!_bridge.IsConnected || message == _lastOperation)
            return;
        _lastOperation = message;
        _ = _bridge.SendAsync(message);
    }

    private void Operation_Click(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource as DependencyObject))
            return; // the eye button handles its own click
        if (sender is not ListBoxItem { DataContext: OperationRow row })
            return;
        Pause();
        if (row.Operation.FirstMove >= 0)
            JumpTo(_timeline.StartOf(row.Operation.FirstMove));
        HighlightLine(row.Operation.StartLine, fromEditor: false);
        ViewHost.Focus();
    }

    /// <summary>A double click leaves only the path of this operation; on the only one shown it brings the others back.</summary>
    private void Operation_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || IsInsideButton(e.OriginalSource as DependencyObject)
            || sender is not ListBoxItem { DataContext: OperationRow row })
            return;
        var hidden = _renderer.HiddenOperations;
        bool alone = !hidden.Contains(row.Operation.Number)
            && _toolpath.Operations.All(o => o.Number == row.Operation.Number || hidden.Contains(o.Number));
        ShowOnlyOperation(alone ? null : row.Operation.Number);
    }

    /// <summary>Leaves only the path of this operation, or shows them all.</summary>
    private void ShowOnlyOperation(int? number)
    {
        _renderer.HiddenOperations.Clear();
        if (number is int only)
            _renderer.HiddenOperations.UnionWith(_toolpath.Operations.Select(o => o.Number).Where(n => n != only));
        RebuildPath();
    }

    private static bool IsInsideButton(DependencyObject? element)
    {
        while (element is not null and not ListBoxItem)
        {
            if (element is Button)
                return true;
            element = element is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }
        return false;
    }

    private void OperationEye_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: OperationRow row })
            return;
        if (!_renderer.HiddenOperations.Remove(row.Operation.Number))
            _renderer.HiddenOperations.Add(row.Operation.Number);
        RebuildPath();
    }

    // ---------------------------------------------------------------- measuring

    private StockProbe? _probe;
    private Heightmap? _probeMap;
    private (int Moves, double Partial, double Swing) _probeAt;

    private void MeasureButton_Click(object sender, RoutedEventArgs e)
    {
        bool on = MeasureButton.IsChecked == true; // the pieces taken out stay out: what is left gets measured
        if (on)
            PieceButton.IsChecked = false;
        MeasureTab.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on)
            OpenToolPage(PanelPage.Measure);
        else
            CloseToolPage(PanelPage.Measure);
        UpdatePieceCard();
        MeasureSource_Click(this, e);
    }

    // ---------------------------------------------------------------- pieces taken out

    /// <summary>Where pieces were taken out (program X / Y): taken out again from every stock shown.</summary>
    private readonly List<(double X, double Y)> _piecesOut = [];
    private readonly HashSet<Heightmap> _piecesApplied = new(ReferenceEqualityComparer.Instance);
    private readonly Stopwatch _pieceClock = Stopwatch.StartNew();

    /// <summary>The Take out button: the next click on the stock takes a piece out. The pieces out stay out when it is off.</summary>
    private void PieceButton_Click(object sender, RoutedEventArgs e)
    {
        bool on = PieceButton.IsChecked == true;
        if (on && MeasureButton.IsChecked == true)
        {
            MeasureButton.IsChecked = false;
            MeasureButton_Click(this, e);
        }
        if (on && StockCheck.IsChecked != true)
        {
            StockCheck.IsChecked = true; // pieces are taken out of the stock
            StockCheck_Click(this, e);
        }
        UpdatePieceCard();
    }

    /// <summary>Clicks on the stock no longer take pieces out: they select path lines again.</summary>
    private void StopTakingOut()
    {
        PieceButton.IsChecked = false;
        UpdatePieceCard();
    }

    /// <summary>The Take out card: shown while a piece is being picked, and as long as pieces are out.</summary>
    private void UpdatePieceCard()
    {
        bool picking = PieceButton.IsChecked == true;
        int count = _piecesOut.Count;
        PieceCard.Visibility = picking || count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PieceActions.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PieceMore.Visibility = picking ? Visibility.Collapsed : Visibility.Visible;
        PieceText.Text = picking ? T("Click a piece cut free to take it out.") : T($"{count} {count:piece is|pieces are} out.");
        ViewHost.Cursor = MeasureButton.IsChecked == true ? Cursors.Cross : picking ? Cursors.Hand : null;
    }

    private void PieceMore_Click(object sender, RoutedEventArgs e)
    {
        PieceButton.IsChecked = true;
        PieceButton_Click(this, e);
    }

    private void PieceBack_Click(object sender, RoutedEventArgs e)
    {
        PutPiecesBack();
        StopTakingOut();
    }

    private void PutPiecesBack()
    {
        if (_piecesOut.Count == 0)
            return;
        _piecesOut.Clear();
        _piecesApplied.Clear();
        RecomputeStock();
    }

    private void TakeOutAt(Point p)
    {
        var map = _renderer.StockMap;
        if (map is null)
        {
            PieceText.Text = _stock is null ? T("There is no stock.") : T("The stock is still being cut…");
            return;
        }
        var (origin, direction) = RayAt(p);
        if (map.Raycast(origin, direction) is not StockHit hit)
            return;
        int cells = map.RemovePiece(hit.I, hit.J);
        if (cells == 0)
        {
            PieceText.Text = T("That piece is still joined to the rest of the stock (not cut free here yet).");
            return;
        }
        _piecesOut.Add((map.CellX(hit.I), map.CellY(hit.J)));
        WireTaperCut.Apply(map, _toolpath);
        if (_finalStock is not null && !ReferenceEquals(_finalStock, map) && TakeOut(_finalStock, _piecesOut[^1]))
            WireTaperCut.Apply(_finalStock, _toolpath);
        TakeOutOfOther(_piecesOut[^1]);
        _renderer.RefreshStock();
        View.InvalidateVisual();
        // One piece at a time: the next click selects a path line again, and does not take out the rest.
        StopTakingOut();
        PieceText.Text = T($"Piece taken out ({cells * map.Cell * map.Cell:0.#} mm²), {_piecesOut.Count} out in all.");
    }

    private static bool TakeOut(Heightmap map, (double X, double Y) at) =>
        map.CellAt(at.X, at.Y) is (int i, int j) && map.RemovePiece(i, j) > 0;

    /// <summary>The pieces out taken out of a stock being shown (once for the finished part, now and then while simulating).</summary>
    private void ApplyPiecesOut(Heightmap? shown, bool finished)
    {
        if (shown is null || _piecesOut.Count == 0)
            return;
        if (finished ? _piecesApplied.Contains(shown) : _playing && _pieceClock.ElapsedMilliseconds < 400)
            return;
        _pieceClock.Restart();
        bool any = false;
        foreach (var at in _piecesOut)
            any |= TakeOut(shown, at);
        if (any)
            WireTaperCut.Apply(shown, _toolpath); // the walls lean where the wire did
        if (finished)
            _piecesApplied.Add(shown);
        if (any && ReferenceEquals(shown, _renderer.StockMap))
            _renderer.RefreshStock();
    }

    private void MeasureClose_Click(object sender, RoutedEventArgs e)
    {
        MeasureButton.IsChecked = false;
        MeasureButton_Click(this, e);
    }

    private void MeasureClear_Click(object sender, RoutedEventArgs e) => ClearMeasure();

    private void MeasureCopy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_kept.Count == 0 ? MeasureText.Text
                : _picks.Count + _stockPicks.Count == 0 ? KeptText() : MeasureText.Text + Environment.NewLine + Environment.NewLine + KeptText());
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // the clipboard is busy; nothing to do
        }
    }

    private void ClearMeasure()
    {
        _stockPicks.Clear();
        _picks.Clear();
        if (MeasuringProgram)
        {
            ShowProgramMeasure();
        }
        else
        {
            _measured = null;
            UpdateMeasure();
        }
    }

    /// <summary>The ray under the mouse, in program coordinates.</summary>
    private (Vec3 Origin, Vec3 Direction) RayAt(Point p)
    {
        float w = (float)ViewHost.ActualWidth, h = (float)ViewHost.ActualHeight;
        var inverse = Matrix4.Invert(_camera.ViewProjection(w / Math.Max(1, h)));
        float x = (float)(2 * p.X / Math.Max(1, w) - 1), y = (float)(1 - 2 * p.Y / Math.Max(1, h));
        Vector3 Unproject(float z)
        {
            var v = new Vector4(x, y, z, 1) * inverse;
            return v.Xyz / v.W;
        }
        var near = Unproject(-1);
        var far = Unproject(1);
        var o = _renderer.Origin;
        return (new Vec3(near.X + o.X, near.Y + o.Y, near.Z + o.Z), new Vec3(far.X - near.X, far.Y - near.Y, far.Z - near.Z));
    }

    /// <summary>The exact probe for the stock shown now (rebuilt when the cut moves on).</summary>
    private StockProbe? ProbeFor(Heightmap map)
    {
        (int, double, double) at = (_toolpath.Moves.Count, 0, 1);
        if (_simActive && ReferenceEquals(map, _material?.Current))
        {
            var position = _timeline.Locate(_simTime);
            at = position.IsDone ? (position.MoveIndex + 1, 0, 1) : (position.MoveIndex, position.Fraction, position.Swing);
        }
        if (_probe is null || !ReferenceEquals(_probeMap, map) || _probeAt != at)
        {
            _probe = new StockProbe(_toolpath, map, at.Item1, at.Item2, at.Item3);
            _probeMap = map;
            _probeAt = at;
        }
        return _probe;
    }

    private void MeasureAt(Point p)
    {
        if (MeasuringProgram)
        {
            MeasureProgramAt(p);
            return;
        }
        MeasureStockAt(p);
    }

    /// <summary>A length in the program's units (inch programs: inches with 4 decimals).</summary>
    private string L(double mm) => _toolpath.InchUnits
        ? (mm / 25.4).ToString("0.0000", CultureInfo.InvariantCulture)
        : mm.ToString("0.000", CultureInfo.InvariantCulture);

    private string UnitName => _toolpath.InchUnits ? "in" : "mm";

    private string Describe(ProbeResult r, Heightmap? map)
    {
        var lines = new List<string>();
        var p = r.Point;
        double top = map?.Top ?? 0, bottom = map?.Bottom ?? p.Z;
        switch (r.Kind)
        {
            case ProbeKind.Wall:
                lines.Add(r.Normal.Y == 0 ? T($"Wall at X {L(p.X)}   (Y {L(p.Y)}, Z {L(p.Z)})")
                    : r.Normal.X == 0 ? T($"Wall at Y {L(p.Y)}   (X {L(p.X)}, Z {L(p.Z)})")
                    : T($"Wall at X {L(p.X)} Y {L(p.Y)} Z {L(p.Z)}"));
                break;
            case ProbeKind.Floor:
                var px = r.Dimensions.FirstOrDefault(d => d.Axis == "X");
                var py = r.Dimensions.FirstOrDefault(d => d.Axis == "Y");
                if (px.Label is not null && py.Label is not null)
                    lines.Add(T($"POCKET  {L(px.Span.Length)} × {L(py.Span.Length)}   depth {L(top - p.Z)} {UnitName}"));
                lines.Add(T($"Floor Z {L(p.Z)}   depth {L(top - p.Z)}   left under it {L(p.Z - bottom)}"));
                break;
            default:
                lines.Add(T($"Top Z {L(p.Z)}   stock height {L(p.Z - bottom)}"));
                break;
        }
        foreach (var d in r.Dimensions)
        {
            var a = d.Span.A;
            var b = d.Span.B;
            string from = d.Axis switch
            {
                "X" => $"X {L(Math.Min(a.X, b.X))} → {L(Math.Max(a.X, b.X))}",
                "Y" => $"Y {L(Math.Min(a.Y, b.Y))} → {L(Math.Max(a.Y, b.Y))}",
                _ => "",
            };
            lines.Add(string.Format(CultureInfo.InvariantCulture, "{0,-9}{1,-3}{2,10}   {3}{4}", d.Label.Local, d.Axis.Length == 1 ? d.Axis : "",
                L(d.Span.Length), from, r.Kind == ProbeKind.Floor ? "   " + T($"at Z {L(a.Z)}") : ""));
        }
        if (r.Dimensions.Count == 0 && r.Kind == ProbeKind.Floor)
            lines.Add(T("Open on the sides: no pocket size here."));
        return string.Join(Environment.NewLine, lines);
    }

    // ---------------------------------------------------------------- work offsets

    private IEnumerable<(int Code, TextBox X, TextBox Y, TextBox Z)> WorkFields() =>
        Enumerable.Range(54, 6).Select(code => (code,
            (TextBox)FindName($"WorkX{code}"), (TextBox)FindName($"WorkY{code}"), (TextBox)FindName($"WorkZ{code}")));

    private void Setup_Opened(object? sender, EventArgs e)
    {
        SetupError.Visibility = Visibility.Collapsed;
        var table = new Dictionary<int, double[]>(_settings.WorkOffsets ?? new());
        var own = WritesInProgram ? _toolpath.Settings : null; // what the program sets is changed there
        foreach (var (code, offset) in own?.WorkOffsets ?? new Dictionary<int, Vec3>())
            table[code] = [offset.X, offset.Y, offset.Z];
        string F(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);
        foreach (var (code, x, y, z) in WorkFields())
        {
            bool known = table.TryGetValue(code, out var v) && v is { Length: 3 };
            x.Text = known ? F(v![0]) : "";
            y.Text = known ? F(v![1]) : "";
            z.Text = known ? F(v![2]) : "";
        }
        WireDiameterBox.Text = (own?.WireDiameter ?? _settings.WireDiameter) is double diameter ? F(diameter) : "";
        WireGapBox.Text = F(own?.WireGap ?? _settings.WireGap);
        WireFeedBox.Text = F(own?.WireFeed ?? _settings.WireFeedRate);
        WireAverageCheck.IsChecked = own?.WireFeed is not null || !_settings.WireFeedPerPass;
        var rates = new Dictionary<string, double>(_settings.WireRates ?? []);
        foreach (var (condition, rate) in own?.WireRates ?? new Dictionary<string, double>())
            rates[condition] = rate;
        WireRatesBox.Text = WireRates.Format(rates);
        CornersStraightRadio.IsChecked = _settings.StraightOutsideCorners;
        CornersArcRadio.IsChecked = !_settings.StraightOutsideCorners;
        HaasDiameterCheck.IsChecked = _settings.HaasDiameterOffsets;
        _setupShown = SetupTexts();
    }

    /// <summary>What the fields showed when the card opened: only what is changed goes into the program.</summary>
    private Dictionary<string, string> _setupShown = [];

    private Dictionary<string, string> SetupTexts()
    {
        var texts = WorkFields().ToDictionary(f => SettingsComments.OffsetKey(f.Code), f => $"{f.X.Text}|{f.Y.Text}|{f.Z.Text}");
        texts["diameter"] = WireDiameterBox.Text;
        texts["gap"] = WireGapBox.Text;
        texts["feed"] = $"{WireFeedBox.Text}|{WireAverageCheck.IsChecked}";
        texts[SettingsComments.Rate] = WireRatesBox.Text;
        return texts;
    }

    /// <summary>
    /// The changed fields as comments of the program. A field that is emptied goes from the viewer's settings too, or its
    /// value there would come back. False when nothing was written.
    /// </summary>
    private bool WriteSetup(Dictionary<int, double[]> offsets, double? diameter, double gap, double feed, IReadOnlyDictionary<string, double> rates)
    {
        bool inch = _toolpath.InchUnits;
        var now = SetupTexts();
        bool Changed(string name) => now[name] != _setupShown.GetValueOrDefault(name);
        var (keys, texts) = (new List<string>(), new List<SettingText>());
        foreach (var (code, _, _, _) in WorkFields().Where(f => Changed(SettingsComments.OffsetKey(f.Code))))
        {
            keys.Add(SettingsComments.OffsetKey(code));
            if (offsets.TryGetValue(code, out var v))
                texts.Add(SettingsComments.For(code, new Vec3(v[0], v[1], v[2]), inch));
            else
                _settings.WorkOffsets?.Remove(code);
        }
        var own = _toolpath.Settings;
        var (d, g, f) = (own?.WireDiameter, own?.WireGap, own?.WireFeed);
        if (Changed("diameter") || Changed("gap"))
        {
            (d, g) = (diameter, diameter is null ? null : gap);
            if (diameter is null)
                (_settings.WireDiameter, _settings.WireGap) = (null, 0);
        }
        if (Changed("feed"))
        {
            f = WireAverageCheck.IsChecked == true ? feed : null;
            if (f is null) // a speed of each pass has no comment
                (_settings.WireFeedRate, _settings.WireFeedPerPass) = (feed, true);
        }
        if (Changed("diameter") || Changed("gap") || Changed("feed"))
        {
            keys.Add(SettingsComments.Wire);
            if (SettingsComments.ForWire(d, g, own?.PartHeight, f, inch) is { } wire)
                texts.Add(wire);
        }
        if (Changed(SettingsComments.Rate))
        {
            keys.Add(SettingsComments.Rate);
            if (SettingsComments.For(rates, inch) is { } known)
                texts.Add(known);
            else
                _settings.WireRates = null;
        }
        return WriteSettings(texts, [.. keys]);
    }

    private void SetupItem_Click(object sender, RoutedEventArgs e) => OpenFromMenu(SetupPopup);

    private void SetupClear_Click(object sender, RoutedEventArgs e)
    {
        foreach (var (_, x, y, z) in WorkFields())
            x.Text = y.Text = z.Text = "";
        WireDiameterBox.Text = "";
        WireGapBox.Text = "0";
        WireFeedBox.Text = "3";
        WireAverageCheck.IsChecked = true;
        WireRatesBox.Text = "";
    }

    private void SetupApply_Click(object sender, RoutedEventArgs e)
    {
        var table = new Dictionary<int, double[]>();
        foreach (var (code, x, y, z) in WorkFields())
        {
            var boxes = new[] { x, y, z };
            if (boxes.All(b => string.IsNullOrWhiteSpace(b.Text)))
                continue; // not set
            var values = new double[3];
            for (int k = 0; k < 3; k++)
            {
                string text = boxes[k].Text.Trim().Replace(',', '.');
                if (text.Length == 0)
                    text = "0";
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out values[k]) || !double.IsFinite(values[k]))
                {
                    SetupError.Text = T($"G{code}: every value must be a number.");
                    SetupError.Visibility = Visibility.Visible;
                    return;
                }
            }
            table[code] = values;
        }
        static bool ReadWire(TextBox box, out double value) =>
            double.TryParse(box.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);

        bool automatic = string.IsNullOrWhiteSpace(WireDiameterBox.Text);
        double diameter = 0;
        if ((!automatic && (!ReadWire(WireDiameterBox, out diameter) || diameter <= 0))
            || !ReadWire(WireGapBox, out double gap) || gap < 0 || (automatic && gap != 0)
            || !ReadWire(WireFeedBox, out double rate) || rate <= 0)
        {
            SetupError.Text = T("Enter positive diameter and feed, with a non-negative gap. For automatic diameter use gap 0.");
            SetupError.Visibility = Visibility.Visible;
            return;
        }
        if (WireRates.Parse(WireRatesBox.Text) is not { } rates)
        {
            SetupError.Text = T("Known speeds: write P and the number of passes, or a condition, each with its feed, e.g. P3 F2  C001 F2.5.");
            SetupError.Visibility = Visibility.Visible;
            return;
        }
        _settings.StraightOutsideCorners = CornersStraightRadio.IsChecked == true;
        _settings.HaasDiameterOffsets = HaasDiameterCheck.IsChecked == true;
        SetupPopup.IsOpen = false;
        bool written = false;
        if (WritesInProgram)
        {
            written = WriteSetup(table, automatic ? null : diameter, gap, rate, rates);
        }
        else
        {
            _settings.WireFeedPerPass = WireAverageCheck.IsChecked != true;
            _settings.WireRates = rates.Count == 0 ? null : new Dictionary<string, double>(rates);
            _settings.WireDiameter = automatic ? null : diameter;
            _settings.WireGap = gap;
            _settings.WireFeedRate = rate;
            _settings.WorkOffsets = table;
        }
        _settings.Save();
        if (!written)
            Reload();
    }

    // ---------------------------------------------------------------- tool editor

    private int _editedTool;

    private void OperationEdit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: OperationRow row } button)
            return;
        if (_toolpath.IsWireEdm)
        {
            SetupPopup.IsOpen = true;
            return;
        }
        int number = row.Operation.Tool;
        _editedTool = number;
        var tool = _toolpath.Tools.GetValueOrDefault(number);
        bool inTable = InToolTable(number), inComment = _toolpath.Settings?.Tools.ContainsKey(number) == true;
        tool ??= row.Operation.FirstMove >= 0
            ? _toolpath.ToolFor(_toolpath.Moves[row.Operation.FirstMove])
            : ToolDefinition.Default(number, 10);

        LatheToolFields.Visibility = _toolpath.IsTurning ? Visibility.Visible : Visibility.Collapsed;
        MillToolFields.Visibility = _toolpath.IsTurning ? Visibility.Collapsed : Visibility.Visible;
        if (_toolpath.IsTurning)
        {
            EditLatheTool(number, tool, inComment, button);
            return;
        }
        ToolEditTable.Visibility = WritesInProgram ? Visibility.Collapsed : Visibility.Visible;
        ToolEditTitle.Text = number == 0 ? T("Tool 0 (no tool change before these moves)") : $"T{number}";
        ToolEditSource.Text = inComment ? T($"From the program's CUTSIGHT comment, which wins over the tool table: {tool.Description}")
            : inTable ? T("From the tool table.")
            : _toolpath.Tools.ContainsKey(number) ? T($"From the program comment: {tool.Description}")
            : T($"Assumed Ø{tool.Diameter:0.###} mm flat end mill. Set the actual tool here.");
        string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        ToolEditShape.SelectedIndex = (int)tool.Shape;
        ToolEditDiameter.Text = F(tool.Diameter);
        ToolEditCorner.Text = F(tool.Shape == ToolShape.Ball ? tool.Diameter / 2 : tool.CornerRadius);
        ToolEditAngle.Text = F(tool.Shape == ToolShape.Drill ? tool.EffectivePointAngle : ToolDefinition.DefaultDrillAngle);
        ToolEditFlute.Text = F(tool.FluteLength);
        ToolEditStickOut.Text = F(tool.StickOut);
        ToolEditHolder.Text = tool.Holder?.ToString() ?? "";
        ToolEditReset.Visibility = inTable || (inComment && WritesInProgram) ? Visibility.Visible : Visibility.Collapsed;
        ToolEditReset.Content = inTable ? T("Use the program's") : T("Remove the comment");
        ToolEditReset.ToolTip = inTable ? T("Remove this tool from the tool table") : T("Take the CUTSIGHT comment of this tool out of the program");
        ToolEditError.Visibility = Visibility.Collapsed;
        UpdateToolEditFields();

        ToolPopup.PlacementTarget = button;
        ToolPopup.IsOpen = true;
        ToolEditDiameter.Focus();
        ToolEditDiameter.SelectAll();
    }

    /// <summary>Whether a tool is the one of the tool table: a CUTSIGHT comment of the program wins over it.</summary>
    private bool InToolTable(int number) => _toolTable.Contains(number) && _toolpath.Settings?.Tools.ContainsKey(number) != true;

    private void ToolEditShape_Changed(object sender, SelectionChangedEventArgs e) => UpdateToolEditFields();

    private void UpdateToolEditFields()
    {
        if (ToolEditCorner is null)
            return; // during InitializeComponent
        var shape = (ToolShape)Math.Max(ToolEditShape.SelectedIndex, 0);
        ToolEditCorner.IsEnabled = shape == ToolShape.Bull;
        ToolEditAngle.IsEnabled = shape == ToolShape.Drill;
    }

    /// <summary>A lathe tool is written as a comment says it; its place is in the program, as the tool table is that of the mill.</summary>
    private void EditLatheTool(int number, ToolDefinition tool, bool inComment, Button button)
    {
        ToolEditTitle.Text = $"T{number:00}";
        ToolEditSource.Text = inComment ? T($"From the program's CUTSIGHT comment: {tool.Description}")
            : tool.Description is "assumed" ? T("Nothing in the program says what this tool is.")
            : T($"From the program comment: {tool.Description}");
        string written = SettingsComments.For(tool, _toolpath.InchUnits).Text;
        ToolEditInsert.Text = tool.Description is "assumed" ? "" : written[(written.IndexOf(' ') + 1)..];
        ToolEditReset.Visibility = inComment ? Visibility.Visible : Visibility.Collapsed;
        ToolEditReset.Content = T("Remove the comment");
        ToolEditReset.ToolTip = T("Take the CUTSIGHT comment of this tool out of the program");
        ToolEditError.Visibility = ToolEditTable.Visibility = Visibility.Collapsed;
        ToolPopup.PlacementTarget = button;
        ToolPopup.IsOpen = true;
        ToolEditInsert.Focus();
        ToolEditInsert.SelectAll();
    }

    private void LatheToolExample_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Content: string example })
            return;
        ToolEditInsert.Text = example;
        ToolEditInsert.Focus();
        ToolEditInsert.CaretIndex = example.Length;
    }

    private void ToolEditSave_Click(object sender, RoutedEventArgs e)
    {
        if (_toolpath.IsTurning)
        {
            string insert = ToolEditInsert.Text.Trim().ToUpperInvariant();
            if (insert.AsSpan().IndexOfAny('(', ')') >= 0 || (ToolDefinition.FromTurningComment(_editedTool, insert) ?? ToolDefinition.FromComment(_editedTool, insert)) is null)
            {
                ShowToolError("Not read as a lathe tool. Write the code of its insert, or one of the examples with your sizes.");
                return;
            }
            ToolPopup.IsOpen = false;
            WriteSettings([new($"T{_editedTool}", $"T{_editedTool} {insert}")], $"T{_editedTool}");
            return;
        }
        static bool Read(TextBox box, out double value) =>
            double.TryParse(box.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value); // "NaN" and "Infinity" parse, but are no size

        var shape = (ToolShape)Math.Max(ToolEditShape.SelectedIndex, 0);
        if (!Read(ToolEditDiameter, out double diameter) || diameter <= 0)
        {
            ShowToolError("The diameter must be a number above 0.");
            return;
        }
        Read(ToolEditCorner, out double corner);
        Read(ToolEditAngle, out double angle);
        Read(ToolEditFlute, out double flute);
        Read(ToolEditStickOut, out double stickOut);
        if (shape == ToolShape.Bull && (corner <= 0 || corner > diameter / 2))
        {
            ShowToolError("A bull nose needs a corner radius above 0 and at most half the diameter.");
            return;
        }
        if (shape == ToolShape.Drill && (angle <= 0 || angle >= 180))
        {
            ShowToolError("The point angle must be between 0° and 180°.");
            return;
        }

        ToolHolder? holder = null;
        if (!string.IsNullOrWhiteSpace(ToolEditHolder.Text) && (holder = ToolHolder.Parse(ToolEditHolder.Text)) is null)
        {
            ShowToolError("A holder is written with a diameter and a length for each step, from the tool up, e.g. D32 L50 D50 L30.");
            return;
        }

        string? comment = _toolpath.Tools.GetValueOrDefault(_editedTool)?.Description;
        var tool = new ToolDefinition(_editedTool, shape, diameter,
            shape == ToolShape.Bull ? corner : 0, Math.Max(flute, 0), Math.Max(stickOut, 0),
            comment is "assumed" ? null : comment, shape == ToolShape.Drill ? angle : 0)
        {
            Holder = holder,
        };
        ToolPopup.IsOpen = false;
        if (WritesInProgram)
        {
            var text = SettingsComments.For(tool, _toolpath.InchUnits);
            WriteSettings([text], text.Key);
            return;
        }
        _toolTable.Set(tool);
        Reload();
    }

    private void ToolEditReset_Click(object sender, RoutedEventArgs e)
    {
        ToolPopup.IsOpen = false;
        if (!InToolTable(_editedTool))
        {
            WriteSettings([], $"T{_editedTool}");
            return;
        }
        _toolTable.Remove(_editedTool);
        Reload();
    }

    private void ShowToolError(LocalText message)
    {
        ToolEditError.Text = message.Local;
        ToolEditError.Visibility = Visibility.Visible;
    }

    /// <summary>Runs the current program again, e.g. after a tool changed.</summary>
    private void Reload()
    {
        if (_text is not null)
            Load(_text, _textPath);
    }

    private string? _textPath;

    private void ShowAllOps_Click(object sender, RoutedEventArgs e)
    {
        _renderer.HiddenOperations.Clear();
        ShowPasses(_ => true);
    }

    private void FoldOps_Click(object sender, RoutedEventArgs e) => ToggleOps();

    // A file dragged onto the viewer opens like Open (the first one, if several).
    private static string? DroppedFile(DragEventArgs e) =>
        e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files
            && File.Exists(files[0]) ? files[0] : null;

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DroppedFile(e) is not null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (DroppedFile(e) is not string path)
            return;
        e.Handled = true;
        if (Path.GetExtension(path).Equals(".stl", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(T("An STL is a part, stock or fixture: load it with Compare, or in the stock setup."), T("CutSight"),
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        OpenFile(path);
    }

    /// <summary>Always in front of other windows; only in a window of its own (not docked in Notepad++).</summary>
    public bool AlwaysOnTop => _settings.AlwaysOnTop;

    private void UpdateOnTopButton()
    {
        bool own = Window.GetWindow(this) is MainWindow;
        OnTopToggle.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
        OnTopToggle.IsChecked = own && _settings.AlwaysOnTop;
    }

    private void OnTop_Click(object sender, RoutedEventArgs e) => SetOnTop(OnTopToggle.IsChecked == true);

    private void SetOnTop(bool on)
    {
        if (Window.GetWindow(this) is not MainWindow window)
            return;
        window.Topmost = on;
        OnTopToggle.IsChecked = on;
        _settings.AlwaysOnTop = on;
        _settings.Save();
    }

    private void ToggleOps()
    {
        SetOpsFolded(OpsPanel.Visibility == Visibility.Visible);
        SaveSettings();
    }

    private void SetOpsFolded(bool folded)
    {
        OpsPanel.Visibility = folded ? Visibility.Collapsed : Visibility.Visible;
        OpsToggle.IsChecked = !folded;
    }

    private void FoldInfo_Click(object sender, RoutedEventArgs e) => ToggleInfo();

    private void ToggleInfo()
    {
        SetInfoFolded(InfoPanel.Visibility == Visibility.Visible);
        SaveSettings();
    }

    private void SetInfoFolded(bool folded)
    {
        InfoPanel.Visibility = folded ? Visibility.Collapsed : Visibility.Visible;
        InfoToggle.IsChecked = !folded;
    }

    // ---------------------------------------------------------------- stock

    private StockBox? _stock;
    private Heightmap? _finalStock;
    private MaterialSimulation? _material;
    private CancellationTokenSource? _stockCancel;
    private IReadOnlyList<Diagnostic> _stockMessages = [];

    private (string Path, DateTime Written, StockBox Stock)? _stlStock;

    /// <summary>The STL stock, read again only when the file changes.</summary>
    private StockBox? StlStock(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return null;
        try
        {
            var written = File.GetLastWriteTimeUtc(path);
            if (_stlStock is { } cached && cached.Path == path && cached.Written == written)
                return cached.Stock;
            var stock = StockBox.FromMesh(StlMesh.Load(path));
            if (!stock.IsValid)
                return null;
            _stlStock = (path, written, stock);
            return stock;
        }
        catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private StockBox? ManualStock()
    {
        if (_settings.StockFromStl)
            return StlStock(_settings.StockStl);
        if (_settings.StockRound)
        {
            if (_settings.StockCylinder is not { Length: 5 } c)
                return null;
            var bar = StockBox.Cylinder(c[0], c[1], c[2], c[3], c[4]);
            return bar.IsValid ? bar : null;
        }
        var a = _settings.StockMin;
        var b = _settings.StockMax;
        if (a is not { Length: 3 } || b is not { Length: 3 })
            return null;
        var box = new StockBox(new Vec3(a[0], a[1], a[2]), new Vec3(b[0], b[1], b[2]));
        return box.IsValid ? box : null;
    }

    /// <summary>
    /// After a new program or stock: the finished part and the rapids through material are
    /// worked out in the background; the simulation's own copy starts again when needed.
    /// </summary>
    private void RecomputeStock()
    {
        _stockCancel?.Cancel();
        _stockCancel = null;
        _previousMaterial = _material ?? _previousMaterial; // its saved states still hold before the first change
        _material = null;
        _finalStock = null;
        (_turnedRun, _turnedSimulation) = (null, null);
        ForgetOtherPart();
        _stockMessages = [];
        _stockContacts = [];
        ShowContacts();
        _stock = StockIsManual ? _toolpath.IsTurning ? ManualBar() : ManualStock() : AutomaticStock();
        RefreshSection();
        if (StockIsManual && _stock is null && StockCheck.IsChecked == true)
            _stockMessages = [new Diagnostic(0, DiagnosticSeverity.Error, "Manual stock unavailable. Check Stock setup. Material removal and stock collisions were not evaluated.")];
        if (StockCheck.IsChecked == true && _stock is not null)
        {
            if (_toolpath.IsTurning)
                RunTurned(_toolpath, _stock);
            else
                RunStock(_toolpath, _stock);
        }
        ShowMessages();
        UpdateStockView();
        if (Clamping.Vise is not null && _stock != _fixtureStock)
            CheckFixture();
    }

    /// <summary>The stock set in the viewer holds, unless the program gives its own in a CUTSIGHT comment.</summary>
    private bool StockIsManual => (_toolpath.IsTurning ? _settings.StockLathe is not null : _settings.StockManual) && _toolpath.Settings?.Stock is null;

    /// <summary>The stock when none is set here; the whole blank of the program when that was asked for this file.</summary>
    private StockBox? AutomaticStock() => StockBox.Automatic(_toolpath, WholeBlank);

    private bool WholeBlank => _path is not null && _settings.WholeBlankFiles?.Contains(ControlChoice.Key(_path)) == true;

    /// <summary>The program's blank is far larger than the cuts, and the stock shown goes around the cuts instead.</summary>
    private bool StockIsFitted => !StockIsManual && !WholeBlank && StockBox.Fitted(_toolpath) is not null;

    private void StockWhole_Click(object sender, RoutedEventArgs e)
    {
        if (_path is null)
            return;
        var files = _settings.WholeBlankFiles ??= [];
        string key = ControlChoice.Key(_path);
        files.Remove(key);
        if (StockWholeCheck.IsChecked == true)
            files.Add(key); // added last: the oldest go first when there are many
        if (files.Count > 300)
            files.RemoveAt(0);
        StockAutoRadio.IsChecked = true;
        _settings.StockManual = false;
        StockCheck.IsChecked = true;
        RecomputeStock();
        SaveSettings();
    }

    private int StockCells => _settings.StockCells > 0 ? Math.Clamp(_settings.StockCells, 200, StockGrid.VeryFine)
        : _stock is null ? StockGrid.Normal : StockGrid.Automatic(_toolpath, _stock);

    /// <summary>The last finished run of the stock, for the next one after an edit to start part of the way in.</summary>
    private StockRun? _lastStockRun;

    /// <summary>The playback simulation before the last edit, until the next one is made from it.</summary>
    private MaterialSimulation? _previousMaterial;

    private async void RunStock(Toolpath toolpath, StockBox stock)
    {
        int cells = StockCells;
        var cancel = new CancellationTokenSource();
        _stockCancel = cancel;
        try
        {
            // After an edit only the moves from the first change on are cut again (from a state saved before it).
            var previous = _lastStockRun;
            var run = await Task.Run(() => MaterialSimulation.Run(toolpath, stock, cells, cancel.Token, previous));
            if (cancel.IsCancellationRequested || !ReferenceEquals(toolpath, _toolpath))
                return;
            _lastStockRun = run;
            var (map, collisions) = (run.Result, run.Collisions);
            _finalStock = map;
            bool estimated = StockIsEstimated(toolpath);
            List<Diagnostic> messages = [.. collisions.Select(DescribeCollision), .. run.RapidCollisions.Select(DescribeCollision), .. CutCheck.Find(run, estimated)];
            if (estimated && !toolpath.IsWireEdm && run.AnyRapid is { } rapid)
            {
                messages.Insert(0, new Diagnostic(rapid.Line,
                    DiagnosticSeverity.Info, $"Rapid checks use estimated stock with top Z{L(stock.Max.Z)} {UnitName}. Verify the actual blank in Stock setup."));
            }
            _stockMessages = messages;
            ShowMessages();
            UpdateStockView();

            var contacts = await Task.Run(() => run.FindContacts(cancel.Token));
            if (cancel.IsCancellationRequested || !ReferenceEquals(toolpath, _toolpath))
                return;
            _stockContacts = contacts;
            ShowContacts();
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>The stock is a guess from the path: neither the program nor the user gives it.</summary>
    private bool StockIsEstimated(Toolpath toolpath) => !StockIsManual && (StockIsFitted || StockBox.FromProgram(toolpath) is null);

    /// <summary>For what is only hit if the rapids of the machine are not straight lines.</summary>
    private static LocalText OnlyIfEachAxis(LocalText message) =>
        $"{message} That is if X, Y and Z rapid each at its own speed; in a straight line this move is clear. Machines tells CutSight how yours does it.";

    private static LocalText NearerIfEachAxis(LocalText message) =>
        $"{message} That is if X, Y and Z rapid each at its own speed. Machines tells CutSight how yours does it.";

    private Diagnostic DescribeCollision(Collision c)
    {
        if (_toolpath.IsTurning)
            return DescribeInBar(c);
        var tool = _toolpath.Tools.GetValueOrDefault(c.Tool);
        LocalText lengths = tool is null ? "" : tool.FluteLength > 0 && tool.StickOut > 0
            ? (LocalText)$" (flute length {tool.EffectiveFluteLength:0.#}, stick-out {tool.EffectiveStickOut:0.#} mm; set the real ones with the tool's pencil)"
            : $" (flute length {tool.EffectiveFluteLength:0.#}, stick-out {tool.EffectiveStickOut:0.#} mm, partly assumed; set the real ones with the tool's pencil)";
        LocalText message = c.Kind switch
        {
            CollisionKind.Rapid => (LocalText)$"Rapid move cuts {c.Depth:0.##} mm into the stock.",
            CollisionKind.Shank => (LocalText)$"T{c.Tool}: material stands {c.Depth:0.##} mm above the flutes, the shank rubs{lengths}.",
            _ => (LocalText)$"T{c.Tool}: the holder hits the material, {c.Depth:0.##} mm deep{lengths}.",
        };
        // With lengths that are only assumed (no FL / SO for the tool) it is a warning: the real tool may well be longer.
        bool assumed = IsAssumed(tool, c.Kind switch { CollisionKind.Shank => ToolPart.Shank, CollisionKind.Holder => ToolPart.Holder, _ => ToolPart.Cutter });
        if (c.IfEachAxis)
            return new Diagnostic(c.Line, DiagnosticSeverity.Warning, OnlyIfEachAxis(message));
        return new Diagnostic(c.Line, assumed ? DiagnosticSeverity.Warning : DiagnosticSeverity.Error, message);
    }

    /// <summary>Stock shown: cut up to the tool while simulating, otherwise the finished part.</summary>
    private void UpdateStockView()
    {
        if (_toolpath.IsTurning)
        {
            _renderer.SetStock(null);
            UpdateTurnedView();
            return;
        }
        _renderer.SetTurned(null, false);
        Heightmap? shown;
        if (StockCheck.IsChecked != true || _stock is null)
        {
            shown = null;
        }
        else if (_simActive && _timeline.MoveCount > 0)
        {
            if (_material is null)
            {
                _material = new MaterialSimulation(_toolpath, _stock, StockCells, _previousMaterial);
                _previousMaterial = null;
            }
            var position = _timeline.Locate(_simTime);
            _material.AdvanceTo(position.MoveIndex, position.Fraction, position.Swing);
            shown = _material.Current;
        }
        else
        {
            shown = _finalStock;
        }
        ApplyPiecesOut(shown, finished: ReferenceEquals(shown, _finalStock));
        UpdateComparison(shown);
        _renderer.SetStock(shown);
        View.InvalidateVisual();
    }

    private void StockCheck_Click(object sender, RoutedEventArgs e)
    {
        if (StockCheck.IsChecked != true)
        {
            _stockCancel?.Cancel();
            _material = null;
        }
        RecomputeStock();
        SaveSettings();
    }

    private void StockSetup_Opened(object sender, RoutedEventArgs e)
    {
        // A lathe has a bar on its axis, and nothing else.
        bool lathe = _toolpath.IsTurning;
        foreach (var part in new FrameworkElement[] { StockManualRadio, StockBlockFields, StockStlRadio, StockStlFields, StockQualityRow,
            StockRoundX, StockRoundY, StockRoundXText, StockRoundYText, StockRoundCentreText })
            part.Visibility = lathe ? Visibility.Collapsed : Visibility.Visible;
        StockRoundBore.Visibility = StockRoundBoreText.Visibility = lathe ? Visibility.Visible : Visibility.Collapsed;
        FixtureSummary.Text = FixtureText() ?? T("none");
        StockAutoText.Text = lathe ? T("Auto: a bar a little larger than what is cut, estimated from the program")
            : T("Auto: the blank in the program (BLK FORM, G30 / G31, G99), otherwise around the cuts, top at Z0 or at the highest cut");
        FixtureButton.Content = lathe ? T("Chuck and tailstock…") : T("Vise and clamps…");
        if (lathe)
        {
            StockWholeCheck.Visibility = StockSetupError.Visibility = Visibility.Collapsed;
            bool set = StockIsManual || (WritesInProgram && _toolpath.Settings?.Stock is not null);
            (StockAutoRadio.IsChecked, StockRoundRadio.IsChecked) = (!set, set);
            FillRoundFields(_stock ?? AutomaticStock());
            return;
        }
        StockAutoRadio.IsChecked = !_settings.StockManual;
        bool oversized = StockBox.Fitted(_toolpath) is not null && _path is not null;
        StockWholeCheck.Visibility = oversized ? Visibility.Visible : Visibility.Collapsed;
        StockWholeCheck.IsChecked = WholeBlank;
        if (oversized && StockBox.FromProgram(_toolpath) is { } blank)
            StockWholeText.Text = T($"The whole blank of the program ({L(blank.Size.X)} × {L(blank.Size.Y)} × {L(blank.Size.Z)} {UnitName})");
        StockManualRadio.IsChecked = _settings.StockManual && !_settings.StockRound && !_settings.StockFromStl;
        StockRoundRadio.IsChecked = _settings.StockManual && _settings.StockRound && !_settings.StockFromStl;
        StockStlRadio.IsChecked = _settings.StockManual && _settings.StockFromStl;
        if (WritesInProgram && _toolpath.Settings?.Stock is { } own)
            (own.Shape == StockShape.Cylinder ? StockRoundRadio : StockManualRadio).IsChecked = true;
        StockStlPath.Text = _settings.StockStl ?? "";
        StockSetupError.Visibility = Visibility.Collapsed;
        FillStockQuality();
        var current = _toolpath.Settings?.Stock ?? ManualStock() ?? _stock;
        FillStockFields(current is { Shape: StockShape.Box or StockShape.Mesh } ? new StockBox(current.Min, current.Max) : AutomaticStock());
        FillRoundFields(current is { Shape: StockShape.Cylinder } ? current : AutomaticStock()?.AsCylinder());
    }

    /// <summary>The levels of quality, with the size of a cell each gives on this stock.</summary>
    private void FillStockQuality()
    {
        StockResolution.Items.Clear();
        Add(T("Automatic"), 0);
        Add(T("Draft"), StockGrid.Draft);
        Add(T("Normal"), StockGrid.Normal);
        Add(T("Fine"), StockGrid.Fine);
        Add(T("Very fine"), StockGrid.VeryFine);
        StockResolution.SelectedIndex = _settings.StockCells switch
        {
            <= 0 => 0,
            <= StockGrid.Draft => 1,
            <= StockGrid.Normal => 2,
            <= StockGrid.Fine => 3,
            _ => 4,
        };

        void Add(string name, int cells)
        {
            string text = name;
            if (_stock is { } stock)
                text += $" · {L(StockGrid.CellSize(stock, cells > 0 ? cells : StockGrid.Automatic(_toolpath, stock)))} {UnitName}";
            StockResolution.Items.Add(new ComboBoxItem { Content = text, Tag = cells });
        }
    }

    private void FillRoundFields(StockBox? bar)
    {
        string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        StockRoundX.Text = bar is null ? "" : F(bar.CentreX);
        StockRoundY.Text = bar is null ? "" : F(bar.CentreY);
        StockRoundD.Text = bar is null ? "" : F(bar.Diameter);
        StockRoundZMin.Text = bar is null ? "" : F(bar.Min.Z);
        StockRoundZMax.Text = bar is null ? "" : F(bar.Max.Z);
        StockRoundBore.Text = F(bar?.Bore ?? 0);
    }

    private void StockPopup_Closed(object sender, EventArgs e) => StockSetupButton.IsChecked = false;

    private void FillStockFields(StockBox? box)
    {
        string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        StockXMin.Text = box is null ? "" : F(box.Min.X);
        StockYMin.Text = box is null ? "" : F(box.Min.Y);
        StockZMin.Text = box is null ? "" : F(box.Min.Z);
        StockXMax.Text = box is null ? "" : F(box.Max.X);
        StockYMax.Text = box is null ? "" : F(box.Max.Y);
        StockZMax.Text = box is null ? "" : F(box.Max.Z);
    }

    private void StockTakeAuto_Click(object sender, RoutedEventArgs e)
    {
        var auto = AutomaticStock();
        FillStockFields(auto);
        FillRoundFields(auto?.AsCylinder());
        if (StockAutoRadio.IsChecked == true)
            (_toolpath.IsTurning ? StockRoundRadio : StockManualRadio).IsChecked = true;
    }

    private static DateTime WrittenAt(string? path)
    {
        try
        {
            return string.IsNullOrEmpty(path) ? default : File.GetLastWriteTimeUtc(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return default;
        }
    }

    private void StockStlBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = T("Stock (STL)"), Filter = StlFilter };
        if (dialog.ShowDialog() == true)
        {
            StockStlPath.Text = dialog.FileName;
            StockStlRadio.IsChecked = true;
        }
    }

    /// <summary>The numbers typed in some of the stock's fields, or null (and a message) when one is not a number.</summary>
    private double[]? StockNumbers(params TextBox[] fields)
    {
        var values = new double[fields.Length];
        for (int k = 0; k < fields.Length; k++)
        {
            if (!double.TryParse(fields[k].Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out values[k])
                || !double.IsFinite(values[k]))
            {
                ShowStockError("Every field needs a number.");
                return null;
            }
        }
        return values;
    }

    /// <summary>The block typed in: X, Y, Z min and then max; null (and a message) when it is not one.</summary>
    private double[]? TypedBlock()
    {
        if (StockNumbers(StockXMin, StockYMin, StockZMin, StockXMax, StockYMax, StockZMax) is not { } values)
            return null;
        if (new StockBox(new Vec3(values[0], values[1], values[2]), new Vec3(values[3], values[4], values[5])).IsValid)
            return values;
        ShowStockError("Each max must be larger than its min.");
        return null;
    }

    /// <summary>The round bar typed in: centre X and Y, diameter, Z min and max; null (and a message) when it is not one.</summary>
    private double[]? TypedBar()
    {
        if (StockNumbers(StockRoundX, StockRoundY, StockRoundD, StockRoundZMin, StockRoundZMax) is not { } values)
            return null;
        if (values[2] > 0 && values[4] > values[3])
            return values;
        ShowStockError("The diameter must be above 0 and Z max above Z min.");
        return null;
    }

    private void ApplyBar()
    {
        StockBox? typed = null;
        if (StockRoundRadio.IsChecked == true)
        {
            if (StockNumbers(StockRoundD, StockRoundBore, StockRoundZMin, StockRoundZMax) is not { } v)
                return;
            typed = StockBox.Cylinder(0, 0, v[0], v[2], v[3]) with { Bore = v[1] };
            if (v[0] <= 0 || !typed.IsValid)
            {
                ShowStockError("The diameter must be above 0 and larger than the hole, and Z max above Z min.");
                return;
            }
            if (!WritesInProgram)
                _settings.StockLathe = v;
        }
        else if (!WritesInProgram)
        {
            _settings.StockLathe = null;
        }
        StockSetupButton.IsChecked = false;
        StockCheck.IsChecked = true;
        if (!WritesInProgram || !WriteSettings(typed is not null && SettingsComments.For(typed, _toolpath.InchUnits) is { } text ? [text] : [], SettingsComments.Stock))
            RecomputeStock();
        SaveSettings();
    }

    private void StockApply_Click(object sender, RoutedEventArgs e)
    {
        if (_toolpath.IsTurning)
        {
            ApplyBar();
            return;
        }
        bool write = WritesInProgram, stl = StockStlRadio.IsChecked == true;
        StockBox? typed = null;
        if (StockManualRadio.IsChecked == true)
        {
            if (TypedBlock() is not { } v)
                return;
            typed = new StockBox(new Vec3(v[0], v[1], v[2]), new Vec3(v[3], v[4], v[5]));
            if (!write)
                (_settings.StockMin, _settings.StockMax) = (v[..3], v[3..]);
        }
        else if (StockRoundRadio.IsChecked == true)
        {
            if (TypedBar() is not { } v)
                return;
            typed = StockBox.Cylinder(v[0], v[1], v[2], v[3], v[4]);
            if (!write)
                _settings.StockCylinder = v;
        }
        else if (stl)
        {
            if (StlStock(StockStlPath.Text) is null)
            {
                ShowStockError("Choose an STL file that can be read (Browse…).");
                return;
            }
            _settings.StockStl = StockStlPath.Text;
        }
        _settings.StockCells = StockResolution.SelectedItem is ComboBoxItem { Tag: int cells } ? cells : 0;
        if (!write || typed is null) // an STL has no place in a comment, and without one the stock set here would come back
        {
            _settings.StockManual = StockAutoRadio.IsChecked != true;
            _settings.StockRound = StockRoundRadio.IsChecked == true;
            _settings.StockFromStl = stl;
        }
        StockSetupButton.IsChecked = false;
        StockCheck.IsChecked = true;
        if (!write || !WriteSettings(typed is not null && SettingsComments.For(typed, _toolpath.InchUnits) is { } text ? [text] : [], SettingsComments.Stock))
            RecomputeStock();
        SaveSettings();
    }

    private void ShowStockError(LocalText message)
    {
        StockSetupError.Text = message.Local;
        StockSetupError.Visibility = Visibility.Visible;
    }

    // ---------------------------------------------------------------- program

    /// <summary>
    /// Opens a program (Open, or a file dropped on the viewer): shown here at once, and opened in
    /// Notepad++ too when it is connected, so the code is there to read and edit.
    /// </summary>
    private void OpenFile(string path)
    {
        try
        {
            OpenProgram(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(ex.Message, "CutSight", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenProgram(string path)
    {
        string text = ProgramFile.Read(File.ReadAllBytes(path)).Text;
        _editorRevision = null;
        Load(text, path);
        if (_bridge.IsConnected)
            _ = _bridge.SendAsync(new OpenMessage(Path.GetFullPath(path)));
    }

    /// <summary>Heidenhain point tables are asked for with their extension: NAME.PNT often stands beside NAME.H.</summary>
    private const string PointTableExtension = ".pnt";

    private static readonly string[] ProgramExtensions =
        ["", ".nc", ".ngc", ".tap", ".cnc", ".gcode", ".mpf", ".spf", ".eia", ".iso", ".i", ".pm", ".prg", ".ptp", ".h", ".hc", ".txt"];

    private static string ProgramFilter =>
        $"G-code|{string.Join(';', ProgramExtensions.Where(e => e.Length > 0).Select(e => "*" + e))}|{T("All files")} (*.*)|*.*";

    private static string StlFilter => $"STL (*.stl)|*.stl|{T("All files")} (*.*)|*.*";

    /// <summary>
    /// Subprograms in files next to the program: O2001, O2001.nc, 2001.nc… (any case, the usual
    /// extensions). Null when the program has no folder (an unsaved document).
    /// </summary>
    private static Func<int, (string Text, string Name)?>? SubprogramFiles(string? path) =>
        HasFolder(path) ? number => ProgramBeside(path!, [$"O{number:0000}", $"O{number}", $"{number:0000}", $"{number}"]) : null;

    /// <summary>Programs called by name in files next to this one: LinuxCNC's o&lt;name&gt; call reads name.ngc, Heidenhain's CALL PGM NAME.H reads name.h, SEL PATTERN name.pnt.</summary>
    private static Func<string, (string Text, string Name)?>? NamedSubprogramFiles(string? path) =>
        HasFolder(path) ? name => ProgramBeside(path!, [name]) : null;

    private static bool HasFolder(string? path) => path is not null && Directory.Exists(Path.GetDirectoryName(path));

    /// <summary>A program file with one of these names (without extension) in the folder of <paramref name="path"/>.</summary>
    private static (string Text, string Name)? ProgramBeside(string path, string[] names)
    {
        try
        {
            // Several with this name (1.tap, 1.i): the one with the program's own extension first.
            string own = Path.GetExtension(path);
            foreach (string file in Directory.EnumerateFiles(Path.GetDirectoryName(path)!)
                .OrderBy(f => Path.GetExtension(f).Equals(own, StringComparison.OrdinalIgnoreCase) ? 0 : 1))
            {
                string name = Path.GetFileName(file);
                string ext = Path.GetExtension(name);
                string stem = Path.GetFileNameWithoutExtension(name);
                if (PointTableExtension.Equals(ext, StringComparison.OrdinalIgnoreCase))
                {
                    if (names.Contains(name, StringComparer.OrdinalIgnoreCase))
                        return (File.ReadAllText(file), name);
                    continue;
                }
                if (!ProgramExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
                    continue;
                if (names.Any(n => string.Equals(n, stem, StringComparison.OrdinalIgnoreCase))
                    && !string.Equals(file, path, StringComparison.OrdinalIgnoreCase))
                    return (File.ReadAllText(file), name);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    /// <summary>How a program is read: its control, and the tools, offsets and wire set in the viewer.</summary>
    private InterpreterOptions OptionsFor(string? path, CancellationToken cancel) => ControlChoice.Apply(WithMachines(_options), ControlFor(path)) with
    {
        CancellationToken = cancel,
        WireDiameter = _settings.WireDiameter,
        WireGap = _settings.WireGap,
        WireFeedRate = _settings.WireFeedRate,
        WireFeedIsAverage = !_settings.WireFeedPerPass,
        WireRates = _settings.WireRates ?? [],
        Tools = new Dictionary<int, ToolDefinition>(_toolTable.Tools),
        SubprogramSource = SubprogramFiles(path),
        NamedSubprogramSource = NamedSubprogramFiles(path),
        OutsideCorners = _settings.StraightOutsideCorners ? OutsideCorners.Straight : OutsideCorners.Arc,
        HaasDiameterOffsets = _settings.HaasDiameterOffsets,
        WorkOffsets = (_settings.WorkOffsets ?? new())
            .Where(kv => kv.Value is { Length: 3 })
            .ToDictionary(kv => kv.Key, kv => new Vec3(kv.Value[0], kv.Value[1], kv.Value[2])),
    };

    private async void Load(string text, string? path, bool tooLarge = false)
    {
        _parseCancel?.Cancel();
        ResetAnalysis();
        using var cancel = new CancellationTokenSource();
        _parseCancel = cancel;
        UpdateDxfItem();
        bool newFile = !string.Equals(path, _path, StringComparison.OrdinalIgnoreCase);
        _text = tooLarge ? null : text;
        _textPath = path; // Reload runs this text with its own path, even while it is still being read
        var options = OptionsFor(path, cancel.Token);
        RememberProgram(path, tooLarge ? null : text);
        Toolpath toolpath;
        try
        {
            IReadOnlyDictionary<string, LocalText>? codes = null;
            toolpath = tooLarge ? Toolpath.Empty : await Task.Run(() =>
            {
                var result = Interpreter.Run(text, options);
                // What the program's codes do on its control, for the tips in Notepad++.
                codes = CodeReference.UsedIn(text.Split('\n'), result.Dialect, result.IsWireEdm);
                return result;
            }, cancel.Token);
            _editorCodes = codes;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A bug in the interpreter must not take the viewer down: show it as the program's error.
            toolpath = Toolpath.Failed($"The program could not be read: {ex.Reason()}");
        }
        finally
        {
            if (ReferenceEquals(_parseCancel, cancel))
                _parseCancel = null;
        }
        if (cancel.IsCancellationRequested)
            return;

        _documentTooLarge = tooLarge;
        // The time belongs to the moves: whatever looks for the current move from here on finds one of this program.
        _toolpath = toolpath;
        (_fixtureHits, _fixturePasses, _fixtureMessages) = (null, [], []); // those of the program before
        (_stockContacts, _fixtureContacts) = ([], []);
        _stateLine = -1;
        _timeline = new ToolpathTimeline(toolpath, toolpath.RapidFeedRate);
        FollowKept(newFile || tooLarge);
        _programHoles = null;
        // Program picks are moves of the old path; stock points stay while editing the same file.
        _picks.Clear();
        _hover = null;
        _stockHover = null;
        _recentArcs.Clear();
        if (MeasuringProgram)
            ShowProgramMeasure();
        UpdateDxfItem();
        if (newFile || tooLarge)
        {
            _renderer.HiddenOperations.Clear();
            _hiddenPasses.Clear();
            _piecesOut.Clear(); // they were pieces of another part
            UpdatePieceCard();
            ClearMeasure(); // points picked on another part
        }
        _piecesApplied.Clear();
        _path = path;
        UpdateControlMenu();
        FindPasses();
        _renderer.SetToolpath(toolpath);
        LegendList.ItemsSource = _renderer.Legend;
        _settingSlider = true;
        try
        {
            // A WPF slider throws on NaN or infinity (a feed too small to finish); the slider would stay locked.
            double total = _timeline.TotalSeconds;
            TimeSlider.Maximum = double.IsFinite(total) ? Math.Max(total, 1e-6) : double.MaxValue / 4;
        }
        finally
        {
            _settingSlider = false;
        }
        if (newFile || toolpath.IsWireEdm != _wireSpeed)
            UseSpeedOf(toolpath.IsWireEdm);
        AnalyzeButton.IsEnabled = !tooLarge && !string.IsNullOrWhiteSpace(text);
        bool resume = !newFile && !tooLarge && _simActive;
        if (newFile || tooLarge)
            StopSimulation();
        else if (_simActive)
            _simTime = Math.Min(_simTime, _timeline.TotalSeconds);
        UpdateClock();
        if (newFile)
            _fitPending = FitTarget.Toolpath;
        UseViewOf(toolpath);

        FileTitle.Text = path is null ? T("Untitled") : Path.GetFileName(path);
        FileTitle.ToolTip = path;
        TitleChanged?.Invoke(path is null ? "CutSight" : $"{Path.GetFileName(path)} – CutSight");
        UpdateOperations();
        UpdateWirePanel();
        UpdateEditCard();
        // Only now, with the operations and passes of this program: these also tell the editor which lines are the current operation.
        // A caret message can arrive while a new document is being interpreted.
        // Refresh both the highlighted path and the readout from this same result.
        HighlightLine(_highlightLine, fromEditor: true);
        RecomputeStock(); // also shows the summary and messages
        CheckFixture(); // the vise stands at the new stock
        // Only now: before RecomputeStock the material simulation is still the previous program's.
        if (resume)
            ApplySimulation();
        View.InvalidateVisual();
    }

    /// <summary>
    /// A lathe is seen as its operator sees it, straight on the plane of the moves. What only a mill or a wire machine has is off.
    /// </summary>
    private void UseViewOf(Toolpath toolpath)
    {
        CompareButton.IsEnabled = PieceButton.IsEnabled = !toolpath.IsTurning;
        if (_camera.Lathe == toolpath.IsTurning)
            return;
        SectionButton.IsChecked = toolpath.IsTurning; // a part is seen best with a quarter cut away
        _camera.Lathe = toolpath.IsTurning;
        SetView(toolpath.IsTurning ? StandardView.Front : StandardView.Isometric);
    }

    private long? _editorRevision;
    private DiagnosticsMessage? _lastSent;
    private IReadOnlyDictionary<string, LocalText>? _editorCodes, _sentCodes;

    private void PublishDiagnostics(IReadOnlyList<Diagnostic> messages)
    {
        PublishOperation();
        if (_editorRevision is not long revision || !_bridge.IsConnected || _parseCancel is not null)
            return;
        var items = messages.Where(d => d.Line >= 0 && d.Severity != DiagnosticSeverity.Info)
            .Select(d => new EditorDiagnostic(d.Line, d.Severity == DiagnosticSeverity.Error ? "error" : "warning", d.Text.Local))
            .ToArray();
        string path = _path ?? "";
        if (_lastSent is { } last && last.Path == path && last.Revision == revision && items.SequenceEqual(last.Items)
            && ReferenceEquals(_sentCodes, _editorCodes))
            return;
        _sentCodes = _editorCodes;
        _lastSent = new DiagnosticsMessage(path, items, revision, _editorCodes?.ToDictionary(c => c.Key, c => c.Value.Local));
        _ = _bridge.SendAsync(_lastSent);
    }

    /// <summary>Summary and messages: the program's, then what the material removal found.</summary>
    private void ShowMessages()
    {
        var messages = _toolpath.Diagnostics.Concat(_stockMessages).Concat(_fixtureMessages).ToList();
        if (_documentTooLarge)
            messages.Insert(0, new Diagnostic(0, DiagnosticSeverity.Error, "Notepad++ document exceeds the 64 MiB sync limit. No program simulated."));
        PublishDiagnostics(messages);
        string summary = Describe(_toolpath, messages);
        if (_toolpath.Wire is { } wire)
        {
            var c = CultureInfo.InvariantCulture;
            summary = T($"Wire EDM · {wire.Offsets.Count} {wire.Offsets.Count:offset register|offset registers} · TP {wire.TableToProgram?.ToString("0.###", c) ?? "—"} · TN {wire.TableToNext?.ToString("0.###", c) ?? "—"}")
                + Environment.NewLine + summary;
        }
        if (_stock is { } stock && StockCheck.IsChecked == true)
        {
            summary += Environment.NewLine + StockSummary(stock);
            if (!StockIsManual && !_toolpath.IsWireEdm && !_toolpath.Bounds.IsEmpty
                && _toolpath.Bounds.Min.Z >= stock.Max.Z)
                summary += Environment.NewLine + T($"Path at or above stock top Z{L(stock.Max.Z)} {UnitName}. No material removed.");
        }
        Summary.Text = summary;
        UpdateChecks();
        RefreshMessages(messages);
        int errors = messages.Count(d => d.Severity == DiagnosticSeverity.Error);
        int warnings = messages.Count(d => d.Severity == DiagnosticSeverity.Warning);
        PillText.Text = $"⛔ {errors}  ⚠ {warnings}";
        UpdateMessagesTab(errors, warnings);
    }

    private string StockSummary(StockBox stock)
    {
        var size = stock.Size;
        LocalText from = stock.Shape == StockShape.Mesh ? (LocalText)$"STL {Path.GetFileName(_settings.StockStl)}"
            : StockIsManual ? "set" : StockBox.FromProgram(_toolpath) is null ? "auto" : StockIsFitted ? "around the cuts" : "from the program";
        return (stock.Shape == StockShape.Cylinder ? T($"Stock Ø{size.X:0.###} × {size.Z:0.###} mm ({from})")
                : T($"Stock {size.X:0.###} × {size.Y:0.###} × {size.Z:0.###} mm ({from})"))
            + (StockIsPending ? " · " + T("cutting…") : _finalStock is null ? "" : " · " + T($"cell {_finalStock.Cell:0.###} mm"));
    }

    private static string Describe(Toolpath t, IReadOnlyList<Diagnostic> messages)
    {
        var s = t.Statistics;
        var size = t.Bounds.Size;
        int errors = messages.Count(d => d.Severity == DiagnosticSeverity.Error);
        int warnings = messages.Count(d => d.Severity == DiagnosticSeverity.Warning);
        var c = CultureInfo.InvariantCulture;
        double k = t.InchUnits ? 1 / 25.4 : 1;
        string u = t.InchUnits ? "in" : "mm";
        string f = t.InchUnits ? "0.####" : "0.###";
        return string.Join(Environment.NewLine,
            T($"{t.LineCount:N0} {t.LineCount:line|lines} · {t.Moves.Count:N0} {t.Moves.Count:move|moves}") + (t.InchUnits ? " · " + T("inch (G20)") : ""),
            T($"Feed {s.FeedLength * k:0.#} {u} · rapid {s.RapidLength * k:0.#} {u}"),
            T($"Estimated time {ToolpathTimeline.FormatDuration(s.EstimatedTime)} (no acceleration)"),
            t.Bounds.IsEmpty ? T("No motion") : t.IsTurning ? T($"Size Ø {(2 * t.Bounds.Max.X * k).ToString(f, c)} · Z {(size.Z * k).ToString(f, c)} {u}")
                : T($"Size X {(size.X * k).ToString(f, c)} · Y {(size.Y * k).ToString(f, c)} · Z {(size.Z * k).ToString(f, c)} {u}"),
            T($"{errors} {errors:error|errors} · {warnings} {warnings:warning|warnings}"))
            + (DescribeMachine(t) is { } machine ? Environment.NewLine + machine : "");
    }

    private void HighlightLine(int line, bool fromEditor)
    {
        if (!fromEditor || line != _highlightLine)
            _selectedLast = -1;
        _highlightLine = line;
        if (line != _stateLine)
            _stateLine = -1;
        SelectCurrentOperation();
        _renderer.SetHighlight(_toolpath, line, last: _selectedLast);
        View.InvalidateVisual();

        bool programmed = _renderer.Mode == PathMode.Programmed;
        IReadOnlyList<int> moves = line < 0 ? []
            : programmed ? _toolpath.ProgrammedMovesOnLine(line) : _toolpath.MovesOnLine(line);
        SelectionStatus.ToolTip = null;
        if (_selectedLast > line)
        {
            SelectionStatus.Text = T($"Lines {line + 1}–{_selectedLast + 1}");
            return;
        }
        if (line < 0)
            SelectionStatus.Text = T("Click a move or a cut surface to find its line.");
        else if (moves.Count == 0)
            SelectionStatus.Text = T($"Line {line + 1}: no motion");
        else
        {
            var m = (programmed ? _toolpath.ProgrammedMoves : _toolpath.Moves)[moves[0]];
            if (!programmed && m.IsRapid && _toolpath.Rapids == RapidShape.EachAxis)
            {
                // A rapid with corners is one move of the program.
                m = _toolpath.ProgrammedMoves[m.ProgramIndex];
                moves = _toolpath.ProgrammedMovesOnLine(line);
            }
            string compensation = m.Compensation == CutterCompensation.Off || m.CompensationRadius <= 0
                ? ""
                : string.Format(CultureInfo.InvariantCulture, "  {0} R{1} {2}",
                    m.Compensation == CutterCompensation.Left ? "G41" : "G42", L(m.CompensationRadius),
                    programmed ? T("(programmed contour; the tool runs beside it)") : _toolpath.IsTurning ? T("(tool tip)") : T("(tool centre)"));
            string P(Vec3 v) => _toolpath.IsTurning ? $"(X{L(2 * v.X)}, Z{L(v.Z)})" : $"({L(v.X)}, {L(v.Y)}, {L(v.Z)})";
            string tool = _toolpath.IsWireEdm ? _toolpath.WireRegister(m.Tool) : $"T{m.Tool}";
            string speed = m.IsRapid ? "" : "  " + (_toolpath.IsTurning ? FeedOf(m) : FormattableString.Invariant($"F{(_toolpath.InchUnits ? m.Feed / 25.4 : m.Feed):0.###}"));
            LocalText kind = m.Kind switch
            {
                MoveKind.Rapid => "Rapid",
                MoveKind.Linear => "Linear",
                MoveKind.ArcClockwise => "Arc, clockwise",
                _ => "Arc, counter-clockwise",
            };
            string details = $"{T($"Line {line + 1}")}: {kind.Local} {P(m.Start)} → {P(m.End)}{speed}  {tool}{compensation}";
            string count = moves.Count > 1 ? " " + T($"(1 of {moves.Count})") : "";
            if (m.IsArc)
            {
                string direction = m.Kind == MoveKind.ArcClockwise ? "G02" : "G03";
                var (radius, endRadius) = ArcMath.Radii(m);
                var (u, v, _) = ArcMath.InPlane(m.Center, m);
                string axes = m.Plane.ToString();
                string centre = _toolpath.IsTurning ? $"X{L(2 * m.Center.X)} Z{L(m.Center.Z)}" : $"{axes[0]}{L(u)} {axes[1]}{L(v)}";
                double angle = Math.Abs(ArcMath.Sweep(m)) * 180 / Math.PI;
                string sweep = angle.ToString("0.###", CultureInfo.InvariantCulture);
                string geometry = $"{direction} {axes}  R{L(radius)}  Ø{L(2 * radius)}  {sweep}°  {T("Length")} {L(m.Length)} {UnitName}";
                SelectionStatus.Text = $"{T($"Line {line + 1}")}{count}: {geometry}  {T("Centre")} {centre}{speed}  {tool}{compensation}";
                SelectionStatus.ToolTip = $"{details}\n{geometry}\n{T("Centre")} {centre} · {T("End radius")} {L(endRadius)} {UnitName}";
            }
            else
            {
                SelectionStatus.Text = details + count;
                SelectionStatus.ToolTip = $"{details}\n{T("Length")} {L(m.Length)} {UnitName}";
            }
        }

        UpdateMachine();
        if (!fromEditor)
            _ = _bridge.SendAsync(new GotoMessage(line));
    }

    // ---------------------------------------------------------------- bridge

    private LocalText _bridgeText = "Notepad++: not connected";

    private void ShowBridge(LocalText text)
    {
        _bridgeText = text;
        BridgeStatus.Text = text.Local;
    }

    private void OnBridgeMessage(BridgeMessage message)
    {
        switch (message)
        {
            case HelloMessage hello:
                ShowBridge($"Notepad++: connected ({hello.Client})");
                break;
            case DocumentMessage document:
                _selectedLast = -1;
                _documentCame?.Invoke(document.Path);
                _editorRevision = document.Revision;
                _lastSent = null;
                _lastOperation = null;
                Load(document.Text, string.IsNullOrEmpty(document.Path) ? null : document.Path, document.TooLarge);
                break;
            case EditedMessage edited:
                _editAnswered?.Invoke(edited);
                break;
            case SelectionMessage selection:
                _highlightLine = selection.First;
                _selectedLast = selection.Last;
                HighlightLine(selection.First, fromEditor: true);
                break;
            case CaretMessage caret:
                bool hadSelection = _selectedLast >= 0;
                _selectedLast = -1;
                if (caret.Line == _stateLine && !hadSelection)
                    break; // the answer to a click in the readout: the tool stays where it is
                if (_simActive && !_playing && _toolpath.MovesOnLine(caret.Line) is { Count: > 0 } onLine)
                {
                    // Paused simulation: put the tool at the end of the line the caret is on.
                    _simTime = EndOf(onLine[^1]);
                    _simLine = caret.Line;
                    ApplySimulation();
                    HighlightLine(caret.Line, fromEditor: true);
                }
                else if (hadSelection || caret.Line != _highlightLine)
                {
                    HighlightLine(caret.Line, fromEditor: true);
                }
                break;
        }
    }

    // ---------------------------------------------------------------- rendering

    private void View_Render(TimeSpan delta)
    {
        float aspect = (float)(ViewHost.ActualWidth / Math.Max(1, ViewHost.ActualHeight));
        if (_fitPending != FitTarget.None && ViewHost.ActualWidth > 0 && ViewHost.ActualHeight > 0)
        {
            var (min, max) = _renderer.LocalBounds;
            if (_stock is { } stock && (_fitPending == FitTarget.Stock || StockCheck.IsChecked == true))
            {
                var bounds = new Bounds3(stock.Min, stock.Max);
                if (_fitPending == FitTarget.Toolpath)
                    bounds = bounds.Union(_toolpath.Bounds);
                (min, max) = (_renderer.ToLocal(bounds.Min), _renderer.ToLocal(bounds.Max));
            }
            _camera.Fit(min, max, aspect);
            _fitPending = FitTarget.None;
        }
        DrawViewCube();
        var viewProjection = _camera.ViewProjection(aspect);
        _renderer.Render(viewProjection, _camera.ViewHeight, -_camera.Forward);
        GiveFrame();
        DrawMeasureOverlay(viewProjection, (float)ViewHost.ActualWidth, (float)ViewHost.ActualHeight);
    }

    private void Fit(FitTarget target = FitTarget.Toolpath)
    {
        _fitPending = target;
        View.InvalidateVisual();
    }

    // ---------------------------------------------------------------- simulation

    private double EndOf(int moveIndex) =>
        Math.Max(_timeline.StartOf(moveIndex), _timeline.StartOf(moveIndex + 1) - 1e-9);

    private void ApplySimulation(bool fromSlider = false)
    {
        if (!_simActive || _timeline.MoveCount == 0)
        {
            _renderer.ClearSimulation();
            View.InvalidateVisual();
            return;
        }

        var position = _timeline.Locate(_simTime);
        _renderer.SetSimulation(_toolpath, position);
        SelectCurrentOperation();
        UpdateStockView();
        if (!fromSlider)
        {
            _settingSlider = true;
            try
            {
                if (double.IsFinite(_simTime))
                    TimeSlider.Value = _simTime;
            }
            finally
            {
                _settingSlider = false;
            }
        }
        UpdateClock();

        int line = position.MoveIndex >= 0 ? _toolpath.Moves[position.MoveIndex].Line : -1;
        if (line != _simLine)
        {
            _simLine = line;
            HighlightLine(line, fromEditor: true);
            FollowInEditor(force: !_playing);
        }
        UpdateMachine(position);
        View.InvalidateVisual();
    }

    /// <summary>Moves the Notepad++ caret with the tool, at most ten times a second while playing.</summary>
    private void FollowInEditor(bool force)
    {
        if (FollowEditor.IsChecked != true || _simLine < 0)
            return;
        long now = Environment.TickCount64;
        if (!force && now - _lastFollowTicks < 100)
            return;
        _lastFollowTicks = now;
        _ = _bridge.SendAsync(new GotoMessage(_simLine, Follow: true));
    }

    private void UpdateClock()
    {
        static string Format(double seconds)
        {
            var time = seconds >= TimeSpan.MaxValue.TotalSeconds ? TimeSpan.MaxValue : TimeSpan.FromSeconds(seconds);
            return seconds >= 3600 ? ToolpathTimeline.FormatDuration(time) : time.ToString(@"mm\:ss\.f", CultureInfo.InvariantCulture);
        }
        SimClock.Text = $"{Format(_simActive ? _simTime : 0)} / {Format(_timeline.TotalSeconds)}";
    }

    private void Play()
    {
        if (_timeline.MoveCount == 0)
            return;
        if (!_simActive || _simTime >= _timeline.TotalSeconds - 1e-9)
            _simTime = 0;
        _simActive = true;
        if (_playing)
            return;
        _playing = true;
        PlayButton.Content = "\uE769";
        _clock.Restart();
        _lastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += OnFrame;
        ApplySimulation();
    }

    private void Pause()
    {
        if (!_playing)
            return;
        _playing = false;
        PlayButton.Content = "\uE768";
        CompositionTarget.Rendering -= OnFrame;
        FollowInEditor(force: true);
        if (_piecesOut.Count > 0)
            UpdateStockView(); // while playing they are taken out now and then only
    }

    private void StopSimulation()
    {
        Pause();
        _simActive = false;
        _simTime = 0; // stepping after Stop starts from the beginning, as the clock shows
        _simLine = -1;
        _settingSlider = true;
        TimeSlider.Value = 0;
        _settingSlider = false;
        _renderer.ClearSimulation();
        UpdateStockView();
        UpdateMachine();
        UpdateClock();
        View.InvalidateVisual();
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = _clock.Elapsed;
        double dt = Math.Min((now - _lastFrame).TotalSeconds, 0.1);
        _lastFrame = now;
        _simTime += dt * _speed;
        if (_simTime >= _timeline.TotalSeconds)
        {
            _simTime = _timeline.TotalSeconds;
            Pause();
        }
        ApplySimulation();
    }

    private void JumpTo(double seconds)
    {
        _simActive = true;
        _simTime = Math.Clamp(seconds, 0, _timeline.TotalSeconds);
        ApplySimulation();
    }

    private void StepForward()
    {
        if (_timeline.MoveCount == 0)
            return;
        var p = _timeline.Locate(_simActive ? _simTime : 0);
        int index = _simActive && p.Fraction >= 1 - 1e-6 && p.Swing >= 1 - 1e-6 ? p.MoveIndex + 1 : p.MoveIndex;
        Pause();
        JumpTo(EndOf(Math.Min(index, _timeline.MoveCount - 1)));
    }

    private void StepBack()
    {
        if (_timeline.MoveCount == 0)
            return;
        if (!_simActive)
            return; // nothing before the start
        var p = _timeline.Locate(_simTime);
        Pause();
        JumpTo(p.MoveIndex <= 0 ? 0 : EndOf(p.MoveIndex - 1));
    }

    private void SimPlay_Click(object sender, RoutedEventArgs e)
    {
        if (_playing) Pause();
        else Play();
    }

    private void SimStart_Click(object sender, RoutedEventArgs e)
    {
        Pause();
        JumpTo(0);
    }

    private void SimEnd_Click(object sender, RoutedEventArgs e)
    {
        Pause();
        JumpTo(_timeline.TotalSeconds);
    }

    private void SimStepBack_Click(object sender, RoutedEventArgs e) => StepBack();

    private void SimStepForward_Click(object sender, RoutedEventArgs e) => StepForward();

    private void SimStop_Click(object sender, RoutedEventArgs e) => StopSimulation();

    private void TimeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_settingSlider || !IsLoaded)
            return;
        _simActive = true;
        _simTime = e.NewValue;
        ApplySimulation(fromSlider: true);
    }

    private readonly ToolTip _timeTip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Top, IsHitTestVisible = false };

    /// <summary>Over the time bar: the operation there, its tool and time, the moment and the line of the program.</summary>
    private void TimeSlider_MouseMove(object sender, MouseEventArgs e)
    {
        if (OperationStrip.TrackOf(TimeSlider) is not { } track || _toolpath.Moves.Count == 0)
            return;
        double seconds = Math.Clamp(track.ValueFromPoint(e.GetPosition(track)), 0, _timeline.TotalSeconds);
        if (!double.IsFinite(seconds) || _timeline.OperationAt(seconds) is not { } operation
            || OperationsList.Items.OfType<OperationRow>().FirstOrDefault(r => r.Operation == operation) is not { } row)
            return;
        int line = _toolpath.Moves[Math.Max(0, _timeline.Locate(seconds).MoveIndex)].Line + 1;
        _timeTip.Content = $"{row.Title}\n{row.Detail} · {row.Time}\n" + T($"Here: {ToolpathTimeline.FormatDuration(TimeSpan.FromSeconds(Math.Min(seconds, 1e9)))}, line {line}");
        _timeTip.PlacementTarget = TimeSlider;
        _timeTip.HorizontalOffset = e.GetPosition(TimeSlider).X - _timeTip.ActualWidth / 2;
        _timeTip.IsOpen = true;
    }

    private void TimeSlider_MouseLeave(object sender, MouseEventArgs e) => _timeTip.IsOpen = false;

    private void SpeedSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (SpeedText is null)
            return; // during InitializeComponent
        _speed = SnapSpeed(Math.Pow(10, e.NewValue));
        SpeedText.Text = FormatSpeed(_speed);
        if (!_initializing && !_settingSpeed)
        {
            if (_wireSpeed)
                _settings.WireSpeed = _speed;
            else
                _settings.MillSpeed = _speed;
            _saveTimer.Stop();
            _saveTimer.Start();
        }
    }

    private void SpeedSlider_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        NudgeSpeed(Math.Sign(e.Delta));
        e.Handled = true;
    }

    /// <summary>Back to real time for a mill, to the speed that fits the program for a wire.</summary>
    private void SpeedSlider_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (!_wireSpeed)
        {
            SpeedSlider.Value = 0;
            return;
        }
        _settings.WireSpeed = null;
        UseSpeedOf(wire: true);
        SaveSettings();
    }

    /// <summary>The slider is for a wire program: it has its own speed and range.</summary>
    private bool _wireSpeed;

    /// <summary>The slider is moved by the program, not by the user.</summary>
    private bool _settingSpeed;

    /// <summary>
    /// Milling and wire EDM have each their own speed: at the one that shows a wire move, a mill is done before it is seen.
    /// </summary>
    private void UseSpeedOf(bool wire)
    {
        _wireSpeed = wire;
        var (slowest, fastest) = wire ? (WirePace.Slowest, WirePace.Fastest) : (0.1, 500);
        double speed = wire ? _settings.WireSpeed ?? WirePace.SpeedFor(_toolpath, _timeline.TotalSeconds) : _settings.MillSpeed;
        speed = double.IsFinite(speed) ? Math.Clamp(speed, slowest, fastest) : wire ? 100 : 10;
        _settingSpeed = true;
        try
        {
            SpeedSlider.Minimum = Math.Log10(slowest);
            SpeedSlider.Maximum = Math.Log10(fastest);
            SpeedSlider.Value = Math.Log10(speed);
        }
        finally
        {
            _settingSpeed = false;
        }
        _speed = SnapSpeed(speed);
        SpeedText.Text = FormatSpeed(_speed);
    }

    /// <summary>One step of the wheel or of + / −: a tenth of a decade, landing on the round values.</summary>
    private void NudgeSpeed(int direction)
    {
        double value = Math.Round(SpeedSlider.Value * 10 + direction) / 10;
        SpeedSlider.Value = Math.Clamp(value, SpeedSlider.Minimum, SpeedSlider.Maximum);
    }

    /// <summary>Close to a round value (1×, 2×, 5×, 10×…) it sticks there; otherwise two significant digits.</summary>
    private static double SnapSpeed(double speed)
    {
        foreach (double stop in SpeedStops)
        {
            if (Math.Abs(Math.Log10(speed / stop)) < 0.03)
                return stop;
        }
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(speed)) - 1);
        return Math.Round(speed / magnitude) * magnitude;
    }

    private static string FormatSpeed(double speed) =>
        speed.ToString(speed < 1 ? "0.0#" : "0.#", CultureInfo.InvariantCulture) + "×";

    private void Follow_Changed(object sender, RoutedEventArgs e) => SaveSettings();

    /// <summary>
    /// A click on the button of an open drop-down closes it. Without this the click first closes the
    /// drop-down (a click outside it) and then, on the button, opens it again.
    /// </summary>
    private static void CloseOnSecondClick(System.Windows.Controls.Primitives.ButtonBase button, object? dropDown)
    {
        long closedAt = 0;
        // While the drop-down is open its button takes no clicks: a click there is a click outside the
        // drop-down, which closes it, and nothing opens it again. The button takes clicks again once the
        // closing click is over.
        void Opened(object? sender, EventArgs e)
        {
            button.IsHitTestVisible = false;
            // A plain button (File, Edit, Display) looks "on" while its menu is open, as the toggle (Stock) does.
            if (button is not System.Windows.Controls.Primitives.ToggleButton)
            {
                button.Background = (System.Windows.Media.Brush)FindResourceOf(button, "BarChecked");
                button.BorderBrush = (System.Windows.Media.Brush)FindResourceOf(button, "BarCheckedBorder");
            }
        }
        void Closed(object? sender, EventArgs e)
        {
            closedAt = Environment.TickCount64;
            button.ClearValue(BackgroundProperty);
            button.ClearValue(BorderBrushProperty);
            button.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
                () => button.IsHitTestVisible = true);
        }
        switch (dropDown)
        {
            case System.Windows.Controls.Primitives.Popup popup:
                popup.Opened += Opened;
                popup.Closed += Closed;
                break;
            case ContextMenu menu:
                menu.Opened += (s, e) => Opened(s, e);
                menu.Closed += (s, e) => Closed(s, e);
                break;
        }
        button.PreviewMouseLeftButtonDown += (_, e) =>
        {
            // Still open (the button gets the press before the drop-down sees the click outside it):
            // close it here and keep the press from the button, which would open it again.
            switch (dropDown)
            {
                case System.Windows.Controls.Primitives.Popup { IsOpen: true } popup:
                    // Through the button: the popup's IsOpen is bound to it (set directly, the binding would be lost).
                    if (button is System.Windows.Controls.Primitives.ToggleButton toggle)
                        toggle.IsChecked = false;
                    else
                        popup.IsOpen = false;
                    closedAt = Environment.TickCount64;
                    e.Handled = true;
                    return;
                case ContextMenu { IsOpen: true } menu:
                    menu.IsOpen = false;
                    e.Handled = true;
                    return;
            }
            // Just closed by this same press (the other order): do not open it again.
            if (Environment.TickCount64 - closedAt < 300)
                e.Handled = true;
        };
    }

    private static object FindResourceOf(FrameworkElement element, string key) => element.FindResource(key);

    /// <summary>Opens what a menu item leads to once the menu is gone; opened at once, the closing menu would close it too.</summary>
    private void OpenFromMenu(System.Windows.Controls.Primitives.Popup popup) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => popup.IsOpen = true);

    /// <summary>A bar button with a menu (File, Edit, Display, the control) opens it under itself.</summary>
    private void BarMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            menu.PlacementTarget = button;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }

    /// <summary>The control chosen for this file, or Auto.</summary>
    private string ControlFor(string? path)
    {
        if (path is null || _settings.ControlByFile is not { } map)
            return ControlChoice.Auto;
        return map.TryGetValue(ControlChoice.Key(path), out var id) && ControlChoice.IsKnown(id) ? id : ControlChoice.Auto;
    }

    private void ControlMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string id } || _path is null)
            return;
        if (_toolpath.Settings?.Control is not null)
        {
            WriteSettings(id == ControlChoice.Auto ? [] : [SettingsComments.ForControl(id)], SettingsComments.Control);
            return;
        }
        var map = _settings.ControlByFile ??= new Dictionary<string, string>();
        string key = ControlChoice.Key(_path);
        map.Remove(key);
        if (id != ControlChoice.Auto)
        {
            map[key] = id; // added last: the oldest choices go first when there are many
            while (map.Count > 300)
                map.Remove(map.Keys.First());
        }
        SaveSettings();
        UpdateControlMenu();
        Reload();
    }

    private void UpdateControlMenu()
    {
        string? comment = _toolpath.Settings?.Control; // wins over the choice kept for the file
        string id = comment ?? ControlFor(_path);
        foreach (var item in ControlMenuButton.ContextMenu.Items.OfType<MenuItem>().Where(i => i.Tag is string))
        {
            item.IsChecked = item.Tag as string == id;
            item.IsEnabled = _path is not null && (comment is null || WritesInProgram);
        }
        string readAs = ControlChoice.ReadAs(_toolpath);
        BarMenu.SetDetail(ControlAutoItem, id == ControlChoice.Auto && _path is not null ? T($"Found: {readAs}") : T("Found from the program"));
        ControlCaption.Text = _path is null ? T("Control") : readAs;
    }

    private void ColourMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag } && Enum.TryParse<ColourMode>(tag, out var mode))
            SetColourMode(mode);
    }

    private void SetColourMode(ColourMode mode)
    {
        _renderer.Colouring = mode;
        UpdateColourMenu();
        if (!_initializing)
            RebuildPath();
    }

    private void UpdateColourMenu()
    {
        ColourMotionItem.IsChecked = _renderer.Colouring == ColourMode.Motion;
        ColourFeedItem.IsChecked = _renderer.Colouring == ColourMode.Feed;
        ColourToolItem.IsChecked = _renderer.Colouring == ColourMode.Tool;
    }

    private void PathMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string tag } || !Enum.TryParse<PathMode>(tag, out var mode))
            return;
        _renderer.Mode = mode;
        UpdatePathMenu();
        if (!_initializing)
            RebuildPath();
    }

    private void UpdatePathMenu()
    {
        PathProgrammedItem.IsChecked = _renderer.Mode == PathMode.Programmed;
        PathCentreItem.IsChecked = _renderer.Mode == PathMode.ToolCentre;
        UpdateFaces();
    }

    private void RebuildPath()
    {
        _renderer.SetToolpath(_toolpath);
        if (MeasuringProgram)
            ClearMeasure();
        LegendList.ItemsSource = _renderer.Legend;
        UpdateOperations();
        if (_simActive)
            ApplySimulation();
        HighlightLine(_highlightLine, fromEditor: true);
        View.InvalidateVisual();
        SaveSettings();
    }

    private void StockOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (StockOpacityText is null)
            return; // still loading the XAML
        StockOpacityText.Text = $"{e.NewValue:0} %";
        if (_initializing)
            return;
        _renderer.StockOpacity = (float)(e.NewValue / 100);
        View.InvalidateVisual();
        SaveSettings();
    }

    private void ToolDisplay_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing)
            return;
        _renderer.ShowHolder = HolderBox.IsChecked == true;
        _renderer.SeeThroughTool = SeeThroughBox.IsChecked == true;
        if (_simActive)
            ApplySimulation();
        View.InvalidateVisual();
        SaveSettings();
    }

    private void SaveSettings()
    {
        if (_initializing)
            return;
        _settings.PathMode = _pathBeforeMeasure ?? _renderer.Mode;
        _settings.ColourMode = _renderer.Colouring;
        _settings.ShowHolder = _renderer.ShowHolder;
        _settings.SeeThroughTool = _renderer.SeeThroughTool;
        _settings.FollowEditor = FollowEditor.IsChecked == true;
        _settings.InfoFolded = InfoPanel.Visibility != Visibility.Visible;
        _settings.OpsFolded = OpsPanel.Visibility != Visibility.Visible;
        _settings.ShowStock = StockCheck.IsChecked == true;
        _settings.StockOpacity = _renderer.StockOpacity;
        _settings.Save();
    }

    // ---------------------------------------------------------------- input

    private void View_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _mouseDown = _mouseLast = e.GetPosition(ViewHost);
        _dragButton = e.ChangedButton;
        _dragged = false;
        ViewHost.CaptureMouse();
        ViewHost.Focus();
    }

    private void View_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragButton is null)
        {
            if (MeasuringProgram)
                UpdateHover(e.GetPosition(ViewHost));
            else if (MeasureButton.IsChecked == true)
                UpdateStockHover(e.GetPosition(ViewHost));
            return;
        }
        var p = e.GetPosition(ViewHost);
        var d = p - _mouseLast;
        _mouseLast = p;
        if ((p - _mouseDown).Length > 3)
            _dragged = true;
        if (!_dragged)
            return;

        if (_dragButton == MouseButton.Left && Keyboard.Modifiers != ModifierKeys.Shift)
            _camera.Orbit((float)d.X, (float)d.Y);
        else
            _camera.Pan((float)d.X, (float)d.Y, (float)ViewHost.ActualHeight);
        View.InvalidateVisual();
    }

    private void View_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragButton == e.ChangedButton)
        {
            ViewHost.ReleaseMouseCapture();
            if (!_dragged && e.ChangedButton == MouseButton.Left)
            {
                if (MeasureButton.IsChecked == true)
                    MeasureAt(e.GetPosition(ViewHost));
                else if (PieceButton.IsChecked == true)
                    TakeOutAt(e.GetPosition(ViewHost));
                else
                    PickAt(e.GetPosition(ViewHost));
            }
            else if (!_dragged && e.ChangedButton == MouseButton.Right)
            {
                CancelTool(); // as in CAD programs: right click leaves the tool (first it clears what was picked)
            }
            _dragButton = null;
        }
    }

    private void View_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var p = e.GetPosition(ViewHost);
        float factor = e.Delta > 0 != _settings.ReverseWheel ? 1 / 1.2f : 1.2f;
        _camera.Zoom(factor,
            (float)(p.X - ViewHost.ActualWidth / 2),
            (float)(p.Y - ViewHost.ActualHeight / 2),
            (float)ViewHost.ActualHeight);
        View.InvalidateVisual();
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox)
            return;
        // Ctrl, Alt and Windows combinations belong to the system and Notepad++ (Ctrl+C is not "colour").
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0)
            return;
        switch (e.Key)
        {
            case Key.F when Keyboard.Modifiers == ModifierKeys.Shift: Fit(FitTarget.Stock); break;
            case Key.F when Keyboard.Modifiers == ModifierKeys.None: Fit(); break;
            case Key.Space: SimPlay_Click(this, e); break;
            case Key.Right: StepForward(); break;
            case Key.Left: StepBack(); break;
            case Key.Home: SimStart_Click(this, e); break;
            case Key.End: SimEnd_Click(this, e); break;
            case Key.Escape:
                if (!CancelTool())
                    StopSimulation();
                break;
            case Key.D:
                MeasureButton.IsChecked = MeasureButton.IsChecked != true;
                MeasureButton_Click(this, e);
                break;
            case Key.D1 or Key.NumPad1: SetView(StandardView.Isometric); break;
            case Key.D2 or Key.NumPad2: SetView(StandardView.Top); break;
            case Key.D3 or Key.NumPad3: SetView(StandardView.Front); break;
            case Key.D4 or Key.NumPad4: SetView(StandardView.Right); break;
            case Key.I: ToggleInfo(); break;
            case Key.T when Keyboard.Modifiers == ModifierKeys.None: SetOnTop(!_settings.AlwaysOnTop); break;
            case Key.M:
                StockCheck.IsChecked = StockCheck.IsChecked != true;
                StockCheck_Click(this, e);
                break;
            case Key.O when Keyboard.Modifiers == ModifierKeys.None: ToggleOps(); break;
            case Key.C: SetColourMode((ColourMode)(((int)_renderer.Colouring + 1) % 3)); break;
            case Key.OemPlus or Key.Add: NudgeSpeed(+1); break;
            case Key.OemMinus or Key.Subtract: NudgeSpeed(-1); break;
            default: return;
        }
        e.Handled = true;
    }

    private void SetView(StandardView view)
    {
        _camera.SetView(view);
        Fit();
    }

    private void Fit_Click(object sender, RoutedEventArgs e) =>
        Fit(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? FitTarget.Stock : FitTarget.Toolpath);

    private void OpenItem_Click(object sender, RoutedEventArgs e) => ApplicationCommands.Open.Execute(null, this);

    private void Open_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = T("Open a G-code program"),
            Filter = ProgramFilter,
        };
        var owner = Window.GetWindow(this);
        if ((owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner)) == true)
            OpenFile(dialog.FileName);
    }

    private void Diagnostics_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DiagnosticsList.SelectedItem is DiagnosticRow row)
            HighlightLine(row.Line, fromEditor: false);
    }
}

/// <summary>A row of the operations list.</summary>
internal sealed class OperationRow
{
    public OperationRow(Operation operation, ToolDefinition? tool, Rgb colour, double seconds, bool hidden, bool fromTable, bool inch, string wireRegister)
    {
        // Sizes in the program's units: an inch program shows its tools in inches.
        double k = inch ? 1 / 25.4 : 1;
        string sizeFormat = inch ? "0.####" : "0.###";
        string unit = inch ? "\"" : "";
        Operation = operation;
        var brush = new SolidColorBrush(Color.FromScRgb(1, colour.R, colour.G, colour.B));
        brush.Freeze();
        Brush = brush;
        Hidden = hidden;

        string number = $"T{operation.Tool}";
        Title = tool is { Shape: ToolShape.Wire }
            ? $"{wireRegister}  {T("offset")} {(tool.WireOffset is double offset ? (offset * k).ToString(inch ? "0.######" : "0.#####", CultureInfo.InvariantCulture) : "?")}{unit}"
            : tool is null
            ? (operation.Tool == 0 ? T("No tool set") : number)
            : tool.Turning is { } insert ? $"{number}  {insert.Describe(inch).Local}"
            : string.Format(CultureInfo.InvariantCulture, "{0}  Ø{1}{2} {3}{4}", number, (tool.Diameter * k).ToString(sizeFormat, CultureInfo.InvariantCulture), unit,
                tool.ShapeName.Local,
                tool.Shape == ToolShape.Drill ? string.Format(CultureInfo.InvariantCulture, " {0:0.#}°", tool.EffectivePointAngle)
                : tool.Shape == ToolShape.Bull ? " R" + (tool.CornerRadius * k).ToString(sizeFormat, CultureInfo.InvariantCulture) + unit
                : "");
        string? comment = tool?.Description is { Length: > 0 } d && d != "assumed" ? d : null;
        if (tool?.Description == "assumed" && !fromTable)
            comment = T("Assumed");
        if (tool is { Shape: ToolShape.Wire })
            comment = comment is not null && comment.StartsWith('H') && comment.Length > 5 ? T($"pass {comment[5..].Trim()}") : null;
        Detail = (comment is null ? "" : comment + " · ") + (fromTable ? T("tool table") + " · " : "") + T($"line {operation.StartLine + 1}");
        var time = seconds >= TimeSpan.MaxValue.TotalSeconds ? TimeSpan.MaxValue : TimeSpan.FromSeconds(seconds);
        Time = time.TotalHours >= 1 ? ToolpathTimeline.FormatDuration(time) : time.ToString(@"m\:ss", CultureInfo.InvariantCulture);
        ToolTip = T($"Operation {operation.Number}: {Title}\nStarts at line {operation.StartLine + 1}\nFeed {operation.FeedLength:0.#} mm · rapid {operation.RapidLength:0.#} mm · {Time}\n"
            + $"Click: go to the tool change\nDouble click: show only this operation, or all again");
    }

    public Operation Operation { get; }

    public SolidColorBrush Brush { get; }

    public bool Hidden { get; }

    public string Title { get; }

    public string Detail { get; }

    public string Time { get; }

    public string ToolTip { get; }

    public string EyeGlyph => Hidden ? "\uED1A" : "\uE7B3";

    public double EyeOpacity => Hidden ? 0.5 : 0.85;

    public double TextOpacity => Hidden ? 0.45 : 1;
}

/// <summary>A row of the messages list.</summary>
internal sealed record DiagnosticRow(int Line, string Icon, string Message, DiagnosticKind Kind)
{
    public DiagnosticRow(Diagnostic d)
        : this(d.Line, d.Severity switch
        {
            DiagnosticSeverity.Error => "⛔",
            DiagnosticSeverity.Warning => "⚠",
            _ => "ℹ",
        }, d.Text.Local, d.Kind)
    {
    }

    public string Category => Kind switch
    {
        DiagnosticKind.Assumption => T("◇ Assumptions"),
        DiagnosticKind.NotSimulated => T("⊘ Not simulated"),
        DiagnosticKind.Check => T("⚑ Checks"),
        _ => T("● General")
    };

    public string Icons => $"{Icon} {Category[0]}";
    public int DisplayLine => Line + 1;
}
