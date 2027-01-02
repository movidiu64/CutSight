using System.Globalization;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// Tools that run anywhere through a bar, a chuck and a tailstock. Beside CutSight the test cuts the bar its own way, as a sheet of small squares,
/// and looks which of them lie in the insert, the shank or the holder: what is left of the bar has to be the same, and so has what is hit.
/// </summary>
public partial class RandomProgramTests
{
    private const int TurnedCrashes = 40;

    [Theory]
    [InlineData("fanuc-lathe")]
    [InlineData("haas-lathe")]
    public void Tools_of_a_lathe_hit_what_is_in_their_way(string control)
    {
        int hits = 0, clear = 0, elsewhereHits = 0;
        for (int number = 0; number < TurnedCrashes; number++)
        {
            var random = new Random(number * 17 + 3);
            double Number(double from, double to) => Math.Round(from + random.NextDouble() * (to - from), 1);
            T One<T>(params T[] of) => of[random.Next(of.Length)];
            string F(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

            double bar = Number(40, 60), length = 80, bore = random.Next(2) == 0 ? Number(16, 26) : 0;
            double chuck = Number(100, 160), face = -Number(45, 65), jaws = Number(15, 35), over = Math.Min(chuck, Number(bar + 10, bar + 50));
            double tail = Number(20, 50), tailLength = Number(20, 45);
            bool center = random.Next(2) == 0;
            var text = new List<string> { F($"(CUTSIGHT STOCK D{bar}{(bore > 0 ? F($" B{bore}") : "")} Z-{length} Z0)"), F($"(CUTSIGHT CHUCK D{chuck} Z{face} L{jaws} J{over})") };
            if (center)
                text.Add(F($"(CUTSIGHT TAILSTOCK D{tail} Z0 L{tailLength})"));
            var moves = new List<string>();
            for (int tool = 1; tool <= 3; tool++)
            {
                int kind = random.Next(4);
                text.Add($"(CUTSIGHT T{tool} " + kind switch
                {
                    0 => F($"{One("CNMG1204", "DNMG1506", "VNMG1604")}{One("04", "08", "12")} SH{One(16, 20, 25)} TIP{One(3, 3, 4)}"),
                    1 => F($"ID {One("CCMT0602", "DCMT11T3")}{One("04", "08")} SH{One(8, 10, 12, 16)} SO{Number(20, 70)}"),
                    2 => F($"GROOVE W{One(2, 3, 4)} SH{One(16, 20)} SO{Number(6, 25)}"),
                    _ => F($"D{Number(5, 18)} DRILL SO{Number(20, 90)}"),
                } + ")");
                moves.Add(control == "haas-lathe" ? $"T{tool}0{tool}" : $"T0{tool}0{tool}");
                moves.Add("G97 S800 M3");
                moves.Add("G0 X260. Z60.");
                if (kind == 3)
                    moves.Add("X0");
                for (int i = 0; i < 8; i++)
                {
                    double z = Number(kind == 3 ? -50 : -65, 12), r = kind == 1 ? Number(6, 20) : Number(8, 42);
                    string to = kind == 3 ? F($"Z{z:0.0}") : random.Next(3) switch { 0 => F($"X{2 * r:0.0}"), 1 => F($"Z{z:0.0}"), _ => F($"X{2 * r:0.0} Z{z:0.0}") };
                    moves.Add(random.Next(3) == 0 ? "G0 " + to : F($"G1 {to} F0.2"));
                    // Out of the way and past the bar, the chuck or the tailstock: clear in a straight line, and often not with each axis at its own speed.
                    if (kind != 3 && random.Next(3) == 0)
                    {
                        moves.Add(F($"G1 X{2 * Number(44, 70):0.0} F0.2"));
                        moves.Add(F($"G0 X{2 * Number(24, 90):0.0} Z{Number(-60, 40):0.0}"));
                    }
                }
                moves.Add("G0 Z60.");
                moves.Add("X260.");
            }
            string program = string.Join("\n", [.. text, .. moves, "M30"]);
            var path = Run(program, control);
            string? wrong = WrongMessage(path);
            var run = TurnedSimulation.Run(path, path.Settings!.Stock!);
            var fixture = LatheFixtureCheck.Run(path, path.Settings.Fixture, path.Settings.Stock);

            var sheet = new Sheet(-length, 0, 0, bar / 2, 0.2, (_, r) => r > bore / 2);
            double hole = bar / 2;
            var held = new Sheet(face - jaws - 60, face, hole, 85, 0.5, (z, r) => r < (z > face - jaws ? Math.Max(over, 0) : chuck) / 2);
            var tailstock = new Sheet(-4, tailLength + 60, 0, tail / 2, 0.5, (z, r) => center && (z > tailLength || r < (z + 4) * Math.Tan(Math.PI / 6)));
            foreach (var move in path.Moves)
            {
                var definition = path.ToolFor(move);
                var parts = TurnedStock.PartsOf(definition);
                bool turns = definition.Turning is null;
                // What is cut off all through the bar is gone for the next tool.
                if (move.Index > 0 && path.Moves[move.Index - 1].Tool != move.Tool)
                {
                    bool gone = run.Simulation.Gone.TryGetValue(move.Index, out double cut);
                    if (gone && !sheet.IsCutThrough(cut, 1))
                        wrong ??= $"line {move.Line + 1}: a part is said to be cut off at Z{Text(cut)}, and is not";
                    if (!gone && sheet.IsCutThrough(double.NaN, 3))
                        wrong ??= $"line {move.Line + 1}: a part is cut off, and stays";
                    if (gone)
                        sheet.DropRightOf(cut);
                }
                double Told(CollisionKind kind) => run.Collisions.Where(c => c.Line == move.Line && c.Kind == kind && c is { IfEachAxis: false, Assumed: false }).Select(c => c.Depth).DefaultIfEmpty(0).Max();
                void Compare(string what, double told, Sheet of, IEnumerable<IReadOnlyList<TurnPoint>> shapes, bool both, double squares)
                {
                    var all = shapes.ToList();
                    bool deep = all.Any(s => of.Meets(move, s, 1.5 * squares, both)), near = all.Any(s => of.Meets(move, s, -1.5 * squares, both));
                    if (deep && told == 0)
                        wrong ??= $"line {move.Line + 1}: {what} is hit, and nothing says it";
                    if (!near && told > 3 * squares)
                        wrong ??= $"line {move.Line + 1}: {what} is said to be hit {Text(told)} deep, and is clear";
                    (hits, clear) = (hits + (deep ? 1 : 0), clear + (near ? 0 : 1));
                }
                void Behind()
                {
                    foreach (var (part, kind) in new[] { (ToolPart.Shank, CollisionKind.Shank), (ToolPart.Holder, CollisionKind.Holder) })
                        Compare($"the bar by the {part}", Told(kind), sheet, parts.Skip(1).Where(p => p.Part == part).Select(p => p.Shape), true, 0.2);
                }
                // The other way of a rapid: both axes at the same speed until one of them is there. Looked at where the straight one is clear.
                var (dx, dz) = (move.End.X - move.Start.X, move.End.Z - move.Start.Z);
                double first = Math.Min(Math.Abs(dx), Math.Abs(dz));
                var corner = move.Start + new Vec3(Math.Sign(dx) * first, 0, Math.Sign(dz) * first);
                Move[] corners = move.IsRapid && first > 0.05 && Math.Abs(Math.Abs(dx) - Math.Abs(dz)) > 0.05 ? [move with { End = corner }, move with { Start = corner }] : [];
                void Other(string what, bool straight, double told, Sheet of, IEnumerable<IReadOnlyList<TurnPoint>> shapes, bool both, double squares)
                {
                    if (corners.Length == 0 || straight)
                        return;
                    var all = shapes.ToList();
                    bool deep = corners.Any(c => all.Any(s => of.Meets(c, s, 1.5 * squares, both))), near = corners.Any(c => all.Any(s => of.Meets(c, s, -1.5 * squares, both)));
                    if (deep && told == 0)
                        wrong ??= $"line {move.Line + 1}: {what} is hit with each axis at its own speed, and nothing says it";
                    if (!near && told > 3 * squares)
                        wrong ??= $"line {move.Line + 1}: {what} is said to be hit {Text(told)} deep with each axis at its own speed, and is clear";
                    elsewhereHits += deep ? 1 : 0;
                }
                double ToldOther(CollisionKind kind) => run.Collisions.Where(c => c.Line == move.Line && c.Kind == kind && c.IfEachAxis).Select(c => c.Depth).DefaultIfEmpty(0).Max();
                if (move.IsRapid)
                {
                    Compare("the bar at rapid", Told(CollisionKind.Rapid), sheet, [parts[0].Shape], turns, 0.2);
                    Other("the bar at rapid", Told(CollisionKind.Rapid) > 0, ToldOther(CollisionKind.Rapid), sheet, [parts[0].Shape], turns, 0.2);
                    if (Told(CollisionKind.Rapid) == 0)
                    {
                        foreach (var (part, kind) in new[] { (ToolPart.Shank, CollisionKind.Shank), (ToolPart.Holder, CollisionKind.Holder) })
                            Other($"the bar by the {part}", Told(kind) > 0, ToldOther(kind), sheet, parts.Skip(1).Where(p => p.Part == part).Select(p => p.Shape), true, 0.2);
                    }
                }
                if (turns)
                    Behind();
                sheet.Cut(move, parts[0].Shape, turns);
                if (!turns)
                    Behind();
                foreach (var (what, of, tailed) in new[] { ("the chuck", held, false), ("the tailstock", tailstock, true) })
                {
                    double told = fixture.Hits.Where(h => h.Line == move.Line && h.Tailstock == tailed && !h.IfEachAxis).Select(h => h.Depth).DefaultIfEmpty(0).Max();
                    bool other = fixture.Hits.Any(h => h.Line == move.Line && h.Tailstock != tailed); // only the deeper of the two is told
                    if (!other || told > 0)
                        Compare(what, told, of, parts.Select(p => p.Shape), true, 0.5);
                    // On that way too only the deeper of the two is told, and nothing where the straight one hits.
                    double elsewhere = fixture.Hits.Where(h => h.Line == move.Line && h.Tailstock == tailed && h.IfEachAxis).Select(h => h.Depth).DefaultIfEmpty(0).Max();
                    if (elsewhere > 0 || !fixture.Hits.Any(h => h.Line == move.Line && (h.Tailstock != tailed || !h.IfEachAxis)))
                        Other(what, told > 0, elsewhere, of, parts.Select(p => p.Shape), true, 0.5);
                }
            }
            wrong ??= sheet.Difference((z, r) => run.Result.SolidAt(z, r));
            Assert.True(wrong is null, $"Part {number}, {control}: {wrong}\n\n{program}");
        }
        Assert.True(hits > TurnedCrashes && clear > TurnedCrashes && elsewhereHits > 3, $"{hits} hits, {clear} clear, {elsewhereHits} only with each axis at its own speed");
    }

    /// <summary>Half a section through round things, in small squares.</summary>
    private sealed class Sheet
    {
        private readonly bool[,] _solid;
        private readonly double _z, _r, _size;

        public Sheet(double fromZ, double toZ, double fromR, double toR, double size, Func<double, double, bool> solid)
        {
            (_z, _r, _size) = (fromZ + 0.0137, fromR + 0.0137, size); // no middle of a square on an edge of a cut
            _solid = new bool[(int)((toZ - fromZ) / size), Math.Max((int)((toR - fromR) / size), 0)];
            for (int i = 0; i < _solid.GetLength(0); i++)
            {
                for (int j = 0; j < _solid.GetLength(1); j++)
                    _solid[i, j] = solid(_z + (i + 0.5) * size, _r + (j + 0.5) * size);
            }
        }

        public void Cut(Move move, IReadOnlyList<TurnPoint> shape, bool both) => Look(move, shape, 0, both, (i, j) =>
        {
            _solid[i, j] = false;
            return false;
        });

        /// <summary>Whether nothing is left across the bar at a Z (or, without one, anywhere between two pieces) in so many rows of squares.</summary>
        public bool IsCutThrough(double z, int rows)
        {
            bool Empty(int i) => i >= 0 && i < _solid.GetLength(0) && !Enumerable.Range(0, _solid.GetLength(1)).Any(j => _solid[i, j]);
            int length = _solid.GetLength(0);
            if (!double.IsNaN(z))
                return Enumerable.Range((int)((z - _z) / _size) - 1, 4).Any(Empty);
            int first = Enumerable.Range(0, length).FirstOrDefault(i => !Empty(i), length), last = Enumerable.Range(0, length).LastOrDefault(i => !Empty(i), -1);
            return Enumerable.Range(first, Math.Max(last - first, 0)).Any(i => Enumerable.Range(i, rows).All(Empty));
        }

        public void DropRightOf(double z)
        {
            for (int i = Math.Max((int)((z - _z) / _size), 0); i < _solid.GetLength(0); i++)
            {
                for (int j = 0; j < _solid.GetLength(1); j++)
                    _solid[i, j] = false;
            }
        }

        /// <summary>Whether a square lies in the shape somewhere along the move, by at least so much from its edges.</summary>
        public bool Meets(Move move, IReadOnlyList<TurnPoint> shape, double inside, bool both) => Look(move, shape, inside, both, (_, _) => true);

        private bool Look(Move move, IReadOnlyList<TurnPoint> shape, double inside, bool both, Func<int, int, bool> found)
        {
            double dz = move.End.Z - move.Start.Z, dr = move.End.X - move.Start.X;
            // Each edge with its side, whichever way round the outline goes.
            double middleZ = shape.Average(p => p.Z), middleR = shape.Average(p => p.R);
            var edges = new List<(double Z, double R, double At)>();
            for (int k = 0; k < shape.Count; k++)
            {
                var (a, b) = (shape[k], shape[(k + 1) % shape.Count]);
                double length = Math.Sqrt((b.Z - a.Z) * (b.Z - a.Z) + (b.R - a.R) * (b.R - a.R));
                if (length < 1e-9)
                    continue;
                double z = (b.R - a.R) / length, r = (a.Z - b.Z) / length, at = z * a.Z + r * a.R;
                edges.Add(z * middleZ + r * middleR > at ? (-z, -r, -at) : (z, r, at));
            }
            double low = shape.Min(p => p.Z) + Math.Min(move.Start.Z, move.End.Z) + Math.Min(inside, 0), high = shape.Max(p => p.Z) + Math.Max(move.Start.Z, move.End.Z) - Math.Min(inside, 0);
            for (int i = Math.Max((int)((low - _z) / _size) - 1, 0); i < Math.Min((high - _z) / _size + 1, _solid.GetLength(0)); i++)
            {
                for (int j = 0; j < _solid.GetLength(1); j++)
                {
                    if (!_solid[i, j])
                        continue;
                    double z = _z + (i + 0.5) * _size - move.Start.Z, r = _r + (j + 0.5) * _size;
                    if ((In(z, r - move.Start.X) || both && In(z, -r - move.Start.X)) && found(i, j))
                        return true;
                }
            }
            return false;

            // The stretch of the move in which the point is on the inner side of all edges.
            bool In(double z, double r)
            {
                double from = 0, to = 1;
                foreach (var (ez, er, at) in edges)
                {
                    double now = ez * z + er * r - at + inside, gone = ez * dz + er * dr; // now − t · gone ≤ 0
                    if (Math.Abs(gone) < 1e-12)
                    {
                        if (now > 0)
                            return false;
                    }
                    else if (gone > 0)
                    {
                        from = Math.Max(from, now / gone);
                    }
                    else
                    {
                        to = Math.Min(to, now / gone);
                    }
                    if (from > to)
                        return false;
                }
                return true;
            }
        }

        /// <summary>A square that is solid here and not there, or the other way, with the same all round it.</summary>
        public string? Difference(Func<double, double, bool> other)
        {
            for (int i = 1; i < _solid.GetLength(0) - 1; i++)
            {
                for (int j = 1; j < _solid.GetLength(1) - 1; j++)
                {
                    bool solid = _solid[i, j], same = true;
                    for (int k = 0; k < 9 && same; k++)
                        same = _solid[i - 1 + k / 3, j - 1 + k % 3] == solid;
                    double z = _z + (i + 0.5) * _size, r = _r + (j + 0.5) * _size;
                    if (same && other(z, r) != solid)
                        return $"at Z{Text(z)}, radius {Text(r)} there is {(solid ? "nothing left" : "material left")}";
                }
            }
            return null;
        }
    }
}
