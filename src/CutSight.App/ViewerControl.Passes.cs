using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CutSight.App.Rendering;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;

namespace CutSight.App;

/// <summary>The pass manager of the Wire page: the passes of each contour, shown, hidden and gone to one by one.</summary>
public partial class ViewerControl
{
    private IReadOnlyList<WireShape> _wireShapes = [];

    /// <summary>Hidden passes by contour and place in it, so that they stay hidden while the program is edited.</summary>
    private readonly HashSet<(int Shape, int Pass)> _hiddenPasses = [];

    /// <summary>The row the simulation is in.</summary>
    private WirePassRow? _currentPass;

    /// <summary>A program was read: its passes, and which of them are not drawn.</summary>
    private void FindPasses()
    {
        _wireShapes = WirePasses.Find(_toolpath);
        HideStretches();
    }

    private void HideStretches()
    {
        _renderer.HiddenStretches.Clear();
        foreach (var shape in _wireShapes)
            _renderer.HiddenStretches.AddRange(shape.Passes.Where((_, i) => _hiddenPasses.Contains((shape.Number, i))).Select(p => p.Span));
    }

    /// <summary>Draws only the passes asked for.</summary>
    private void ShowPasses(Func<WirePass, bool> shown)
    {
        _hiddenPasses.Clear();
        foreach (var shape in _wireShapes)
            _hiddenPasses.UnionWith(shape.Passes.Select((p, i) => (p, i)).Where(x => !shown(x.p)).Select(x => (shape.Number, x.i)));
        PassesChanged();
    }

    private void PassesChanged()
    {
        HideStretches();
        UpdatePassList();
        RebuildPath();
    }

    private void UpdatePassList()
    {
        int finishing = _wireShapes.Sum(s => s.Passes.Count(p => p.Kind == WirePassKind.Finish));
        WireFilter.Visibility = finishing > 0 && WirePassesTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        var all = _wireShapes.SelectMany(s => s.Passes.Select((p, i) => (Finish: p.Kind == WirePassKind.Finish, Hidden: _hiddenPasses.Contains((s.Number, i))))).ToList();
        PassesAll.IsChecked = !all.Any(p => p.Hidden);
        PassesRough.IsChecked = finishing > 0 && all.All(p => p.Hidden == p.Finish);
        PassesFinish.IsChecked = finishing > 0 && all.All(p => p.Hidden != p.Finish);

        var rows = new List<object>();
        foreach (var shape in _wireShapes)
        {
            var passes = shape.Passes.Select((p, i) => new WirePassRow(shape, i, _hiddenPasses.Contains((shape.Number, i)))
            {
                Brush = Frozen(_renderer.ToolColour(_toolpath.ProgrammedMoves[p.FirstMove].Tool)),
                Title = PassName(shape, p) + (p.Offset is null && p.Register == 0 ? "" : $" · {_toolpath.WireRegister(p.Register)}"),
                Detail = PassDetail(p),
                Time = TimeText(PassSeconds(p)),
                ToolTip = PassTip(p),
            }).ToList();
            rows.Add(new WireShapeRow(shape, passes.TrueForAll(p => p.Hidden))
            {
                Title = T($"Contour {shape.Number}"),
                Detail = $"{(shape.Closed ? T("Closed") : T("Open"))} · {L(shape.Length)} {UnitName} · "
                    + (shape.Passes.Count > shape.Rounds ? T($"{shape.Rounds} {shape.Rounds:pass|passes} and a tab") : T($"{shape.Rounds} {shape.Rounds:pass|passes}"))
                    + $" · {ShapeTime(shape)}"
                    + (WireRates.AverageOf(_toolpath, shape) is double speed
                        ? " · " + T($"average {(_toolpath.InchUnits ? speed / 25.4 : speed).ToString(_toolpath.InchUnits ? "0.####" : "0.##", CultureInfo.InvariantCulture)} {UnitName}/min") : ""),
                Notes = string.Join(Environment.NewLine, shape.Notes.Select(n => n.Text.Local)),
            });
            rows.AddRange(passes);
        }
        WirePassList.ItemsSource = rows;
        WirePassesTab.Content = T($"Passes ({_wireShapes.Sum(s => s.Passes.Count)})");
        SelectCurrentPass(force: true);

        static Brush Frozen(Rgb colour)
        {
            var brush = new SolidColorBrush(Color.FromScRgb(1, colour.R, colour.G, colour.B));
            brush.Freeze();
            return brush;
        }
    }

    private static string PassName(WireShape shape, WirePass pass) => pass.Kind switch
    {
        WirePassKind.Rough => T("Roughing"),
        WirePassKind.Finish => shape.Rounds > 2 ? T($"Finishing {pass.Number - 1}") : T("Finishing"),
        _ => T("Tab"),
    };

    private string PassDetail(WirePass pass)
    {
        // Wire offsets are written with five and more decimals.
        string Fine(double mm) => (_toolpath.InchUnits ? mm / 25.4 : mm).ToString("0.###", CultureInfo.InvariantCulture);
        var parts = new List<string>();
        if (pass.Offset is double offset)
            parts.Add(T($"offset {(_toolpath.InchUnits ? offset / 25.4 : offset).ToString("0.0##", CultureInfo.InvariantCulture)}"));
        if (pass.Condition is { } condition)
            parts.Add(condition);
        if (pass.Takes is double takes && takes > 1e-6)
            parts.Add(T($"takes {Fine(takes)}"));
        if (pass.Leaves is double leaves && Math.Abs(leaves) > 1e-6)
            parts.Add(T($"leaves {Fine(leaves)}"));
        if (pass.Reversed)
            parts.Add(T("backwards"));
        return string.Join(" · ", parts);
    }

    /// <summary>The time along the contour with all its passes, and what the ways in and back add.</summary>
    private string ShapeTime(WireShape shape)
    {
        double all = shape.Passes.Sum(PassSeconds);
        if (WireRates.Minutes(_toolpath, shape) * 60 is not double along)
            return TimeText(all);
        return TimeText(along) + (all - along >= 1 ? " + " + T($"{TimeText(all - along)} in and back") : "");
    }

    private double PassSeconds(WirePass pass)
    {
        var (first, last) = CentreMoves(pass);
        return first < 0 || last < first ? 0 : _timeline.StartOf(last + 1) - _timeline.StartOf(first);
    }

    private static string TimeText(double seconds)
    {
        var time = seconds >= TimeSpan.MaxValue.TotalSeconds ? TimeSpan.MaxValue : TimeSpan.FromSeconds(Math.Max(seconds, 0));
        return time.TotalHours >= 1 ? ToolpathTimeline.FormatDuration(time) : time.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }

    private string PassTip(WirePass pass) =>
        T($"Lines {pass.FirstLine + 1}–{pass.LastLine + 1} · cut {L(pass.Length)} {UnitName}")
        + (pass.Offset is null && pass.Register > 0 ? Environment.NewLine + T($"The program does not give the value of {_toolpath.WireRegister(pass.Register)}.") : "")
        + Environment.NewLine + T("Click: go to the start of the pass");

    /// <summary>The first and last move of a pass in the path of the wire's centre, with the way in and back; -1 when there is none.</summary>
    private (int First, int Last) CentreMoves(WirePass pass)
    {
        int before = -1;
        for (int i = pass.Span.First - 1; i >= 0 && before < 0; i--)
            before = _toolpath.LastMoveFor(i);
        int last = -1;
        for (int i = pass.Span.Last; i >= pass.Span.First && last < 0; i--)
            last = _toolpath.LastMoveFor(i);
        return last < 0 ? (-1, -1) : (before + 1, last);
    }

    /// <summary>During a simulation the row of the pass the wire is in is selected.</summary>
    private void SelectCurrentPass(bool force = false)
    {
        WirePassRow? current = null;
        if (_simActive && _wireShapes.Count > 0 && _timeline.MoveCount > 0)
        {
            int move = _toolpath.Moves[_timeline.Locate(_simTime).MoveIndex].ProgramIndex;
            bool In(WirePassRow? row) => row is not null && move >= row.Pass.Span.First && move <= row.Pass.Span.Last;
            current = !force && In(_currentPass) ? _currentPass : WirePassList.Items.OfType<WirePassRow>().FirstOrDefault(In);
        }
        if (ReferenceEquals(current, _currentPass) && !force)
            return;
        _currentPass = current;
        WirePassList.SelectedItem = current;
        if (current is not null)
            WirePassList.ScrollIntoView(current);
    }

    private void WireTabs_Click(object sender, RoutedEventArgs e)
    {
        WirePassList.Visibility = WirePassesTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        WireOffsets.Visibility = WireOffsetsTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        WireContours.Visibility = WireContoursTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        UpdatePassList();
        ViewHost.Focus();
    }

    private void WireFilter_Click(object sender, RoutedEventArgs e)
    {
        string? which = (sender as FrameworkElement)?.Tag as string;
        ShowPasses(p => which == "All" || p.Kind == WirePassKind.Finish == (which == "Finish"));
        ViewHost.Focus();
    }

    private void WirePass_Click(object sender, MouseButtonEventArgs e)
    {
        if (_parseCancel is not null || IsInsideButton(e.OriginalSource as DependencyObject))
            return;
        switch ((sender as FrameworkElement)?.DataContext)
        {
            case WirePassRow row:
                Pause();
                if (CentreMoves(row.Pass).First is >= 0 and int first)
                    JumpTo(_timeline.StartOf(first));
                HighlightLine(row.Pass.FirstLine, fromEditor: false);
                break;
            case WireShapeRow { Shape.Passes: [var pass, ..] }:
                Pause();
                HighlightLine(pass.FirstLine, fromEditor: false);
                break;
        }
        ViewHost.Focus();
    }

    /// <summary>The simulation goes to the end of the pass, with the stock shown.</summary>
    private void WirePassEnd_Click(object sender, RoutedEventArgs e)
    {
        if (_parseCancel is not null || sender is not Button { Tag: WirePassRow row } || CentreMoves(row.Pass).Last is not (>= 0 and int last))
            return;
        Pause();
        if (StockCheck.IsChecked != true)
        {
            StockCheck.IsChecked = true;
            StockCheck_Click(this, e);
        }
        JumpTo(EndOf(last));
        HighlightLine(row.Pass.LastLine, fromEditor: false);
        ViewHost.Focus();
    }

    private void WirePassEye_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: WirePassRow row })
            return;
        if (!_hiddenPasses.Remove((row.Shape.Number, row.Index)))
            _hiddenPasses.Add((row.Shape.Number, row.Index));
        PassesChanged();
    }

    private void WireShapeEye_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: WireShapeRow row })
            return;
        for (int i = 0; i < row.Shape.Passes.Count; i++)
        {
            if (row.Hidden)
                _hiddenPasses.Remove((row.Shape.Number, i));
            else
                _hiddenPasses.Add((row.Shape.Number, i));
        }
        PassesChanged();
    }
}

/// <summary>A contour in the pass manager; its passes are the rows under it.</summary>
public sealed record WireShapeRow(WireShape Shape, bool Hidden)
{
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public string Notes { get; init; } = "";
    public Visibility NotesVisibility => Notes.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string ToolTip => T("Click: go to its first line");
    public string EyeGlyph => Hidden ? "\uED1A" : "\uE7B3";
}

/// <summary>A pass in the pass manager.</summary>
public sealed record WirePassRow(WireShape Shape, int Index, bool Hidden)
{
    public WirePass Pass => Shape.Passes[Index];
    public Brush? Brush { get; init; }
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public string Time { get; init; } = "";
    public string ToolTip { get; init; } = "";
    public string EyeGlyph => Hidden ? "\uED1A" : "\uE7B3";
    public double EyeOpacity => Hidden ? 0.5 : 0.85;
    public double TextOpacity => Hidden ? 0.45 : 1;
}
