using System.Globalization;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// Lathe programs at random without cycles: lines, arcs, angles, chamfers and rounds, threads, loops, subprograms, work offsets, G52 and G50,
/// in diameters, absolute and incremental, mm and inches. The test keeps its own list of the moves, with the time that each takes at a fixed
/// speed or with G96.
/// </summary>
public partial class RandomProgramTests
{
    private const int LathePrograms = 100;

    [Theory]
    [InlineData("fanuc-lathe", false)]
    [InlineData("fanuc-lathe", true)]
    [InlineData("haas-lathe", false)]
    public void Lathe_program_makes_its_moves(string control, bool systemB)
    {
        for (int number = 0; number < LathePrograms; number++)
        {
            var writer = new LatheWriter(number, control == "haas-lathe", systemB);
            string program = writer.Program();
            var path = Run(program, control);
            string? wrong = WrongMessage(path);
            var moves = path.Moves.Skip(1).ToList(); // the first comes from home
            for (int i = 0; wrong is null && i < Math.Max(moves.Count, writer.Moves.Count); i++)
            {
                if (i >= moves.Count || i >= writer.Moves.Count)
                {
                    wrong = $"{moves.Count} moves, not {writer.Moves.Count}";
                    break;
                }
                var (move, meant) = (moves[i], writer.Moves[i]);
                string at = $"line {move.Line + 1}, move {i + 1}: ";
                if ((Seen(move.Start) - meant.From).Length > 1e-3 || (Seen(move.End) - meant.To).Length > 1e-3)
                    wrong = $"{at}from {Seen(move.Start)} to {Seen(move.End)}, not from {meant.From} to {meant.To}";
                else if (move.IsRapid != (meant.Minutes == 0) || move.IsArc != meant.Center is not null)
                    wrong = $"{at}{move.Kind}";
                else if (meant.Center is { } c && ((Seen(move.Center) - c).Length > 2e-3 || move.Kind == MoveKind.ArcCounterClockwise != meant.Ccw))
                    wrong = $"{at}{move.Kind} about {Seen(move.Center)}, not {(meant.Ccw ? "counter-clockwise" : "clockwise")} about {c}";
                else if (meant.Minutes > 0 && Math.Abs(move.Length / move.Feed / meant.Minutes - 1) > 0.01)
                    wrong = $"{at}takes {Text(move.Length / move.Feed)} min, not {Text(meant.Minutes)}";
                else if ((move.Turning?.IsThread ?? false) != meant.Thread)
                    wrong = $"{at}{(meant.Thread ? "is no thread" : "is a thread")}";
            }
            Assert.True(wrong is null, $"Part {number}, {control}: {wrong}\n\n{program}");
        }
    }

    private static P2 Seen(Vec3 p) => new(p.Z, p.X);

    /// <summary>A move as it is meant; X is Z of the lathe and Y the radius. No minutes: at rapid.</summary>
    private sealed record LatheMove(P2 From, P2 To, P2? Center, bool Ccw, double Minutes, bool Thread);

    private sealed class LatheWriter(int number, bool haas, bool systemB)
    {
        private readonly Random _random = new(number * 31 + 7);
        private readonly bool _inch = number % 3 == 1;
        private readonly List<string> _text = [], _subprograms = [];
        private readonly P2[] _work = new P2[6];
        private P2 _at = new(20, 70), _local, _moved;
        private int _workNow, _comment;
        private bool _perTurn = true, _constant, _step;
        private double _feed = 0.2, _speed = 800, _cutting = 150, _limit = 2500;
        private string? _motion;

        public List<LatheMove> Moves { get; } = [];

        private double Between(double from, double to) => Math.Round(from + _random.NextDouble() * (to - from), 3);
        private bool Maybe(int oneIn = 2) => _random.Next(oneIn) == 0;
        private string N(double mm) => (_inch ? mm / 25.4 : mm) is var v && Math.Abs(v) < 5e-8 ? "0.0" : v.ToString("0.0######", CultureInfo.InvariantCulture);
        private static string Angle(double degrees) => degrees.ToString("0.0########", CultureInfo.InvariantCulture);
        /// <summary>The zero in force, seen from that of G54, where the part is drawn.</summary>
        private P2 Zero => _work[_workNow] - _work[0] + _local + _moved;
        private P2 Anywhere() => new(Between(-60, 10), Between(8, 60));

        private P2 Far(P2 from, double least)
        {
            while (true)
            {
                var p = Anywhere();
                if ((p - from).Length > least)
                    return p;
            }
        }

        public string Program()
        {
            _text.Add(_inch ? "G20" : "G21");
            _text.Add(systemB ? "G90 G95" : "G99");
            for (int i = 0; i < 6; i++)
            {
                _work[i] = i == 0 && Maybe() ? default : new P2(Between(-30, 30), Between(-3, 3));
                _text.Add($"G10 L2 P{i + 1} X{N(2 * _work[i].Y)} Z{N(_work[i].X)}");
            }
            _text.Add($"{(systemB ? "G92" : "G50")} S2500");
            _text.Add(haas ? "T101" : "T0101");
            _text.Add("G54 G97 S800 M3");
            _text.Add($"G0 X{N(2 * (_at - Zero).Y)} Z{N((_at - Zero).X)}");
            _motion = "G0";
            _text.Add($"G1 X{N(2 * (_at - Zero).Y - 2)} F{N(0.2)}");
            _motion = "G1";
            Line(new P2(_at.X, _at.Y - 1));
            int steps = _random.Next(6, 16);
            for (int i = 0; i < steps; i++)
                Step();
            return string.Join("\n", ["%", "O0001", .. _text, "M30", .. _subprograms, "%"]);
        }

        // ------------------------------------------------------------ what is meant

        private double Minutes(Func<double, P2> at, double length, double lead = 0)
        {
            const int parts = 4000;
            double minutes = 0;
            for (int i = 0; i < parts; i++)
            {
                double radius = at((i + 0.5) / parts).Y - Zero.Y; // the control takes the X of the program for G96
                double turns = _constant ? Math.Min(_limit, _cutting * 1000 / (2 * Math.PI * radius)) : _speed;
                minutes += length / parts / (lead > 0 ? lead * turns : _perTurn ? _feed * turns : _feed);
            }
            return minutes;
        }

        private void Line(P2 to, bool rapid = false, double lead = 0)
        {
            var from = _at;
            double length = (to - from).Length;
            _at = to;
            if (length > 1e-6)
                Moves.Add(new LatheMove(from, to, null, false, rapid ? 0 : Minutes(t => from + (to - from) * t, length, lead), lead > 0));
        }

        private void Arc(P2 to, P2 center, bool ccw)
        {
            var from = _at;
            double radius = (from - center).Length, start = Math.Atan2(from.Y - center.Y, from.X - center.X);
            double sweep = Math.Atan2(to.Y - center.Y, to.X - center.X) - start;
            sweep = ccw ? (sweep <= 0 ? sweep + 2 * Math.PI : sweep) : sweep >= 0 ? sweep - 2 * Math.PI : sweep;
            _at = to;
            Moves.Add(new LatheMove(from, to, center, ccw, Minutes(t => center + new P2(Math.Cos(start + sweep * t), Math.Sin(start + sweep * t)) * radius, Math.Abs(sweep) * radius), false));
        }

        /// <summary>A line to a corner and one away from it, with the corner cut off or rounded.</summary>
        private void Cornered(P2 corner, P2 to, double size, bool round)
        {
            P2 before = (_at - corner) * (1 / (_at - corner).Length), after = (to - corner) * (1 / (to - corner).Length);
            double half = Math.Acos(Math.Clamp(before.X * after.X + before.Y * after.Y, -1, 1)) / 2, back = round ? size / Math.Tan(half) : size;
            var end = corner + after * back;
            Line(corner + before * back);
            if (round)
            {
                var middle = before + after;
                // To the left or to the right.
                bool left = before.X * after.Y - before.Y * after.X < 0;
                Arc(end, corner + middle * (size / Math.Sin(half) / middle.Length), left);
            }
            else
            {
                Line(end);
            }
            Line(to);
        }

        // ------------------------------------------------------------ how it is written

        /// <summary>The words of an end point: X and Z, or U and W, or a mix; in system B with G90 or G91 in front.</summary>
        private string End(P2 to, P2 from, bool x = true, bool z = true, string g = "")
        {
            var zero = Zero;
            string word = Motion(g);
            if (systemB)
            {
                bool step = Maybe(3);
                if (step != _step || Maybe(4))
                    word = (step ? "G91 " : "G90 ") + word;
                _step = step;
                var p = step ? to - from : to - zero;
                return word + (x ? $"X{N(2 * p.Y)} " : "") + (z ? $"Z{N(p.X)} " : "");
            }
            if (x)
                word += Maybe(3) ? $"U{N(2 * (to.Y - from.Y))} " : Maybe(6) ? $"X[{N(to.Y - zero.Y)}*2.] " : $"X{N(2 * (to.Y - zero.Y))} ";
            if (z)
                word += Maybe(3) ? $"W{N(to.X - from.X)} " : $"Z{N(to.X - zero.X)} ";
            return word;
        }

        private string Motion(string g)
        {
            bool same = g == _motion && Maybe();
            _motion = g;
            return same || g == "" ? "" : g + " ";
        }

        private void Add(string block) => _text.Add(block.TrimEnd());

        private void Step()
        {
            var from = _at;
            switch (_random.Next(13))
            {
                case 0:
                {
                    var to = Far(from, 1);
                    Add(End(to, from, g: "G0"));
                    Line(to, rapid: true);
                    break;
                }
                case 1 or 2:
                {
                    var to = Far(from, 1);
                    int kind = _random.Next(3);
                    if (kind == 1)
                        to = new P2(from.X, to.Y);
                    else if (kind == 2)
                        to = new P2(to.X, from.Y);
                    Add(End(to, from, kind != 2, kind != 1, "G1"));
                    Line(to);
                    break;
                }
                case 3 or 4:
                {
                    // An arc of less than a half circle, or with I and K also more; the centre above or below, and all of it above the axis.
                    double radius = Between(3, 30), start = Between(-3.1, 3.1), sweep = Between(0.2, Maybe() ? 2.9 : 5.5) * (Maybe() ? 1 : -1);
                    var center = from - new P2(Math.Cos(start), Math.Sin(start)) * radius;
                    if (center.Y - radius < 1)
                        break;
                    var to = center + new P2(Math.Cos(start + sweep), Math.Sin(start + sweep)) * radius;
                    string end = End(to, from, g: sweep > 0 ? "G3" : "G2");
                    Add(end + (Math.Abs(sweep) < 3 && Maybe() ? $"R{N(radius)}" : $"I{N(center.Y - from.Y)} K{N(center.X - from.X)}"));
                    Arc(to, center, sweep > 0);
                    break;
                }
                case 5: // the angle of the line and one of its ends
                {
                    var to = Far(from, 5);
                    double angle = Math.Atan2(to.Y - from.Y, to.X - from.X) * 180 / Math.PI;
                    bool x = Math.Abs(to.Y - from.Y) > 2, z = !x;
                    if (z && Math.Abs(to.X - from.X) < 2)
                        break;
                    Add(End(to, from, x, z, "G1") + (haas && Maybe() ? "A" : ",A") + Angle(angle));
                    Line(to);
                    break;
                }
                case 6 or 7: // a corner between any two lines, or lines known by their angle
                {
                    P2 corner = Far(from, 12), to = Far(corner, 12);
                    P2 a = (corner - from) * (1 / (corner - from).Length), b = (to - corner) * (1 / (to - corner).Length);
                    if (Math.Abs(a.X * b.Y - a.Y * b.X) < 0.4)
                        break;
                    bool round = Maybe(), angles = !haas && Maybe();
                    double size = Between(0.3, 2);
                    double Way(P2 way) => Math.Atan2(way.Y, way.X) * 180 / Math.PI;
                    if (angles)
                    {
                        Add($"{Motion("G1")},A{Angle(Way(a))} ,{(round ? "R" : "C")}{N(size)}");
                        // U and W of the second block count from the last point that is known.
                        Add($"{(systemB ? "G90 " : "")}X{N(2 * (to - Zero).Y)} Z{N((to - Zero).X)} ,A{Angle(Way(b))}");
                        _step = false;
                    }
                    else
                    {
                        Add(End(corner, from, g: "G1") + $",{(round ? "R" : "C")}{N(size)}");
                        Add(End(to, corner, g: "G1"));
                    }
                    Cornered(corner, to, size, round);
                    break;
                }
                case 8: // I, K, C or R between a shoulder and a cylinder
                {
                    bool alongX = Maybe();
                    var to = Far(from, 1);
                    if (Math.Abs(to.X - from.X) < 5 || Math.Abs(to.Y - from.Y) < 5)
                        break;
                    var corner = alongX ? new P2(from.X, to.Y) : new P2(to.X, from.Y);
                    bool round = Maybe();
                    double size = Between(0.3, 2), sign = alongX ? Math.Sign(to.X - from.X) : Math.Sign(to.Y - from.Y);
                    string word = round ? "R" : haas || Maybe() ? alongX ? "K" : "I" : "C";
                    Add(End(corner, from, alongX, !alongX, "G1") + word + N(size * sign));
                    Add(End(to, corner, !alongX, alongX, "G1"));
                    Cornered(corner, to, size, round);
                    break;
                }
                case 9: // a thread: F is the lead along the longer way
                {
                    var to = Far(from, 6);
                    if (Maybe())
                        to = new P2(to.X, from.Y);
                    if (Math.Abs(to.X - from.X) < 2)
                        break;
                    double lead = Between(0.5, 3), length = (to - from).Length;
                    Add(End(to, from, g: "G32") + $"F{N(lead)}");
                    _motion = null;
                    Line(to, lead: lead * length / Math.Max(Math.Abs(to.X - from.X), Math.Abs(to.Y - from.Y)));
                    _feed = _perTurn ? Between(0.05, 0.4) : Between(50, 400);
                    var next = Far(to, 1);
                    Add(End(next, to, g: "G1") + $"F{N(_feed)}");
                    Line(next);
                    break;
                }
                case 10: // the same steps again and again, in a loop or a subprogram
                {
                    int times = _random.Next(1, 4);
                    var steps = Enumerable.Range(0, _random.Next(1, 4)).Select(_ => new P2(Between(-4, 4), Between(-1.5, 1.5))).ToList();
                    if (from.Y < 25)
                        break;
                    var body = steps.Select(d => systemB ? $"G91 G1 X{N(2 * d.Y)} Z{N(d.X)}" : $"G1 U{N(2 * d.Y)} W{N(d.X)}").ToList();
                    if (Maybe())
                    {
                        Add("#1=0");
                        Add($"WHILE[#1LT{times}]DO1");
                        _text.AddRange(body);
                        Add("#1=#1+1");
                        Add("END1");
                    }
                    else
                    {
                        int name = 2000 + _comment++;
                        Add(haas ? $"M98 P{name} L{times}" : $"M98 P{times:000}{name}");
                        _subprograms.AddRange([$"O{name}", .. body, "M99"]);
                    }
                    for (int i = 0; i < times; i++)
                    {
                        foreach (var d in steps)
                            Line(_at + d);
                    }
                    (_motion, _step) = ("G1", true);
                    break;
                }
                case 11: // other zeros
                {
                    int kind = _random.Next(haas ? 2 : 3);
                    if (kind == 0)
                    {
                        _workNow = _random.Next(6);
                        Add($"G{54 + _workNow}");
                    }
                    else if (kind == 1)
                    {
                        _local = Maybe(3) ? default : new P2(Between(-10, 10), Between(-2, 2));
                        Add($"G52 X{N(2 * _local.Y)} Z{N(_local.X)}");
                    }
                    else
                    {
                        // The place where the tool is gets other numbers.
                        var before = from - Zero;
                        var named = before + new P2(Between(-10, 10), Between(-2, 2));
                        _moved += before - named;
                        Add($"{(systemB ? "G90 G92" : "G50")} X{N(2 * named.Y)} Z{N(named.X)}");
                        _step = false;
                    }
                    break;
                }
                default: // another feed and speed
                {
                    _perTurn = Maybe(3) ? !_perTurn : _perTurn;
                    _feed = _perTurn ? Between(0.05, 0.4) : Between(50, 400);
                    _constant = Maybe();
                    if (_constant)
                    {
                        if (Maybe())
                        {
                            _limit = _random.Next(500, 4000);
                            Add($"{(systemB ? "G92" : "G50")} S{_limit}");
                        }
                        int cutting = _random.Next(60, 300);
                        _cutting = _inch ? cutting * 0.3048 : cutting;
                        Add($"G96 S{cutting}");
                    }
                    else
                    {
                        _speed = _random.Next(200, 2000);
                        Add($"G97 S{_speed}");
                    }
                    var to = Far(from, 1);
                    Add($"{(systemB ? _perTurn ? "G95" : "G94" : _perTurn ? "G99" : "G98")} {End(to, from, g: "G1")}F{N(_feed)}");
                    Line(to);
                    break;
                }
            }
        }
    }
}
