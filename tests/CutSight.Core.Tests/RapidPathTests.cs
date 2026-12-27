using CutSight.Core.Analysis;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machines;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Rapids of machines whose axes run each at its own speed: the path has corners.</summary>
public class RapidPathTests
{
    private const string Tool = "(CUTSIGHT T1 D10 FL30 SO45)\nG21 G90\nT1 M6\nM3 S3000\nG43 H1 Z50\n";

    private static MachineProfile Mill(RapidShape? rapids, double? speed = 10_000, double? z = 10_000) => new() { Name = "Test", Rapids = rapids, Rapid = speed, RapidZ = z };

    private static Toolpath Run(string program, RapidShape? rapids = null, double? speed = 10_000, double? z = 10_000, Dialect? dialect = null) =>
        Interpreter.Run(program, new InterpreterOptions { MillingMachine = Mill(rapids, speed, z), Dialect = dialect ?? Dialect.Generic });

    private static List<Vec3> Ends(Toolpath path, int line) => path.Moves.Where(m => m.Line == line).Select(m => m.End).ToList();

    [Fact]
    public void Axes_that_arrive_one_after_the_other_leave_corners()
    {
        var corners = RapidPath.Corners(Vec3.Zero, new Vec3(100, -40, 10), new Vec3(10_000, 10_000, 5_000))!;
        Assert.Equal([new Vec3(20, -20, 10), new Vec3(40, -40, 10), new Vec3(100, -40, 10)], corners.Select(c => c.Point));
        Assert.Equal([0.002, 0.004, 0.01], corners.Select(c => Math.Round(c.Minutes, 9)));
        Assert.Null(RapidPath.Corners(Vec3.Zero, new Vec3(30, 0, 0), new Vec3(1, 1, 1))); // one axis
        Assert.Null(RapidPath.Corners(Vec3.Zero, new Vec3(30, 30, 15), new Vec3(2, 2, 1))); // they arrive together
        Assert.Null(RapidPath.Corners(Vec3.Zero, Vec3.Zero, new Vec3(1, 1, 1)));
    }

    [Fact]
    public void The_path_has_the_corners_and_the_program_does_not()
    {
        const string program = "G21 G90\nG0 X0 Y0 Z50\nX100 Y40\nG1 X120 F500\nG0 Z60";
        var path = Run(program, RapidShape.EachAxis);
        Assert.Equal([new Vec3(40, 40, 50), new Vec3(100, 40, 50)], Ends(path, 2));
        Assert.Equal(path.Moves.Select((_, i) => i), path.Moves.Select(m => m.Index));
        for (int i = 1; i < path.Moves.Count; i++)
            Assert.Equal(path.Moves[i - 1].End, path.Moves[i].Start);
        int rapid = path.ProgrammedMovesOnLine(2).Single();
        Assert.Equal(new Vec3(100, 40, 50), path.ProgrammedMoves[rapid].End);
        Assert.Equal(new Vec3(100, 40, 50), path.Moves[path.LastMoveFor(rapid)].End);
        Assert.False(path.HasCompensation);
        Assert.Equal([new Vec3(0, 0, 50), new Vec3(40, 40, 50), new Vec3(100, 40, 50)], path.RapidWay(path.ProgrammedMoves[rapid])); // drawn as programmed too
        Assert.Null(Run(program).RapidWay(path.ProgrammedMoves[rapid]));

        // 100 mm at 10 m/min, whatever Y does meanwhile.
        var timeline = new ToolpathTimeline(path, path.RapidFeedRate);
        int first = path.MovesOnLine(2)[0];
        Assert.Equal(0.6, timeline.StartOf(first + 2) - timeline.StartOf(first), 6);
        Assert.Equal(path.Statistics.EstimatedTime.TotalSeconds, timeline.TotalSeconds, 3);
        Assert.Equal(40 * Math.Sqrt(2) / (40 * Math.Sqrt(2) + 60), path.PartOfRapid(first, 1), 9);
        Assert.Equal(1, path.PartOfRapid(first + 1, 1), 9);

        Assert.Equal([new Vec3(100, 40, 50)], Ends(Run(program, RapidShape.Straight), 2));
        Assert.Equal([new Vec3(100, 40, 50)], Ends(Run(program), 2));
    }

    [Fact]
    public void Compensated_paths_keep_their_programmed_moves()
    {
        var path = Run(Tool + "G0 X-30 Y-20\nZ-2\nG41 D1 G1 X0 Y0 F500 (R5)\nY40\nX40\nG40 X60 Y60\nG0 Z50\nX0 Y0", RapidShape.EachAxis);
        Assert.All(path.Moves, m => Assert.Equal(m.Line, path.ProgrammedMoves[m.ProgramIndex].Line));
        Assert.Equal([new Vec3(-20, -20, 50), new Vec3(-30, -20, 50)], Ends(path, 5));
    }

    [Theory]
    [InlineData(null, null, "the same speed is assumed for X, Y and Z")]
    [InlineData(20_000.0, null, "The rapid of Z is not set in Machines")]
    [InlineData(20_000.0, 15_000.0, null)]
    public void Speeds_that_are_not_set_are_said_to_be_assumed(double? speed, double? z, string? message)
    {
        var assumed = Run("G21 G90\nG0 X0 Y0 Z50\nX100 Y40 Z20", RapidShape.EachAxis, speed, z).Diagnostics.Where(d => d.Message.Contains("rapid", StringComparison.OrdinalIgnoreCase)).ToList();
        if (message is null)
        {
            Assert.Empty(assumed);
            return;
        }
        var only = Assert.Single(assumed);
        Assert.Contains(message, only.Message);
        Assert.Equal(DiagnosticKind.Assumption, only.Kind);
    }

    [Fact]
    public void The_control_tells_where_its_manual_does_and_the_machine_wins()
    {
        Assert.Equal(RapidShape.NotKnown, Run("G0 X1").Rapids);
        Assert.Equal(RapidShape.Straight, Run("G0 X1", dialect: Dialect.HeidenhainIso).Rapids);
        Assert.Equal(RapidShape.Straight, Run("G0 X1", dialect: Dialect.LinuxCncNgc).Rapids);
        Assert.Equal(RapidShape.EachAxis, Run("G0 X1", RapidShape.EachAxis, dialect: Dialect.LinuxCncNgc).Rapids);
        // A Haas that is chosen in Machines says nothing about how a Heidenhain runs its rapids: straight (TNC 640 ISO 9/2016, p. 257).
        var haas = MachineTemplates.All.First(m => m.Name == "Haas VF-2");
        RapidShape On(Dialect dialect) => Interpreter.Run("G0 X1", new InterpreterOptions { MillingMachine = haas, Dialect = dialect }).Rapids;
        Assert.Equal(RapidShape.Straight, On(Dialect.HeidenhainIso));
        Assert.Equal(RapidShape.EachAxis, On(Dialect.Haas));
        Assert.Equal(RapidShape.EachAxis, On(Dialect.Generic));
        // The Haas manual: "Generally, rapid motion will not be in a single straight line."
        Assert.All(MachineTemplates.All, m => Assert.Equal(m.Control is "haas" or "haas-lathe" ? RapidShape.EachAxis : null, m.Rapids));
    }

    // Past a clamp beside the part: the straight line from X0 Y0 to X100 Y40 is clear of it, the way at 45° is not.
    private const string PastTheClamp = Tool + "G0 X0 Y0\nZ5\nX100 Y40\nZ50";
    private static readonly SimpleFixture Clamp = new(null, [new StockBox(new Vec3(35, 38, -20), new Vec3(45, 60, 20))]);

    [Fact]
    public void A_clamp_that_the_straight_line_passes_by_is_hit()
    {
        var mesh = Clamp.Mesh(null)!;
        Assert.Empty(FixtureCheck.Check(Run(PastTheClamp, RapidShape.Straight), mesh));
        var hit = Assert.Single(FixtureCheck.Check(Run(PastTheClamp, RapidShape.EachAxis), mesh).DistinctBy(h => h.Line));
        Assert.Equal((7, false), (hit.Line, hit.IfEachAxis));
        // Not known how the machine does it: found too, and marked.
        var possible = Assert.Single(FixtureCheck.Check(Run(PastTheClamp), mesh));
        Assert.Equal((7, true), (possible.Line, possible.IfEachAxis));
        Assert.Equal(15, possible.Depth, 1);

        ProgramCheck Listed(RapidShape? rapids)
        {
            var path = Run(PastTheClamp, rapids);
            return ProgramChecks.Find(path, new CheckInput { FixtureChosen = true, FixtureHits = FixtureCheck.Check(path, mesh) }).Single(c => c.Name.English.Contains("fixture"));
        }
        Assert.Equal(CheckState.InOrder, Listed(RapidShape.Straight).State);
        Assert.Equal(CheckState.Error, Listed(RapidShape.EachAxis).State);
        Assert.Equal(CheckState.Warning, Listed(null).State);
        Assert.Contains("each axis", Listed(null).Note!.English);
        // Clear of it: the list says how close it was, and goes there.
        var clear = Run(PastTheClamp, RapidShape.Straight);
        var check = ProgramChecks.Find(clear, new CheckInput { FixtureChosen = true, FixtureHits = [], FixturePasses = FixtureClearance.Find(clear, mesh) }).Single(c => c.Name.English.Contains("fixture"));
        Assert.Matches(@"^no contact, closest T1 at 1\d(\.\d+)? mm on line 8, stick-out given for all tools$", check.Note!.English);
        Assert.Equal(7, check.Line);
    }

    // The same with a boss that is left standing in the stock.
    private const string PastTheBoss = Tool + "G0 X-20 Y-10\nZ-5\nG1 X20 F500\nG0 X120 Y30\nG0 Z50";
    private static readonly StockBox Block = new(new Vec3(40, 15, -20), new Vec3(60, 60, 0));

    [Fact]
    public void Material_on_the_other_way_is_found_and_not_cut()
    {
        var straight = MaterialSimulation.Run(Run(PastTheBoss, RapidShape.Straight), Block, 200);
        Assert.Empty(straight.Collisions);
        Assert.Empty(straight.RapidCollisions);

        var each = MaterialSimulation.Run(Run(PastTheBoss, RapidShape.EachAxis), Block, 200);
        Assert.Equal((8, CollisionKind.Rapid, false), Assert.Single(each.Collisions) is var c ? (c.Line, c.Kind, c.IfEachAxis) : default);

        var path = Run(PastTheBoss);
        var both = MaterialSimulation.Run(path, Block, 200);
        Assert.Empty(both.Collisions);
        var possible = Assert.Single(both.RapidCollisions);
        Assert.Equal((8, CollisionKind.Rapid, true), (possible.Line, possible.Kind, possible.IfEachAxis));
        Assert.Equal(5, possible.Depth, 3);
        for (int j = 0; j < both.Result.Ny; j++)
        {
            for (int i = 0; i < both.Result.Nx; i++)
                Assert.True(both.Result[i, j] == straight.Result[i, j] && both.Result.CutBy(i, j) == straight.Result.CutBy(i, j));
        }

        var check = ProgramChecks.Find(path, new CheckInput { Stock = both }).Single(k => k.Name.English == "Rapid moves through the stock");
        Assert.Equal((CheckState.Warning, 8), (check.State, check.Line));
        // The machine is chosen after that: nothing is taken over from the run before.
        Assert.Empty(MaterialSimulation.Run(Run(PastTheBoss, RapidShape.Straight), Block, 200, previous: both).RapidCollisions);
        // An edit at the end keeps what was found before it.
        var edited = MaterialSimulation.Run(Run(PastTheBoss + "\nX0"), Block, 200, previous: both);
        Assert.True(edited.ReusedMoves > 0);
        Assert.Equal(possible, Assert.Single(edited.RapidCollisions));
    }
}
