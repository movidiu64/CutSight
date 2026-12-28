using System.Text.Json;
using CutSight.Core.Export;
using CutSight.Core.GCode;

namespace CutSight.Core.Tests;

public class MoveListTests
{
    private const string Program = "G21 G90\nG10 L12 P1 R5\nG0 X-20 Y0 Z2\nG1 Z-1 F100\nG41 D1 X0\nG3 X20 Y20 I0 J20 F250.5\nG1 Y40\nG40 X-20";

    private static string Csv(string program, InterpreterOptions? options = null)
    {
        var writer = new StringWriter { NewLine = "\n" };
        MoveList.WriteCsv(writer, Interpreter.Run(program, options));
        return writer.ToString();
    }

    [Fact]
    public void Csv_has_the_arc_as_an_arc_as_programmed_and_offset()
    {
        var rows = Csv(Program).TrimEnd('\n').Split('\n').Select(r => r.Split(',')).ToList();
        Assert.All(rows, r => Assert.Equal(rows[0].Length, r.Length));
        string Of(string path) => string.Join(',', Assert.Single(rows, r => r[0] == path && r[2] == "G3"));
        Assert.Equal("programmed,6,G3,0,0,-1,20,20,-1,0,20,-1,XY,250.5,0,0,Left,5,Program,yes,0,no", Of("programmed"));
        Assert.Equal("centre,6,G3,0,5,-1,15,20,-1,0,20,-1,XY,250.5,0,0,Left,5,Compensated,yes,0,no", Of("centre"));
    }

    [Fact]
    public void Csv_has_one_path_without_compensation() =>
        Assert.DoesNotContain("centre", Csv("G0 X1 Y2 Z3\nG1 X-0.00000001 F100"));

    [Fact]
    public void Json_can_be_read_and_has_the_same_moves_and_the_messages()
    {
        var path = Interpreter.Run(Program + "\nG12.7");
        using var stream = new MemoryStream();
        MoveList.WriteJson(stream, path);
        using var json = JsonDocument.Parse(stream.ToArray());
        var root = json.RootElement;
        Assert.Equal(path.Diagnostics.Count, root.GetProperty("messages").GetArrayLength());
        Assert.Equal(path.ProgrammedMoves.Count, root.GetProperty("programmed").GetArrayLength());
        Assert.Equal(path.Moves.Count, root.GetProperty("centre").GetArrayLength());
        var arc = Assert.Single(root.GetProperty("centre").EnumerateArray(), m => m.GetProperty("motion").GetString() == "G3");
        Assert.Equal([0, 20, -1], arc.GetProperty("centre").EnumerateArray().Select(v => v.GetDouble()));
        Assert.Equal(6, arc.GetProperty("line").GetInt32());
    }

    [Fact]
    public void Json_has_the_messages_of_other_checks_when_they_are_given()
    {
        var path = Interpreter.Run(Program);
        using var stream = new MemoryStream();
        MoveList.WriteJson(stream, path, [.. path.Diagnostics, new Diagnostic(3, DiagnosticSeverity.Error, "T1: \"3 mm\" in the stock.", DiagnosticKind.Check)], (["the path", "the stock"], ["the fixture"]));
        using var json = JsonDocument.Parse(stream.ToArray());
        var message = json.RootElement.GetProperty("messages").EnumerateArray().Last();
        Assert.Equal((4, "Error", "T1: \"3 mm\" in the stock."), (message.GetProperty("line").GetInt32(), message.GetProperty("severity").GetString(), message.GetProperty("text").GetString()));
        Assert.Equal(["the path", "the stock"], json.RootElement.GetProperty("checked").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal("the fixture", json.RootElement.GetProperty("notChecked")[0].GetString());
        Assert.Equal(path.ProgrammedMoves.Count, json.RootElement.GetProperty("programmed").GetArrayLength());
    }

    [Fact]
    public void Json_of_a_program_without_moves_can_be_read()
    {
        using var stream = new MemoryStream();
        MoveList.WriteJson(stream, Interpreter.Run(""));
        using var json = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(0, json.RootElement.GetProperty("programmed").GetArrayLength());
    }
}
