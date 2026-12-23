using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;

namespace CutSight.Core.Tests;

public class WirePaceTests
{
    /// <summary>A square opening of this size, cut at this many mm/min.</summary>
    private static (double Speed, double Seconds) Square(double size, double feed)
    {
        double h = size / 2;
        var lines = new[]
        {
            "H001 = +000000.200000;", "G92 X0 Y0;", "T91;", "G41 H001;", $"G01 X0 Y{-h};", $"X{h};", $"Y{h};", $"X{-h};", $"Y{-h};", "X0;", "G40;", "Y0;", "T90;", "M02;",
        };
        var path = Interpreter.Run(string.Join("\n", lines), new InterpreterOptions { WireFeedRate = feed });
        double seconds = new ToolpathTimeline(path).TotalSeconds;
        return (WirePace.SpeedFor(path, seconds), seconds);
    }

    [Theory]
    [InlineData(10, 3)]
    [InlineData(10, 8)]
    [InlineData(60, 1)]
    [InlineData(300, 3)]
    public void A_square_takes_some_seconds_whatever_its_size_and_feed(double size, double feed)
    {
        var (speed, seconds) = Square(size, feed);
        Assert.InRange(seconds / speed, 4, 20);
    }

    [Fact]
    public void Nothing_cut_still_has_a_speed()
    {
        Assert.InRange(WirePace.SpeedFor(Toolpath.Empty, 0), WirePace.Slowest, WirePace.Fastest);
        Assert.InRange(WirePace.SpeedFor(Toolpath.Empty, double.PositiveInfinity), WirePace.Slowest, WirePace.Fastest);
    }

    [Fact]
    public void Many_openings_are_shown_one_after_the_other()
    {
        string Opening(int x) => $"G00 X{x} Y0;\nT91;\nG41 H001;\nG01 X{x} Y-10;\nX{x + 10};\nY10;\nX{x - 10};\nY-10;\nX{x};\nG40;\nY0;\nT90;";
        var path = Interpreter.Run("H001 = +000000.200000;\nG92 X0 Y0;\n" + string.Join("\n", Enumerable.Range(0, 20).Select(i => Opening(30 * i))) + "\nM02;",
            new InterpreterOptions { WireFeedRate = 3 });
        double seconds = new ToolpathTimeline(path).TotalSeconds;
        Assert.InRange(seconds / WirePace.SpeedFor(path, seconds) / 20, 4, 8); // for each of them
    }
}
