using System.Text.RegularExpressions;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// The parts of <see cref="RandomProgramTests"/> in the planes G18 and G19. A program for G17 is turned over to the other plane, word
/// by word, as a head turned to another axis would have it. The moves, seen along that axis, have to be those of the part.
/// </summary>
public partial class RandomProgramTests
{
    /// <summary>A working plane: its two axes and the one of the tool, with their signs in the part's own X, Y and Z.</summary>
    private sealed record TurnedPlane(int Code, char[] Axes, int[] Signs)
    {
        /// <summary>ZX and YZ, as the axes follow each other: angles count from the first one.</summary>
        public static TurnedPlane Of(int code) => code == 18 ? new(18, ['Z', 'X', 'Y'], [1, 1, 1]) : new(19, ['Y', 'Z', 'X'], [1, 1, 1]);

        /// <summary>Philips 432 (2.1): seen from the tool, X to the right in G18 and Z to the left in G19.</summary>
        public static TurnedPlane Philips(int code) => code == 18 ? new(18, ['X', 'Z', 'Y'], [1, -1, 1]) : new(19, ['Z', 'Y', 'X'], [-1, 1, 1]);

        private static readonly Regex Word = new(@"(?<![A-Z])(I(?=[XYZ]))?([XYZIJK])(?![A-Z])([-+]?)", RegexOptions.CultureInvariant);

        public string Program(string text) => string.Join("\n", text.Split('\n').Select(line =>
        {
            bool mirror = line.StartsWith("G73 ", StringComparison.Ordinal); // Philips: X-1 names the axis
            if (line.StartsWith("G14 ", StringComparison.Ordinal))
                return line; // and J how often
            return Word.Replace(line, m =>
            {
                char letter = m.Groups[2].Value[0];
                int axis = letter >= 'X' ? letter - 'X' : letter - 'I';
                string sign = m.Groups[3].Value;
                if (Signs[axis] < 0 && !mirror)
                    sign = sign == "-" ? "" : "-";
                return m.Groups[1].Value + (char)(Axes[axis] - (letter >= 'X' ? 0 : 'X' - 'I')) + sign;
            });
        }));

        private Vec3 Seen(Vec3 p)
        {
            double Along(int i) => Signs[i] * (Axes[i] == 'X' ? p.X : Axes[i] == 'Y' ? p.Y : p.Z);
            return new Vec3(Along(0), Along(1), Along(2));
        }

        public List<Move> Seen(IEnumerable<Move> moves) =>
            [.. moves.Select(m => m with { Start = Seen(m.Start), End = Seen(m.End), Center = Seen(m.Center), Plane = Plane.XY })];
    }

    /// <param name="how">"only" for Philips: no other plane in the program, it is drawn with the tool along Z then. "poles" for Heidenhain:
    /// the working plane stays G17, and only the circle centres (I and K, J and K) say where an arc lies.</param>
    [Theory]
    [InlineData("fanuc", 18)]
    [InlineData("fanuc", 19)]
    [InlineData("haas", 18)]
    [InlineData("haas", 19)]
    [InlineData("linuxcnc", 18)]
    [InlineData("linuxcnc", 19)]
    [InlineData("philips-432", 18)]
    [InlineData("philips-432", 19)]
    [InlineData("philips-432", 18, "only")]
    [InlineData("heidenhain-iso", 18)]
    [InlineData("heidenhain-iso", 19)]
    [InlineData("heidenhain-iso", 18, "poles")]
    [InlineData("heidenhain-iso", 19, "poles")]
    public void Part_in_another_plane_is_the_same_part(string control, int plane, string how = "")
    {
        bool only = how == "only", poles = how == "poles", philips = control == "philips-432";
        var turned = philips ? TurnedPlane.Philips(plane) : TurnedPlane.Of(plane);
        for (int number = 0; number < Parts; number++)
        {
            var random = new RandomParts(number);
            var steps = random.Mill(frames: control != "linuxcnc", corners: false, OrderOf(control), centers: control == "fanuc")
                .Where(s => s switch
                {
                    Step.Holes => false, // the drilling cycles are simulated along Z only
                    Step.Contour => !(poles || control == "haas" || control == "linuxcnc" && plane == 19), // no G41 / G42 there
                    Step.Loop => !philips,
                    _ => true,
                })
                // LinuxCNC turns about Z only, and Heidenhain in the working plane.
                .Select(s => (poles || control == "linuxcnc") && s is Step.Frame f ? new Step.Frame(new Placement(f.At.Shift))
                    : poles && s is Step.Arc a ? a with { Radius = null } : s).ToList(); // an arc with R is in the working plane
            string program = turned.Program(WriterOf(control, klartext: false).Write(steps, random.Radius));
            program = poles ? program : philips && !only ? program.Replace("N2 G90", $"N2 G90\nG{plane}") : program.Replace("G17", $"G{plane}");
            var path = Run(program, control);
            var (programmed, cut) = only ? (path.ProgrammedMoves, path.Moves) : (turned.Seen(path.ProgrammedMoves), turned.Seen(path.Moves));
            string? wrong = WrongMessage(path)
                ?? WrongMove(programmed, Moves(steps, scalesHeight: !philips))
                ?? WrongContour(cut, steps, philips);
            Assert.True(wrong is null, $"Part {number}, {control}: {wrong}\n\n{program}");
        }
    }
}
