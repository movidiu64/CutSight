using System.Globalization;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

// LinuxCNC: the order the lines run in (O-codes, M98 / M99) and the parameters.
public sealed partial class Interpreter
{
    /// <summary>Subroutines in subroutines that LinuxCNC allows.</summary>
    private const int LinuxCncDeepestCall = 10;

    /// <summary>What a subroutine has of its own: #1–#30, its local names, the counts of its repeats, the state M70 / M73 keeps.</summary>
    private sealed class LinuxCncFrame
    {
        public double[] Numbers { get; init; } = new double[31];
        public Dictionary<string, double> Names { get; } = [];

        /// <summary>Passes left of each "repeat" that runs, by its line.</summary>
        public Dictionary<int, int> Repeats { get; } = [];

        /// <summary>The line after the call.</summary>
        public int ReturnTo { get; init; }

        /// <summary>M98: the first line of the subprogram, and how many times it still runs.</summary>
        public (int Start, int Left)? Fanuc { get; set; }

        public LinuxCncModes? Saved { get; set; }

        /// <summary>M73: the state comes back when the subroutine ends.</summary>
        public bool RestoreAtEnd { get; set; }
    }

    /// <summary>The state M70 keeps and M72 brings back.</summary>
    private sealed record LinuxCncModes(bool Inch, Plane Plane, CutterCompensation Compensation, int? ActiveD, double? CutterRadius,
        bool Absolute, bool ArcCenterAbsolute, int FeedMode, int WorkCode, bool ReturnToInitial, double Feed, double Spindle, SpindleTurn Turn);

    /// <summary>LinuxCNC's parameters and the state only it has.</summary>
    private sealed class LinuxCncState(State state) : ILinuxCncParameters
    {
        public Stack<LinuxCncFrame> Frames { get; } = new([new LinuxCncFrame()]);

        private readonly Dictionary<int, double> _numbers = [];
        private readonly Dictionary<string, double> _global = [];

        private bool _g54Read; // #5221 = #5221 + …: moved from where it was, though that is not known

        /// <summary>The motion code in force (group 1, in tenths); null after G80 and at the start.</summary>
        public int? Motion { get; set; }

        /// <summary>The rotation (degrees) of each coordinate system, G10 L2 R.</summary>
        public Dictionary<int, double> Rotations { get; } = [];

        /// <summary>#5211–#5213: the offset G92.3 brings back.</summary>
        public Vec3 StoredG92 { get; set; }

        /// <summary>G94 or G95 came after the last F: LinuxCNC has none until the next one.</summary>
        public bool FeedForgotten { get; set; }

        /// <summary>The lines of the file that the program never comes to (<see cref="Interpreter._notRun"/>).</summary>
        public HashSet<int> NotRun { get; } = [];

        /// <summary>The second control point of the last G5, from its end; null when another move came after it.</summary>
        public (double P, double Q)? SplineEnd { get; set; }

        /// <summary>The control points of an open G5.2, with their weights and the order.</summary>
        public (List<(Vec3 Point, double Weight)> Points, int Order, int Line)? Nurbs { get; set; }

        /// <summary>The R and Z of the drilling cycle in force, as written.</summary>
        public (double? R, double? Z) Cycle { get; set; }

        public double Unit => state.Inch ? 25.4 : 1;

        public double? Get(int n)
        {
            if (n is >= 1 and <= 30)
                return Frames.Peek().Numbers[n];
            if (Coordinate(n) is var (code, axis))
            {
                _g54Read |= code == 54;
                return axis == 9 ? Rotations.GetValueOrDefault(code)
                    : axis < 3 ? Axis(state.WorkTable.GetValueOrDefault(code), axis) / Unit : 0;
            }
            return n switch
            {
                >= 5211 and <= 5213 => Axis(StoredG92, n - 5211) / Unit,
                5220 => state.WorkCode > 59 ? state.WorkCode - 584 : state.WorkCode - 53,
                5400 => state.Tool,
                5410 => (ToolRadius(state.Tool) ?? 0) * 2 / Unit,
                >= 5420 and <= 5422 => Axis(state.Position, n - 5420) / Unit,
                >= 5061 and <= 5063 or 5070 when Probed is int probe => ProbeResult(n, probe),
                >= 5161 and <= 5163 or >= 5181 and <= 5183 => StoredNumber(n),
                _ => _numbers.GetValueOrDefault(n),
            };
        }

        /// <summary>#1 to this one are all there are (2.9.4, RS274NGC_MAX_PARAMETERS).</summary>
        private const int LastParameter = 5601;

        // #5161–#5163 (G28) and #5181–#5183 (G30), mm: as shown where G28.1 or G30.1 kept it, or on the machine where the program wrote it.
        private readonly Dictionary<int, (double At, bool OnMachine)> _stored = [];

        /// <summary>G28.1 and G30.1 keep the place where the tool is, as shown.</summary>
        public void Store(int code, Vec3 shown)
        {
            for (int axis = 0; axis < 3; axis++)
                _stored[StoredFrom(code) + axis] = (Axis(shown, axis), false);
        }

        private static int StoredFrom(int code) => code == 280 ? 5161 : 5181;

        /// <summary>
        /// The place that G28 or G30 goes to, as shown. Null when the program did not say it, or said it in the coordinates of the machine
        /// while the place of G54 on the machine is not known.
        /// </summary>
        public Vec3? StoredPlace(int code, int line)
        {
            var place = Vec3.Zero;
            for (int axis = 0; axis < 3; axis++)
            {
                if (!_stored.TryGetValue(StoredFrom(code) + axis, out var kept))
                    return null;
                if (kept.OnMachine && !state.IsWorkZeroSet)
                {
                    state.WarnOnce("lcnc-stored-place", line, $"#{StoredFrom(code)} to #{StoredFrom(code) + 2} are a place on the machine, and where G54 is on it is not known here (G10 L2 P1): only the way up in Z is shown.");
                    return null;
                }
                place = With(place, axis, kept.OnMachine ? kept.At - Axis(state.WorkZero ?? Vec3.Zero, axis) : kept.At);
            }
            return place;
        }

        /// <summary>A number of the place that G28.1, G30.1 or the program itself has kept: a place on the machine.</summary>
        private double StoredNumber(int n)
        {
            if (!_stored.TryGetValue(n, out var kept))
            {
                state.WarnOnce("lcnc-stored-unknown", state.CurrentLine, $"#{n} is a position that the machine keeps from before, which is not known here: it is read as 0.");
                return 0;
            }
            if (kept.OnMachine)
                return kept.At / Unit;
            if (!state.IsWorkZeroSet)
                state.WarnOnce("lcnc-stored-number", state.CurrentLine, $"#{n} is a place on the machine, and where G54 is on it is not known here (G10 L2 P1): it is read as if G54 were the zero of the machine.");
            return (kept.At + Axis(state.WorkZero ?? Vec3.Zero, (n - 5161) % 20)) / Unit;
        }

        /// <summary>The code of the last probing move; null before one.</summary>
        public int? Probed { get; set; }

        /// <summary>
        /// What a probing move left. G38.2 and G38.4 stop the program when they fail, so after them it did work; after G38.3 and
        /// G38.5 both are possible. Where it happened is never known here.
        /// </summary>
        private double ProbeResult(int n, int probe)
        {
            if (n != 5070)
                state.WarnOnce("lcnc-probe-point", state.CurrentLine, $"#{n} is where the probe changed, which is not known here: the programmed end of the move is used. What follows may be another path on the machine.");
            else if (probe is 383 or 385)
                state.WarnOnce("lcnc-probe-result", state.CurrentLine, $"#5070 says whether G38.{probe % 10} worked, 1 or 0: both are possible and it is not known here. 1 is used, so what the program does at 0 is not simulated.");
            return _numbers.GetValueOrDefault(n);
        }

        /// <summary>The radius a tool has in the program or the tool table, mm.</summary>
        public double? ToolRadius(int tool) => state.KnownToolRadius(tool);

        private static double Axis(Vec3 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;

        private static Vec3 With(Vec3 v, int axis, double value) =>
            axis == 0 ? v with { X = value } : axis == 1 ? v with { Y = value } : v with { Z = value };

        /// <summary>#5221–#5390: the coordinate systems G54 to G59.3, 20 apart: 0 X, 1 Y, 2 Z … 9 the rotation.</summary>
        private static (int Code, int Axis)? Coordinate(int n)
        {
            if (n is < 5221 or > 5390 || (n - 5221) % 20 > 9)
                return null;
            return (CoordinateSystem(1 + (n - 5221) / 20), (n - 5221) % 20);
        }

        /// <summary>1–9 → 54–59, and 591–593 for G59.1–G59.3.</summary>
        public static int CoordinateSystem(int number) => number <= 6 ? 53 + number : 584 + number;

        public void Set(int n, double value)
        {
            if (n is >= 1 and <= 30)
                Frames.Peek().Numbers[n] = value;
            else if (Coordinate(n) is var (code, axis) && (axis < 3 || axis == 9))
            {
                if (axis == 9)
                    state.Reframe(() => Rotations[code] = value);
                else
                    state.Reframe(() => state.SetWork(code, With(state.WorkTable.GetValueOrDefault(code), axis, value * Unit), null, added: _g54Read));
            }
            else if (n is >= 5211 and <= 5213)
                StoredG92 = With(StoredG92, n - 5211, value * Unit);
            else if (n is >= 5161 and <= 5163 or >= 5181 and <= 5183)
                _stored[n] = (value * Unit, true);
            else if (n is >= 5400 and <= 5413 or >= 5420 and <= 5428) // 2.9.4, _readonly_parameters
                throw new MacroException($"#{n} is set by LinuxCNC and cannot be changed.");
            else if (n is <= 0 or > LastParameter)
                throw new MacroException($"#{n} cannot be set.");
            else
                _numbers[n] = value;
        }

        public void Set(string name, double value)
        {
            if (Predefined(name) is not null)
                throw new MacroException($"#<{name}> is set by LinuxCNC and cannot be changed.");
            if (name[0] == '_')
                _global[name] = value;
            else
                Frames.Peek().Names[name] = value;
        }

        public void SetReturned(double? value)
        {
            _global["_value"] = value ?? 0;
            _global["_value_returned"] = value is null ? 0 : 1;
        }

        public bool Exists(string name) =>
            Predefined(name) is not null || _global.ContainsKey(name) || Frames.Peek().Names.ContainsKey(name);

        public double GetNamed(string name)
        {
            if (Predefined(name) is double known)
                return known;
            if (name[0] == '_')
                return _global.GetValueOrDefault(name);
            return Frames.Peek().Names.TryGetValue(name, out double value) ? value
                : throw new MacroException($"#<{name}> has no value here: LinuxCNC stops with an error.");
        }

        private double? Predefined(string name)
        {
            if (name.StartsWith("_ini[", StringComparison.Ordinal) || name.StartsWith("_hal[", StringComparison.Ordinal))
            {
                state.WarnOnce("lcnc-" + name, state.CurrentLine, $"#<{name}> is set on the machine and not known here: it is read as 0.");
                return 0;
            }
            static double Is(bool b) => b ? 1 : 0;
            return name switch
            {
                "_vmajor" => 2.9,
                "_vminor" => 0,
                "_line" => state.CurrentLine + 1,
                "_task" => 0, // a preview, not the machine
                "_x" or "_y" or "_z" => Axis(state.Position, name[1] - 'x') / Unit,
                "_a" or "_b" or "_c" or "_u" or "_v" or "_w" => 0,
                "_motion_mode" => Motion ?? 800,
                "_plane" => state.Plane switch { Plane.XY => 170, Plane.ZX => 180, _ => 190 },
                "_ccomp" => state.Compensation switch { CutterCompensation.Off => 400, CutterCompensation.Left => 410, _ => 420 },
                "_metric" => Is(!state.Inch),
                "_imperial" => Is(state.Inch),
                "_absolute" => Is(state.Absolute),
                "_incremental" => Is(!state.Absolute),
                "_inverse_time" => Is(state.FeedMode == InverseTimeFeed),
                "_units_per_minute" => Is(state.FeedMode == FeedPerMinute),
                "_units_per_rev" => Is(state.FeedMode == FeedPerRevolution),
                "_coord_system" => state.WorkCode > 59 ? state.WorkCode : state.WorkCode * 10,
                "_retract_r_plane" => Is(!state.ReturnToInitial),
                "_retract_old_z" => Is(state.ReturnToInitial),
                "_spindle_rpm_mode" => 1,
                "_spindle_css_mode" => 0,
                "_ijk_absolute_mode" => Is(state.ArcCenterAbsolute),
                "_lathe_diameter_mode" => 0,
                "_lathe_radius_mode" => 1,
                "_feed" => state.FeedMode == InverseTimeFeed ? state.Feed : state.Feed / Unit,
                "_rpm" => state.Spindle,
                "_current_tool" => state.Tool,
                "_selected_tool" => state.PendingTool,
                "_call_level" => Frames.Count - 1,
                "_remap_level" => 0,
                _ => null,
            };
        }
    }

    /// <summary>Near enough to a whole number for LinuxCNC (2.9.4, read_integer_value).</summary>
    private static bool IsWhole(double value) => Math.Abs(value - Math.Round(value)) <= 1e-4;

    /// <summary>Runs a LinuxCNC program: O-codes decide which line comes next, the other lines run as blocks.</summary>
    private void RunLinuxCnc(string[] text, State s)
    {
        var p = s.LinuxCnc = new LinuxCncState(s);
        var lines = new List<LinuxCncLine>(text.Length + 1);
        var blocks = new LinuxCncBlocks();
        var numbered = new Dictionary<int, int>(); // O100 alone: Fanuc's subprograms (M98 P100)
        // Subroutines from other files, once per calling line of this program: their moves and messages show on that line.
        var files = new Dictionary<string, (string Text, string Name)?>();
        var external = new Dictionary<(string Label, int Line), int>();

        // The whole text of a file, or what is between two "%" when it starts with one; its subroutines.
        Dictionary<string, int> Read(string[] source, int? callLine, string? file)
        {
            int from = lines.Count;
            bool? tape = null;
            for (int k = 0; k < source.Length; k++)
            {
                _options.CancellationToken.ThrowIfCancellationRequested();
                var line = LinuxCncParser.Read(source[k], callLine ?? k);
                if (line.Error is not null && file is not null)
                    line.Error = $"In {file}, line {k + 1}: {line.Error}";
                if (line.Percent && tape == true)
                    break;
                if (line.Percent || line.OWord is not null || line.Words.Count > 0)
                    tape ??= line.Percent;
                if (line.OWord is { Keyword: "", Label: string label } && int.TryParse(label, out int number))
                    numbered.TryAdd(number, lines.Count);
                lines.Add(line);
            }
            lines.Add(new LinuxCncLine(callLine ?? Math.Max(0, source.Length - 1)) { FileEnd = true });
            return blocks.Add(lines, from, lines.Count, (at, message) => s.Error(lines[at].Line, file is null ? message : $"In {file}: {message}"));
        }

        int? External(string label, int line)
        {
            if (external.TryGetValue((label, line), out int known))
                return known;
            if (!files.TryGetValue(label, out var source))
            {
                string name = label.Trim('<', '>');
                files[label] = source = _options.NamedSubprogramSource?.Invoke(name)
                    ?? (int.TryParse(name, out int number) ? _options.SubprogramSource?.Invoke(number) : null);
            }
            if (source is not { } found)
                return null;
            var read = Read(SplitLines(found.Text), line, found.Name);
            foreach (var (other, start) in read)
                external.TryAdd((other, line), start);
            if (!read.TryGetValue(label, out int sub))
            {
                files[label] = null;
                s.Error(line, $"{found.Name} has no {LinuxCncBlocks.Name(label, "sub")}.");
                return null;
            }
            s.InfoOnce($"subfile-{label}", line, $"Subroutine {LinuxCncBlocks.ShownLabel(label)} read from {found.Name}.");
            return sub;
        }

        // Out of the subroutine that runs, to the line after its call.
        int Leave()
        {
            var frame = p.Frames.Pop();
            if (frame.Fanuc is { Left: > 1 } again)
            {
                frame.Fanuc = again with { Left = again.Left - 1 };
                p.Frames.Push(frame);
                return again.Start;
            }
            if (frame.RestoreAtEnd && frame.Saved is { } modes)
                RestoreModes(modes, s);
            return frame.ReturnTo;
        }

        double Value(Expr e) => e.Eval(p) ?? 0;

        var subs = Read(text, null, null);
        int own = lines.Count;
        var ran = new bool[text.Length]; // what follows the second % is not in the lines at all
        int pc = 0;
        for (long executed = 0; pc < lines.Count && !s.Ended;)
        {
            _options.CancellationToken.ThrowIfCancellationRequested();
            var at = lines[pc];
            s.CurrentLine = at.Line;
            if (pc < own && !at.FileEnd)
                ran[at.Line] = true;
            if (++executed > MaxExecutedBlocks)
            {
                s.Error(at.Line, $"More than {MaxExecutedBlocks:N0} blocks executed: the simulation stops here (endless loop?).");
                break;
            }
            if (at.FileEnd)
            {
                if (p.Frames.Count == 1)
                    break;
                pc = Leave();
                continue;
            }
            if (at.Error is not null)
            {
                s.Error(at.Line, $"{at.Error} The line is not executed.");
                pc++;
                continue;
            }
            try
            {
                pc = at.OWord is { } o ? RunOWord(o, at) : RunLine(at);
            }
            catch (MacroException ex)
            {
                s.Error(at.Line, $"{ex.Reason()} The line is not executed.");
                // A block whose condition has no value is passed whole, so that a loop does not run for ever.
                pc = at.OWord is { Keyword: "if" or "while" or "repeat" } && blocks.End(pc) is int end ? end + 1 : pc + 1;
            }
        }
        p.NotRun.UnionWith(Enumerable.Range(0, ran.Length).Where(i => !ran[i]));
        if (p.Nurbs is { } open)
            s.Error(open.Line, "G5.2 without G5.3 at its end: the curve is left out.");

        int RunLine(LinuxCncLine at)
        {
            var block = new Block(at.Line) { BlockDelete = at.BlockDelete, Comment = at.Comment };
            foreach (var (letter, value, column) in at.Words)
                block.Words.Add(new Word(letter, Value(value), true, column));
            // G41.1 and G42.1 have a diameter in D.
            if (block.Words.Find(w => !IsWhole(w.Value) && (w.Letter is 'T' or 'H' || (w.Letter == 'D' && block.Words.Exists(g => g is { Letter: 'G', Value: 41 or 42 })))) is { Letter: not '\0' } broken)
            {
                s.Error(at.Line, $"{broken.Letter}{broken.Value.ToString(CultureInfo.InvariantCulture)} is not a whole number: LinuxCNC stops with an error; the line is left out.");
                return pc + 1;
            }
            // All the values are read before the first parameter changes.
            var settings = new List<(int Number, string? Name, double Value)>(at.Settings.Count);
            foreach (var (number, name, value) in at.Settings)
            {
                double index = number is null ? 0 : Value(number);
                if (!IsWhole(index))
                    throw new MacroException($"#{index.ToString(CultureInfo.InvariantCulture)} is not a variable number.");
                settings.Add(((int)Math.Round(index), name, Value(value)));
            }
            foreach (var (number, name, value) in settings)
            {
                if (name is not null)
                    p.Set(name, value);
                else
                    p.Set(number, value);
            }

            (s.Call, s.Return) = (null, false);
            Execute(block, s);
            if (s.Call is var (program, times))
            {
                if (!numbered.TryGetValue(program, out int start))
                {
                    s.Error(at.Line, !subs.ContainsKey(program.ToString(CultureInfo.InvariantCulture))
                        ? (LocalText)$"M98 P{program}: there is no subprogram O{program} in this program; the call is left out."
                        : $"M98 P{program}: o{program} is written with sub / endsub and is called with \"o{program} call\"; the call is left out.");
                }
                else if (p.Frames.Count > LinuxCncDeepestCall)
                {
                    s.Error(at.Line, $"Subroutines nested more than {LinuxCncDeepestCall} deep: LinuxCNC stops with an error; the call is left out.");
                }
                else if (times > 0)
                {
                    // Fanuc's subprograms share #1–#30 with the program that calls them.
                    p.Frames.Push(new LinuxCncFrame { Numbers = p.Frames.Peek().Numbers, ReturnTo = pc + 1, Fanuc = (start + 1, times) });
                    return start + 1;
                }
            }
            else if (s.Return)
            {
                if (p.Frames.Count > 1)
                    return Leave();
                s.InfoOnce("m99-main", at.Line, "M99 in the main program: the machine would start the program again; the simulation stops here.");
                return lines.Count;
            }
            return pc + 1;
        }

        int RunOWord(LinuxCncOWord o, LinuxCncLine at)
        {
            int next = pc + 1;
            var repeats = p.Frames.Peek().Repeats;
            switch (o.Keyword)
            {
                case "sub":
                    return blocks.End(pc) + 1 ?? next; // only a call runs it
                case "endsub" or "return":
                    if (p.Frames.Count == 1 || p.Frames.Peek().Fanuc is not null)
                    {
                        s.Error(at.Line, $"{o.Keyword} outside of a subroutine: LinuxCNC stops with an error.");
                        return next;
                    }
                    p.SetReturned(o.Arguments.Count > 0 ? Value(o.Arguments[0]) : null);
                    return Leave();
                case "call":
                    return Call(o, at.Line);
                case "if":
                {
                    if (blocks.End(pc) is not int endif || Value(o.Arguments[0]) != 0)
                        return next;
                    foreach (int branch in blocks.Branches(pc))
                    {
                        if (lines[branch].OWord is { Keyword: "elseif" } elseif && Value(elseif.Arguments[0]) == 0)
                            continue;
                        return branch + 1;
                    }
                    return endif + 1;
                }
                case "elseif" or "else": // the branch before it has run
                    return blocks.End(pc) + 1 ?? next;
                case "while" when blocks.Start(pc) is int start: // the end of do … while
                    return Value(o.Arguments[0]) != 0 ? start + 1 : next;
                case "while":
                    return blocks.End(pc) is int end && Value(o.Arguments[0]) == 0 ? end + 1 : next;
                case "endwhile":
                    return blocks.Start(pc) ?? next;
                case "repeat":
                {
                    int times = (int)Math.Clamp(Math.Round(Value(o.Arguments[0])), 0, int.MaxValue);
                    repeats[pc] = times - 1;
                    return times > 0 ? next : blocks.End(pc) + 1 ?? next;
                }
                case "endrepeat" when blocks.Start(pc) is int first:
                    return (repeats[first] = repeats.GetValueOrDefault(first) - 1) >= 0 ? first + 1 : next;
                case "break":
                    return blocks.End(pc) + 1 ?? next;
                case "continue":
                    // To where the loop decides: the end of repeat and do … while, the start of while.
                    return blocks.Start(pc) is int loop ? lines[loop].OWord!.Keyword == "while" ? loop : blocks.End(pc)!.Value : next;
                default:
                    return next; // do, endif, a program number
            }
        }

        int Call(LinuxCncOWord o, int line)
        {
            string label = o.Label ?? Math.Round(Value(o.LabelValue!)).ToString(CultureInfo.InvariantCulture);
            string name = LinuxCncBlocks.Name(label, "call");
            if ((subs.TryGetValue(label, out int here) ? here : External(label, line)) is not int sub)
            {
                s.Error(line, $"{name}: the subroutine is neither in this file nor in a file next to it ({label.Trim('<', '>')}.ngc); the call is left out.");
                return pc + 1;
            }
            if (p.Frames.Count > LinuxCncDeepestCall)
            {
                s.Error(line, $"Subroutines nested more than {LinuxCncDeepestCall} deep: LinuxCNC stops with an error; the call is left out.");
                return pc + 1;
            }
            if (o.Arguments.Count > 30)
                s.Error(line, $"{name}: more than 30 values; LinuxCNC stops with an error.");
            // #1–#30 are the subroutine's own: the values of the call, and what the caller has for the others.
            var numbers = (double[])p.Frames.Peek().Numbers.Clone();
            for (int k = 0; k < Math.Min(30, o.Arguments.Count); k++)
                numbers[k + 1] = Value(o.Arguments[k]);
            p.SetReturned(null);
            p.Frames.Push(new LinuxCncFrame { Numbers = numbers, ReturnTo = pc + 1 });
            return sub + 1;
        }
    }

    private static LinuxCncModes KeepModes(State s) => new(s.Inch, s.Plane, s.Compensation, s.ActiveD, s.CutterRadius, s.Absolute,
        s.ArcCenterAbsolute, s.FeedMode, s.WorkCode, s.ReturnToInitial, s.Feed, s.Spindle, s.Turn);

    private static void RestoreModes(LinuxCncModes m, State s)
    {
        (s.Inch, s.Plane, s.Compensation, s.ActiveD, s.CutterRadius) = (m.Inch, m.Plane, m.Compensation, m.ActiveD, m.CutterRadius);
        (s.Absolute, s.ArcCenterAbsolute, s.FeedMode, s.ReturnToInitial) = (m.Absolute, m.ArcCenterAbsolute, m.FeedMode, m.ReturnToInitial);
        (s.Feed, s.Spindle, s.Turn) = (m.Feed, m.Spindle, m.Turn);
        if (s.WorkCode != m.WorkCode)
            s.Reframe(() => s.WorkCode = m.WorkCode);
    }
}
