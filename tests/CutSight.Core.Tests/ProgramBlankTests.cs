using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>The blank written in the program (BLK FORM, G30 / G31, G99) is the stock when none is set by hand.</summary>
public class ProgramBlankTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    private static Toolpath Philips(params string[] lines) =>
        Interpreter.Run(string.Join("\n", lines), new InterpreterOptions { Dialect = Dialect.Philips432 });

    private static void Is(StockBox? stock, Vec3 min, Vec3 max)
    {
        Assert.NotNull(stock);
        Assert.Equal(0, (stock.Min - min).Length, 6);
        Assert.Equal(0, (stock.Max - max).Length, 6);
    }

    private static string[] Klartext(string min, string max, string units = "MM") =>
    [
        $"0 BEGIN PGM T {units}", "1 BLK FORM 0.1 Z " + min, "2 BLK FORM 0.2 " + max,
        "3 TOOL CALL 1 Z S2000 F400", "4 L Z+50 R0 FMAX M3",
        "5 L X-12 Y+20 R0 FMAX", "6 L Z-5 R0 FMAX", "7 L X+60 R0 F400", "8 L Z+50 R0 FMAX M30", $"9 END PGM T {units}",
    ];

    [Fact]
    public void Klartext_blank_is_the_stock_and_a_rapid_beside_it_is_no_collision()
    {
        var tp = Run(Klartext("X+0 Y+0 Z-25", "X+90 Y+40 Z+0"));
        var stock = StockBox.Automatic(tp);
        Is(stock, new Vec3(0, 0, -25), new Vec3(90, 40, 0));
        Assert.Empty(MaterialSimulation.RunAll(tp, stock!, 400).Collisions);
        // Around the cuts the stock would reach past X-12, where the tool goes down at rapid.
        Assert.Contains(MaterialSimulation.RunAll(tp, StockBox.Auto(tp)!, 400).Collisions, c => c.Kind == CollisionKind.Rapid);
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("90 × 40 × 25 mm") && d.Message.Contains("takes it over"));
    }

    [Fact]
    public void A_rapid_into_the_programs_blank_is_still_found()
    {
        var lines = Klartext("X+0 Y+0 Z-25", "X+90 Y+40 Z+0");
        lines[5] = "5 L X+12 Y+20 R0 FMAX";
        var tp = Run(lines);
        Assert.Contains(MaterialSimulation.RunAll(tp, StockBox.Automatic(tp)!, 400).Collisions, c => c.Kind == CollisionKind.Rapid && c.Line == 6);
    }

    [Fact]
    public void The_maximum_point_may_be_incremental()
    {
        Is(StockBox.Automatic(Run(Klartext("X-10 Y-5 Z-25", "IX+100 IY+50 Z+1"))), new Vec3(-10, -5, -25), new Vec3(90, 45, 1));
        Is(StockBox.Automatic(Run("%T G71 *", "N10 G30 G17 X-10 Y-5 Z-25*", "N20 G31 G91 X+100 Y+50 Z+25*", "N30 T1 G17 S2000*",
            "N40 G00 G40 G90 Z+50 M3*", "N50 X-20 Y+20*", "N60 G01 Z-5 F400*", "N70 X+60*", "N80 G00 Z+50 M2*", "N99999999 %T G71 *")),
            new Vec3(-10, -5, -25), new Vec3(90, 45, 0));
    }

    [Fact]
    public void An_inch_program_has_its_blank_in_inches()
    {
        var lines = Klartext("X-1 Y+0 Z-1", "X+3 Y+2 Z+0", "INCH");
        lines[5] = "5 L X-2 Y+1 R0 FMAX";
        lines[6] = "6 L Z-0.2 R0 FMAX";
        lines[7] = "7 L X+2 R0 F20";
        var tp = Run(lines);
        Is(StockBox.Automatic(tp), new Vec3(-25.4, 0, -25.4), new Vec3(76.2, 50.8, 0));
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("101.6 × 50.8 × 25.4 mm"));
    }

    [Theory]
    [InlineData("X+0 Y+0 Z-25", "X+Q1 Y+40 Z+0")] // not a plain number
    [InlineData("X+0 Y+0 Z-25", "X+90 Y+40")] // a coordinate missing
    [InlineData("X+0 Y+0 Z+0", "X+90 Y+40 Z+0")] // no thickness
    [InlineData("X+500 Y+500 Z-25", "X+590 Y+540 Z+0")] // nowhere near the cuts
    public void A_blank_that_cannot_be_the_stock_leaves_the_estimate(string min, string max)
    {
        var tp = Run(Klartext(min, max));
        Assert.Null(StockBox.FromProgram(tp));
        Assert.Equal(StockBox.Auto(tp), StockBox.Automatic(tp));
        Assert.DoesNotContain(tp.Diagnostics, d => d.Message.Contains("takes it over"));
    }

    [Fact]
    public void A_blank_far_larger_than_the_cuts_is_cut_down_to_them()
    {
        var tp = Run(Klartext("X-400 Y-300 Z-80", "X+400 Y+300 Z+0"));
        var auto = StockBox.Auto(tp)!;
        Is(StockBox.Automatic(tp), auto.Min, auto.Max);
        Is(StockBox.Automatic(tp, wholeBlank: true), new Vec3(-400, -300, -80), new Vec3(400, 300, 0));
        Assert.Contains(tp.Diagnostics, d => d.Message.Contains("800 × 600 × 80 mm") && d.Message.Contains("around the cuts"));

        // The edges, the bottom and the top of the blank still hold.
        tp = Run(Klartext("X+0 Y+0 Z-6", "X+800 Y+600 Z+1"));
        Is(StockBox.Automatic(tp), new Vec3(0, StockBox.Auto(tp)!.Min.Y, -6), new Vec3(StockBox.Auto(tp)!.Max.X, StockBox.Auto(tp)!.Max.Y, 1));
    }

    [Theory]
    [InlineData("X-400 Y+0 Z-25", "X+400 Y+40 Z+0")] // a long bar cut at one place
    [InlineData("X-100 Y-50 Z-25", "X+150 Y+100 Z+0")] // larger, but a plausible plate
    public void A_larger_blank_that_may_be_real_is_kept(string min, string max)
    {
        var tp = Run(Klartext(min, max));
        Assert.Null(StockBox.Fitted(tp));
        Assert.Equal(StockBox.FromProgram(tp), StockBox.Automatic(tp));
    }

    [Fact]
    public void Philips_G99_is_the_stock()
    {
        var tp = Philips("%PM100", "N100 G17 G71", "N1 G99 X-10 Y-5 Z-20 I100 J60 K20", "N2 T1 M6", "N3 S2000 M3 F400",
            "N4 G0 X-20 Y20 Z50", "N5 Z-4", "N6 G1 X70", "N7 G0 Z50", "N8 M30");
        var stock = StockBox.Automatic(tp);
        Is(stock, new Vec3(-10, -5, -20), new Vec3(90, 55, 0));
        Assert.Empty(MaterialSimulation.RunAll(tp, stock!, 400).Collisions);
    }

    [Fact]
    public void Philips_G99_is_turned_with_the_vertical_head()
    {
        // G18: the machine's Y is up, so the blank stands Y-20…0 and lies Z0…60 = the viewer's Y-60…0.
        var tp = Philips("%PM100", "N100 G18 G71", "N1 G99 X0 Y-20 Z0 I100 J20 K60", "N2 T1 M6", "N3 S2000 M3 F400",
            "N4 G0 X-20 Z30 Y50", "N5 Y-4", "N6 G1 X70", "N7 G0 Y50", "N8 M30");
        Is(StockBox.Automatic(tp), new Vec3(0, -60, -20), new Vec3(100, 0, 0));
    }

    [Fact]
    public void Without_a_blank_the_stock_is_estimated()
    {
        var tp = Run("G90 G21", "T1 M6", "G0 X0 Y0 Z5", "G1 Z-3 F200", "X40", "G0 Z5", "M30");
        Assert.Null(tp.Blank);
        Assert.Equal(StockBox.Auto(tp), StockBox.Automatic(tp));
    }
}
