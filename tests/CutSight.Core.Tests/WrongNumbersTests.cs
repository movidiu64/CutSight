using CutSight.Core.Export;
using CutSight.Core.GCode;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Programs with a slip of the keyboard in them, as they come up while one types: each is read, with a message, and nothing stops or fills the memory.</summary>
public class WrongNumbersTests
{
    private static Toolpath Run(string program, string control)
    {
        var (dialect, machine) = ControlCatalog.All[control];
        return Interpreter.Run(program, new InterpreterOptions { Dialect = dialect, Machine = machine });
    }

    [Theory]
    [InlineData("G0 X0 Y-20 Z5 A0\nG1 A99999999. F500", 277778)]
    [InlineData("G0 X0 Y-20 Z5 A0 C0\nG1 X10 C-9000000. F500", 25000)]
    public void An_axis_that_turns_thousands_of_times_is_an_error_and_not_drawn_in_millions_of_pieces(string lines, int turns)
    {
        var path = Run($"G21 G90\n{lines}\nG0 Z50\nM30", "fanuc");
        var told = Assert.Single(path.Diagnostics, d => d.Message.Contains("times in one move"));
        Assert.Equal((DiagnosticSeverity.Error, 2), (told.Severity, told.Line));
        Assert.Contains($" {turns} times", told.Message);
        Assert.InRange(path.Moves.Count, 3, 2_000_000);
    }

    /// <summary>The table turns under a tool that stands still, so the path on the part is a circle each time, however many there are.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(200)]
    public void A_move_with_many_turns_stays_as_round_as_one_with_few(int turns)
    {
        var path = Run($"(CUTSIGHT AXES B TABLE X0 Z-50 C TABLE X0 Y0)\nG21 G90\nG0 B0 C0\nG0 X50 Y0 Z5\nG1 Z0 F500\nG1 Z-20 C{turns * 360}.\nG0 Z50\nM30", "fanuc");
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var spiral = path.Moves.Where(m => m.Line == 5).ToList();
        Assert.All(spiral, m => Assert.InRange(((m.Start + m.End) * 0.5) is var p ? Math.Sqrt(p.X * p.X + p.Y * p.Y) : 0, 49.985, 50.001));
    }

    [Fact]
    public void An_axis_whose_letter_hangs_on_another_word_is_told()
    {
        var path = Run("GA43.4 H1\nG1 X-10 F100\nG1 X10. C350.\nM30", "fanuc");
        Assert.Contains(path.Diagnostics, d => d.Line == 0 && d.Severity == DiagnosticSeverity.Error && d.Message.Contains("A is not taken for an axis"));
    }

    [Theory]
    [InlineData("G3 X40 Y10 R10 F100")] // ends where it starts, but for Y
    [InlineData("G3 X40 R10 F100")]
    public void An_arc_on_a_lathe_with_a_radius_and_the_same_end_is_refused(string arc)
    {
        var path = Run($"T0101\nG98\nG0 X40. Z2.\n{arc}\nG1 Z-5\nM30", "fanuc-lathe");
        Assert.Contains(path.Diagnostics, d => d.Line == 3 && d.Message.Contains("cannot be a full circle"));
        Assert.All(path.Moves, m => Assert.True(double.IsFinite(m.Length) && double.IsFinite((m.Center + m.End).X)));
    }

    /// <summary>Cuts from all sides through a small block. The bottom of the block is drawn on its own, and has to meet what is cut into it from below.</summary>
    [Fact]
    public void The_surface_of_a_part_cut_from_all_sides_is_closed()
    {
        for (int seed = 0; seed < 40; seed++)
        {
            var random = new Random(seed);
            var lines = new List<string> { "(CUTSIGHT STOCK X-20 Y-10 Z-20 X20 Y10 Z0)", "(CUTSIGHT ROTARY Y0 Z-10)", $"(CUTSIGHT T1 D{random.Next(3, 9)} {(random.Next(2) == 0 ? "BALL " : "")}FL40)", "G21 G90 G17 G40", "T1 M6", "S3000 M3", "G0 A0", "G0 X0 Y0 Z40" };
            for (int k = 0; k < 4; k++)
                lines.AddRange([$"G0 A{random.Next(0, 72) * 5}.", $"G0 X{random.Next(-22, 22)}. Y{random.Next(-10, 10)}.", $"G1 Z{random.Next(-10, 9)}. F300", $"G1 X{random.Next(-22, 22)}. Y{random.Next(-10, 10)}. Z{random.Next(-10, 9)}.", "G0 Z40."]);
            var path = Run(string.Join('\n', lines) + "\nM30", "haas");
            var part = StockProbe.ForAll(path, MaterialSimulation.RunAll(path, path.Settings!.Stock!, 60).Result);
            var (points, corners, _) = new StockFaces(part).Tiles.Whole(default);
            var mesh = new Core.Solids.SolidMesh(points, [.. corners]);
            Assert.True(mesh.IsClosed, $"part {seed}: {mesh.Over.Count(k => k < 0)} open sides\n{string.Join('\n', lines)}");
        }
    }
}
