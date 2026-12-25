using System.Globalization;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// Milling programs with moves anywhere round and through a stock, clamps and the chuck of a rotary table. Beside CutSight the test looks for
/// itself, at points thrown into the way of each part of the tool, whether there is material or a clamp. A program is made of
/// moves that are surely clear, and every other one ends with a move that surely is not: that crash has to be told, on its line
/// and as what it is, and nothing else.
/// </summary>
public partial class RandomProgramTests
{
    private const int MillCrashes = 25;

    [Theory]
    [InlineData("fanuc", false)]
    [InlineData("haas", false)]
    [InlineData("haas", true)]
    [InlineData("fanuc", true)]
    [InlineData("linuxcnc", false)]
    [InlineData("heidenhain-iso", false)]
    [InlineData("klartext", false)]
    [InlineData("philips-432", false)]
    public void Tools_of_a_mill_hit_what_is_in_their_way(string control, bool table)
    {
        var told = new Dictionary<string, int>();
        int silent = 0;
        for (int number = 0; number < MillCrashes; number++)
        {
            var made = new Crash(control, table, number);
            var path = Run(made.Program, control == "klartext" ? "heidenhain-iso" : control);
            string context = $"{control} crash {number}{(table ? " on a table" : "")}, ";
            string? wrong = WrongMessage(path);
            Assert.True(wrong is null, $"{context}{wrong}\n{made.Program}");
            var found = CrashesOf(path);
            // A corner that is only just touched can lie between all the points of the test.
            if (found.Exists(f => f.Depth < 0.6 && (f.Line != made.Line || !made.Perhaps.Contains(f.Kind))))
                continue;
            var other = found.Where(f => f.Line != made.Line).ToList();
            Assert.True(other.Count == 0, $"{context}clear, but told: {string.Join("; ", other.Select(f => $"line {f.Line + 1} {f.Kind} {f.Depth:0.###}"))}\n{made.Program}");
            var kinds = found.Select(f => f.Kind).Distinct().ToList();
            foreach (string kind in made.Kinds)
                Assert.True(kinds.Contains(kind), $"{context}line {made.Line + 1}: not told that it is {kind}; told: {string.Join(' ', kinds)}\n{made.Program}");
            foreach (string kind in kinds.Except(made.Kinds))
                Assert.True(made.Perhaps.Contains(kind), $"{context}line {made.Line + 1}: told {kind}, but it is {string.Join(' ', made.Kinds)}\n{made.Program}");
            foreach (string kind in made.Kinds)
                told[kind] = told.GetValueOrDefault(kind) + 1;
            silent += made.Line < 0 ? 1 : 0;
        }
        foreach (string kind in table ? ["rapid", "holder", "chuck"] : new[] { "rapid", "holder", "fixture" })
            Assert.True(told.GetValueOrDefault(kind) > 1, $"{control}: only {told.GetValueOrDefault(kind)} with {kind}");
        Assert.True(silent > MillCrashes / 6, $"only {silent} without a crash");
    }

    private static List<(int Line, string Kind, double Depth)> CrashesOf(Toolpath path)
    {
        var stock = StockBox.Automatic(path)!;
        var run = MaterialSimulation.Run(path, stock, Crash.Cells);
        var fixture = path.Settings?.Fixture ?? SimpleFixture.None;
        return [.. run.Collisions.Concat(run.RapidCollisions).Select(c => (c.Line, c.Kind.ToString().ToLowerInvariant() + (c.IfEachAxis ? "?" : ""), c.Depth)),
            .. FixtureCheck.Run(path, fixture, stock).Hits.Select(h => (h.Line, (h.Chuck ? "chuck" : "fixture") + (h.IfEachAxis ? "?" : ""), h.Depth))];
    }

    /// <summary>A program made at random, and what the test itself says of it.</summary>
    private sealed class Crash
    {
        public const int Cells = 250;

        /// <summary>What is nearer than this is left out, mm: along the sides the cells of the stock, in height next to nothing.</summary>
        private const double Side = 1.2, High = 0.06;

        /// <summary>Part of a tool, from one height over its tip to another.</summary>
        private readonly record struct Piece(string Kind, double Radius, double Low, double High);

        /// <summary>A straight way of the tip, with the angle of the table.</summary>
        private readonly record struct Way(Vec3 From, Vec3 To, double Angle, bool Rapid);

        private readonly record struct Solid(Vec3 Low, Vec3 High, double Radius)
        {
            /// <summary>Inside, and further from the sides than so much.</summary>
            public bool Has(Vec3 p, double by, double high) => p.Z > Low.Z + high && p.Z < High.Z - high
                && (Radius > 0 ? Math.Sqrt(Math.Pow(p.X - Low.X, 2) + Math.Pow(p.Y - Low.Y, 2)) < Radius - by
                    : p.X > Low.X + by && p.X < High.X - by && p.Y > Low.Y + by && p.Y < High.Y - by);
        }

        private readonly Random _random;
        private readonly bool _table, _bar;
        private readonly Solid _stock;
        private readonly double _barRadius;
        private readonly List<Solid> _clamps = [];
        private readonly (double Face, double Jaws, double JawRadius, double Radius)? _chuck;
        private readonly List<(Way Way, Piece Cutter)> _cuts = [];
        private readonly bool _eachAxis, _highFirst;

        public string Program { get; }

        /// <summary>The line of the crash, zero-based; −1 without one.</summary>
        public int Line { get; private set; } = -1;

        /// <summary>What has to be told, and what may be told too.</summary>
        public HashSet<string> Kinds { get; } = [];
        public HashSet<string> Perhaps { get; } = [];

        private double Number(double from, double to) => Math.Round(from + _random.NextDouble() * (to - from), 1);

        public Crash(string control, bool table, int number)
        {
            _random = new Random(number * 31 + 7);
            _table = table;
            _eachAxis = control is "fanuc" or "haas";
            _highFirst = control == "philips-432";
            bool heidenhain = control is "heidenhain-iso" or "klartext";
            _bar = table && number % 2 == 0;
            string F(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
            var lines = new List<string>();
            void Set(FormattableString text) => lines.Add(heidenhain ? "; CUTSIGHT " + F(text) : "(CUTSIGHT " + F(text) + ")");

            double x = Number(60, 90), y = Number(40, 70), z = Number(30, 50);
            if (_bar)
            {
                _barRadius = Number(20, 30);
                _stock = new Solid(new(-x, -_barRadius, -_barRadius), new(0, _barRadius, _barRadius), 0);
                Set($"STOCK D{2 * _barRadius} X{-x} X0");
            }
            else
            {
                // On a table the part stands about the axis, which is that of X.
                _stock = table ? new Solid(new(-x, -y / 2, -z / 2), new(0, y / 2, z / 2), 0) : new Solid(new(0, 0, -z), new(x, y, 0), 0);
                Set($"STOCK X{_stock.Low.X} Y{_stock.Low.Y} Z{_stock.Low.Z} X{_stock.High.X} Y{_stock.High.Y} Z{_stock.High.Z}");
            }
            if (table)
            {
                double jaws = Number(12, 25), over = Number(60, 90), body = Number(over, 130);
                _chuck = (-x + 12, jaws, over / 2, body / 2);
                Set($"CHUCK D{body} X{-x + 12} L{jaws} J{over}");
            }
            else
            {
                double top = Number(5, 25), wide = Number(10, 25), from = Number(0, y - 20);
                _clamps.Add(new Solid(new(-20, from, -z), new(10, from + wide, top), 0));
                Set($"CLAMP X-20 Y{from} Z{-z} X10 Y{from + wide} Z{top}");
                double round = Number(6, 12), up = Number(5, 40), at = Number(0, y);
                _clamps.Add(new Solid(new(x + round + 4, at, -z), new(0, 0, up), round));
                Set($"CLAMP D{2 * round} X{x + round + 4} Y{at} Z{-z} Z{up}");
            }
            var tools = new List<Piece[]>();
            for (int tool = 1; tool <= 2; tool++)
            {
                double radius = _random.Next(2) == 0 ? 5 : 8, flutes = Number(8, 22), shank = _random.Next(3) == 0 ? radius + 2 : radius, reach = flutes + Number(3, 12);
                double holder = Number(12, 22), nut = Number(15, 30);
                Set($"T{tool} D{2 * radius} FL{flutes} SO{reach}{(shank > radius ? $" SH{2 * shank}" : "")} HOLDER D{2 * holder} L{nut} D{2 * holder + 14} L30");
                tools.Add([new("rapid", radius, 0, flutes), new("shank", shank, flutes, reach), new("holder", holder, reach, reach + nut), new("holder", holder + 7, reach + nut, 500)]);
            }
            if (!heidenhain && control != "philips-432")
                lines.Add("G21");

            double free = (table ? Math.Max(_bar ? _barRadius : Math.Sqrt(y * y + z * z) / 2, _chuck!.Value.Radius) : 40) + 10;
            // The crash it ends with, if any.
            string? crash = _random.Next(5) switch { 0 => "rapid", 1 => "shank", 2 => "holder", 3 => table ? "chuck" : "fixture", _ => null };
            var place = new Vec3(0, 0, 0);
            double angle = 0;
            if (control == "klartext")
                lines.AddRange(["0 BEGIN PGM CRASH MM", F($"1 BLK FORM 0.1 Z X{_stock.Low.X} Y{_stock.Low.Y} Z{_stock.Low.Z}"), F($"2 BLK FORM 0.2 X{_stock.High.X} Y{_stock.High.Y} Z{_stock.High.Z}")]);
            else if (control == "philips-432")
                lines.AddRange(["%PM9001", "N9001", "G17 G71 G90 G54"]);
            else if (control == "heidenhain-iso")
                lines.AddRange(["%CRASH G71 *", F($"G30 G17 X{_stock.Low.X} Y{_stock.Low.Y} Z{_stock.Low.Z} *"), F($"G31 G90 X{_stock.High.X} Y{_stock.High.Y} Z{_stock.High.Z} *")]);
            string end = control == "heidenhain-iso" ? " *" : "";

            void Move(Vec3 to, bool rapid) => lines.Add(control switch
            {
                "klartext" => F($"L X{to.X:0.0} Y{to.Y:0.0} Z{to.Z:0.0} R0 ") + (rapid ? "FMAX" : "F500"),
                "heidenhain-iso" => F($"{(rapid ? "G00" : "G01")} G40 X{to.X:0.0} Y{to.Y:0.0} Z{to.Z:0.0}{(rapid ? "" : " F500")} *"),
                "philips-432" => F($"{(rapid ? "G0" : "G1")} X{to.X:0.0} Y{to.Y:0.0} Z{to.Z:0.0}{(rapid ? "" : " F500")}"),
                _ => F($"{(rapid ? "G00" : "G01")} X{to.X:0.0} Y{to.Y:0.0} Z{to.Z:0.0}{(rapid ? "" : " F500")}"),
            });

            for (int tool = 1; tool <= 2 && Line < 0; tool++)
            {
                var parts = tools[tool - 1];
                string head = control switch { "klartext" => $"TOOL CALL {tool} Z S3000", "heidenhain-iso" => $"T{tool} G17 S3000 *", "philips-432" => $"T{tool} M6", _ => $"T{tool} M6" };
                lines.Add(head);
                if (control != "klartext")
                    lines.Add((heidenhain ? "M03" : "S3000 M3") + end);
                // Over everything first; where the tool comes from does not matter there.
                double start = Number(_stock.Low.X, _stock.High.X), side = Number(_stock.Low.Y, _stock.High.Y);
                double home = free + 60;
                if (heidenhain)
                    lines.Add(control == "klartext" ? F($"L Z{home:0.0} R0 FMAX M3") : F($"G00 G40 G90 Z{home:0.0} *"));
                else if (control != "philips-432")
                    lines.Add(F($"G00 G43 H{tool} Z{home:0.0}"));
                else
                    lines.Add(F($"G0 Z{home:0.0}"));
                place = new Vec3(start, side, home);
                Move(place, true);
                int steps = 0;
                for (int tries = 0; tries < 150 && steps < 9; tries++)
                {
                    if (table && steps > 0 && place.Z >= home - 1e-9 && _random.Next(3) == 0)
                    {
                        angle = One(0, 90, 180, 270, 30, 45, -90, 360, 17.5);
                        lines.Add(F($"G00 A{angle}"));
                        steps++;
                        continue;
                    }
                    var to = _random.Next(5) switch
                    {
                        0 => place with { Z = home },
                        1 => place with { Z = Number(_stock.Low.Z - 5, _stock.High.Z + 15) },
                        2 => place with { X = Number(_stock.Low.X - 25, _stock.High.X + 25) },
                        3 => place with { X = Number(_stock.Low.X - 25, _stock.High.X + 25), Y = Number(_stock.Low.Y - 25, _stock.High.Y + 25) },
                        _ => new Vec3(Number(_stock.Low.X - 25, _stock.High.X + 25), Number(_stock.Low.Y - 25, _stock.High.Y + 25), Number(_stock.High.Z - 20, _stock.High.Z + 20)),
                    };
                    bool rapid = _random.Next(2) == 0;
                    if (Vec3.Distance(place, to) < 1)
                        continue;
                    var (sure, perhaps) = Meets(new Way(place, to, angle, rapid), parts);
                    if (perhaps.Count > 0 && (steps < 3 || crash is null || !sure.Any(k => k.TrimEnd('?') == crash)))
                        continue;
                    Move(to, rapid);
                    steps++;
                    if (perhaps.Count > 0)
                    {
                        Line = lines.Count - 1;
                        Kinds.UnionWith(sure);
                        Perhaps.UnionWith(perhaps);
                        break;
                    }
                    _cuts.Add((new Way(place, to, angle, rapid), parts[0]));
                    place = to;
                }
                if (Line < 0)
                    Move(place with { Z = home }, false);
            }
            lines.Add(control switch { "klartext" => "END PGM CRASH MM", "heidenhain-iso" => "N99999999 %CRASH G71 *", _ => "M30" });
            Program = string.Join("\n", lines);

            T One<T>(params T[] of) => of[_random.Next(of.Length)];
        }

        /// <summary>What a move surely runs into, and what it may run into when everything is a little larger.</summary>
        private (HashSet<string> Sure, HashSet<string> Perhaps) Meets(Way way, Piece[] tool)
        {
            var sure = new HashSet<string>();
            var perhaps = new HashSet<string>();
            if (_highFirst && way.Rapid)
            {
                // Its rapids go up before they go along, and down after that.
                var corner = way.To.Z > way.From.Z ? way.From with { Z = way.To.Z } : way.To with { Z = way.From.Z };
                One(way with { To = corner }, "");
                One(way with { From = corner }, "");
            }
            else
            {
                One(way, "");
            }
            if (_eachAxis && way.Rapid)
            {
                // Each axis at the same speed until it is there.
                var (d, at) = (way.To - way.From, way.From);
                foreach (double t in new[] { Math.Abs(d.X), Math.Abs(d.Y), Math.Abs(d.Z) }.Order())
                {
                    double Step(double all) => Math.Abs(all) <= t ? all : Math.Sign(all) * t;
                    var next = way.From + new Vec3(Step(d.X), Step(d.Y), Step(d.Z));
                    if (Vec3.Distance(at, next) > 1e-9)
                        One(way with { From = at, To = next }, "?");
                    at = next;
                }
            }
            // The other way of a rapid is only looked at where the straight one is clear.
            foreach (string kind in perhaps.Where(k => !k.EndsWith('?')).ToList())
                sure.Remove(kind + "?");
            return (sure, perhaps);

            void One(Way w, string mark)
            {
                foreach (var piece in tool)
                {
                    string material = piece.Kind;
                    foreach (var p in Points(w, piece, -Side, -High))
                    {
                        // The flutes take away what is in their way on a feed move, and a little of it may be left beside.
                        if (material != "rapid" || w.Rapid)
                        {
                            if (InStock(p, Side, High, w.Angle))
                                (material != "rapid" && Covers(w, tool[0], p, Side, High) ? perhaps : sure).Add(material + mark);
                        }
                        if (InFixture(p, Side, High))
                            sure.Add((_table ? "chuck" : "fixture") + mark);
                    }
                    foreach (var p in Points(w, piece, Side, High))
                    {
                        if ((material != "rapid" || w.Rapid) && InStock(p, -Side, -High, w.Angle))
                            perhaps.Add(material + mark);
                        if (InFixture(p, -Side, -High))
                            perhaps.Add((_table ? "chuck" : "fixture") + mark);
                    }
                }
                perhaps.UnionWith(sure);
            }
        }

        private const int Throws = 3000;

        /// <summary>Points in the way of a piece of the tool that is so much larger, as the machine has them. Half of them near its rim and its lower face.</summary>
        private IEnumerable<Vec3> Points(Way way, Piece piece, double by, double high)
        {
            double r = piece.Radius + by, low = piece.Low - high, top = Math.Min(piece.High, 150) + high;
            if (r <= 0 || top <= low)
                yield break;
            for (int i = 0; i < Throws; i++)
            {
                double t = i % 10 == 0 ? 1 : i % 10 == 1 ? 0 : _random.NextDouble(), turn = _random.NextDouble() * Math.Tau;
                double at = r * (i % 2 == 0 ? 1 - 1e-6 : Math.Sqrt(_random.NextDouble())), z = i % 4 < 2 ? low + 1e-6 : low + (top - low) * _random.NextDouble();
                var p = Vec3.Lerp(way.From, way.To, t);
                yield return new Vec3(p.X + at * Math.Cos(turn), p.Y + at * Math.Sin(turn), p.Z + z);
            }
        }

        /// <summary>A piece of the tool goes over a point with more than so much to spare.</summary>
        private static bool Covers(Way way, Piece piece, Vec3 p, double by, double high)
        {
            // The heights first, then the nearest place of the way between them.
            var d = way.To - way.From;
            double r = piece.Radius - by, from = 0, to = 1;
            double low = p.Z - piece.High + high - way.From.Z, up = p.Z - piece.Low - high - way.From.Z; // where the tip may be
            if (Math.Abs(d.Z) < 1e-9)
            {
                if (low > 0 || up < 0)
                    return false;
            }
            else
            {
                (double a, double b) = (low / d.Z, up / d.Z);
                (from, to) = (Math.Max(from, Math.Min(a, b)), Math.Min(to, Math.Max(a, b)));
            }
            if (r <= 0 || from > to)
                return false;
            double flat = d.X * d.X + d.Y * d.Y, x = p.X - way.From.X, y = p.Y - way.From.Y;
            double near = Math.Clamp(flat < 1e-12 ? from : (x * d.X + y * d.Y) / flat, from, to);
            return Math.Pow(x - d.X * near, 2) + Math.Pow(y - d.Y * near, 2) < r * r;
        }

        /// <summary>A place of the machine with the table at an angle, on the part: A90 brings the front, −Y, up.</summary>
        private static Vec3 OnPart(Vec3 p, double angle)
        {
            double a = angle * Math.PI / 180;
            return new Vec3(p.X, p.Y * Math.Cos(a) - p.Z * Math.Sin(a), p.Y * Math.Sin(a) + p.Z * Math.Cos(a));
        }

        private static Vec3 OnMachine(Vec3 p, double angle) => OnPart(p, -angle);

        /// <summary>There is material left, and so much more round it.</summary>
        private bool InStock(Vec3 place, double by, double high, double angle)
        {
            var p = OnPart(place, angle);
            // Turned, the cells of the stock are at the top too.
            double up = _table ? by * Math.Sign(high) * Math.Sign(by) : high;
            bool inside = _bar ? p.X > _stock.Low.X + by && p.X < _stock.High.X - by && Math.Sqrt(p.Y * p.Y + p.Z * p.Z) < _barRadius - by : _stock.Has(p, by, up);
            return inside && !_cuts.Exists(c => Covers(c.Way, c.Cutter, OnMachine(p, c.Way.Angle), -by, _table && c.Way.Angle != angle ? -Math.Abs(by) * Math.Sign(by) : -high));
        }

        private bool InFixture(Vec3 p, double by, double high)
        {
            if (_chuck is not var (face, jaws, over, radius))
                return _clamps.Exists(c => c.Has(p, by, high));
            double r = Math.Sqrt(p.Y * p.Y + p.Z * p.Z);
            return p.X < face - by && p.X > face - jaws + by && r < over - by || p.X < face - jaws - by && p.X > face - jaws - 60 + by && r < radius - by;
        }
    }
}
