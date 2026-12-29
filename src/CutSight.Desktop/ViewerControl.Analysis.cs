using CutSight.Core.Analysis;
using CutSight.Core.GCode;

namespace CutSight.Desktop;

public partial class ViewerControl
{
    private AnalysisReport? _report;
    private int _analysisVersion;
    private LocalText? _analysisStatus;

    private void ResetAnalysis()
    {
        ++_analysisVersion;
        _report = null;
        _analysisStatus = null;
        AnalyzeButton.Content = T("Analyze");
        AnalyzeButton.IsEnabled = false;
        DiagnosticsList.ItemsSource = null;
    }

    private async void Analyze_Click(object sender, RoutedEventArgs e)
    {
        if (_report is not null)
        {
            _report = null;
            AnalyzeButton.Content = T("Analyze");
            ShowMessages();
            return;
        }
        if (_text is not string text || _parseCancel is not null || !AnalyzeButton.IsEnabled)
            return;
        int version = ++_analysisVersion;
        var path = _toolpath;
        AnalyzeButton.IsEnabled = false;
        _analysisStatus = "Checking program…";
        ShowMessages();
        try
        {
            var report = await Task.Run(() => ProgramAnalyzer.Analyze(path,
                text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None)));
            if (version != _analysisVersion)
                return;
            _report = report;
            _analysisStatus = null;
            AnalyzeButton.Content = T("Messages");
        }
        catch (Exception ex)
        {
            if (version == _analysisVersion)
                _analysisStatus = $"Analysis failed. {ex.Reason()}";
        }
        finally
        {
            if (version == _analysisVersion)
            {
                AnalyzeButton.IsEnabled = true;
                ShowMessages();
            }
        }
    }

    private void Filter_Click(object sender, RoutedEventArgs e) => ShowMessages();

    /// <summary>The kinds of the errors that the filters hide are shown again.</summary>
    private void HiddenErrors_Click(object sender, RoutedEventArgs e)
    {
        foreach (var kind in _hiddenErrors)
            FilterOf(kind).IsChecked = true;
        ShowMessages();
    }

    private IReadOnlyList<DiagnosticKind> _hiddenErrors = [];

    private bool IncludesKind(DiagnosticKind kind) => FilterOf(kind).IsChecked == true;

    private CheckBox FilterOf(DiagnosticKind kind) => kind switch
    {
        DiagnosticKind.Assumption => AssumptionFilter,
        DiagnosticKind.NotSimulated => UnsupportedFilter,
        DiagnosticKind.Check => CheckFilter,
        _ => GeneralFilter
    };

    private void RefreshMessages(IReadOnlyList<Diagnostic> messages)
    {
        // The program's, stock and fixture messages stay; the report adds only its findings.
        IReadOnlyList<Diagnostic> source = _report is null ? messages : [.. messages, .. _report.Findings];
        var rows = source.Where(d => IncludesKind(d.Kind)).OrderBy(d => d.Severity switch { DiagnosticSeverity.Error => 0, DiagnosticSeverity.Warning => 1, _ => 2 }).Select(d => new DiagnosticRow(d)).ToList();
        // In a report each kind has a title over its rows.
        DiagnosticsList.ItemsSource = _report is null ? rows
            : rows.GroupBy(r => r.Category).SelectMany(g => g.Prepend(DiagnosticRow.TitleOf(g.Key))).ToList();
        MessageFilters.IsVisible = source.Count != 0;
        MessagesHeader.IsVisible = _analysisStatus is not null || _report is not null || source.Count > 0;
        DiagnosticsList.IsVisible = rows.Count > 0;
        // The totals are of all there is, whatever the filters leave in the list.
        int errors = source.Count(d => d.Severity == DiagnosticSeverity.Error), warnings = source.Count(d => d.Severity == DiagnosticSeverity.Warning);
        int notes = source.Count - errors - warnings;
        string title = (_report is null ? T("Messages") : T("Program report")) + " · "
            + T($"{errors} {errors:error|errors} · {warnings} {warnings:warning|warnings}") + " · " + T($"{notes} {notes:note|notes}");
        MessagesHeader.Text = _analysisStatus?.Local ?? (source.Count == 0 ? T("Program report · No findings")
            : rows.Count == source.Count ? title : title + Environment.NewLine + T($"{rows.Count} of {source.Count} shown"));
        var hidden = source.Where(d => d.Severity == DiagnosticSeverity.Error && !IncludesKind(d.Kind)).ToList();
        _hiddenErrors = [.. hidden.Select(d => d.Kind).Distinct()];
        HiddenErrors.IsVisible = hidden.Count > 0;
        HiddenErrors.Content = T($"{hidden.Count} {hidden.Count:error|errors} hidden by the filters · Show");
    }
}
