using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using CutSight.Core.Analysis;
using CutSight.Core.GCode;
using CutSight.Core.Machining;

namespace CutSight.App;

/// <summary>What was checked, on the Program page: each check in order, with problems, or not checked and why.</summary>
public partial class ViewerControl
{
    private int _checksVersion;

    /// <summary>What the check of the fixture found; null until it is done, or without one.</summary>
    private IReadOnlyList<FixtureHit>? _fixtureHits;

    /// <summary>How close each tool passes to the fixture, with <see cref="_fixtureHits"/>.</summary>
    private IReadOnlyList<FixturePass> _fixturePasses = [];

    /// <summary>The check that was clicked last, and which of its lines was shown.</summary>
    private (ProgramCheck? Check, int At) _checkShown;

    private CheckInput ChecksInput() => new()
    {
        Stock = _finalStock is null ? null : _lastStockRun,
        Turned = _turnedRun,
        StockRunning = StockIsPending && StockCheck.IsChecked == true,
        StockEstimated = StockIsEstimated(_toolpath),
        FixtureChosen = HasFixture,
        SecondChuckGiven = Clamping.SecondChuck is not null,
        FixtureHits = _fixtureHits,
        FixturePasses = _fixturePasses,
        FixtureRunning = _fixture is not null && _fixtureHits is null,
    };

    private async void UpdateChecks(IReadOnlyList<Diagnostic> messages)
    {
        int version = ++_checksVersion;
        var (toolpath, input) = (_toolpath, ChecksInput());
        // A long program has many moves to look at.
        var (checks, steps) = await Task.Run(() => (ProgramChecks.Find(toolpath, input), NextStep.Find(toolpath, input, messages)));
        if (version != _checksVersion)
            return;
        UpdateProperties(); // the stock and the fixture are known now
        ShowSteps(steps);
        _checkShown = default;
        ChecksList.ItemsSource = checks.Select(c => new CheckRow(c)).ToList();
        ChecksHeader.Visibility = checks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Goes to the first line of a check, and with each further click to its next one.</summary>
    private void Check_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not CheckRow { Check: { Lines.Count: > 0 } check } || _parseCancel is not null)
            return;
        int at = ReferenceEquals(_checkShown.Check, check) ? (_checkShown.At + 1) % check.Lines.Count : 0;
        _checkShown = (check, at);
        HighlightLine(check.Lines[at], fromEditor: false);
    }
}

/// <summary>A row of the list of checks.</summary>
internal sealed class CheckRow(ProgramCheck check)
{
    private static readonly Brush Good = Frozen(0x7B, 0xD8, 0x8F), Amber = Frozen(0xFF, 0xC8, 0x57), Red = Frozen(0xFF, 0x6B, 0x6B), Quiet = Frozen(0x9A, 0xA3, 0xB0);

    public ProgramCheck Check { get; } = check;

    public string Name { get; } = check.Name.Local;

    public string Note { get; } = check.Note?.Local ?? "";

    public Visibility NoteShown => Note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public string Icon => Check.State switch
    {
        CheckState.InOrder => "✓",
        CheckState.Limited => "◇",
        CheckState.Warning => "⚠",
        CheckState.Error => "⛔",
        CheckState.Running => "…",
        _ => "○",
    };

    public Brush Colour => Check.State switch
    {
        CheckState.InOrder => Good,
        CheckState.Limited or CheckState.Warning => Amber,
        CheckState.Error => Red,
        _ => Quiet,
    };

    public Cursor? Hand => Check.Line is null ? null : Cursors.Hand;

    public string Tip => StateText(Check.State) + Check.Lines.Count switch
    {
        0 => "",
        1 => Environment.NewLine + T("Click: go to the line"),
        _ => Environment.NewLine + T("Click: go to the first line, click again for the next one"),
    };

    internal static string StateText(CheckState state) => state switch
    {
        CheckState.InOrder => T("In order"),
        CheckState.Limited => T("Nothing found, but with something assumed or left out"),
        CheckState.Warning or CheckState.Error => T("Problems found: see Messages"),
        CheckState.Running => T("Being checked…"),
        _ => T("Not checked"),
    };

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
