using System.Text.Json;
using CutSight.Core.Bridge;
using CutSight.Core.Remote;

namespace CutSight.Core.Tests;

/// <summary>Lines that an AI program changes in the program that is open in Notepad++.</summary>
public class LineEditTests
{
    private const string Program = "O1\r\nG0 X0\r\nG1 X10 F100\r\nG1 Y10\r\nM30\r\n";

    private static string Apply(params LineEdit[] edits)
    {
        var (edit, problem) = LineEdit.Combine(Program, edits);
        Assert.Null(problem);
        return edit!.Apply();
    }

    private static string Refused(params LineEdit[] edits)
    {
        var (edit, problem) = LineEdit.Combine(Program, edits);
        Assert.Null(edit);
        return problem!;
    }

    [Theory]
    [InlineData(3, 3, "G1 X10 F100", "G1 X12 F80", "O1\nG0 X0\nG1 X12 F80\nG1 Y10\nM30\n")]
    [InlineData(3, 3, "G1 X10 F100\n", "G1 X12 F80\n", "O1\nG0 X0\nG1 X12 F80\nG1 Y10\nM30\n")] // with their line ends
    [InlineData(3, 4, "G1 X10 F100\r\nG1 Y10", "G2 X10 Y10 R5", "O1\nG0 X0\nG2 X10 Y10 R5\nM30\n")]
    [InlineData(3, 4, "G1 X10 F100\nG1 Y10", "", "O1\nG0 X0\nM30\n")]
    [InlineData(3, 3, "G1 X10 F100", "\n", "O1\nG0 X0\n\nG1 Y10\nM30\n")] // an empty line
    [InlineData(3, 3, "G1 X10 F100", "G1 X10 F100\nX11\nX12", "O1\nG0 X0\nG1 X10 F100\nX11\nX12\nG1 Y10\nM30\n")]
    [InlineData(1, 1, "O1", "%\nO1", "%\nO1\nG0 X0\nG1 X10 F100\nG1 Y10\nM30\n")]
    [InlineData(2, 3, "G0 X0\nG1 X10 F100", "G0 X1\nZ5\nZ1\nG1 X10 F100", "O1\nG0 X1\nZ5\nZ1\nG1 X10 F100\nG1 Y10\nM30\n")]
    [InlineData(2, 4, "G0 X0\nG1 X10 F100\nG1 Y10", "G0 X0\nG1 Y10", "O1\nG0 X0\nG1 Y10\nM30\n")]
    [InlineData(6, 6, "", "(END)", "O1\nG0 X0\nG1 X10 F100\nG1 Y10\nM30\n(END)")]
    public void Lines_are_replaced_added_and_taken_away(int first, int last, string old, string @new, string expected) =>
        Assert.Equal(expected.Replace("\n", "\r\n"), Apply(new LineEdit(first, last, old, @new)));

    [Fact]
    public void Several_edits_count_lines_as_they_were()
    {
        Assert.Equal("(A)\r\nO1\r\nG1 X10 F100\r\nG1 Y11\r\nM30\r\n",
            Apply(new LineEdit(4, 4, "G1 Y10", "G1 Y11"), new LineEdit(1, 1, "O1", "(A)\nO1"), new LineEdit(2, 2, "G0 X0", "")));
        Assert.Contains("line 3", Refused(new LineEdit(2, 3, "G0 X0\nG1 X10 F100", "X"), new LineEdit(3, 3, "G1 X10 F100", "Y")));
    }

    [Fact]
    public void Only_what_is_different_is_written()
    {
        var (edit, _) = LineEdit.Combine(Program, [new LineEdit(1, 5, "O1\nG0 X0\nG1 X10 F100\nG1 Y10\nM30", "O1\nG0 X0\nG1 X10 F90\nG1 Y10\nM30")]);
        Assert.Equal("2\tG1 X10 F90\n", EditMessage.For("a.nc", edit!, 1).Text);
    }

    [Fact]
    public void Nothing_is_written_over_that_was_not_read()
    {
        string problem = Refused(new LineEdit(2, 2, "G0 X0", "G0 X1"), new LineEdit(3, 3, "G1 X10 F200", "G1 X10 F80"));
        Assert.Contains("G1 X10 F100", problem); // what is there
        Assert.Contains("Nothing was changed", problem);
        Refused(new LineEdit(2, 3, "G0 X0", "G0 X1")); // two lines, the text of one
        Assert.Contains("has 6", Refused(new LineEdit(7, 7, "", "X")));
        Refused(new LineEdit(0, 1, "O1", "X"));
        Refused(new LineEdit(3, 2, "", "X"));
        Refused(new LineEdit(2, 2, "G0 X0", "G0 X0"));
        Refused(new LineEdit(2, 2, "G0 X0", "G0\0X0"));
    }

    [Fact]
    public void The_edits_of_a_request_are_read_whole_or_not_at_all()
    {
        static (IReadOnlyList<LineEdit> Edits, string? Problem) Read(string json) => LineEdit.Read(new RemoteRequest("edit_lines", JsonDocument.Parse(json).RootElement));
        Assert.Equal([new LineEdit(3, 3, "a", "b"), new LineEdit(5, 6, "c", "")],
            Read("""{"edits":[{"first":3,"old_text":"a","new_text":"b"},{"first":5,"last":6,"old_text":"c","new_text":""}]}""").Edits);
        Assert.NotNull(Read("""{"edits":[{"first":3,"old_text":"a","new_text":"b"},{"first":5,"new_text":""}]}""").Problem);
        Assert.NotNull(Read("""{"edits":[]}""").Problem);
        Assert.NotNull(Read("{}").Problem);
    }
}
