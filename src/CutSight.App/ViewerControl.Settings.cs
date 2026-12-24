using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CutSight.Core.Updates;
using TextLanguage = CutSight.Core.Languages.Language; // a control has a Language of its own

namespace CutSight.App;

/// <summary>The Settings card of the bar: what holds for the whole viewer, not for one program.</summary>
public partial class ViewerControl
{
    private static readonly double[] Scales = [0.9, 1, 1.15, 1.3, 1.5];

    private double InterfaceScale => double.IsFinite(_settings.InterfaceScale) ? Math.Clamp(_settings.InterfaceScale, Scales[0], Scales[^1]) : 1;

    private void SetUpSettings()
    {
        var automatic = Choice(LanguageChoices, "language", _settings.Language is null, () => ChooseLanguage(null));
        automatic.SetBinding(ContentProperty, new Languages.T("Automatic"));
        foreach (var language in TextLanguage.All)
            Choice(LanguageChoices, "language", _settings.Language == language.Code, () => ChooseLanguage(language.Code)).Content = language.Name;
        foreach (double scale in Scales)
            Choice(ScaleChoices, "scale", Math.Abs(InterfaceScale - scale) < 0.01, () => ChooseScale(scale)).Content = scale.ToString("0 %", CultureInfo.InvariantCulture);
        ReverseWheelCheck.IsChecked = _settings.ReverseWheel;
        (_settings.UpdateChannel == UpdateChannel.Test ? TestChannel : StableChannel).IsChecked = true;
        AllowToolsCheck.IsChecked = AllowToolEditsCheck.IsEnabled = CopyToolsButton.IsEnabled = _settings.AllowTools;
        AllowToolEditsCheck.IsChecked = _settings.AllowToolEdits;
        FindUpdatesCheck.IsChecked = _settings.FindUpdates;
        VersionText.Text = $"CutSight {Running.Version.ToString(3)}" + (Running.Commit is { Length: >= 7 } commit ? $" · {commit[..7]}" : "");
        ShowUpdate();
        ApplyScale();

        RadioButton Choice(Panel into, string group, bool chosen, Action choose)
        {
            var chip = new RadioButton { Style = (Style)FindResource("PanelTab"), GroupName = group, IsChecked = chosen, Margin = new Thickness(0, 0, 5, 5) };
            chip.Click += (_, _) => choose();
            into.Children.Add(chip);
            return chip;
        }
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => SettingsPopup.IsOpen = true;

    private void ChooseLanguage(string? code)
    {
        if (_settings.Language == code)
            return;
        _settings.Language = code;
        SaveSettings();
        var before = TextLanguage.Current;
        TextLanguage.Use(code); // the texts of the XAML follow by themselves
        if (TextLanguage.Current != before)
            RefreshTexts();
    }

    private void ChooseScale(double scale)
    {
        _settings.InterfaceScale = scale;
        SaveSettings();
        ApplyScale();
        UpdateInfoSize();
    }

    /// <summary>Enlarges the bar, the panels, the cards and the menus; the 3D view stays as it is.</summary>
    private void ApplyScale()
    {
        var scale = new ScaleTransform(InterfaceScale, InterfaceScale);
        scale.Freeze();
        FrameworkElement?[] parts =
        [
            Status, SimBar, SectionBar, CommandBar, InfoPanel, OpsPanel, PieceCard, CompareCard, EditCard, _compareMenu, _shop,
            .. new[] { SettingsPopup, DxfPopup, StockPopup, FixturePopup }.Select(p => p.Child as FrameworkElement),
            .. new[] { FileMenuButton, EditMenuButton, DisplayMenuButton, ControlMenuButton }.Select(b => b.ContextMenu),
        ];
        foreach (var part in parts)
            part?.SetCurrentValue(LayoutTransformProperty, scale);
    }

    private void ReverseWheel_Click(object sender, RoutedEventArgs e)
    {
        _settings.ReverseWheel = ReverseWheelCheck.IsChecked == true;
        SaveSettings();
    }

    /// <summary>The language was changed: writes again the texts that are set in code.</summary>
    private void RefreshTexts()
    {
        ShowBridge(_bridgeText);
        ShowUpdate();
        if (FileTitle.ToolTip is null && _text is not null)
            FileTitle.Text = T("Untitled");
        AnalyzeButton.Content = _report is null ? T("Analyze") : T("Messages");
        _renderer.RefreshLegend(_toolpath);
        LegendList.ItemsSource = _renderer.Legend;
        UpdateControlMenu();
        UpdateWirePanel();
        UpdateOperations();
        HighlightLine(_highlightLine, fromEditor: true);
        if (_simActive)
            ApplySimulation(); // the readout of the machine
        KeptChanged();
        UpdatePieceCard();
        UpdateRefreshedMeasure();
        if (EditCard.IsOpen)
        {
            EditCard.RefreshTexts(EditsInEditor, _toolpath.InchUnits);
            UpdateEditCard();
        }
        if (CompareButton.IsChecked == true)
        {
            CompareTitle.Text = T($"Compare with {(_part is null ? OtherName : _partName)}");
            UpdateChanges();
            _turnedComparison = null; // its figures are written again
            UpdateStockView();
        }
        _lastSent = null;
        _lastOperation = null;
        _facts = default;
        UpdateProperties();
        UpdateNextStep();
        ShowMessages(); // also in the editor
        View.InvalidateVisual();
    }

    private void UpdateRefreshedMeasure()
    {
        if (MeasureButton.IsChecked != true)
            return;
        if (MeasuringProgram)
            ShowProgramMeasure();
        else
            UpdateMeasure();
    }
}
