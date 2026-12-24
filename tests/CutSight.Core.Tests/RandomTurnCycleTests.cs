using System.Globalization;
using System.Text;
using CutSight.Core.GCode;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// Parts made with the simple cycles of a lathe, at random: faced with G94, turned and bored with G90, grooved with G75, drilled with G83 or G74,
/// threaded with G76 or G92. The radius that is left, outside and in the bore, is worked out here from the figures of the cycles.
/// </summary>
public partial class RandomProgramTests
{
    private const int CyclePartsCount = 40;

    [Theory]
    [InlineData("fanuc-lathe")]
    [InlineData("haas-lathe")]
    public void Part_of_the_simple_turning_cycles_is_the_drawn_one(string control)
    {
        for (int number = 0; number < CyclePartsCount; number++)
        {
            var part = new CyclePart(number, control == "haas-lathe");
            string? wrong = part.Wrong(control);
            Assert.True(wrong is null, $"Part {number}, {control}: {wrong}\n\n{part.Program}");
        }
    }

    private sealed class CyclePart
    {
        private readonly Random _random;
        private readonly StringBuilder _text = new();
        private readonly bool _haas;

        private readonly double _bar, _front, _faceEnd, _faceSlope; // the bar, what the face takes off, and its cone
        private readonly double _thread, _crest, _height, _lead, _angle, _threadSlope, _threadStart;
        private readonly double _groove, _grooveFloor;
        private readonly double _body, _bodyEnd, _bodySlope;
        private readonly double _drill, _drillEnd, _bore, _boreEnd, _boreSlope;
        private readonly int _threadCuts, _moreCuts; // for Haas the least cut is a setting (99): with it there are fewer

        public string Program => _text.ToString();

        public CyclePart(int seed, bool haas)
        {
            _random = new Random(seed * 104729 + 7);
            _haas = haas;
            _bar = Number(24, 32);
            _front = Number(1, 2.5);
            double off = _bar + 1.5; // the radius of the start points outside

            // The face, down past the axis; its outer part may lie further back.
            Tool(1, "CNMG120400", off, _front + 2);
            double back = Chance(0.4) ? Number(0.3, 1.2) : 0;
            _faceSlope = back / (off + 0.5);
            _faceEnd = -0.5;
            Line($"G94 {X(-0.5, off)} {Z(_front / 2, _front + 2)}{(back > 0 ? (_haas ? " K" : " R") + N(-back) : "")} F0.2");
            Line("Z0.0");

            // The body, then the seat of the thread, each in cuts of its own.
            _thread = Number(14, 22);
            _groove = Number(4, 6);
            _bodyEnd = _thread + _groove + Number(6, 14);
            _body = Number(17, 20);
            double taper = Chance(0.5) ? -Number(0.4, 1.5) : 0;
            _crest = Math.Round(_body + taper - Number(0.3, 0.6), 3); // under the cone everywhere
            double start = 3;
            _bodySlope = taper / (start + _bodyEnd);
            Line($"G0 X{N(2 * off)} Z{N(start)}");
            Turn(_bar, _body, off, start, -_bodyEnd, taper);
            double threadTaper = Chance(0.4) ? -Number(0.3, 0.9) : 0;
            double seatEnd = _thread + _groove / 2;
            _threadStart = Number(4, 6);
            _threadSlope = threadTaper / (_threadStart + seatEnd);
            // The seat has the cone of the thread; its cut starts nearer.
            Line($"G0 X{N(2 * off)} Z{N(start)}");
            Turn(_body, _crest, off, start, -seatEnd, Math.Round(_threadSlope * (start + seatEnd), 4));

            // The groove behind the thread. The blade is set by its left corner.
            double blade = Number(2, 3.5);
            _grooveFloor = Math.Round(_crest - Number(2.2, 3.5), 3);
            Tool(2, FormattableString.Invariant($"GROOVE W{blade} R0"), off, -(_thread + blade));
            double peck = Number(0.8, 2), step = Math.Round(blade * Number(0.5, 0.95), 3);
            if (haas)
            {
                Line($"G75 {X(_grooveFloor, off)} {Z(-(_thread + _groove), -(_thread + blade))} I{N(peck)} K{N(step)} F0.1");
            }
            else
            {
                Line("G75 R0.3");
                Line($"G75 {X(_grooveFloor, off)} {Z(-(_thread + _groove), -(_thread + blade))} P{Micron(peck)} Q{Micron(step)} F0.1");
            }

            // The thread, up to the middle of the groove.
            _angle = Chance(0.5) ? 60 : 55;
            _lead = Number(1.5, 2.5);
            _height = Math.Round(_lead * Number(0.5, 0.65), 3);
            Tool(3, $"THREAD {_angle:0}DEG", _body + 1.5, _threadStart);
            string cone = threadTaper == 0 ? "" : (_haas ? " I" : " R") + N(threadTaper);
            double root = _crest - _height, first = Number(0.2, 0.35);
            if (Chance(0.4))
            {
                _threadCuts = 4;
                for (int i = 1; i <= _threadCuts; i++)
                {
                    double x = Math.Round(_crest - _height * Math.Sqrt(i / 4.0), 4);
                    Line(i == 1 ? $"G92 {X(x, _body + 1.5)} {Z(-seatEnd, _threadStart)}{cone} F{N(_lead)}" : $"X{N(2 * x)}");
                }
            }
            else if (haas)
            {
                Line($"G76 {X(root, _body + 1.5)} {Z(-seatEnd, _threadStart)} K{N(_height)} D{N(first)} A{_angle:0}{cone} F{N(_lead)}");
                (_threadCuts, _moreCuts) = (Cuts(_height, first, 0.0254), Cuts(_height, first, 0) + 1);
            }
            else
            {
                double finish = Number(0.03, 0.08), least = 0.05;
                int finishes = _random.Next(1, 4);
                Line($"G76 P{finishes:00}00{_angle:00} Q{Micron(least)} R{N(finish)}");
                Line($"G76 {X(root, _body + 1.5)} {Z(-seatEnd, _threadStart)}{cone} P{Micron(_height)} Q{Micron(first)} F{N(_lead)}");
                _threadCuts = Cuts(_height - finish, first, least) + finishes;
            }

            // The hole and the bore.
            _drill = Number(8, 9);
            _drillEnd = Number(25, 35);
            Tool(4, FormattableString.Invariant($"DRILL D{2 * _drill}"), 0, 5);
            double deep = Number(5, 12);
            if (!haas && Chance(0.4))
            {
                Line("G74 R1.0");
                Line($"G74 {Z(-_drillEnd, 5)} Q{Micron(deep)} F0.15");
            }
            else
            {
                Line($"G83 Z{N(-_drillEnd)} R{(haas ? "2.0" : "-3.0")} Q{(haas ? N(deep) : Micron(deep))} F0.15");
                Line("G80");
            }
            _bore = Number(9.8, 12);
            _boreEnd = Number(10, 20);
            double inside = Math.Round(_drill - 0.8, 3), boreTaper = Chance(0.5) ? Number(0.2, 0.9) : 0;
            _boreSlope = boreTaper / (2 + _boreEnd);
            Tool(5, "CCMT060200 ID", inside, 2);
            Turn(_drill, _bore, inside, 2, -_boreEnd, boreTaper);
            Line("G0 Z50.0\nM30");
        }

        private bool Chance(double p) => _random.NextDouble() < p;
        private double Number(double from, double to) => Math.Round(from + _random.NextDouble() * (to - from), 3);
        private static string N(double v) => (v + 0.0).ToString("0.0###", CultureInfo.InvariantCulture);
        private static string Micron(double v) => ((int)Math.Round(v * 1000)).ToString(CultureInfo.InvariantCulture);
        private void Line(string line) => _text.Append(line).Append('\n');
        private string X(double r, double from) => Chance(0.3) ? $"U{N(2 * (r - from))}" : $"X{N(2 * r)}";
        private string Z(double z, double from) => Chance(0.3) ? $"W{N(z - from)}" : $"Z{N(z)}";

        private void Tool(int number, string words, double r, double z)
        {
            string code = _haas ? $"T{number}{number:00}" : $"T{number:00}{number:00}";
            _text.Append($"G0 Z80.0\nX100.0\n({code} {words})\n{code}\nG97 S800 M3\nG0 X{N(2 * r)}\nZ{N(z)}\n");
        }

        /// <summary>G90 in cuts of 1 to 2 mm; the last one is as drawn.</summary>
        private void Turn(double from, double to, double startR, double startZ, double end, double taper)
        {
            int cuts = (int)Math.Ceiling(Math.Abs(to - from) / Number(1, 2));
            for (int i = 1; i <= cuts; i++)
            {
                double r = i == cuts ? to : Math.Round(from + (to - from) * i / cuts, 3);
                Line(i > 1 ? $"X{N(2 * r)}" : $"G90 {X(r, startR)} {Z(end, startZ)}{(taper == 0 ? "" : (_haas ? " I" : " R") + N(taper))} F0.2");
            }
        }

        /// <summary>The cuts of G76 that take equal chips: the depth grows with the root of their number, and by the least cut.</summary>
        private static int Cuts(double height, double first, double least)
        {
            int n = 0;
            for (double depth = 0; depth < height - 1e-6;)
                depth = Math.Max(first * Math.Sqrt(++n), depth + least);
            return n;
        }

        public string? Wrong(string control)
        {
            var (dialect, machine) = ControlCatalog.All[control];
            var path = Interpreter.Run(Program, new InterpreterOptions { Dialect = dialect, Machine = machine });
            if (WrongMessage(path) is { } message)
                return message;

            var cuts = path.Moves.Where(m => m.Turning is { IsThread: true } && Math.Abs(m.End.Z - m.Start.Z) > 5).ToList();
            // Haas has a finishing cut of its own in a setting; without its size it may be drawn once more at the full depth.
            if (cuts.Count != _threadCuts && !(_haas && cuts.Count > _threadCuts && cuts.Count <= _moreCuts))
                return $"{cuts.Count} cuts of the thread instead of {_threadCuts}";
            double lean = Math.Tan(_angle / 2 * Math.PI / 180);
            foreach (var cut in cuts)
            {
                // Each cut stays between the flanks of the last one.
                double up = cut.Start.X - cuts[^1].Start.X;
                if (Math.Abs(cut.Turning!.Lead - _lead) > 1e-6 || up < -1e-6 || Math.Abs(cut.Start.Z - _threadStart) > up * lean + 0.002)
                    return $"a cut of the thread starts at Z{Text(cut.Start.Z)} X{Text(cut.Start.X)} with the lead {Text(cut.Turning.Lead)}";
            }

            const double length = 60;
            var run = TurnedSimulation.Run(path, StockBox.Cylinder(0, 0, 2 * _bar, -length, _front));
            if (run.Collisions.Count > 0)
                return $"line {run.Collisions[0].Line + 1}: {run.Collisions[0].Kind} {Text(run.Collisions[0].Depth)} deep in the material";
            string? Look(double z, double r, bool solid) =>
                run.Result.SolidAt(z, r) == solid ? null : $"Z{Text(z)} X{Text(r)} (radius) is {(solid ? "missing" : "left")}";
            const double near = 0.05;

            for (double r = _bore + 1.5; r < _grooveFloor; r += 0.7)
            {
                double face = -_faceSlope * (r - _faceEnd);
                if ((Look(face - near, r, true) ?? Look(face + near, r, false)) is { } wrong)
                    return "face: " + wrong;
            }
            for (int i = 0; i < 60; i++)
            {
                double z = -Number(1.5, _bodyEnd + 5);
                double? outer = z > -_thread + 0.1 ? null // the thread, below
                    : z < -_thread - 0.1 && z > -(_thread + _groove) + 0.1 ? _grooveFloor
                    : z < -(_thread + _groove) - 0.1 && z > -_bodyEnd + 0.1 ? _body + _bodySlope * (z + _bodyEnd)
                    : z < -_bodyEnd - 0.1 ? _bar : null;
                if (outer is double radius && (Look(z, radius - near, true) ?? (radius < _bar ? Look(z, radius + near, false) : null)) is { } wrong)
                    return "outside: " + wrong;
                double? inner = z > -_boreEnd + 0.1 ? _bore + _boreSlope * (z + _boreEnd)
                    : z < -_boreEnd - 0.1 && z > -_drillEnd + 6 ? _drill : null;
                if (inner is double hole && (Look(z, hole + near, true) ?? Look(z, hole - near, false)) is { } also)
                    return "inside: " + also;
            }
            // The thread is drawn as rings, one a turn from its start point.
            double end = _thread + _groove / 2;
            for (int k = 1; ; k++)
            {
                double z = _threadStart - k * _lead, middle = z - _lead / 2;
                if (middle < -_thread + 0.3)
                    break;
                if (z > -1.5)
                    continue;
                double crest = _crest + _threadSlope * (z + end), between = _crest + _threadSlope * (middle + end);
                if ((Look(z, crest - _height - near, true) ?? Look(z, crest - _height + near, false) ?? Look(middle, between - near, true) ?? Look(middle, between + near, false)) is { } wrong)
                    return "thread: " + wrong;
            }
            return null;
        }
    }
}
