using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CutSight.Core.Machining;
using CutSight.Core.Updates;
using static CutSight.Desktop.Tests.WindowTests;

namespace CutSight.Desktop.Tests;

/// <summary>The window of the settings, and the settings that had two places: each has one now, and what it holds counts everywhere.</summary>
public sealed class SettingsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("cutsight").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static ViewerSettings New() => new() { Temporary = true, Language = "en" };

    private static void Press(Button button)
    {
        if (button is RadioButton or CheckBox)
            ((Avalonia.Controls.Primitives.ToggleButton)button).IsChecked = button is RadioButton || ((CheckBox)button).IsChecked != true;
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static List<string> Pages(ViewerControl view) => [.. view.SettingsCard.Pages.Items.Cast<ListBoxItem>().Select(i => i.Name!)];

    [AvaloniaFact]
    public async Task Each_page_opens_alone_and_the_last_one_comes_back()
    {
        var (window, view, _) = await Open(Sample("guide-plate.nc"));
        Press(view.SettingsButton);
        var card = view.SettingsCard;
        Assert.True(TopLevel.GetTopLevel(card) is CardWindow { IsVisible: true });
        Assert.Equal(["GeneralItem", "ViewItem", "EditorItem", "UpdatesItem", "AiItem", "AboutItem"], Pages(view));
        Control[] bodies = [card.GeneralPage, card.ViewPage, card.EditorPage, card.UpdatesPage, card.AiPage, card.AboutPage];
        for (int i = 0; i < bodies.Length; i++)
        {
            card.Pages.SelectedIndex = i;
            Assert.Equal([bodies[i]], bodies.Where(b => b.IsVisible));
        }
        Press(view.SettingsButton);
        Assert.Null(card.GetVisualParent());
        Press(view.SettingsButton);
        Assert.Equal(SettingsPage.About, card.Page);
        window.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.False(TopLevel.GetTopLevel(card) is { IsVisible: true }); // it goes with the viewer
    }

    [AvaloniaFact]
    public void Editor_has_no_page_in_notepad()
    {
        var view = new ViewerControl(null, New());
        var window = new Window { Content = view };
        window.Show();
        Press(view.SettingsButton);
        Assert.Equal(["GeneralItem", "ViewItem", "UpdatesItem", "AiItem", "AboutItem"], Pages(view));
        Assert.False(view.SettingsCard.OpenLastPart.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Settings_that_were_saved_are_shown_and_what_is_chosen_is_kept()
    {
        var settings = New();
        (settings.ReverseWheel, settings.OpenLastPrograms, settings.UpdateChannel, settings.StockCells, settings.InterfaceScale, settings.TextWrap) = (true, false, UpdateChannel.Test, StockGrid.Fine, 1.15, true);
        var (window, view, text) = await Open(Sample("guide-plate.nc"), settings);
        Press(view.SettingsButton);
        var card = view.SettingsCard;
        Assert.Equal((true, false, true, true), (card.ReverseWheelCheck.IsChecked, card.OpenLastCheck.IsChecked, card.TestChannel.IsChecked, card.WrapCheck.IsChecked));
        Assert.Equal(3, card.Quality.SelectedIndex);
        Assert.Equal("115 %", card.ScaleChoices.Children.OfType<RadioButton>().Single(b => b.IsChecked == true).Content);

        card.Quality.SelectedIndex = 1;
        Press(card.ReverseWheelCheck);
        Press(card.WrapCheck);
        Press(card.StableChannel);
        double size = settings.TextSize;
        Press(card.LargerText);
        Press(card.ScaleChoices.Children.OfType<RadioButton>().Last());
        Assert.Equal((StockGrid.Draft, false, false, UpdateChannel.Stable, 1.5), (settings.StockCells, settings.ReverseWheel, settings.TextWrap, settings.UpdateChannel, settings.InterfaceScale));
        Assert.False(text.Editor.WordWrap);
        Assert.True(settings.TextSize > size);
        Assert.Equal(text.LetterSize.ToString("0"), card.TextSizeText.Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Language_is_changed_in_the_open_window()
    {
        var (window, view, _) = await Open(Sample("guide-plate.nc"));
        Press(view.SettingsButton);
        var card = view.SettingsCard;
        var choices = card.LanguageChoices.Children.OfType<RadioButton>().ToList();
        try
        {
            Press(choices.Single(c => c.Content as string == "Română"));
            Assert.Equal("CutSight – Setări", ((Window)TopLevel.GetTopLevel(card)!).Title);
            Assert.StartsWith("Automat", ((ComboBoxItem)card.Quality.SelectedItem!).Content as string);
        }
        finally
        {
            Press(choices.Single(c => c.Content as string == "English"));
        }
        window.Close();
    }

    [AvaloniaFact]
    public async Task Stock_is_as_clear_beside_measure_as_in_display()
    {
        var (window, view, _) = await Open(Sample("guide-plate.nc"));
        view.StockOpacity.Value = 40;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("40 %", view.StockOpacityText.Text);
        window.Close();
    }

    /// <summary>With errors and warnings, in Romanian and in the narrowest panel, Measure went to a second row.</summary>
    [AvaloniaTheory]
    [InlineData(200)]
    [InlineData(320)]
    public async Task Tabs_of_the_panel_stay_on_one_row(double width)
    {
        var settings = New();
        settings.Language = "ro";
        try
        {
            var (window, view, _) = await Open(Sample("guide-plate.nc"), settings);
            view.MessagesBadges.Content = PageParts.Badges(120, 45, small: true);
            view.InfoPanel.Width = width;
            Dispatcher.UIThread.RunJobs();
            view.InfoPanel.UpdateLayout();
            var tabs = view.PanelTabs.Children.Where(c => c.IsVisible).ToList();
            var panel = view.InfoPanel.GetTransformedBounds()!.Value;
            Assert.Single(tabs.Select(t => t.Bounds.Top).Distinct());
            Assert.All(tabs, t => Assert.True(t.TranslatePoint(new Point(t.Bounds.Width, 0), view.InfoPanel)!.Value.X <= view.InfoPanel.Bounds.Width));
            Assert.True(panel.Bounds.Width > 0);
            window.Close();
        }
        finally
        {
            Core.Languages.Language.Use("en");
        }
    }

    /// <summary>The wire is given in Tools alone. Taking it back leaves what else the comment says.</summary>
    [AvaloniaFact]
    public async Task Wire_is_taken_out_of_the_comment_and_its_speed_stays()
    {
        string file = Path.Combine(_folder, "wire.nc");
        string text = File.ReadAllText(Sample("wire-sodick-punch-die.nc"));
        File.WriteAllText(file, text);
        var settings = New();
        settings.WireDiameter = 0.2;
        var (window, view, program) = await Open(file, settings);
        Press(view.ToolsButton);
        Assert.Contains("every wire program", view.ToolCard.SourceText.Text);
        Press(view.ToolCard.ResetButton);
        Assert.Null(settings.WireDiameter);

        program.Editor.Document.Insert(text.IndexOf('\n') + 1, "(CUTSIGHT WIRE D0.25 G0.02 H40 F2)\n");
        await Until(() => view.ToolCard.ResetButton.Content as string == "Remove the comment");
        Press(view.ToolCard.ResetButton);
        await Until(() => !view.ToolCard.ResetButton.IsVisible);
        Assert.Contains("(CUTSIGHT WIRE H40 F2)", program.Text);
        window.Close();
    }

    /// <summary>Apply on the machine setup leaves the zeros and the wire that are set in their own places.</summary>
    [AvaloniaFact]
    public async Task Machine_setup_leaves_what_has_another_place()
    {
        var settings = New();
        (settings.WireDiameter, settings.WireGap, settings.WriteInProgram) = (0.2, 0.01, false);
        settings.WorkOffsets = new() { [55] = [1, 2, 3] };
        var (window, view, _) = await Open(Sample("wire-sodick-punch-die.nc"), settings);
        Press(view.MachinesButton);
        Press(view.SetupCard.FindAncestorOfType<ShopPanel>()!.SetupTab);
        view.SetupCard.WireFeedBox.Text = "0";
        view.SetupCard.Apply_Click(this, new RoutedEventArgs());
        Assert.True(view.SetupCard.ErrorText.IsVisible);
        Assert.Equal(3, settings.WireFeedRate);
        view.SetupCard.WireFeedBox.Text = "2.5";
        view.SetupCard.Apply_Click(this, new RoutedEventArgs());
        Assert.Equal((2.5, 0.2, 0.01), (settings.WireFeedRate, settings.WireDiameter, settings.WireGap));
        Assert.Equal([1d, 2, 3], settings.WorkOffsets[55]);
        Assert.Contains("0.2", view.SetupCard.WireText.Text);
        window.Close();
    }

    [Fact]
    public void Value_of_another_version_leaves_the_other_settings_as_they_are()
    {
        var settings = ViewerSettings.Read("""
            { "Language": "ro", "ColourMode": "Depth", "MillSpeed": 28, "TextWidth": "wide",
              "StockByFile": { "/A.NC": { "Source": "Block", "Size": [0, 0, -5, 10, 10, 0] }, "/B.NC": { "Source": "Cast" } } }
            """);
        Assert.Equal(("ro", 28, 460), (settings.Language, settings.MillSpeed, settings.TextWidth));
        Assert.Equal(new ViewerSettings().ColourMode, settings.ColourMode);
        Assert.Equal(["/A.NC"], settings.StockByFile!.Keys);
        Assert.Throws<System.Text.Json.JsonException>(() => ViewerSettings.Read("{ \"Language\": "));
    }

    [Fact]
    public void Tool_table_with_an_empty_entry_is_read()
    {
        Assert.Empty(ToolTable.In("[ null ]"));
        Assert.Equal(7, Assert.Single(ToolTable.In("""[ null, { "Number": 7, "Diameter": 8 } ]""")).Number);
    }
}
