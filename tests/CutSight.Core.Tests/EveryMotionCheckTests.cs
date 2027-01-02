using CutSight.Core.GCode;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// Every kind of motion against every check. One block stands at X-10..10, Y-10..10, Z-30..0, as the stock or as a clamp, and the tool goes past it
/// with its tip at Z-25: near enough for one part of it to run into the block, or clear of it. So a repair that takes a kind of motion out of a
/// check shows here, whatever it was made for. A new kind of motion belongs into <see cref="Motions"/>.
/// </summary>
public class EveryMotionCheckTests
{
    public enum Way { Rapid, Cut, Probe }

    /// <summary>Control, motion, the block with {y} for where it goes past, and how it gets there.</summary>
    private static readonly (string Control, string Name, string Block, Way Way, bool Down)[] Motions =
    [
        .. from control in new[] { "haas", "fanuc", "linuxcnc" }
           from motion in new (string, string, Way, bool)[]
           {
               ("G0", "G0 X30.", Way.Rapid, false),
               ("G1", "G1 X30. F200.", Way.Cut, false),
               ("G2", "G2 X30. Y{y} R1500. F200.", Way.Cut, false),
               ("G3", "G3 X30. Y{y} R1500. F200.", Way.Cut, false),
               ("G0 down", "G0 Z-25.", Way.Rapid, true),
               ("G1 down", "G1 Z-25. F200.", Way.Cut, true),
               ("G81", "G81 Z-25. R5. F200.", Way.Cut, true),
               ("G82", "G82 Z-25. R5. P1. F200.", Way.Cut, true),
               ("G83", "G83 Z-25. R5. Q3. F200.", Way.Cut, true),
               ("G73", "G73 Z-25. R5. Q3. F200.", Way.Cut, true),
               ("G84", "G84 Z-25. R5. F500.", Way.Cut, true),
               ("G85", "G85 Z-25. R5. F200.", Way.Cut, true),
           }
           select (control, motion.Item1, motion.Item2, motion.Item3, motion.Item4),
        .. from control in new[] { "haas", "fanuc" }
           from motion in new[] { ("G31", "G31 X30. F80.", false), ("G31 down", "G31 Z-25. F80.", true) }
           select (control, motion.Item1, motion.Item2, Way.Probe, motion.Item3),
        .. from code in new[] { "G38.2", "G38.3", "G38.4", "G38.5" }
           from motion in new[] { ("", " X30. F80.", false), (" down", " Z-25. F80.", true) }
           select ("linuxcnc", code + motion.Item1, code + motion.Item2, Way.Probe, motion.Item3),
    ];

    public static TheoryData<string, string, string, bool> Cases()
    {
        var data = new TheoryData<string, string, string, bool>();
        foreach (var (control, name, _, _, _) in Motions)
        {
            foreach (string part in new[] { "tip", "shank", "holder" })
            {
                data.Add(control, name, part, false);
                data.Add(control, name, part, true);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void What_is_in_the_way_is_told_and_what_is_clear_is_not(string control, string name, string part, bool inFixture)
    {
        var (_, _, block, way, down) = Motions.Single(m => m.Control == control && m.Name == name);
        // The tip is 4 mm wide. Its edge passes the block by 2 mm where the shank (12 mm) or the holder (20 mm) is to hit it.
        string tool = part switch { "shank" => "D4 FL3 SH12 SO60", "holder" => "D4 FL3 SO20 HOLDER D20 L60", _ => "D4 FL40 SO60" };
        (string What, bool Assumed)[] expected = part switch
        {
            // A cut into the stock is what it is for, and a probe stops at what it touches.
            "tip" when way == Way.Probe || (way == Way.Cut && !inFixture) => [],
            "tip" => [(inFixture ? "Cutter" : "Rapid", false)],
            "shank" => [("Shank", false)],
            _ => [("Holder", false)],
        };
        Assert.Equal(expected.Select(e => e.What), Told(part == "tip" ? 9 : 14));
        Assert.Empty(Told(25));

        string[] Told(double y)
        {
            string program = $"""
                (CUTSIGHT CONTROL {control})
                (CUTSIGHT STOCK {(inFixture ? "X-10 Y-80 Z-30 X10 Y-60 Z0" : "X-10 Y-10 Z-30 X10 Y10 Z0")})
                {(inFixture ? "(CUTSIGHT CLAMP X-10 Y-10 Z-30 X10 Y10 Z0)" : "")}
                (CUTSIGHT T1 {tool})
                G21 G90 G17 G94
                T1 M6
                S500 M3
                G0 X{(down ? 0 : -30)}. Y{y}. Z50.
                {(down ? "" : "G0 Z-25.")}
                {block.Replace("{y}", $"{y}.")}
                G80
                M30
                """;
            var path = Interpreter.Run(program, new InterpreterOptions());
            Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            var stock = StockBox.Automatic(path)!;
            var run = MaterialSimulation.Run(path, stock, 200);
            var told = run.Collisions.Select(c => (c.Line, What: c.Kind.ToString()));
            if (inFixture)
            {
                var fixture = FixtureCheck.Run(path, path.Settings!.Fixture!, stock);
                Assert.All(fixture.Hits, h => Assert.True(h.IsCertain));
                Assert.Equal(fixture.Hits.Count > 0, fixture.Contacts.Count > 0);
                told = told.Concat(fixture.Hits.Select(h => (h.Line, What: h.Part.ToString())));
            }
            else
            {
                Assert.Equal(run.Collisions.Count > 0, run.FindContacts().Count > 0);
            }
            Assert.All(told, t => Assert.Equal(9, t.Line));
            return [.. told.Select(t => t.What).Distinct()];
        }
    }
}
