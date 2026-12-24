using System.Windows;
using System.Windows.Data;
using CutSight.Core.Analysis;
using CutSight.Core.GCode;

namespace CutSight.App;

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

    private bool IncludesKind(DiagnosticKind kind) => (kind switch
    {
        DiagnosticKind.Assumption => AssumptionFilter,
        DiagnosticKind.NotSimulated => UnsupportedFilter,
        DiagnosticKind.Check => CheckFilter,
        _ => GeneralFilter
    }).IsChecked == true;

    private void RefreshMessages(IReadOnlyList<Diagnostic> messages)
    {
        // The program's, stock and fixture messages stay; the report adds only its findings.
        // The error / warning totals stay unfiltered.
        IReadOnlyList<Diagnostic> source = _report is null ? messages : [.. messages, .. _report.Findings];
        var rows = source.Where(d => IncludesKind(d.Kind)).OrderBy(d => d.Severity switch { DiagnosticSeverity.Error => 0, DiagnosticSeverity.Warning => 1, _ => 2 }).Select(d => new DiagnosticRow(d)).ToList();
        var view = new ListCollectionView(rows);
        if (_report is not null)
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DiagnosticRow.Category)));
        DiagnosticsList.ItemsSource = view;
        MessageFilters.Visibility = source.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        MessagesHeader.Visibility = _analysisStatus is not null || _report is not null || source.Count > 0
            ? Visibility.Visible : Visibility.Collapsed;
        DiagnosticsList.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        string title = _report is null ? T("Messages") : T($"Program report · {_report.Findings.Count} {_report.Findings.Count:check|checks} flagged");
        MessagesHeader.Text = _analysisStatus?.Local ?? (source.Count == 0 ? T("Program report · No findings")
            : T($"{title} · {rows.Count} of {source.Count} shown"));
    }
}
