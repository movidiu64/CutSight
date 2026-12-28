using Avalonia.Styling;
using System.Globalization;
using CutSight.Core.Machining;
using CutSight.Core.Updates;

using TextLanguage = CutSight.Core.Languages.Language; // a control has a Language of its own

namespace CutSight.Desktop;

/// <summary>The window of the settings: what holds for the whole viewer, not for one program. It stays open beside the program, and what is chosen holds at once.</summary>
public partial class ViewerControl
{
    private static readonly double[] Scales = [0.9, 1, 1.15, 1.3, 1.5];

    private readonly Dictionary<string, RadioButton> _languages = [];
    private readonly Dictionary<double, RadioButton> _scales = [];
    private CardWindow? _settingsWindow;

    internal SettingsCard SettingsCard { get; } = new();

    private double InterfaceScale => double.IsFinite(_settings.InterfaceScale) ? Math.Clamp(_settings.InterfaceScale, Scales[0], Scales[^1]) : 1;

    private void SetUpSettings()
    {
        var card = SettingsCard;
        card.CloseButton.Click += (_, _) => _settingsWindow?.Close();
        _languages[""] = Choice(card.LanguageChoices, "language", () => ChooseLanguage(null));
        _languages[""].Bind(ContentProperty, TExtension.Of("Automatic"));
        foreach (var language in TextLanguage.All)
            (_languages[language.Code] = Choice(card.LanguageChoices, "language", () => ChooseLanguage(language.Code))).Content = language.Name;
        foreach (double scale in Scales)
            (_scales[scale] = Choice(card.ScaleChoices, "scale", () => ChooseScale(scale))).Content = scale.ToString("0 %", CultureInfo.InvariantCulture);
        card.DarkTheme.Click += (_, _) => ChooseTheme(white: false);
        card.WhiteTheme.Click += (_, _) => ChooseTheme(white: true);
        AttachedToVisualTree += (_, _) => Palette.Changed += ShowTheme;
        DetachedFromVisualTree += (_, _) => Palette.Changed -= ShowTheme;

        Keep(card.OpenLastCheck, on => _settings.OpenLastPrograms = on);
        Keep(card.ReverseWheelCheck, on => _settings.ReverseWheel = on);
        card.Quality.SelectionChanged += (_, _) => ChooseStockQuality();

        Keep(card.FollowCheck, on => FollowEditor.IsChecked = on);
        card.SmallerText.Click += (_, _) => _own?.Zoom(-1);
        card.LargerText.Click += (_, _) => _own?.Zoom(+1);
        card.WrapCheck.Click += (_, _) => _own?.Change(() => _settings.TextWrap = card.WrapCheck.IsChecked == true);
        card.SignsCheck.Click += (_, _) => _own?.Change(() => _settings.TextSigns = card.SignsCheck.IsChecked == true);

        card.StableChannel.Click += (_, _) => ChooseChannel(UpdateChannel.Stable);
        card.TestChannel.Click += (_, _) => ChooseChannel(UpdateChannel.Test);
        Keep(card.FindUpdatesCheck, on => _settings.FindUpdates = on);
        card.UpdateButton.Click += Update_Click;
        card.VersionsButton.Click += (_, _) => Browse(UpdateClient.Page);

        card.AllowToolsCheck.Click += AllowTools_Click;
        Keep(card.AllowToolEditsCheck, on => _settings.AllowToolEdits = on);
        card.CopyToolsButton.Click += CopyTools_Click;
        card.LogButton.Click += OpenLog_Click;
        card.VersionText.Text = $"CutSight {Running.Version.ToString(3)}" + (Running.Commit is { Length: >= 7 } commit ? $" · {commit[..7]}" : "");
        if (!OperatingSystem.IsWindows()) // Notepad++ and its plugin are not there
        {
            card.AllowToolEditsPart.IsVisible = false;
            card.LanguageText[!TextBlock.TextProperty] = TExtension.Bind("Also for the setup sheet. Automatic: the language of the system.");
        }
        ShowTheme();
        ShowUpdate();
        ApplyScale();

        RadioButton Choice(Panel into, string group, Action choose)
        {
            var part = new RadioButton { Theme = PageParts.Style("Segment"), GroupName = group };
            part.Click += (_, _) => choose();
            into.Children.Add(part);
            return part;
        }

        void Keep(CheckBox box, Action<bool> keep) => box.Click += (_, _) =>
        {
            keep(box.IsChecked == true);
            SaveSettings();
        };
    }

    // ---------------------------------------------------------------- the window

    /// <summary>The button of the bar opens the window, and closes it when it is there already.</summary>
    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (_settingsWindow is not null)
            _settingsWindow.Close();
        else
            OpenSettings(_update is not null ? SettingsPage.Updates : null); // what the dot on the button is about
        SettingsButton.IsChecked = _settingsWindow is not null;
    }

    /// <param name="page">Null for the one that was looked at last.</param>
    private void OpenSettings(SettingsPage? page = null)
    {
        SettingsCard.HasEditor = _own is not null;
        if (page is { } wanted)
            SettingsCard.Open(wanted);
        if (_settingsWindow is not null)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized)
                _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.Activate();
            return;
        }
        SettingsCard.CopyToolsText.IsVisible = SettingsCard.LogText.IsVisible = false; // what a button said the last time
        var viewer = TopLevel.GetTopLevel(this);
        var window = new CardWindow(SettingsCard, viewer, new Size(760, 530), new Size(600, 360), null, InterfaceScale) { Topmost = viewer is Window { Topmost: true } };
        window.Closed += (_, _) =>
        {
            window.Release(); // the card is kept for the next time
            _settingsWindow = null;
            SettingsButton.IsChecked = false;
        };
        _settingsWindow = window;
        ShowSettings();
        window.Open();
        SettingsButton.IsChecked = true;
    }

    /// <summary>The card shows what holds now: some of it can be chosen in other places too.</summary>
    private void ShowSettings()
    {
        if (_settingsWindow is null)
            return;
        var card = SettingsCard;
        _settingsWindow.Title = "CutSight – " + T("Settings");
        foreach (var (code, choice) in _languages)
            choice.IsChecked = code == (_settings.Language ?? "");
        foreach (var (scale, choice) in _scales)
            choice.IsChecked = Math.Abs(InterfaceScale - scale) < 0.01;
        (card.DarkTheme.IsChecked, card.WhiteTheme.IsChecked) = (!Palette.White, Palette.White);
        card.OpenLastCheck.IsChecked = _settings.OpenLastPrograms;
        card.ReverseWheelCheck.IsChecked = _settings.ReverseWheel;
        card.FollowCheck.IsChecked = FollowEditor.IsChecked;
        if (_own is not null)
            card.TextSizeText.Text = _own.LetterSize.ToString("0", CultureInfo.InvariantCulture);
        (card.WrapCheck.IsChecked, card.SignsCheck.IsChecked) = (_settings.TextWrap, _settings.TextSigns);
        bool test = _settings.UpdateChannel == UpdateChannel.Test;
        (card.StableChannel.IsChecked, card.TestChannel.IsChecked) = (!test, test);
        card.FindUpdatesCheck.IsChecked = _settings.FindUpdates;
        card.AllowToolsCheck.IsChecked = card.AllowToolEditsCheck.IsEnabled = card.CopyToolsButton.IsEnabled = _settings.AllowTools;
        card.AllowToolEditsCheck.IsChecked = _settings.AllowToolEdits;
        FillStockQuality();
    }

    /// <summary>The levels of precision, with the size of a cell each gives on the stock that is there.</summary>
    private void FillStockQuality()
    {
        if (_settingsWindow is null)
            return;
        var levels = new (string Name, int Cells)[] { (T("Automatic"), 0), (T("Draft"), StockGrid.Draft), (T("Normal"), StockGrid.Normal), (T("Fine"), StockGrid.Fine), (T("Very fine"), StockGrid.VeryFine) };
        int chosen = _settings.StockCells <= 0 ? 0 : Math.Min(levels.Skip(1).Count(l => _settings.StockCells > l.Cells) + 1, 4);
        var items = levels.Select((level, i) =>
        {
            string size = _stock is { } stock && !_toolpath.IsTurning ? $" · {L(StockGrid.CellSize(stock, level.Cells > 0 ? level.Cells : StockGrid.Automatic(_toolpath, stock)))} {UnitName}" : "";
            return new ComboBoxItem { Content = level.Name + size, Tag = i == chosen ? _settings.StockCells : level.Cells };
        }).ToList();
        var list = SettingsCard.Quality;
        if (list.SelectedIndex == chosen && list.Items.OfType<ComboBoxItem>().Select(i => (i.Content, i.Tag)).SequenceEqual(items.Select(i => (i.Content, i.Tag))))
            return; // it may be open
        list.Items.Clear();
        foreach (var item in items)
            list.Items.Add(item);
        list.SelectedIndex = chosen;
    }

    private void ChooseStockQuality()
    {
        if (SettingsCard.Quality.SelectedItem is not ComboBoxItem { Tag: int cells } || cells == _settings.StockCells)
            return;
        _settings.StockCells = cells;
        SaveSettings();
        RecomputeStock();
    }

    // ---------------------------------------------------------------- what is chosen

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

    /// <summary>Dark or white, for the whole window.</summary>
    private void ChooseTheme(bool white)
    {
        _settings.LightTheme = white;
        SaveSettings();
        Palette.Use(white); // comes back through ShowTheme
        ShowTheme();
    }

    /// <summary>What does not follow the brushes by itself: the 3D view, the text, and what is drawn by hand.</summary>
    private void ShowTheme()
    {
        ShowSettings();
        _renderer.OnLight = Palette.White;
        _own?.ShowSettings();
        foreach (var part in this.GetVisualDescendants())
            part.InvalidateVisual();
        View.Draw();
    }

    private void ChooseScale(double scale)
    {
        _settings.InterfaceScale = scale;
        SaveSettings();
        ApplyScale();
        UpdateInfoSize();
        _shopWindow?.Scale(scale);
        _settingsWindow?.Scale(scale);
    }

    /// <summary>Enlarges the bar, the panels, the windows and the menus; the 3D view stays as it is.</summary>
    private void ApplyScale()
    {
        Application.Current!.Resources["InterfaceScale"] = new ScaleTransform(InterfaceScale, InterfaceScale); // that of the LayoutTransformControls
    }

    /// <summary>The language was changed: writes again the texts that are set in code.</summary>
    private void RefreshTexts()
    {
        ShowBridge(_bridgeText);
        ShowUpdate();
        ShowSettings();
        if (ToolTip.GetTip(FileTitle) is null && _text is not null)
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
        _edit.Rebuild();
        UpdateEdit();
        _sectionPage.Rebuild();
        _display.Rebuild();
        _help.Rebuild();
        _compare.Rebuild();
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
        _setup.Rebuild();
        UpdateNextStep();
        ShowMessages(); // also in the editor
        View.Draw();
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
