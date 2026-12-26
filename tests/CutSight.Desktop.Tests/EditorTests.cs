using System.Text;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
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
