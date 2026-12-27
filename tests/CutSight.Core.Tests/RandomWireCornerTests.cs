using System.Globalization;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;
using static CutSight.Core.Tests.RandomParts;

namespace CutSight.Core.Tests;

/// <summary>
/// The corners of a leaning wire on a Sodick, in contours at random: sharp ones, those rounded with R on G01, which have the same radius on
/// both faces, and arcs, which open into a cone (Sodick manual p. 75). Both shapes are worked out here from the polygon.
/// </summary>
public partial class RandomProgramTests
{
    private const int WireCorners = 200;

    private enum CornerKind { Sharp, SameRadius, Cone }

    [Fact]
    public void Wire_corners_are_round_on_both_faces_as_they_are_written()
    {
        int same = 0, cones = 0;
        for (int number = 0; number < WireCorners; number++)
        {
            var random = new Random(number * 15485863 + 11);
            double Number(double from, double to) => Math.Round(from + random.NextDouble() * (to - from), 3);
            // A polygon about the zero, its first side cut from the middle.
            int count = random.Next(4, 8);
            double turned = Number(0, 360);
            var points = Enumerable.Range(0, count).Select(i =>
            {
                double at = (turned + 360.0 * i / count + Number(-0.2, 0.2) * 360 / count) * Math.PI / 180, far = Number(22, 40);
                return new P2(Math.Round(far * Math.Cos(at), 3), Math.Round(far * Math.Sin(at), 3));
            }).ToList();
            var kinds = points.Select(_ => (CornerKind)random.Next(3)).ToList();
            var radii = points.Select(_ => Number(1.8, 3.5)).ToList();
            same += kinds.Count(k => k == CornerKind.SameRadius);
            cones += kinds.Count(k => k == CornerKind.Cone);
            double height = Number(10, 40), angle = Number(0.3, 2), offset = Number(0.1, 0.3);
            bool programOnTop = random.Next(2) == 0, wireLeft = random.Next(2) == 0, two = random.Next(2) == 0;
            int lean = random.Next(2) == 0 ? 1 : -1; // to the left, seen along the first pass

            // The start hole on the side of the wire.
            var start = (points[0] + points[^1]) * 0.5;
            var along = (points[0] - points[^1]).Normalized;
            var hole = start + new P2(-along.Y, along.X) * (wireLeft ? 5 : -5);
            hole = new P2(Math.Round(hole.X, 3), Math.Round(hole.Y, 3));
            start = new P2(Math.Round(start.X, 4), Math.Round(start.Y, 4));

            var lines = new List<string>
            {
                "C001 = 012 016 2215 000 251 036 8 0039 0 000 0000 025 160 100 045;", F($"H001 = {offset:0.000##};"), F($"H002 = {offset / 2:0.0000#};"),
                F($"TP {(programOnTop ? height : 0):0.0##};"), F($"TN {(programOnTop ? 0 : height):0.0##};"), "G90;", $"G92 {At(hole)};", "T84;", "C001;",
            };
            var passes = new List<(IReadOnlyList<P2> Points, IReadOnlyList<CornerKind> Kinds, IReadOnlyList<double> Radii, bool Left, int Lean, double Offset, int First, int Last)>();
            for (int pass = 0; pass < (two ? 2 : 1); pass++)
            {
                bool back = pass == 1, left = wireLeft != back;
                var (ps, ks, rs) = back ? (Enumerable.Reverse(points).ToList(), Enumerable.Reverse(kinds).ToList(), Enumerable.Reverse(radii).ToList()) : (points, kinds, radii);
                int way = back ? -lean : lean;
                lines.AddRange([F($"{(left ? "G41" : "G42")} H00{pass + 1};"), F($"{(way > 0 ? "G51" : "G52")} A{angle:0.0##};"), $"G01 {At(start)};"]);
                int first = lines.Count;
                var here = start;
                for (int i = 0; i < count; i++)
                {
                    var next = i + 1 < count ? ps[i + 1] : start;
                    if (ks[i] == CornerKind.Cone)
                    {
                        var (from, to, center, ccw) = Rounded(here, ps[i], next, rs[i]);
                        lines.Add($"G01 {At(from)};");
                        lines.Add(F($"{(ccw ? "G03" : "G02")} {At(to)} I{center.X - from.X:0.0####} J{center.Y - from.Y:0.0####};"));
                    }
                    else
                    {
                        lines.Add($"G01 {At(ps[i])}{(ks[i] == CornerKind.SameRadius ? F($" R{rs[i]:0.0##}") : "")};");
                    }
                    here = ps[i];
                }
                lines.Add($"G01 {At(start)};");
                passes.Add((ps, ks, rs, left, way, offset / (pass + 1), first, lines.Count - 1));
                lines.AddRange(["G50 A0;", $"G40 G01 {At(hole)};"]);
            }
            lines.Add("M02;");
            string program = string.Join("\n", lines);

            var (dialect, machine) = ControlCatalog.All["sodick-wire"];
            var path = Interpreter.Run(program, new InterpreterOptions { Dialect = dialect, Machine = machine });
            string? wrong = WrongMessage(path) ?? (path.TaperPath is null ? "no path on the other face" : null);
            foreach (var pass in passes.TakeWhile(_ => wrong is null))
            {
                double side = pass.Left ? pass.Offset : -pass.Offset;
                double shift = (programOnTop ? -height : height) * Math.Tan(angle * Math.PI / 180) * pass.Lean;
                foreach (var (moves, moved, face) in ((IEnumerable<Move>, double, string)[])[(path.Moves, 0, "program plane"), (path.TaperPath!, shift, "other face")])
                {
                    var cut = moves.Where(m => m.Line >= pass.First && m.Line <= pass.Last).ToList();
                    var shape = Shape(pass.Points, pass.Kinds, pass.Radii, moved).Select(s => new Side(s.From - hole, s.To - hole, s.Center - hole, s.Ccw)).ToList();
                    wrong ??= Beside(cut, shape, side, 0.004) is { } beside ? $"{face}: {beside}" : null;
                    foreach (var move in cut)
                    {
                        for (int i = 1; i <= 8 && wrong is null; i++)
                        {
                            var p = On(move, i / 8.0);
                            double near = shape.Min(s => Distance(p, s));
                            // Round the outside of a sharp corner the wire goes in an arc, which opens into a cone too where it leans to that side.
                            if (near < pass.Offset - 0.004 && !(moved * side > 0 && shape.Any(s => s.Center is null && (p - s.To).Length < 3 * (Math.Abs(moved) + pass.Offset)
                                && shape.Any(o => o.Center is null && o.From == s.To))))
                                wrong = $"{face}: line {move.Line + 1} is only {Text(near)} from the shape at {p}";
                        }
                    }
                }
            }
            Assert.True(wrong is null, $"Part {number}, sodick-wire: {wrong}\n\n{program}");
        }
        Assert.True(same > 50 && cones > 50);

        static string F(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
        static string At(P2 p) => F($"X{p.X:0.0####} Y{p.Y:0.0####}");
    }

    /// <summary>Where a round of a corner begins and ends, its centre and its way.</summary>
    private static (P2 From, P2 To, P2 Center, bool Ccw) Rounded(P2 before, P2 corner, P2 after, double radius)
    {
        var (u, v) = ((corner - before).Normalized, (after - corner).Normalized);
        double cross = u.X * v.Y - u.Y * v.X, dot = u.X * v.X + u.Y * v.Y;
        double cut = radius * Math.Abs(cross) / (1 + dot);
        var from = corner - u * cut;
        return (from, corner + v * cut, from + new P2(-u.Y, u.X) * (radius * Math.Sign(cross)), cross > 0);
    }

    /// <summary>The polygon with its sides moved to the left and its corners cut again.</summary>
    private static List<Side> Shape(IReadOnlyList<P2> points, IReadOnlyList<CornerKind> kinds, IReadOnlyList<double> radii, double left)
    {
        int n = points.Count;
        // The corner i lies between the side to it and the one after it.
        P2 Moved(int i)
        {
            var (a, b, c) = (points[(i + n - 1) % n], points[i], points[(i + 1) % n]);
            var (u, v) = ((b - a).Normalized, (c - b).Normalized);
            double k = left / (1 + u.X * v.X + u.Y * v.Y);
            return b + new P2(-(u.Y + v.Y), u.X + v.X) * k;
        }
        var corners = Enumerable.Range(0, n).Select(Moved).ToList();
        var sides = new List<Side>();
        var at = (corners[^1] + corners[0]) * 0.5;
        var end = at;
        for (int i = 0; i < n; i++)
        {
            var (before, corner, after) = (corners[(i + n - 1) % n], corners[i], corners[(i + 1) % n]);
            if (kinds[i] == CornerKind.Sharp)
            {
                sides.Add(new Side(at, corner, null, false));
                at = corner;
                continue;
            }
            bool turnsLeft = Rounded(before, corner, after, 1).Ccw;
            double radius = kinds[i] == CornerKind.SameRadius ? radii[i] : radii[i] + (turnsLeft ? -left : left);
            var (from, to, center, ccw) = Rounded(before, corner, after, radius);
            sides.Add(new Side(at, from, null, false));
            sides.Add(new Side(from, to, center, ccw));
            at = to;
        }
        sides.Add(new Side(at, end, null, false));
        return sides;
    }
}
