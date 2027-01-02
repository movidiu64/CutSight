using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using CutSight.Core.Editing;
using static CutSight.Desktop.Tests.WindowTests;

namespace CutSight.Desktop.Tests;

/// <summary>The editor of programs, in the window without a screen: with the keys and the buttons, as a person uses it.</summary>
public sealed class EditorTests : IDisposable
{
    private const string Program = "%\nO1 (PLATE)\nG21 G90\nT1 M6 (D10 END MILL)\nS2000 M3\nG0 X0 Y0 Z5.\nG1 Z-1. F200\nX20.\nG0 Z50.\n(THE HOLES)\nT2 M6 (D5 DRILL)\nS1000 M3\nG81 X5. Y5. Z-9. R2. F100\nG80\nG0 Z50.\nM30\n%";

    private readonly string _folder = Directory.CreateTempSubdirectory("cutsight").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private async Task<(MainWindow Window, ViewerControl View, ProgramText Text, TextEditor Editor)> OpenProgram(string program = Program, string name = "O1.nc")
    {
        string file = Path.Combine(_folder, name);
        File.WriteAllText(file, program);
        var (window, view, text) = await Open(file);
        text.FocusText();
        return (window, view, text, text.Editor);
    }

    private static void Press(MainWindow window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, PhysicalKey.None, null);
        window.KeyRelease(key, modifiers, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Type(MainWindow window, string text)
    {
        foreach (char c in text)
            window.KeyTextInput(c.ToString());
        Dispatcher.UIThread.RunJobs();
    }

    private static void Caret(TextEditor editor, string before)
    {
        editor.TextArea.ClearSelection();
        editor.CaretOffset = editor.Text.IndexOf(before, StringComparison.Ordinal) + before.Length;
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task The_white_theme_is_for_the_whole_window_and_is_chosen_in_the_settings()
    {
        var (window, view, text, editor) = await OpenProgram();
        var bar = Assert.IsType<SolidColorBrush>(view.FindControl<Border>("Status")!.Background);
        Color dark = bar.Color;
        Assert.Equal((false, ThemeVariant.Dark, CodeColours.Dark), (Palette.White, window.ActualThemeVariant, text.Colours));

        view.SettingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        view.SettingsCard.WhiteTheme.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((true, ThemeVariant.Light, CodeColours.White), (Palette.White, window.ActualThemeVariant, text.Colours));
        Assert.Same(CodeColours.White.Paper, editor.Background);
        Assert.True(bar.Color.R > 200 && dark.R < 60); // the same brush, in its other colour
        Assert.True(view.SettingsCard.WhiteTheme.IsChecked);

        view.SettingsCard.DarkTheme.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((false, ThemeVariant.Dark, CodeColours.Dark, dark), (Palette.White, window.ActualThemeVariant, text.Colours, bar.Color));
    }

    [Theory]
    [InlineData("#F2F2F2"), InlineData("#C9D2DE"), InlineData("#94A0B0"), InlineData("#8CC4FF"), InlineData("#FF6B6B"), InlineData("#FFC857"), InlineData("#81C784"), InlineData("#D7E9A8")]
    public void Words_can_be_read_on_white(string colour)
    {
        static double Part(byte value) => value <= 10 ? value / 255.0 / 12.92 : Math.Pow((value / 255.0 + 0.055) / 1.055, 2.4);
        var c = Palette.OnWhite(Color.Parse(colour));
        double contrast = 1.05 / (0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B) + 0.05);
        Assert.True(contrast > 4, $"{colour} becomes {c}: {contrast:0.0}");
    }

    [AvaloniaFact]
    public async Task A_button_at_the_arc_writes_that_the_centres_are_absolute()
    {
        const string arcs = "%\r\nO1 (PLATE)\r\nG21 G90 G17\r\nG0 X30. Y20. Z0\r\nG3 X40. Y30. I30. J30. F200\r\nG3 X30. Y40. I30. J30.\r\nM30\r\n%";
        var (_, _, text, editor) = await OpenProgram(arcs);
        var arc = editor.Document.GetLineByNumber(5);
        for (int i = 0; i < 200 && !text.Tab.Problems.ContainsKey(arc); i++)
        {
            await Task.Delay(25);
            Dispatcher.UIThread.RunJobs();
        }
        var view = editor.TextArea.TextView;
        text.ShowCardAt(view.GetVisualPosition(new TextViewPosition(5, 2), AvaloniaEdit.Rendering.VisualYPosition.LineMiddle) - view.ScrollOffset);
        var button = Assert.Single(text.Card.Children.OfType<Button>());
        Assert.Equal(((CutSight.Core.Languages.LocalText)"Read the centres as absolute").Local, button.Content);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(arcs.Replace("(PLATE)\r\n", "(PLATE)\r\n(CUTSIGHT CENTRES ABSOLUTE)\r\n"), editor.Text);
        for (int i = 0; i < 200 && text.Tab.Problems.Values.Any(p => p.Any(d => d.Severity == CutSight.Core.GCode.DiagnosticSeverity.Error)); i++)
        {
            await Task.Delay(25);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.DoesNotContain(text.Tab.Problems.Values, p => p.Any(d => d.Severity == CutSight.Core.GCode.DiagnosticSeverity.Error));
    }

    [AvaloniaFact]
    public async Task A_cutsight_comment_comes_from_the_list_and_tab_goes_through_its_numbers()
    {
        var (window, _, text, editor) = await OpenProgram();
        Caret(editor, "O1 (PLATE)");
        Type(window, "\n(c");
        Assert.True(text.CodesPopup.IsOpen);
        Type(window, "utsight stock");
        Press(window, Key.Tab);
        Assert.Equal("(cutsight STOCK X0 Y0 Z-20 X100 Y80 Z0)", Line(3));
        Assert.Equal("0", editor.SelectedText);
        Type(window, "-5");
        Assert.False(text.CodesPopup.IsOpen); // the numbers are written, not another comment
        Press(window, Key.Tab);
        Press(window, Key.Tab);
        Assert.Equal("-20", editor.SelectedText);
        Press(window, Key.Tab, RawInputModifiers.Shift);
        Type(window, "7.5");
        foreach (string _ in new[] { "Z", "X", "Y", "Z", "end" })
            Press(window, Key.Tab);
        Assert.Equal("(cutsight STOCK X-5 Y7.5 Z-20 X100 Y80 Z0)", Line(3));
        Assert.Equal(editor.Document.GetLineByNumber(3).EndOffset, editor.CaretOffset);
        Press(window, Key.Enter);
        Type(window, "G8");
        Assert.True(text.CodesPopup.IsOpen); // and then codes come up again
        window.Close();

        string Line(int number) => editor.Document.GetText(editor.Document.GetLineByNumber(number));
    }

    [AvaloniaFact]
    public async Task Files_dragged_onto_the_window_open_in_tabs()
    {
        var (window, view, text, _) = await OpenProgram();
        var files = new DataTransfer();
        foreach (string name in new[] { "O2.nc", "O3.nc" })
        {
            string path = Path.Combine(_folder, name);
            File.WriteAllText(path, "G21 G0 X1.\nM30");
            files.Add(DataTransferItem.CreateFile((await window.StorageProvider.TryGetFileFromPathAsync(new Uri(path)))!));
        }
        foreach (var on in new Control[] { text.Editor, view.ViewHost })
        {
            var at = on.TranslatePoint(new Point(on.Bounds.Width / 2, on.Bounds.Height / 2), window)!.Value;
            window.DragDrop(at, RawDragEventType.DragEnter, files, DragDropEffects.Copy);
            window.DragDrop(at, RawDragEventType.DragOver, files, DragDropEffects.Copy);
            window.DragDrop(at, RawDragEventType.Drop, files, DragDropEffects.Copy);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(["O1.nc", "O2.nc", "O3.nc"], text.Tabs.Select(t => t.Name));
            foreach (var tab in text.Tabs.Skip(1).ToList())
                text.Close(tab);
        }
        window.Close();
    }

    [AvaloniaFact]
    public async Task With_the_text_the_window_is_in_front_only_when_asked()
    {
        string file = Path.Combine(_folder, "O1.nc");
        File.WriteAllText(file, Program);
        // As the viewer beside Notepad++ left it.
        var settings = new ViewerSettings { Temporary = true, Language = "en", AlwaysOnTop = true };
        var (window, view, _) = await Open(file, settings);
        Assert.False(window.Topmost || view.OnTopToggle.IsChecked == true);
        Click(window, view.OnTopToggle);
        Assert.True(window.Topmost && settings.TextOnTop && settings.AlwaysOnTop);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Letters_typed_into_the_text_are_not_keys_of_the_view()
    {
        var (window, view, _, editor) = await OpenProgram();
        Caret(editor, "O1 (PLATE)");
        Press(window, Key.T); // on top
        Press(window, Key.End); // the end of the simulation
        Press(window, Key.Right);
        Assert.False(window.Topmost);
        Assert.Equal(0, view.TimeSlider.Value);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Programs_are_open_side_by_side()
    {
        var (window, view, text, editor) = await OpenProgram();
        Caret(editor, "X20.");
        Type(window, " Y3.");
        string other = Path.Combine(_folder, "O2.nc");
        File.WriteAllText(other, "O2\nG21 G0 X1.\nM30");
        view.OpenProgram(other);
        await Until(() => view.FileTitle.Text == "O2.nc");
        Assert.Equal(["O1.nc", "O2.nc"], text.Tabs.Select(t => t.Name));
        Assert.True(text.Tabs[0].Unsaved && !text.Tabs[1].Unsaved);

        Press(window, Key.Tab, RawInputModifiers.Control);
        await Until(() => view.FileTitle.Text == "O1.nc");
        Assert.Contains("X20. Y3.", text.Text);
        Assert.Equal(editor.Text.IndexOf(" Y3.", StringComparison.Ordinal) + 4, editor.CaretOffset); // where it was left
        Assert.Equal("* O1.nc – CutSight", window.Title);

        view.OpenProgram(text.Tabs[0].Path!); // it is open already: its changes stay
        Assert.Equal(2, text.Tabs.Count);
        Assert.Contains("X20. Y3.", text.Text);

        text.Select(text.Tabs[1]);
        Press(window, Key.W, RawInputModifiers.Control);
        await Until(() => text.Tabs.Count == 1);
        Assert.Equal("O1.nc", text.Tab.Name);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_first_of_many_tabs_can_be_reached()
    {
        var (window, view, text, _) = await OpenProgram();
        Assert.False(text.TabsLeftButton.IsVisible || text.TabsRightButton.IsVisible || text.TabListButton.IsVisible); // one has room
        for (int i = 2; i <= 8; i++)
        {
            string path = Path.Combine(_folder, $"A-LONGER-NAME-{i}.nc");
            File.WriteAllText(path, "G21 G0 X1.\nM30");
            view.OpenProgram(path);
        }
        await Until(() => text.Tab.Name == "A-LONGER-NAME-8.nc" && text.TabScroll.Offset.X > 0);
        Assert.True(text.TabsLeftButton.IsEnabled && !text.TabsRightButton.IsEnabled && text.TabListButton.IsVisible);
        Assert.False(Seen(0));

        for (int i = 0; i < 20 && text.TabsLeftButton.IsEnabled; i++)
            Click(window, text.TabsLeftButton);
        Assert.True(Seen(0) && text.TabsRightButton.IsEnabled);
        Assert.Equal("A-LONGER-NAME-8.nc", text.Tab.Name); // only looked at
        Click(window, text.Heads.Children[0].GetVisualDescendants().OfType<TextBlock>().First());
        Assert.Equal("O1.nc", text.Tab.Name);

        var at = text.TabScroll.TranslatePoint(new Point(40, 15), window)!.Value;
        for (int i = 0; i < 40; i++)
            window.MouseWheel(at, new Vector(0, -1));
        Dispatcher.UIThread.RunJobs();
        Assert.True(Seen(7));
        for (int i = 0; i < 40; i++)
            window.MouseWheel(at, new Vector(0, 1));
        Dispatcher.UIThread.RunJobs();
        Assert.True(Seen(0));

        Click(window, text.TabListButton);
        var items = ((MenuFlyout)text.TabListButton.Flyout!).Items.OfType<MenuItem>().Skip(1).ToList();
        Assert.Equal(text.Tabs.Count, items.Count);
        Assert.Equal([true, .. new bool[7]], items.Select(i => i.IsChecked));
        items[^1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Until(() => Seen(7));
        Assert.Same(text.Tabs[^1], text.Tab);

        foreach (var tab in text.Tabs.Skip(1).ToList())
            text.Close(tab);
        Dispatcher.UIThread.RunJobs();
        Assert.False(text.TabsLeftButton.IsVisible || text.TabListButton.IsVisible);
        window.Close();

        bool Seen(int tab)
        {
            var head = text.Heads.Children[tab].Bounds;
            double x = text.TabScroll.Offset.X;
            return head.Left >= x - 0.5 && head.Right <= x + text.TabScroll.Viewport.Width + 0.5;
        }
    }

    [AvaloniaFact]
    public async Task Tab_with_changes_asks_before_it_closes()
    {
        var (window, _, text, editor) = await OpenProgram();
        Type(window, "(A)");
        Press(window, Key.W, RawInputModifiers.Control);
        Press(window, Key.Escape);
        Assert.Equal("O1.nc", text.Tab.Name);
        Press(window, Key.W, RawInputModifiers.Control);
        Press(window, Key.Enter); // Save has the focus
        await Until(() => text.Tab.Name != "O1.nc");
        Assert.True(text.Tab.IsBlank); // the last one leaves an empty one
        Assert.Contains("(A)", File.ReadAllText(Path.Combine(_folder, "O1.nc")));
        Assert.Equal("", editor.Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Codes_come_up_while_one_types_and_enter_stays_a_new_line()
    {
        var (window, _, text, editor) = await OpenProgram();
        Caret(editor, "X20.");
        Press(window, Key.Enter);
        Type(window, "G8");
        Assert.True(text.CodesPopup.IsOpen);
        Press(window, Key.Enter);
        Assert.False(text.CodesPopup.IsOpen);
        Assert.Contains("X20.\nG8\n\nG0 Z50.", editor.Text);

        Press(window, Key.Back);
        Press(window, Key.Back);
        Type(window, "8");
        Assert.True(text.CodesPopup.IsOpen);
        Press(window, Key.Down);
        Press(window, Key.Down);
        Press(window, Key.Enter); // an arrow went into the list: now it writes
        Assert.Contains("X20.\nG81\nG0 Z50.", editor.Text);
        Press(window, Key.Escape);

        Type(window, " (G8");
        Assert.False(text.CodesPopup.IsOpen); // not in a comment
        window.Close();
    }

    [AvaloniaFact]
    public async Task Replacing_all_is_one_step_to_undo()
    {
        var (window, _, text, editor) = await OpenProgram();
        Press(window, Key.H, RawInputModifiers.Control);
        text.FindBox.Text = "m3";
        text.ReplaceBox.Text = "M4";
        await Until(() => text.Found.Count == 3); // M3 twice, and in M30
        text.WordButton.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Assert.Equal(2, text.Found.Count);
        text.FindBox.Focus();
        Press(window, Key.Enter);
        Assert.Equal("M3", editor.SelectedText);
        text.ReplaceAll();
        Assert.Equal(Program.Replace("M3\n", "M4\n"), editor.Text);
        Press(window, Key.Escape);
        Assert.False(text.FindBar.IsVisible);
        Press(window, Key.Z, RawInputModifiers.Control);
        Assert.Equal(Program, editor.Text);
        Assert.False(text.Unsaved);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Lines_go_into_comments_and_back()
    {
        var (window, _, text, editor) = await OpenProgram();
        int start = Program.IndexOf("G1 Z-1.", StringComparison.Ordinal);
        editor.Select(start, "G1 Z-1. F200\nX20.".Length);
        Press(window, Key.Q, RawInputModifiers.Control);
        Assert.Contains("\n(G1 Z-1. F200)\n(X20.)\n", editor.Text);
        Press(window, Key.Q, RawInputModifiers.Control);
        Assert.Equal(Program, editor.Text);
        Press(window, Key.D, RawInputModifiers.Control);
        Assert.Contains("X20.\nG1 Z-1. F200\nX20.\n", text.Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Text_shows_the_operations_and_what_is_wrong()
    {
        var (window, view, text, editor) = await OpenProgram();
        await Until(() => text.Tab.Operations.Count == 2);
        Assert.Equal((4, 10), (text.Tab.Operations[0].First.LineNumber, text.Tab.Operations[0].Last.LineNumber));
        Assert.Equal(2, text.Tab.OperationAt(13)!.Tool);
        Assert.DoesNotContain(text.Tab.Problems, p => p.Key.LineNumber == 8);

        Caret(editor, "X20");
        Type(window, ",5"); // a comma in place of the point
        await Until(() => text.Tab.Problems.Keys.Any(l => l.LineNumber == 8));
        // It goes along when a line comes above it.
        editor.Document.Insert(0, "(FIRST)\n");
        Assert.Contains(text.Tab.Problems.Keys, l => l.LineNumber == 9);
        Assert.Equal(2, text.Tab.OperationAt(14)!.Tool);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Lines_of_a_tool_fold_and_open_when_something_is_there()
    {
        var (window, _, text, editor) = await OpenProgram();
        Assert.Equal(2, text.Tab.Folds.AllFoldings.Count());
        Press(window, Key.D0, RawInputModifiers.Alt);
        Assert.All(text.Tab.Folds.AllFoldings, f => Assert.True(f.IsFolded));
        // What introduces a tool is not hidden with the one before it.
        Assert.Equal(9, editor.Document.GetLineByOffset(text.Tab.Folds.AllFoldings.First().EndOffset).LineNumber);
        Press(window, Key.G, RawInputModifiers.Control);
        text.GoBox.Text = "8";
        text.GoBox.Focus();
        Press(window, Key.Enter);
        Assert.Equal(8, editor.TextArea.Caret.Line);
        Assert.Equal([false, true], text.Tab.Folds.AllFoldings.Select(f => f.IsFolded));
        Press(window, Key.G, RawInputModifiers.Control);
        text.GoBox.Text = "T2";
        Press(window, Key.Enter);
        Assert.Equal(11, editor.TextArea.Caret.Line);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Bookmarks_stay_at_their_lines()
    {
        var (window, _, text, editor) = await OpenProgram();
        Caret(editor, "X20.");
        Press(window, Key.F2, RawInputModifiers.Control);
        editor.Document.Insert(0, "(A)\n(B)\n");
        Assert.Equal([10], text.Tab.BookmarkedLines());
        editor.CaretOffset = 0;
        Press(window, Key.F2);
        Assert.Equal(10, editor.TextArea.Caret.Line);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Program_that_another_one_wrote_anew_is_read_again()
    {
        var (window, view, text, editor) = await OpenProgram();
        editor.TextArea.Caret.Line = 7;
        File.WriteAllText(text.Path!, Program.Replace("X20.", "X25.5"));
        await view.LookAtFiles();
        Assert.Contains("X25.5", editor.Text);
        Assert.Equal(7, editor.TextArea.Caret.Line);
        Assert.False(text.Unsaved);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Simulation_goes_on_from_a_line()
    {
        var (window, view, text, editor) = await OpenProgram();
        view.OpenProgram(text.Path!);
        Caret(editor, "S1000 M3");
        text.Wish(new TextWish.Run(editor.TextArea.Caret.Line - 1));
        await Until(() => view.TimeSlider.Value > 0);
        Assert.Equal(1, view.OperationsList.SelectedIndex);
        window.Close();
    }
}
