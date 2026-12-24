using System.Globalization;
using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;
using static CutSight.Core.Tests.RandomParts;

namespace CutSight.Core.Tests;

/// <summary>
/// Free contour programming of Heidenhain (FK) at random: a contour of lines and arcs is made up, and only a part of what a drawing could tell of
/// it is written. Either CutSight finds that contour, or it says that the data allow others or are not enough; what it draws has to have
/// every size that was given.
/// </summary>
public partial class RandomProgramTests
{
    private const int FreeContours = 40;

    [Theory]
    [InlineData(true)] // each element can be worked out from its own block
    [InlineData(false)] // some only from those after it
    public void Free_contour_is_found_from_its_sizes(bool dense)
    {
        int found = 0, several = 0, open = 0;
        for (int number = 0; number < FreeContours; number++)
        {
            var (program, sides, given) = FreeContour(number, dense);
            var path = Run(program, "heidenhain-iso");
            var notes = path.Diagnostics.Where(d => d.Severity != DiagnosticSeverity.Info).Select(d => d.Message).ToList();
            string? wrong = null;
            var moves = path.Moves.Where(m => m.Line >= 5 && m.Line < 5 + sides.Count).ToList();
            bool ambiguous = notes.Exists(n => n.Contains("more than one contour")), unknown = notes.Exists(n => n.Contains("not enough"));
            if (notes.Count > (ambiguous ? 1 : 0) + (unknown ? 1 : 0))
                wrong = notes.First(n => !n.Contains("more than one contour") && !n.Contains("not enough"));
            if (unknown && dense)
                wrong ??= "every block has what it needs, and is not worked out";
            if (ambiguous && dense)
                wrong ??= "every block has only one answer, and several are found";
            if (!unknown && moves.Count != sides.Count)
                wrong ??= $"{moves.Count} moves for {sides.Count} blocks";
            for (int i = 0; wrong is null && i < moves.Count; i++)
            {
                if (!ambiguous && !unknown && Distance(moves[i], sides[i]) is > 0.05 and var off)
                    wrong = $"line {moves[i].Line + 1} ends at {Flat(moves[i].End)} (centre {Flat(moves[i].Center)}), {Text(off)} beside {sides[i].To} (centre {sides[i].Center}), and nothing is said";
                var had = i == 0 ? new P2(1, 0) : Way(moves[i - 1], end: true);
                foreach (var (word, value) in given[i])
                {
                    if (Off(moves[i], had, word, value) is > 0.03 and var by)
                        wrong ??= $"line {moves[i].Line + 1}: {word}{Text(value)} is missed by {Text(by)}";
                }
            }
            Assert.True(wrong is null, $"Part {number}, heidenhain-iso: {wrong}\n\n{program}");
            (found, several, open) = (found + (ambiguous || unknown ? 0 : 1), several + (ambiguous ? 1 : 0), open + (unknown ? 1 : 0));
        }
        Assert.True(found > FreeContours / 8, $"{found} found, {several} with several answers, {open} open");

        static double Distance(Move move, Side side) =>
            Math.Max((Flat(move.End) - side.To).Length, side.Center is { } c ? (Flat(move.Center) - c).Length : 0);
    }

    private static P2 Turned(P2 p) => new(-p.Y, p.X);
    private static double Degrees(P2 way) => Math.Atan2(way.Y, way.X) * 180 / Math.PI;

    /// <summary>The direction at the start or the end of a move.</summary>
    private static P2 Way(Move move, bool end)
    {
        if (!move.IsArc)
            return (Flat(move.End) - Flat(move.Start)) * (1 / (Flat(move.End) - Flat(move.Start)).Length);
        var out_ = Flat(end ? move.End : move.Start) - Flat(move.Center);
        return Turned(out_) * ((move.Kind == MoveKind.ArcCounterClockwise ? 1 : -1) / out_.Length);
    }

    /// <summary>How far a move is from a word of its block, in mm.</summary>
    private static double Off(Move move, P2 before, string word, double value)
    {
        P2 from = Flat(move.Start), to = Flat(move.End), center = Flat(move.Center);
        double length = (to - from).Length;
        double Angle(double is_) => Math.Abs(Math.IEEERemainder(is_ - value, 360)) * Math.PI / 180 * Math.Max(1, Math.Min(length, 5)) / 5;
        return word switch
        {
            "X" => Math.Abs(to.X - value),
            "Y" => Math.Abs(to.Y - value),
            "IX" => Math.Abs(to.X - from.X - value),
            "IY" => Math.Abs(to.Y - from.Y - value),
            "LEN" => Math.Abs(length - value),
            "AN" => Angle(Degrees(Way(move, end: false))),
            "IAN" => Angle(Degrees(Way(move, end: false)) - Degrees(before)),
            "PR" => Math.Abs(to.Length - value),
            "PA" => Angle(Degrees(to)),
            "R" => Math.Abs((to - center).Length - value),
            "CCX" => Math.Abs(center.X - value),
            "CCY" => Math.Abs(center.Y - value),
            "ICCX" => Math.Abs(center.X - from.X - value),
            "ICCY" => Math.Abs(center.Y - from.Y - value),
            "CCA" => Angle(Math.Abs(ArcMath.Sweep(move)) * 180 / Math.PI),
            "T" => Math.Abs(before.X * Way(move, end: false).Y - before.Y * Way(move, end: false).X) + (before.X * Way(move, end: false).X + before.Y * Way(move, end: false).Y < 0 ? 1 : 0),
            _ => throw new ArgumentException(word),
        };
    }

    private static (string Program, List<Side> Sides, List<List<(string, double)>> Given) FreeContour(int number, bool dense)
    {
        var random = new Random(number * 41 + (dense ? 1 : 2));
        double Number(double from, double to) => Math.Round(from + random.NextDouble() * (to - from), 3);
        var sides = new List<Side>();
        var given = new List<List<(string, double)>>();
        var text = new List<string> { "BEGIN PGM FK MM", "TOOL CALL \"D4 END MILL\" Z S2000 F400", "L X-10 Y+0 Z+5 R0 FMAX M3", "FPOL X+0 Y+0", "L X+0 Y+0 Z-2 R0 F200" };
        (text[3], text[4]) = (text[4], text[3]);
        var (at, heading) = (new P2(0, 0), new P2(1, 0));
        int count = random.Next(2, 7);
        for (int i = 0; i < count; i++)
        {
            bool tangent = random.Next(2) == 0, arc = random.Next(2) == 0;
            tangent &= arc || i == 0 || sides[^1].Center is not null; // two lines on end have no joint that could be found
            double turn = tangent ? 0 : Number(20, 150) * (random.Next(2) == 0 ? 1 : -1);
            var (sin, cos) = Math.SinCos(turn * Math.PI / 180);
            var way = new P2(heading.X * cos - heading.Y * sin, heading.X * sin + heading.Y * cos);
            Side side;
            var all = new Dictionary<string, double>();
            if (arc)
            {
                bool ccw = random.Next(2) == 0;
                double radius = Number(3, 20), sweep = Number(20, 250) * Math.PI / 180;
                var center = at + Turned(way) * (ccw ? radius : -radius);
                var (s, c) = Math.SinCos(ccw ? sweep : -sweep);
                var out_ = at - center;
                side = new Side(at, center + new P2(out_.X * c - out_.Y * s, out_.X * s + out_.Y * c), center, ccw);
                (all["R"], all["CCX"], all["CCY"], all["ICCX"], all["ICCY"], all["CCA"]) = (radius, center.X, center.Y, center.X - at.X, center.Y - at.Y, sweep * 180 / Math.PI);
                heading = Turned(side.To - center) * ((ccw ? 1 : -1) / radius);
            }
            else
            {
                side = new Side(at, at + way * Number(5, 40), null, false);
                heading = way;
            }
            (all["X"], all["Y"], all["IX"], all["IY"], all["LEN"], all["AN"]) = (side.To.X, side.To.Y, side.To.X - at.X, side.To.Y - at.Y, (side.To - at).Length, Degrees(way));
            (all["PR"], all["PA"]) = (side.To.Length, Degrees(side.To));
            if (!arc)
                all["IAN"] = turn;

            string x = random.Next(3) == 0 ? "IX" : "X", y = random.Next(3) == 0 ? "IY" : "Y", cx = random.Next(3) == 0 ? "ICCX" : "CCX", cy = random.Next(3) == 0 ? "ICCY" : "CCY";
            string[] words;
            if (dense || i == count - 1)
            {
                string better = Math.Abs(way.X) > Math.Abs(way.Y) ? x : y;
                string[][] ways = (arc, tangent) switch
                {
                    (false, false) => [[x, y], ["LEN", "AN"], ["LEN", "IAN"], [better, "AN"], [better, "IAN"], ["PR", "PA"]],
                    (false, true) => [["LEN"], [better], [x, y]],
                    (true, false) => [["R", "AN", "CCA"], [cx, cy, "CCA"], [cx, cy, x, y], [cx, cy, "LEN", "CCA"]],
                    _ => [["R", "CCA"], [x, y], [cx, cy, "CCA"], ["R", x, y]],
                };
                words = ways[random.Next(ways.Length)];
            }
            else
            {
                words = all.Keys.OrderBy(_ => random.Next()).Take(random.Next(arc ? 2 : tangent ? 0 : 1, arc ? 5 : 3)).ToArray();
            }
            var mine = words.Select(w => (w, Math.Round(all[w], 5))).ToList();
            text.Add($"F{(arc ? "C" : "L")}{(tangent ? "T" : "")}{(arc ? side.Ccw ? " DR+" : " DR-" : "")}"
                + string.Concat(mine.Select(w => $" {w.w}{(w.w is "LEN" or "R" or "CCA" or "PR" ? "" : w.Item2 < 0 ? "" : "+")}{w.Item2.ToString("0.0####", CultureInfo.InvariantCulture)}")));
            if (tangent)
                mine.Add(("T", 0));
            given.Add(mine);
            sides.Add(side);
            at = side.To;
        }
        text.AddRange(["L Z+50 R0 FMAX M30", "END PGM FK MM"]);
        return (string.Join("\n", text.Select((t, i) => $"{i} {t}")), sides, given);
    }
}
