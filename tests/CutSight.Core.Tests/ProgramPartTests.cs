using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;

namespace CutSight.Core.Tests;

/// <summary>The finished parts of two programs compared.</summary>
public class ProgramPartTests
{
    private static readonly StockBox Stock = new(new Vec3(0, 0, -20), new Vec3(60, 40, 0));

    private static Heightmap Part(string program, int cells = 300)
    {
        var tp = Interpreter.Run(program);
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return MaterialSimulation.RunAll(tp, Stock, cells).Result;
    }

    private static ComparisonSummary Compare(string one, string other, double tolerance = 0.02) =>
        new ProgramPart(Part(other)).Compare(Part(one), tolerance);

    private const string Head = "G21 G90 G17\nT1 M6 (D12 END MILL)\nG0 X-10 Y-10 Z5\n";

    // A step round a boss at a depth, with the tool's path at an offset from X10 Y10 – X50 Y30.
    private static string Boss(string depth, double offset = 6, bool reversed = false)
    {
        string x0 = (10 - offset).ToString(System.Globalization.CultureInfo.InvariantCulture), x1 = (50 + offset).ToString(System.Globalization.CultureInfo.InvariantCulture);
        string y0 = (10 - offset).ToString(System.Globalization.CultureInfo.InvariantCulture), y1 = (30 + offset).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return reversed
            ? $"{Head}G0 X{x1} Y-10\nZ-{depth}\nG1 Y{y1} F500\nX{x0}\nY{y0}\nX70\nG0 Z5\nM30\n"
            : $"{Head}G0 X{x0} Y-10\nZ-{depth}\nG1 Y{y1} F500\nX{x1}\nY{y0}\nX-10\nG0 Z5\nM30\n";
    }

    [Fact]
    public void The_same_program_is_all_the_same()
    {
        var s = Compare(Boss("5"), Boss("5"));
        Assert.Equal(s.Cells, s.InTolerance);
        Assert.Equal(300 * 200, s.Cells);
        Assert.Null(s.GougeAt);
        Assert.Null(s.LeftAt);
    }

    [Fact]
    public void A_step_cut_in_two_passes_is_the_same_part()
    {
        string twice = Boss("5").Replace("G0 Z5\nM30", "G0 Z5\nG0 X-10 Y-10\nG0 X4\nZ-5\nG1 Y36 F500\nX56\nY4\nX-10\nG0 Z5\nM30");
        var s = Compare(Boss("5"), twice);
        Assert.Equal(s.Cells, s.InTolerance);
    }

    [Fact]
    public void A_deeper_step_is_cut_too_deep_and_the_other_way_round_material_is_left()
    {
        var deeper = Compare(Boss("5.3"), Boss("5"));
        Assert.Equal(0.3, deeper.DeepestGouge, 3);
        Assert.True(deeper.Gouged > 10_000);
        Assert.Equal(0, deeper.Left);
        Assert.NotNull(deeper.GougeAt);

        var higher = Compare(Boss("5"), Boss("5.3"));
        Assert.Equal(0.3, higher.MostLeft, 3);
        Assert.Equal(deeper.Gouged, higher.Left);
        Assert.Equal(0, higher.Gouged);
    }

    [Fact]
    public void A_wall_less_than_a_cell_away_is_the_same_and_one_further_off_is_not()
    {
        // Cells of 0.2 mm.
        var near = Compare(Boss("5"), Boss("5", offset: 6.11));
        Assert.Equal(near.Cells, near.InTolerance);

        var far = Compare(Boss("5"), Boss("5", offset: 6.5)); // the other leaves 0.5 mm more on the boss
        Assert.True(far.Gouged > 500);
        Assert.Equal(5, far.DeepestGouge, 3);
        Assert.Equal(0, far.Left);
    }

    [Fact]
    public void A_narrow_groove_only_one_program_cuts_is_found()
    {
        string groove = "G21 G90 G17\nT1 M6 (D0.4 END MILL)\nG0 X-5 Y20.1 Z5\nZ-1\nG1 X65 F100\nG0 Z5\nM30\n";
        var s = Compare(groove, "G21 G90 G17\nT1 M6 (D0.4 END MILL)\nG0 X-5 Y20 Z5\nM30\n");
        Assert.Equal(1, s.DeepestGouge, 3);
        Assert.True(s.Gouged >= 300);
    }

    [Fact]
    public void A_hole_from_the_side_counts_under_the_surface()
    {
        const string head = "0 BEGIN PGM A MM\n1 TOOL CALL 1 Z S2000 F200\n2 ; T1 D6\n3 L Z+50 R0 FMAX M3\n";
        const string drilled = head + "4 PLANE SPATIAL SPA+0 SPB+90 SPC+0 TURN MB MAX FMAX\n5 L X+10 Y+20 R0 FMAX\n6 L Z+62 R0 FMAX\n7 L Z+40 F200\n8 L Z+80 R0 FMAX\n9 M30\n10 END PGM A MM\n";
        var plain = new Heightmap(Stock, 300);
        var tp = Interpreter.Run(drilled);
        var map = MaterialSimulation.RunAll(tp, Stock, 300).Result;
        Assert.True(map.HasLayers);

        var s = new ProgramPart(plain).Compare(map, 0.02);
        Assert.True(s.Gouged > 1000);
        Assert.Equal(0, s.Left);
        var back = new ProgramPart(map).Compare(plain, 0.02);
        Assert.Equal(s.Gouged, back.Left);
        Assert.Equal(s.DeepestGouge, back.MostLeft, 4);
        var same = new ProgramPart(map).Compare(map.Clone(), 0.02);
        Assert.Equal(same.Cells, same.InTolerance);
    }

    [Fact]
    public void A_piece_taken_out_of_one_counts_as_missing()
    {
        const string slot = "G21 G90 G17\nT1 M6 (D2 END MILL)\nG0 X20 Y10 Z5\nG1 Z-20.5 F100\nX40\nY30\nX20\nY10\nG0 Z5\nM30\n";
        var one = Part(slot);
        var other = Part(slot);
        var (i, j) = one.CellAt(30, 20)!.Value;
        Assert.True(one.RemovePiece(i, j) > 0);
        var s = new ProgramPart(other).Compare(one, 0.02);
        Assert.Equal(20, s.DeepestGouge, 3);
        Assert.Equal(18.0 * 18, s.Gouged * one.Cell * one.Cell, 1.0 * 18 * 2);

        Assert.True(other.RemovePiece(i, j) > 0);
        s = new ProgramPart(other).Compare(one, 0.02);
        Assert.Equal(0, s.Gouged);
    }

    [Fact]
    public void Another_grid_is_refused() =>
        Assert.Throws<ArgumentException>(() => new ProgramPart(new Heightmap(Stock, 200)).Compare(new Heightmap(Stock, 300), 0.02));
}
