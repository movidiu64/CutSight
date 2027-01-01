using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CutSight.Core.GCode;
using static CutSight.Desktop.Tests.WindowTests;

namespace CutSight.Desktop.Tests;

/// <summary>A part in several clampings, in the window: the list of its programs, and what happens when one of them changes.</summary>
public sealed class ClampingTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("cutsight").FullName;

    public ClampingTests()
    {
        foreach (string name in new[] { "OP1.nc", "OP2.nc", "OP3.nc" })
            File.Copy(Sample(Path.Combine("three-clampings", name)), At(name));
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string At(string name) => Path.Combine(_folder, name);

    private static Button[] Rows(ViewerControl view) => [.. view.PartList.Children.OfType<Button>()];

    private static bool HasError(ViewerControl view) => view.ToolpathInUse.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);

    [AvaloniaFact]
    public async Task Programs_of_the_part_are_listed_and_a_click_opens_one()
    {
        var (window, view, _) = await Open(At("OP3.nc"));
        await Until(() => Rows(view).Length == 3);
        Assert.True(view.PartPanel.IsVisible);
        Assert.Contains("3 clampings", view.PartHeader.Text);
        Rows(view)[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => view.FileTitle.Text == "OP1.nc" && Rows(view).Length == 3);
        view.OpenProgram(Sample("guide-plate.nc"));
        await Until(() => view.FileTitle.Text == "guide-plate.nc" && !view.PartPanel.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_change_of_the_program_before_comes_through_and_a_missing_one_is_an_error()
    {
        var (window, view, _) = await Open(At("OP2.nc"));
        await Until(() => view.ToolpathInUse.Settings?.Before?.Problem is null && view.ToolpathInUse.Settings?.Stock is not null);
        Assert.False(HasError(view));
        var before = view.ToolpathInUse.Settings!.Before;

        string first = File.ReadAllText(At("OP1.nc"));
        File.WriteAllText(At("OP1.nc"), first.Replace("G0 Z50. M9", "G0 Z50. M9\nG0 X40. Y30.\nG0 Z2.\nG1 Z-6. F200\nG0 Z50."));
        await Until(() => view.ToolpathInUse.Settings?.Before is { } now && !ReferenceEquals(now, before));
        Assert.Contains("OP1", view.SelectionStatus.Text);

        File.Delete(At("OP1.nc"));
        await Until(() => HasError(view));
        Assert.Null(view.ToolpathInUse.Settings?.Stock);

        File.WriteAllText(At("OP1.nc"), first);
        await Until(() => !HasError(view) && view.ToolpathInUse.Settings?.Stock is not null);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_collision_of_the_program_before_is_told_until_it_is_corrected()
    {
        string first = File.ReadAllText(At("OP1.nc"));
        File.WriteAllText(At("OP1.nc"), first.Replace("G0 Z50. M9", "G0 Z50. M9\nG0 X40. Y30.\nG0 Z-15."));
        var (window, view, text) = await Open(At("OP3.nc"), new() { Temporary = true, Language = "en", ShowStock = true });
        bool Told() => view.DiagnosticsList.ItemsSource?.OfType<DiagnosticRow>().Any(r => r.Severity == DiagnosticSeverity.Warning && r.Message.StartsWith("OP1.nc has a collision of its own")) == true;
        bool Checked(string icon) => view.ChecksList.ItemsSource?.OfType<CheckRow>().Any(c => c.Name == "Programs of the clampings before" && c.Icon == icon) == true;
        await Until(() => Told() && Checked("⚠"));

        // An edit of this program changes nothing in that.
        text.Editor.Document.Text = text.Text.Replace("M30", "(END)\nM30");
        await Until(() => view.ToolpathInUse.LineCount > 0 && view.StockRunInUse is not null && Told());

        File.WriteAllText(At("OP1.nc"), first);
        await Until(() => view.StockRunInUse is not null && !Told() && !Checked("…") && !Checked("⚠"));
        Assert.Contains(view.ChecksList.ItemsSource!.OfType<CheckRow>(), c => c.Name == "Programs of the clampings before");
        window.Close();
    }

    /// <summary>The fixture that CutSight keeps for the program before counts as when that one is open.</summary>
    [AvaloniaFact]
    public async Task A_clamp_set_for_the_program_before_counts_in_the_later_one()
    {
        var settings = new ViewerSettings { Temporary = true, Language = "en", ShowStock = true, FixtureByFile = [] };
        settings.FixtureByFile[ControlChoice.Key(At("OP1.nc"))] = new() { Clamps = [[30, -6, -30, 45, 8, 10]] };
        var (window, view, _) = await Open(At("OP2.nc"), settings);
        await Until(() => view.DiagnosticsList.ItemsSource?.OfType<DiagnosticRow>().Any(r => r.Message.StartsWith("OP1.nc has a collision of its own") && r.Message.Contains("into the fixture")) == true);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Line_that_CAM_leaves_out_is_put_back_with_a_click()
    {
        var (window, view, text) = await Open(At("OP2.nc"));
        await Until(() => Rows(view).Length == 3);
        string line = text.Text.Split('\n').Single(l => l.Contains("STOCK FROM"));
        text.Editor.Document.Text = text.Text.Replace(line + "\n", "");
        Button? back = null;
        await Until(() => (back = view.PartList.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Content as string == "Put it back" || (b.Content as TextBlock)?.Text == "Put it back")) is not null);
        back!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => view.ToolpathInUse.Settings?.StockFrom is not null);
        Assert.Contains(line.Trim(), text.Text);
        window.Close();
    }
}
