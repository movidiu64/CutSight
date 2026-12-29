using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>A program that starts from the part that another one has left.</summary>
public class EarlierPartTests
{
    /// <summary>A block 60 × 40 × 20 with a step 10 deep along its front (Y0 to Y12), and a pocket 20 × 10 × 5 in its top.</summary>
    private static readonly string Step = """
        O1
        (CUTSIGHT STOCK X0 Y0 Z-20 X60 Y40 Z0)
        (CUTSIGHT T1 D10 FL30 SO50)
        G21 G90 G17
        T1 M6
        S3000 M3
        G0 X-10 Y2
        Z5
        G1 Z-10 F500
        X70
        Y7
        X-10
        G0 Z5
        X25 Y25
        G1 Z-5
        X35
        G0 Z50
        M30
        """.ReplaceLineEndings("\n"); // as Git has the file on Windows, it would have other ones

    private static EarlierProgram? Source(string name, params (string Name, string Text)[] programs)
    {
        foreach (var (file, text) in programs)
        {
            if (!file.Equals(name, StringComparison.OrdinalIgnoreCase))
                continue;
            var path = Interpreter.Run(text, Options([.. programs.Where(p => p.Name != file)]));
            return new(file + ".nc", path, StockBox.Automatic(path), path.Settings?.SetsStock != true);
        }
        return null;
    }

    /// <summary>Whatever its name is, for the tests that read all the examples.</summary>
    internal static EarlierProgram Block(string _) => Source("OP1", ("OP1", Step))!;

    private static InterpreterOptions Options(params (string Name, string Text)[] programs) => new() { PartSource = name => Source(name, programs) };

    private static Toolpath Next(string comment, string code = "", params (string Name, string Text)[] programs) =>
        Interpreter.Run($"O9\n(CUTSIGHT {comment})\n(CUTSIGHT T2 D6 FL20 SO40)\nG21 G90 G17\nT2 M6\nS4000 M3\n{code}\nG0 Z50\nM30", Options(programs.Length == 0 ? [("OP1", Step)] : programs));

    private static Heightmap Grid(StockBox stock, int cells = 600) => new(stock, cells);

    private static double Volume(Heightmap map)
    {
        double all = 0;
        Span<Layer> buffer = stackalloc Layer[2];
        for (int j = 0; j < map.Ny; j++)
        {
            for (int i = 0; i < map.Nx; i++)
            {
                foreach (var layer in map.Solid(i, j, buffer))
                    all += layer.High - layer.Low;
            }
        }
        return all * map.Cell * map.Cell;
    }

    [Theory]
    [InlineData("FROM OP1", "OP1", null, 0, null)]
    [InlineData("FROM OP1 UP BACK", "OP1", PartFace.Back, 0, null)]
    [InlineData("from op1.nc up bottom turn 90", "op1.nc", PartFace.Bottom, 90, null)]
    [InlineData("FROM OP1 TURN -90", "OP1", null, 270, null)]
    [InlineData("FROM PLATE SIDE 2 UP LEFT ZERO RIGHT BACK", "PLATE SIDE 2", PartFace.Left, 0, "RIGHT BACK")]
    [InlineData("FROM \"PLATE UP TOP\" UP LEFT ZERO", "PLATE UP TOP", PartFace.Left, 0, "TOP")]
    [InlineData("FROM OP1 ZERO MIDDLE LEFT", "OP1", null, 0, "LEFT MIDDLE")]
    [InlineData("FROM OP1 ZERO BOTTOM", "OP1", null, 0, "BOTTOM")]
    public void The_comment_is_read(string text, string file, PartFace? up, int turn, string? zero)
    {
        var place = PartPlace.Read(text, 1)!;
        Assert.Equal((file, up, turn, zero), (place.File, place.Up, place.Turn, place.Zero?.ToString()));
        Assert.Equal(place, PartPlace.Read(place.Write(false)!, 1));
    }

    [Theory]
    [InlineData("FROM")]
    [InlineData("FROM OP1 UP BACK UP LEFT")]
    [InlineData("FROM OP1 UP BACK TURN 45")]
    [InlineData("FROM OP1 UP BACK ZERO LEFT RIGHT")]
    [InlineData("FROM OP1 UP BACK X1 X2")]
    public void What_makes_no_sense_is_refused(string text) => Assert.Null(PartPlace.Read(text, 1));

    [Fact]
    public void A_shift_is_in_the_units_of_the_program()
    {
        var place = PartPlace.Read("FROM OP1 UP TOP ZERO LEFT FRONT X1 Z-.5", 25.4)!;
        Assert.Equal(new Vec3(25.4, 0, -12.7), place.Shift);
        Assert.Equal("FROM OP1 UP TOP ZERO LEFT FRONT X1 Z-0.5", place.Write(inch: true));
    }

    [Fact]
    public void All_points_and_turns_are_written_as_they_are_read()
    {
        foreach (var up in Enum.GetValues<PartFace>())
        {
            for (int k = 0; k < 27 * 4; k++)
            {
                var place = new PartPlace("A 12", up, k / 27 * 90, new(k % 3 - 1, k / 3 % 3 - 1, k / 9 % 3 - 1), new(1.5, -2, 0));
                Assert.Equal(place, PartPlace.Read(place.Write(false)!, 1));
            }
        }
    }

    /// <summary>Where a corner of the first clamping comes to: the left front corner on top is the zero of the second one.</summary>
    [Theory]
    [InlineData("UP TOP", 0, 0, 0, 0, 0, 0)]
    [InlineData("UP BACK", 0, 40, 0, 0, 0, 0)] // the back is up: the old top looks to the front
    [InlineData("UP FRONT", 0, 0, -20, 0, 0, 0)] // the front is up: the old bottom looks to the front
    [InlineData("UP LEFT", 0, 0, -20, 0, 0, 0)] // the front stays in front, the old top is at the right
    [InlineData("UP RIGHT", 60, 0, 0, 0, 0, 0)] // the old top is at the left
    [InlineData("UP BOTTOM", 60, 0, -20, 0, 0, 0)] // turned over from side to side
    [InlineData("UP TOP TURN 90", 0, 40, 0, 0, 0, 0)] // against the clock: the old left side is in front
    [InlineData("UP TOP TURN 180", 60, 40, 0, 0, 0, 0)]
    [InlineData("UP TOP TURN 270", 60, 0, 0, 0, 0, 0)]
    [InlineData("UP BACK ZERO RIGHT BACK BOTTOM X-3", 60, 0, -20, 3, 0, 0)]
    [InlineData("X10", 0, 0, 0, -10, 0, 0)] // not taken out: only the zero is elsewhere
    public void The_part_is_turned_as_said(string words, double x, double y, double z, double nowX, double nowY, double nowZ)
    {
        var place = PartPlace.Read("FROM OP1 " + words, 1)!;
        var there = place.From(new Bounds3(new(0, 0, -20), new(60, 40, 0))).Apply(new Vec3(x, y, z));
        Assert.True(there.ApproximatelyEquals(new Vec3(nowX, nowY, nowZ)), $"{there}");
    }

    [Theory]
    [InlineData("UP TOP", 60, 40, 20)]
    [InlineData("UP BOTTOM TURN 90", 40, 60, 20)]
    [InlineData("UP FRONT", 60, 20, 40)]
    [InlineData("UP BACK", 60, 20, 40)]
    [InlineData("UP LEFT", 20, 40, 60)]
    [InlineData("UP RIGHT TURN 270", 40, 20, 60)]
    public void It_keeps_its_volume_whatever_side_is_up(string words, double x, double y, double z)
    {
        var first = Interpreter.Run(Step);
        double before = Volume(MaterialSimulation.Run(first, StockBox.Automatic(first)!, 600).Result);
        var stock = StockBox.Automatic(Next($"STOCK FROM OP1 {words} ZERO LEFT FRONT"))!;
        Assert.Equal(StockShape.Part, stock.Shape);
        Assert.True((stock.Size - new Vec3(x, y, z)).Length < 1e-9, $"{stock.Size}");
        Assert.True(stock.Min.ApproximatelyEquals(new Vec3(0, 0, -z)));
        Assert.Equal(before, Volume(Grid(stock)), before * 0.004);
    }

    [Fact]
    public void A_wall_cut_before_is_as_exact_as_if_it_was_cut_here()
    {
        // The front is up: the step is at -12 and its floor is a wall now, and the pocket is a hole in the side.
        var map = Grid(StockBox.Automatic(Next("STOCK FROM OP1 UP FRONT ZERO LEFT FRONT"))!);
        Assert.Equal(-12, map.HeightAt(30, 15)!.Value, 0.0005); // the old Z-5
        Assert.Equal(0, map.HeightAt(30, 5)!.Value, 0.0005); // the old Z-15
        Assert.False(map.SolidAt((int)(30 / map.Cell), (int)(18 / map.Cell), -25)); // in the pocket, Y25 Z-2
        Assert.True(map.SolidAt((int)(30 / map.Cell), (int)(18 / map.Cell), -15));
        Assert.Equal(0, map.CutBy((int)(30 / map.Cell), (int)(15 / map.Cell)));
    }

    [Fact]
    public void In_the_same_clamping_two_programs_give_what_one_gives()
    {
        const string more = "G0 X50 Y30\nZ2\nG1 Z-8 F300\nX20\nG0 Z5";
        var both = Interpreter.Run(Step.Replace("G0 Z50\nM30", $"G0 Z50\nT2 M6\n{more}\nG0 Z50\nM30").Replace("(CUTSIGHT T1", "(CUTSIGHT T2 D6 FL20 SO40)\n(CUTSIGHT T1"));
        var one = MaterialSimulation.Run(both, StockBox.Automatic(both)!, 600);
        var second = Next("STOCK FROM OP1", more);
        var two = MaterialSimulation.Run(second, StockBox.Automatic(second)!, 600);
        Assert.Equal((one.Result.Nx, one.Result.Ny), (two.Result.Nx, two.Result.Ny));
        for (int j = 0; j < one.Result.Ny; j++)
        {
            for (int i = 0; i < one.Result.Nx; i++)
                Assert.Equal(one.Result[i, j], two.Result[i, j], 1e-5f);
        }
        Assert.Equal(one.Collisions.Count(c => c.Tool == 2), two.Collisions.Count);
    }

    [Theory]
    [InlineData(0)] // where the first program has cut, a rapid is clear
    [InlineData(1)]
    public void Only_what_is_still_there_is_run_into(int inside)
    {
        // The front is up: at the old Z-5 (Y15) the part ends at Z-12.
        var second = Next("STOCK FROM OP1 UP FRONT ZERO LEFT FRONT", inside == 1 ? "G0 X30 Y15\nZ-12.5\nZ5" : "G0 X30 Y15\nZ-11.9\nZ5");
        var run = MaterialSimulation.Run(second, StockBox.Automatic(second)!);
        Assert.Equal(inside, run.Collisions.Count);
        if (inside == 1)
            Assert.Equal(0.5, run.Collisions[0].Depth, 0.002);
    }

    [Fact]
    public void The_third_clamping_has_the_cuts_of_the_first_two()
    {
        string second = "O2\n(CUTSIGHT STOCK FROM OP1 UP BOTTOM ZERO LEFT FRONT)\n(CUTSIGHT T2 D6 FL20 SO40)\nG21 G90 G17\nT2 M6\nS4000 M3\nG0 X10 Y30\nZ2\nG1 Z-25 F200\nG0 Z50\nM30";
        var third = Next("STOCK FROM OP2 UP BOTTOM ZERO LEFT FRONT", "", ("OP1", Step), ("OP2", second));
        Assert.DoesNotContain(third.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
        var map = Grid(StockBox.Automatic(third)!);
        Assert.Equal(new Vec3(60, 40, 20), map.Stock.Size);
        Assert.Equal(-10, map.HeightAt(30, 5)!.Value, 0.0005); // the step, back where it was
        Assert.Equal(-5, map.HeightAt(30, 25)!.Value, 0.0005);
        // The hole of the second one, from below: turned over from side to side, X10 is X50 again.
        Assert.False(map.SolidAt((int)(50 / map.Cell), (int)(30 / map.Cell), -10));
        Assert.True(map.SolidAt((int)(10 / map.Cell), (int)(30 / map.Cell), -10));
    }

    [Fact]
    public void The_zero_is_on_what_is_left_and_not_on_the_first_stock()
    {
        // The whole top is taken down by 4 mm, and the front side by 5.
        string first = "O1\n(CUTSIGHT STOCK X0 Y0 Z-20 X60 Y40 Z0)\n(CUTSIGHT T1 D50 FL30 SO50)\nG21 G90\nT1 M6\nG0 X-30 Y20\nG1 Z-4 F500\nX90\nG0 Z5\nX-30 Y-20\nG1 Z-25\nX90\nG0 Z50\nM30";
        var stock = StockBox.Automatic(Next("STOCK FROM OP1 UP TOP ZERO LEFT FRONT", "", ("OP1", first)))!;
        Assert.True(stock.Size.ApproximatelyEquals(new Vec3(60, 35, 16), 1e-3), $"{stock.Size}");
        Assert.True(stock.Max.ApproximatelyEquals(new Vec3(60, 35, 0), 1e-3));
    }

    [Theory]
    [InlineData("D40 Z-60 Z0", "UP FRONT", 40, 60, 40)]
    [InlineData("D40 Z-60 Z0", "UP LEFT", 60, 40, 40)]
    [InlineData("D40 X0 X60 B10", "UP LEFT", 40, 40, 60)]
    [InlineData("D40 X0 X60 B10", "UP TOP TURN 90", 40, 60, 40)]
    public void A_round_bar_can_lie_any_way(string bar, string words, double x, double y, double z)
    {
        string first = $"O1\n(CUTSIGHT STOCK {bar})\n(CUTSIGHT T1 D10)\nG21 G90\nT1 M6\nG0 X-200 Y-200 Z50\nM30";
        var stock = StockBox.Automatic(Next($"STOCK FROM OP1 {words} ZERO LEFT FRONT", "", ("OP1", first)))!;
        Assert.True(stock.Size.ApproximatelyEquals(new Vec3(x, y, z), 0.01), $"{stock.Size}");
        double inside = bar.Contains('B') ? 5 : 0, exact = Math.PI * (20 * 20 - inside * inside) * 60;
        Assert.Equal(exact, Volume(Grid(stock)), exact * 0.003);
    }

    [Fact]
    public void A_model_as_the_first_stock_is_turned_too()
    {
        // A wedge: 40 long, 20 deep, 30 high at its left and nothing at its right.
        Vec3 a = new(0, 0, 0), b = new(40, 0, 0), c = new(0, 0, 30), up = new(0, 20, 0);
        var mesh = new StlMesh([(a, b, c), (a + up, c + up, b + up), (a, a + up, b), (b, a + up, b + up), (a, c, a + up), (a + up, c, c + up), (b, b + up, c), (c, b + up, c + up)]);
        var path = Interpreter.Run("O1\n(T1 D10)\nG21 G90\nT1 M6\nG0 X-200 Y-200 Z50\nM30");
        var program = new EarlierProgram("OP1.nc", path, StockBox.FromMesh(mesh), false);
        foreach (string words in new[] { "UP TOP", "UP BOTTOM", "UP FRONT", "UP LEFT TURN 90" })
        {
            var stock = program.Placed(PartPlace.Read($"FROM OP1 {words} ZERO LEFT FRONT", 1)!)!;
            Assert.Equal(12000, Volume(Grid(stock)), 60.0);
        }
    }

    [Fact]
    public void Without_the_program_before_there_is_no_stock_and_an_error()
    {
        foreach (var (path, why) in new[]
        {
            (Next("STOCK FROM OP7 UP BACK"), "there is no program \"OP7\""),
            (Next("STOCK FROM OP1 UP BACK", "", ("OP1", "O1\n(CUTSIGHT STOCK X0 Y0 Z-20 X60 Y40 Z0)\nG21 G90\nT1 M6\nG0 X0 Y0 Z5\nG2 X10 Y0 I50 J3 F100\nM30")), "has an error in line 6"),
            (Next("STOCK FROM OP1 UP BACK", "", ("OP1", "O1\n(CUTSIGHT STOCK FROM OP0)\nG21\nT1 M6\nG1 X10 F100\nM30")), "has an error in line 2"),
            (Interpreter.Run("(CUTSIGHT STOCK FROM OP1)\nG21\nG1 X10 F100"), "no other program can be looked for here"),
        })
        {
            var error = Assert.Single(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Contains(why, error.Message);
            Assert.True(path.Settings!.StockIsMissing);
            Assert.Null(StockBox.Automatic(path));
        }
    }

    [Fact]
    public void A_comment_that_cannot_be_read_gives_no_full_block_either()
    {
        var path = Next("STOCK FROM OP1 UP BACK TURN 45", "G0 X0 Y0\nG1 Z-5 F100\nX20");
        Assert.Contains(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("TURN 90"));
        Assert.Null(StockBox.Automatic(path));
    }

    [Fact]
    public void What_is_only_assumed_is_said()
    {
        string none = Step.Replace("(CUTSIGHT STOCK X0 Y0 Z-20 X60 Y40 Z0)\n", "").Replace("(CUTSIGHT T1 D10 FL30 SO50)\n", "");
        var messages = Next("STOCK FROM OP1 UP BACK", "", ("OP1", none)).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning).Select(d => d.Message).ToList();
        Assert.Contains(messages, m => m.Contains("ZERO LEFT FRONT"));
        Assert.Contains(messages, m => m.Contains("only estimated"));
        Assert.Contains(messages, m => m.Contains("T1 and its size is not known"));
        Assert.DoesNotContain(Next("STOCK FROM OP1 UP BACK ZERO LEFT FRONT").Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
    }

    [Fact]
    public void Pieces_that_came_apart_are_told()
    {
        string apart = "O1\n(CUTSIGHT STOCK X0 Y0 Z-20 X60 Y40 Z0)\n(CUTSIGHT T1 D10)\nG21 G90\nT1 M6\nG0 X30 Y-10\nG1 Z-20 F500\nY50\nG0 Z50\nM30";
        Assert.Contains(Next("STOCK FROM OP1 UP TOP ZERO LEFT FRONT", "", ("OP1", apart)).Diagnostics, d => d.Message.Contains("leaves 2 pieces"));
    }

    [Fact]
    public void The_same_part_is_the_same_stock()
    {
        var program = Source("OP1", ("OP1", Step))!;
        var place = PartPlace.Read("FROM OP1 UP BACK", 1)!;
        Assert.Same(program.Placed(place), program.Placed(PartPlace.Read("FROM OP1 UP BACK", 1)!));
        Assert.Equal(program.Placed(place), Source("OP1", ("OP1", Step))!.Placed(place));
        Assert.NotEqual(program.Placed(place), Source("OP1", ("OP1", Step.Replace("Z-5", "Z-6")))!.Placed(place));
    }

    [Fact]
    public void A_wire_or_lathe_program_does_not_start_from_it()
    {
        var lathe = Interpreter.Run("(CUTSIGHT STOCK FROM OP1)\nG21\nG0 X50 Z2\nG1 Z-10 F0.2", Options(("OP1", Step)) with { Dialect = Dialect.FanucLathe });
        Assert.Contains(lathe.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("only a milling program"));
    }
}

/// <summary>The comment that names the program before, in the tools that change a program.</summary>
public class EarlierPartCommentTests
{
    [Fact]
    public void A_side_that_is_clicked_comes_up()
    {
        foreach (var up in Enum.GetValues<PartFace>())
        {
            foreach (int turn in new[] { 0, 90, 180, 270 })
            {
                var place = new PartPlace("OP1", up, turn, ZeroPoint.Usual);
                Assert.Same(place, place.WithUp(new Vec3(0, 0, 1)));
                foreach (var way in new[] { new Vec3(1, 0, 0), new Vec3(-1, 0, 0), new Vec3(0, 1, 0), new Vec3(0, -1, 0), new Vec3(0, 0, -1) })
                {
                    var now = place.WithUp(way);
                    // What looked that way before looks up now.
                    var there = now.Rotation.ApplyLinear(place.Rotation.Inverse().ApplyLinear(way));
                    Assert.Equal(1, there.Z, 9);
                    Assert.Equal((0, place.Zero), (now.Turn, now.Zero));
                }
            }
        }
        Assert.Equal(PartFace.Back, new PartPlace("OP1").WithUp(new Vec3(0, 1, 0)).Up);
    }

    private const string Program = "O9\n(CUTSIGHT STOCK FROM PLATE X20 UP BACK ZERO LEFT FRONT X5)\n(CUTSIGHT T2 D6)\nG21 G90 G17\nT2 M6\nG0 X10 Y10\nZ5\nG1 Z-3 F200\nG0 Z50\nM30";

    private static string Line(ProgramEdit edit)
    {
        Assert.Null(edit.Refusal);
        return edit.Apply().Split('\n')[1];
    }

    [Fact]
    public void It_is_written_from_the_stock_and_read_back()
    {
        var program = new EarlierProgram("OP1.nc", Interpreter.Run("(CUTSIGHT STOCK X0 Y0 Z-20 X60 Y40 Z0)\nG21\nT1 M6"), new StockBox(new(0, 0, -20), new(60, 40, 0)), false);
        var stock = program.Placed(new PartPlace("OP1", PartFace.Left, 180, new(1, 0, -1), new(0, 0, 2)))!;
        Assert.Equal("STOCK FROM OP1 UP LEFT TURN 180 ZERO RIGHT BOTTOM Z2", SettingsComments.For(stock, inch: false)!.Value.Text);
        Assert.Null(SettingsComments.For(new PartPlace("OP (1)"), false));
    }

    [Fact]
    public void A_shift_of_the_program_moves_the_zero_on_the_part()
    {
        string line = Line(OriginShift.Run(Program.Replace("PLATE X20", "\"PLATE X20\""), new Vec3(10, 0, -2)));
        Assert.Equal("(CUTSIGHT STOCK FROM \"PLATE X20\" UP BACK ZERO LEFT FRONT X-5 Z2)", line);
        // The part and the path stay as they were to each other.
        var left = new Bounds3(new(0, 0, -20), new(60, 40, 0));
        var before = PartPlace.Read("FROM \"PLATE X20\" UP BACK ZERO LEFT FRONT X5", 1)!.From(left);
        Assert.Equal(before.T + new Vec3(10, 0, -2), PartPlace.Read(line["(CUTSIGHT STOCK ".Length..^1], 1)!.From(left).T);
    }

    [Fact]
    public void Other_units_change_its_shift_and_not_its_name() =>
        Assert.Equal("(CUTSIGHT STOCK FROM \"PLATE X20\" UP BACK ZERO LEFT FRONT X0.1969)", Line(UnitForm.ToInch(Program.Replace("PLATE X20", "\"PLATE X20\""))));

    [Fact]
    public void Mirrored_or_turned_it_stays_and_that_is_said()
    {
        string program = Program.Replace("PLATE X20", "PLATE");
        foreach (var edit in new[] { PathTransform.Mirror(program, true), PathTransform.Rotate(program, 90) })
        {
            Assert.Equal(program.Split('\n')[1], Line(edit));
            Assert.Contains(edit.Notes, n => n.Line == 1 && n.Text.English.Contains("part of the program before"));
        }
    }

    [Fact]
    public void It_is_explained_and_completed_only_for_mills()
    {
        var help = CutSight.Core.Help.HelpBook.In(CutSight.Core.Languages.Language.English);
        Assert.Contains(help.For(ToolUse.Milling), c => c.Examples[0].StartsWith("STOCK FROM"));
        Assert.DoesNotContain(help.For(ToolUse.Turning).Concat(help.For(ToolUse.Wire)), c => c.Examples[0].StartsWith("STOCK FROM"));
        Assert.StartsWith("What another program leaves", CodeCompletion.SettingAt("(CUTSIGHT STOCK FROM OP7 UP LEFT)", 12, help)!.Text);
        Assert.StartsWith("A block", CodeCompletion.SettingAt("(CUTSIGHT STOCK X0 Y0 Z-5 X10 Y10 Z0)", 12, help)!.Text);
    }
}
