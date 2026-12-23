using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Settings written in the program in CUTSIGHT comments: stock, tools, work offsets, wire, control.</summary>
public class ProgramSettingsTests
{
    private const string Cut = "\nG90 G17\nT1 M6\nG0 X0 Y0 Z50 S1000 M3\nG1 Z-2 F100\nX40\nG0 Z50\nM30";

    private static Diagnostic Refused(Toolpath toolpath) =>
        Assert.Single(toolpath.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("is not read"));

    [Theory]
    [InlineData("(CUTSIGHT STOCK X-50 Y-40 Z-20 X50 Y40 Z0)", "G21", 1)]
    [InlineData("( cutsight: stock Z0 X50. Y40. Z-20 X-50. Y-40. )", "G21", 1)]
    [InlineData("(CUTSIGHT STOCK X-2 Y-1.5 Z-1 X2 Y1.5 Z0)", "G20", 25.4)]
    public void A_block_from_two_corners_in_the_units_of_the_program(string comment, string units, double scale)
    {
        var tp = Interpreter.Run(comment + "\n" + units + Cut);
        var stock = StockBox.Automatic(tp);
        var max = scale == 1 ? new Vec3(50, 40, 0) : new Vec3(2, 1.5, 0) * scale;
        Assert.Equal(StockShape.Box, stock!.Shape);
        Assert.Equal(0, (stock.Max - max).Length, 6);
        Assert.Equal(-max.X, stock.Min.X, 6);
        Assert.Contains(tp.Diagnostics, d => d is { Line: 0, Kind: DiagnosticKind.Assumption, Severity: DiagnosticSeverity.Info } && d.Message.Contains("stock"));
    }

    [Theory]
    [InlineData("STOCK D60 L40", 0, 0, -40, 0)]
    [InlineData("STOCK D60 L40 Z1 X10 Y-5", 10, -5, -39, 1)]
    [InlineData("STOCK D60 Z2 Z-30", 0, 0, -30, 2)]
    public void A_round_bar(string text, double x, double y, double bottom, double top)
    {
        var stock = Interpreter.Run($"G21 ; CUTSIGHT {text}" + Cut).Settings!.Stock!;
        Assert.Equal(StockShape.Cylinder, stock.Shape);
        Assert.Equal((60, x, y, bottom, top), (stock.Diameter, stock.CentreX, stock.CentreY, stock.Min.Z, stock.Max.Z));
    }

    [Fact]
    public void In_Klartext_it_wins_over_the_blank_of_the_program()
    {
        var tp = Interpreter.Run("0 BEGIN PGM A MM\n1 BLK FORM 0.1 Z X+0 Y+0 Z-20\n2 BLK FORM 0.2 X+100 Y+80 Z+0\n3 ; CUTSIGHT STOCK X-5 Y-5 Z-30 X105 Y85 Z1\n"
            + "4 * - CUTSIGHT T1 D12 BALL\n5 TOOL CALL 1 Z S1000 F200\n6 L X+10 Y+10 R0 FMAX M3\n7 L Z-2 F100\n8 L X+50\n9 END PGM A MM");
        Assert.Equal(new Vec3(-5, -5, -30), StockBox.Automatic(tp)!.Min);
        Assert.Equal((ToolShape.Ball, 12.0), (tp.Tools[1].Shape, tp.Tools[1].Diameter));
        Assert.Contains(tp.Diagnostics, d => d.Message.StartsWith("Blank") && d.Message.Contains("CUTSIGHT comment is used"));
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
    }

    [Fact]
    public void Tools_and_work_offsets_win_over_the_viewers()
    {
        var tp = Interpreter.Run("(CUTSIGHT T1 D10 R1 FL30 SO45)\n(CUTSIGHT G55 X100 Z-5)\n(CUTSIGHT G54.1 P2 Y30)\nG21 G90\nT1 M6 (T1 D6)\nG0 X0 Y0 Z10\nG55 X0 Y0 Z10\nG54.1 P2 X0 Y0 Z10",
            new InterpreterOptions
            {
                Tools = new Dictionary<int, ToolDefinition> { [1] = ToolDefinition.Default(1, 20), [2] = ToolDefinition.Default(2, 8) },
                WorkOffsets = new Dictionary<int, Vec3> { [55] = new(1, 2, 3) },
            });
        Assert.Equal((ToolShape.Bull, 10.0, 1.0, 30.0, 45.0), (tp.Tools[1].Shape, tp.Tools[1].Diameter, tp.Tools[1].CornerRadius, tp.Tools[1].FluteLength, tp.Tools[1].StickOut));
        Assert.Equal(8, tp.Tools[2].Diameter);
        Assert.Contains(tp.Moves, m => m.Line == 6 && m.End == new Vec3(100, 0, 5));
        Assert.Contains(tp.Moves, m => m.Line == 7 && m.End == new Vec3(0, 30, 10));
    }

    [Fact]
    public void The_control_and_the_wire()
    {
        const string program = "G92 X0 Y0\nH1=0.15\nT91\nG41 H1 G01 X10 Y0\nY20\nX0\nM02";
        var tp = Interpreter.Run("(CUTSIGHT CONTROL Sodick)\n(CUTSIGHT WIRE D0.2 G0.03 H45)\n" + program);
        Assert.True(tp.IsWireEdm);
        Assert.Equal((0.0, 45.0), (tp.Wire!.TableToProgram, tp.Wire.TableToNext));
        Assert.All(tp.Tools.Values, t => Assert.Equal((0.2, 0.03), (t.Diameter, t.WireGap)));
        Assert.Equal((0.0, 45.0), (StockBox.Automatic(tp)!.Min.Z, StockBox.Automatic(tp)!.Max.Z));

        // The program's own heights hold.
        Assert.Equal(30, Interpreter.Run("(CUTSIGHT CONTROL sodick wire)\n(CUTSIGHT WIRE H45)\nTP0 TN30\n" + program).Wire!.Thickness);
        Assert.True(Interpreter.Run("(CUTSIGHT CONTROL philips 432)\nN1 G0 X0").Dialect.PhilipsCycles);
    }

    [Theory]
    [InlineData("STOCK X0 Y0 Z0", "two corners")]
    [InlineData("STOCK X0 Y0 Z0 X10 Y10 Z0", "two corners")]
    [InlineData("STOCK D50", "two corners")]
    [InlineData("STOCK X0 Y0 Z-5 X10 Y10 Z0 STEEL", "letters with numbers")]
    [InlineData("STOK X0", "starts with none")]
    [InlineData("T1 BALL", "diameter")]
    [InlineData("G55", "X, Y and Z once")]
    [InlineData("G54.1 X5", "X, Y and Z once")]
    [InlineData("WIRE D0", "the wire takes")]
    [InlineData("CONTROL Siemens", "the controls are")]
    [InlineData("", "starts with none")]
    public void What_cannot_be_read_is_named(string text, string why)
    {
        var tp = Interpreter.Run($"G21\n(CUTSIGHT {text})" + Cut);
        var message = Refused(tp);
        Assert.Equal(1, message.Line);
        Assert.Contains(why, message.Message);
        Assert.Null(tp.Settings!.Stock);
    }

    [Fact]
    public void Other_comments_are_never_read_as_settings()
    {
        var tp = Interpreter.Run("(STOCK X0 Y0 Z-20 X100 Y80 Z0)\n(MADE FOR CUTSIGHT STOCK X0 Y0 Z-20 X100 Y80 Z0)\nG21" + Cut);
        Assert.Null(tp.Settings);
        // A setting is not read as a tool comment of the tool before it.
        Assert.False(Interpreter.Run("G21 G90\nT1 M6\n(CUTSIGHT STOCK D60 L40)\nG0 X0 Y0 Z50\nG1 Z-2 F100\nX40").Tools.ContainsKey(1));
    }

    [Fact]
    public void Above_the_first_line_of_a_Klartext_program()
    {
        var tp = Interpreter.Run("; CUTSIGHT STOCK X-1 Y-1 Z-1 X1 Y1 Z0\n0 BEGIN PGM A INCH\n1 TOOL CALL 1 Z S1000 F20\n2 L X+1 Y+0 R0 FMAX\n3 END PGM A INCH");
        Assert.True(tp.Dialect.HeidenhainCycles && tp.InchUnits);
        Assert.Equal(50.8, tp.Settings!.Stock!.Size.X, 6);
    }

    [Fact]
    public void Given_twice_the_last_one_counts()
    {
        var tp = Interpreter.Run("(CUTSIGHT T1 D10)\n(CUTSIGHT T1 D12)" + Cut);
        Assert.Equal(12, tp.Tools[1].Diameter);
        Assert.Contains(tp.Diagnostics, d => d.Line == 1 && d.Message.Contains("more than once"));
    }

    [Fact]
    public void The_comment_for_a_stock_reads_back_the_same()
    {
        foreach (var stock in new[] { new StockBox(new(-1.5, 0, -20), new(100, 80.25, 0.5)), StockBox.Cylinder(12.5, -3, 60, -40, 1) })
        {
            Assert.Equal(stock, Interpreter.Run(ProgramSettings.StockComment(stock, Dialect.Fanuc, inch: false) + "\nG21" + Cut).Settings!.Stock);
            string klartext = ProgramSettings.StockComment(stock, Dialect.HeidenhainIso, inch: false)!;
            Assert.StartsWith("; CUTSIGHT", klartext);
            Assert.Equal(stock, Interpreter.Run($"0 BEGIN PGM A MM\n1 {klartext}\n2 L X+1 F100\n3 END PGM A MM").Settings!.Stock);
        }
    }
}
