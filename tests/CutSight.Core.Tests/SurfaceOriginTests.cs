using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>A click on the cut stock: which move made that surface.</summary>
public class SurfaceOriginTests
{
    private static readonly StockBox Block = new(new Vec3(0, 0, -20), new Vec3(100, 100, 0));

    private static readonly string[] Pocket =
    [
        "(T1 D20 FLAT)", "(T2 D6 FLAT)",
        "T1 M6", "G0 X50. Y50. Z5.", "G1 Z-10. F200", // 2..4: down, a floor at Z-10 round X50 Y50
        "X70.",                                       // 5: the slot to X70, walls at Y40 and Y60
        "G0 Z5.",
        "T2 M6", "G0 X20. Y20.", "G1 Z-5. F200", "Y80.", "G0 Z5.", // 10: another slot, X17..X23, floor at Z-5
        "T2 M6", "G0 X50. Y50.", "G1 Z-12. F200", "G0 Z5.",        // 14: a deeper hole in the first floor
    ];

    private static (int Line, SurfaceOrigin Origin)? At(string[] program, Vec3 target, Vec3 direction, StockBox? stock = null, Heightmap? shown = null)
    {
        var tp = Interpreter.Run(string.Join("\n", program));
        var run = MaterialSimulation.Run(tp, stock ?? Block, 200);
        shown ??= run.Result;
        var hit = shown.Raycast(target - direction * 100, direction)!.Value;
        Assert.Equal(target.X, hit.Point.X, 0.8);
        Assert.Equal(target.Z, hit.Point.Z, 0.8);
        return SurfaceOrigin.Find(run, shown, hit, direction) is { } origin ? (tp.Moves[origin.MoveIndex].Line, origin) : null;
    }

    private static readonly Vec3 Down = new(0, 0, -1);

    [Fact]
    public void A_floor_is_of_the_move_that_cut_it_last_deeper()
    {
        Assert.Equal(5, At(Pocket, new(72, 50.3, -10), Down)!.Value.Line);
        Assert.Equal(4, At(Pocket, new(44, 50.3, -10), Down)!.Value.Line);
        Assert.Equal(10, At(Pocket, new(20, 60.3, -5), Down)!.Value.Line);
        Assert.Equal(14, At(Pocket, new(50.3, 50.3, -12), Down)!.Value.Line);
    }

    [Fact]
    public void A_wall_is_of_the_move_that_cut_beside_it()
    {
        // The wall at Y60, seen from inside the slot.
        var direction = new Vec3(0, 0.6, -0.8);
        Assert.Equal(5, At(Pocket, new(65.3, 60, -5), direction)!.Value.Line);
    }

    [Fact]
    public void The_blank_is_of_no_move()
    {
        Assert.Null(At(Pocket, new(90.3, 90.3, 0), Down));
        Assert.Null(At(Pocket, new(100, 50.3, -8), new Vec3(-1, 0, 0)));
    }

    [Fact]
    public void The_place_along_the_move_is_where_the_tool_got_there()
    {
        // The slot from Y20 to Y80 with a radius of 3: at Y50 the front of the tool is there after 27 of 60.
        var origin = At(Pocket, new(20, 50.2, -5), Down)!.Value.Origin;
        Assert.Equal(27.0 / 60, origin.Fraction, 0.03);
    }

    [Fact]
    public void A_finishing_pass_takes_the_wall_over_from_the_roughing()
    {
        string[] program =
        [
            "(T1 D10 FLAT)", "T1 M6", "G0 X-10. Y14.5 Z-10.",
            "G1 X110. F500", // 3: leaves 0.5 at the wall Y20
            "G0 Z5.", "X-10. Y15.", "Z-10.",
            "G1 X110.",      // 7
        ];
        Assert.Equal(7, At(program, new(50.3, 20, -5), new Vec3(0, 0.6, -0.8))!.Value.Line);
        Assert.Equal(3, At(program, new(50.3, 15.3, -10), Down)!.Value.Line); // the floor was there already
    }

    [Fact]
    public void Many_moves_with_saved_states_give_the_same_line()
    {
        var program = new List<string> { "(T1 D6 FLAT)", "T1 M6", "G0 X5. Y5. Z5." };
        for (int k = 0; k < 150; k++)
            program.AddRange([$"G0 X{5 + k % 15 * 6}. Y{5 + k / 15 * 9}.", $"G1 Z-{1 + k % 7}. F200", "G0 Z5."]);
        for (int k = 7; k < 150; k += 13)
            Assert.Equal(3 + 3 * k + 1, At([.. program], new(5.2 + k % 15 * 6, 5.3 + k / 15 * 9, -(1 + k % 7)), Down)!.Value.Line);
    }

    [Fact]
    public void In_a_simulation_the_stock_so_far_is_asked()
    {
        // Before the deeper hole is made, the floor there is still of the first plunge.
        var tp = Interpreter.Run(string.Join("\n", Pocket));
        var simulation = new MaterialSimulation(tp, Block, 200);
        simulation.AdvanceTo(tp.Moves.First(m => m.Line == 10).Index, 1);
        Assert.Equal(4, At(Pocket, new(50.3, 50.3, -10), Down, shown: simulation.Current)!.Value.Line);
    }

    [Fact]
    public void The_wall_a_wire_leaves_is_of_its_contour_also_with_the_piece_out()
    {
        var tp = Interpreter.Run(string.Join("\n",
            "G92 X0 Y0", "G90", "G1 X-10. Y0 F5", "Y10.", "X10.", "Y-10.", "X-10.", "Y0", "M02"),
            new InterpreterOptions { Dialect = Dialect.FanucWireEdm });
        var run = MaterialSimulation.Run(tp, new StockBox(new Vec3(-20, -20, -20), new Vec3(20, 20, 0)), 200);
        var open = run.Result.Clone();
        Assert.True(open.RemovePiece(open.CellAt(0, 3)!.Value.I, open.CellAt(0, 3)!.Value.J) > 0);
        var direction = new Vec3(0.8, 0, -0.6);
        var hit = open.Raycast(new Vec3(10, 3, -10) - direction * 12, direction)!.Value;
        Assert.True(hit.OnSide);
        Assert.Equal(5, tp.Moves[SurfaceOrigin.Find(run, open, hit, direction)!.MoveIndex].Line);
    }
}
