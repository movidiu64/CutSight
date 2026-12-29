using System.IO;
using CutSight.Core.Analysis;
using CutSight.Core.Machining;
using CutSight.Core.Setup;
using CutSight.Core.Toolpaths;

namespace CutSight.Desktop;

/// <summary>
/// The Properties page, which follows the operation that is chosen, and under every page the next step: the first thing that is wrong or that is
/// not known yet, with the button that goes there. A step can be put aside for a program.
/// </summary>
public partial class ViewerControl
{
    /// <summary>The program as a whole is shown, although the tool stands in one of its operations.</summary>
    private bool _wholeProgram = true;

    private (Toolpath? Path, int Number, OperationFacts? Facts) _facts;

    private IReadOnlyList<NextStep> _steps = [];
    private readonly HashSet<(StepKind Kind, int Tool)> _putAside = [];
    private string? _stepsFor;
    private int _errorAt;

    private void SetUpProperties()
    {
        PropertiesCard.WholeChosen += () =>
        {
            _wholeProgram = true;
            UpdateProperties();
        };
        PropertiesCard.SetupChosen += kind => OpenStep(new NextStep(kind, ""));
        PropertiesCard.ToolChosen += operation => OpenShop(ShopPage.Tools, ToolOf(operation));
        PropertiesCard.LineChosen += operation => HighlightLine(operation.StartLine, fromEditor: false);
        PropertiesCard.OnlyChosen += operation => ShowOnlyOperation(IsAlone(operation) ? null : operation.Number);
        PropertiesCard.RunChosen += operation =>
        {
            Pause();
            if (operation.FirstMove >= 0)
                JumpTo(_timeline.StartOf(operation.FirstMove));
            Play();
        };
        PropertiesCard.Filled += tool => UseTool(tool, tool.Number);
    }

    /// <summary>Only the path of this operation is shown.</summary>
    private bool IsAlone(Operation operation) => !_renderer.HiddenOperations.Contains(operation.Number)
        && _toolpath.Operations.Count > 1 && _toolpath.Operations.All(o => o.Number == operation.Number || _renderer.HiddenOperations.Contains(o.Number));

    /// <summary>An operation was picked by hand: its properties come up, unless a tool such as measuring has the panel.</summary>
    private void ShowOperation()
    {
        _wholeProgram = false;
        UpdateProperties();
        if (InfoPanel.IsVisible && _page is not (PanelPage.Measure or PanelPage.Wire))
            ShowPage(PanelPage.Properties);
    }

    private void UpdateProperties()
    {
        if (!_wholeProgram && _currentOperation >= 0 && _currentOperation < _toolpath.Operations.Count
            && OperationsList.Items.Count > _currentOperation && OperationsList.Items[_currentOperation] is OperationRow row)
        {
            if (_facts.Path != _toolpath || _facts.Number != row.Operation.Number)
                _facts = (_toolpath, row.Operation.Number, OperationFacts.Find(_toolpath, row.Operation));
            PropertiesCard.Show(row, OperationFacts.ToolOf(_toolpath, row.Operation), _facts.Facts!,
                Operation.LinesOf(_toolpath.Operations, _currentOperation, _toolpath.ProgrammedMoves), _toolpath.InchUnits, IsAlone(row.Operation));
            return;
        }
        PropertiesCard.Show(Setup());
    }

    private List<SetupRow> Setup()
    {
        if (_toolpath.LineCount == 0)
            return [];
        bool turning = _toolpath.IsTurning, wire = _toolpath.IsWireEdm;
        var rows = new List<SetupRow>
        {
            new(T("Machine"), _toolpath.Machine?.Name ?? T("not chosen"), _toolpath.Machine is not null, StepKind.Machine),
            new(T("Stock"), _stock is { } stock ? StockSize(stock) : T("none"), wire || !StockIsEstimated(_toolpath), StepKind.Stock),
        };
        if (wire)
            return rows;
        rows.Add(new(turning ? T("Chuck and tailstock") : Clamping.Chuck is not null || _toolpath.TurnedTable is not null ? T("Fixture") : T("Vise and clamps"), FixtureText() ?? (_toolpath.Settings?.NoFixture == true ? T("none, as the program says") : T("not given")), HasFixture, StepKind.Fixture));
        var tools = _toolpath.Operations.DistinctBy(o => o.Tool).Select(o => OperationFacts.ToolOf(_toolpath, o)).OfType<ToolDefinition>().OrderBy(t => t.Number).ToList();
        var open = tools.Where(t => OperationFacts.IsUnknown(t) || OperationFacts.Missing(t).Count > 0).Select(t => $"T{t.Number}").ToList();
        rows.Add(new(T("Tools"), tools.Count == 0 ? T("none") : open.Count == 0 ? T($"{tools.Count}, all their sizes are given") : T($"{tools.Count}, sizes missing for {string.Join(", ", open.Take(4)) + (open.Count > 4 ? " …" : "")}"),
            tools.Count > 0 && open.Count == 0, StepKind.Tool));
        return rows;
    }

    private string StockSize(StockBox stock)
    {
        var size = stock.Size;
        return (stock.IsRound ? $"Ø{Shown(stock.Diameter)} × {Shown(stock.Length)} {UnitName}" : $"{Shown(size.X)} × {Shown(size.Y)} × {Shown(size.Z)} {UnitName}")
            + (stock.Part is not null && _toolpath.Settings?.Before is { } before ? ", " + T($"from {before.Name}") : "") + (StockIsEstimated(_toolpath) ? ", " + T("estimated") : "");
    }

    // ---------------------------------------------------------------- the next step

    private void ShowSteps(IReadOnlyList<NextStep> steps)
    {
        if (_stepsFor != _textPath)
        {
            _stepsFor = _textPath;
            _putAside.Clear();
            _errorAt = 0;
        }
        _steps = steps;
        UpdateNextStep();
    }

    private List<NextStep> OpenSteps() => [.. _steps.Where(s => !_putAside.Contains((s.Kind, s.Tool)))];

    private NextStep? Shown()
    {
        if (_steps.Count == 0 && string.IsNullOrWhiteSpace(_text))
            return new NextStep(StepKind.Open, !OwnTextInUse ? "Open a program in Notepad++, or here." : ShowsText ? "Open a program, drop its file here, or paste its text on the left."
                : "Open a program, or drop its file here.");
        var errors = _steps.Where(s => s.Kind == StepKind.Error).ToList();
        return errors.Count > 0 ? errors[Math.Min(_errorAt, errors.Count - 1)] : OpenSteps().FirstOrDefault();
    }

    private void UpdateNextStep()
    {
        int errors = _steps.Count(s => s.Kind == StepKind.Error), open = OpenSteps().Count(s => s.Kind is not (StepKind.Error or StepKind.Run));
        InfoPillText.Content = errors > 0 ? PageParts.Badges(errors, 0) : open > 0 ? $"◇ {open}" : "✓";
        ToolTip.SetTip(InfoPill, (errors > 0 ? T($"{errors} {errors:error|errors}") : open > 0 ? T($"{open} {open:thing|things} to fill in") : T("Nothing to fill in")) + Environment.NewLine + T("Show the panel (I)"));
        // The messages have the errors in their list, with all the rest; a page where something is set has its own buttons.
        if (Shown() is not { } step || (_side != SidePageKind.None && _page == PanelPage.Properties) || (step.Kind == StepKind.Error && _page == PanelPage.Messages))
        {
            NextBox.IsVisible = false;
            return;
        }
        bool error = step.Kind == StepKind.Error;
        NextBox.IsVisible = true;
        NextBox.Background = Found<IBrush>(error ? "ErrorFill" : "NextFill");
        NextBox.BorderBrush = Found<IBrush>(error ? "ErrorEdge" : "NextEdge");
        NextCaption.Text = !error ? T("NEXT STEP") : errors == 1 ? T($"ERROR · line {step.Line + 1}") : T($"ERROR {Math.Min(_errorAt, errors - 1) + 1} OF {errors} · line {step.Line + 1}");
        NextText.Text = step.Text.Local;
        string? code = error ? LineOfProgram(step.Line) : null;
        NextCode.Text = code ?? "";
        NextCode.IsVisible = !(string.IsNullOrWhiteSpace(code));
        NextButton.Content = step.Kind switch
        {
            StepKind.Open => T("Open…"),
            StepKind.Error => T("Go to the line"),
            StepKind.Tool => T("Set the tool"),
            StepKind.Stock => T("Stock…"),
            StepKind.Fixture => _toolpath.IsTurning || _toolpath.TurnedTable is not null ? T("Chuck…") : T("Vise and clamps…"),
            StepKind.Machine => T("Choose…"),
            StepKind.ToolSize => T("Fill in"),
            _ => T("Run"),
        };
        NextOther.Content = error ? T("Next") : T("Later");
        ToolTip.SetTip(NextOther, error ? T("The next error (F8)") : T("Puts this step aside, for this program"));
        NextOther.IsVisible = error ? errors > 1 : step.Kind is not (StepKind.Run or StepKind.Open);
    }

    private string? LineOfProgram(int line)
    {
        if (_text is null || line < 0)
            return null;
        using var reader = new StringReader(_text);
        for (int i = 0; i < line; i++)
        {
            if (reader.ReadLine() is null)
                return null;
        }
        return reader.ReadLine()?.Trim();
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        if (Shown() is { } step)
            OpenStep(step);
    }

    private void NextOther_Click(object sender, RoutedEventArgs e)
    {
        if (Shown() is not { } step)
            return;
        if (step.Kind == StepKind.Error)
        {
            NextError();
            return;
        }
        _putAside.Add((step.Kind, step.Tool));
        UpdateNextStep();
        ViewHost.Focus();
    }

    /// <summary>Goes to the next error, and after the last to the first again.</summary>
    private void NextError()
    {
        int errors = _steps.Count(s => s.Kind == StepKind.Error);
        if (errors == 0)
            return;
        // The first time it goes to the error that is shown.
        _errorAt = Shown() is { } step && step.Line != _highlightLine ? Math.Min(_errorAt, errors - 1) : (_errorAt + 1) % errors;
        UpdateNextStep();
        HighlightLine(Shown()!.Line, fromEditor: false);
    }

    private void OpenStep(NextStep step)
    {
        switch (step.Kind)
        {
            case StepKind.Open:
                OpenItem_Click(this, new RoutedEventArgs());
                break;
            case StepKind.Error:
                HighlightLine(step.Line, fromEditor: false);
                ViewHost.Focus();
                break;
            case StepKind.Tool:
                OpenShop(ShopPage.Tools, step.Tool >= 0 ? step.Tool : null);
                break;
            case StepKind.Machine:
                OpenShop(ShopPage.Machines);
                break;
            case StepKind.Stock:
                OpenSetup(SetupStep.Stock);
                break;
            case StepKind.Fixture:
                OpenSetup(SetupStep.Fixture);
                break;
            case StepKind.ToolSize when _toolpath.Operations.FirstOrDefault(o => o.Tool == step.Tool) is { } operation:
                StopSimulation();
                HighlightLine(operation.StartLine, fromEditor: false);
                ShowOperation();
                ShowPage(PanelPage.Properties);
                PropertiesCard.StartFilling();
                break;
            case StepKind.Run:
                Play();
                ViewHost.Focus();
                break;
        }
    }
}
