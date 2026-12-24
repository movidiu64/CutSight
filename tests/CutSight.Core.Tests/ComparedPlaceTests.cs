using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;

namespace CutSight.Core.Tests;

/// <summary>The list of the places where a stock is out of tolerance.</summary>
public class ComparedPlaceTests
{
    private static readonly StockBox Stock = new(new Vec3(0, 0, -20), new Vec3(60, 40, 0));

    private static Heightmap Part(string program) => MaterialSimulation.RunAll(Interpreter.Run(program), Stock, 300).Result;

    private static string Holes(string first, string second, string third) =>
        $"G21 G90 G17\nT1 M6 (D8 END MILL)\nG0 X10 Y10 Z5\nG1 Z{first} F200\nG0 Z5\nX30\nG1 Z{second}\nG0 Z5\nX50 Y30\nG1 Z{third}\nG0 Z5\nM30\n";

    [Fact]
    public void Each_place_is_listed_once_the_worst_first()
    {
        var places = ComparedPlace.Of(new ProgramPart(Part(Holes("-5", "-5", "-5"))), Part(Holes("-5.2", "-5", "-4.5")), 0.05);

        Assert.Equal(2, places.Count);
        Assert.Equal(0.5, places[0].Off, 3);
        Assert.InRange(places[0].At.X, 46, 54);
        Assert.InRange(places[0].At.Y, 26, 34);
        Assert.Equal(-4.5, places[0].At.Z, 3);
        Assert.Equal(-0.2, places[1].Off, 3);
        Assert.InRange(places[1].At.X, 6, 14);
        Assert.InRange(places[1].Size, 40, 60); // a hole of 8 mm
    }

    [Fact]
    public void Within_the_tolerance_there_is_none()
    {
        Assert.Empty(ComparedPlace.Of(new ProgramPart(Part(Holes("-5", "-5", "-5"))), Part(Holes("-5.2", "-5", "-4.9")), 0.25));
    }

    [Fact]
    public void A_place_of_a_turned_part_has_its_move_and_the_size_off()
    {
        const string Head = "G18 G21 G97 S1000 M3\nT0101 (CNMG120408)\nG0 X52 Z2\n";
        var bar = StockBox.Cylinder(0, 0, 50, -60, 0);
        var path = Interpreter.Run(Head + "X40.4\nG1 Z-20 F0.2\nX52\nG0 Z2\nM30\n", new InterpreterOptions { Dialect = Dialect.FanucLathe });
        var other = Interpreter.Run(Head + "X40\nG1 Z-20 F0.2\nX52\nG0 Z2\nM30\n", new InterpreterOptions { Dialect = Dialect.FanucLathe });
        var with = TurnedReference.Of(TurnedSimulation.Run(other, bar).Result);

        var places = ComparedPlace.Of(with.Compare(TurnedSimulation.Run(path, bar).Result, 0.05));

        var place = Assert.Single(places);
        Assert.Equal(0.2, place.Off, 2);
        Assert.InRange(place.At.X, 20, 20.3);
        Assert.InRange(place.At.Z, -20, 0);
        Assert.Equal(4, path.Moves[place.Move].Line);
    }
}
