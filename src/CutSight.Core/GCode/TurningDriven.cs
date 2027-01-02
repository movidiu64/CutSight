using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>
/// Driven tools of a lathe, with the C and Y axes: Fanuc 0i-F (B-64604EN-1 §3.1 and §4.3) and Haas (96-8910, p. 252–254 and 388–423). The program
/// is read in the coordinates of the machine or of the interpolation; <see cref="DrivenPath"/> lays the moves on the part.
/// </summary>
public sealed partial class Interpreter
{
    /// <summary>The drilling cycles that work along X: those of Fanuc, and those of Haas with a driven tool.</summary>
    private static readonly HashSet<int> FanucSideDrills = [870, 875, 876, 880, 890];
    private static readonly HashSet<int> HaasSideDrills = [1950, 1960, 2410, 2420, 2430, 2450, 2460, 2490];

    private sealed partial class LatheState
    {
        /// <summary>Where the C axis is, degrees, and where the next move takes it.</summary>
        public double C { get; set; }
        public double TargetC { get; set; }

        /// <summary>What G50 C adds to the C of the program.</summary>
        public double ZeroC { get; set; }

        /// <summary>C or Y was given since the tool change: the tool is a driven one, or the part is only indexed.</summary>
        public bool Engaged { get; set; }

        /// <summary>The driven spindle was started (M133 on a Haas).</summary>
        public bool Live { get; set; }

        public LatheMap Map { get; set; }

        /// <summary>The radius of the cylinder of G07.1 / G107, mm.</summary>
        public double Cylinder { get; set; }

        /// <summary>X is a radius while G12.1 / G112 is on.</summary>
        public bool PolarRadius { get; set; }

        /// <summary>The plane that G12.1 and G107 put aside.</summary>
        public Plane PlaneBefore { get; set; }

        /// <summary>The program chose G17 or G19: that tells how the tool stands.</summary>
        public bool PlaneSaid { get; set; }
    }

    private sealed partial class State
    {
        /// <summary>The blocks of the program, for what has to be known before it is run.</summary>
        public IReadOnlyList<Block> Blocks { get; set; } = [];

        private ToolDefinition? KnownTool => _options.Tools.TryGetValue(Tool, out var configured) ? configured : Tools.GetValueOrDefault(Tool);

        /// <summary>The tool in use is an insert: C only turns the part to a place for it.</summary>
        public bool IsInsert => KnownTool is { Turning: not null };

        /// <summary>The tool in use turns itself.</summary>
        public bool TurnsItself => KnownTool is { Turning: null };

        /// <summary>The radius for G41 / G42 with a driven tool, mm; null when it is not one.</summary>
        private double? DrivenRadius(LatheState lathe, int line)
        {
            if (IsInsert || !(TurnsItself || lathe.Map != LatheMap.Machine || lathe.Live))
                return null;
            if (lathe.NoseRadii.TryGetValue(ActiveD ?? 0, out double set))
                return set + lathe.NoseWear.GetValueOrDefault(ActiveD ?? 0);
            if (KnownTool is { } tool)
            {
                InfoOnce($"driven-radius-{Tool}", line, $"Cutter radius {tool.Diameter / 2:0.###} for T{Tool:00} taken from its diameter; the control has it in the offset.");
                return tool.Diameter / 2;
            }
            WarnOnce($"driven-radius-{Tool}", line, $"The diameter of T{Tool:00} is not known, so the programmed path is shown without G41 / G42. Write it in a comment, such as (CUTSIGHT T{Tool} D10).");
            return 0;
        }

        /// <summary>A move of a lathe, with where the part stands on it.</summary>
        public void AddTurning(MoveKind kind, Vec3 start, Vec3 end, Vec3 centre, int line)
        {
            var lathe = Lathe!;
            var (plane, compensation) = (Plane, Compensation);
            bool isArc = kind is MoveKind.ArcClockwise or MoveKind.ArcCounterClockwise;
            if (lathe.Map == LatheMap.Cylinder && Plane == Plane.ZX)
            {
                // The developed cylinder with Z first and C second: seen from outside it turns the other way than Y with Z.
                Plane = Plane.YZ;
                Compensation = compensation switch { CutterCompensation.Left => CutterCompensation.Right, CutterCompensation.Right => CutterCompensation.Left, _ => compensation };
                kind = kind switch { MoveKind.ArcClockwise => MoveKind.ArcCounterClockwise, MoveKind.ArcCounterClockwise => MoveKind.ArcClockwise, _ => kind };
            }
            Add(kind, start, end, centre, line);
            (Plane, Compensation) = (plane, compensation);

            bool side = Cycle != 0 && (FanucSideDrills.Contains(Cycle) && !lathe.Haas || HaasSideDrills.Contains(Cycle));
            double from = lathe.C, to = lathe.Map == LatheMap.Machine ? lathe.TargetC : lathe.C;
            if (lathe.Engaged || lathe.Live || side || from != 0 || to != 0 || start.Y != 0 || end.Y != 0)
            {
                bool drills = Cycle != 0 && IsDrill(Cycle, lathe);
                bool sure = lathe.Map != LatheMap.Machine || lathe.Live || side || Math.Abs(end.Y) > 1e-9
                    || (lathe.Engaged && (drills && Math.Abs(end.X) > 1e-3 || kind != MoveKind.Rapid && Math.Abs(to - from) > 1e-9));
                bool? radial = lathe.Map switch
                {
                    LatheMap.Polar => false,
                    LatheMap.Cylinder => true,
                    _ => side ? true : drills ? false : lathe.PlaneSaid ? Plane == Plane.YZ : null,
                };
                Moves[^1] = Moves[^1] with { Angle = new LatheAngle(from, to, lathe.Map, radial, sure, lathe.Cylinder, lathe.Haas ? 0 : Inch ? 25.4 : 1) };
            }
            lathe.C = to;
        }

        /// <summary>The tool is changed: the next one may be an insert again.</summary>
        public void EndDriven()
        {
            var lathe = Lathe!;
            lathe.Engaged = lathe.PlaneSaid = lathe.Live = false;
            lathe.TargetC = lathe.C;
        }
    }

    private static readonly HashSet<int> HaasFaceTaps = [950, 1860];

    private static bool IsDrill(int code, LatheState lathe) =>
        TurningDrills.Contains(code) || (lathe.Haas && (HaasFaceTaps.Contains(code) || HaasSideDrills.Contains(code)));

    /// <summary>C, H, Y and V of a block, as far as they are axes: where C goes to. False when the block has none of them.</summary>
    private bool DrivenWords(Dictionary<char, Word> words, int line, State s)
    {
        var lathe = s.Lathe!;
        bool hasC = words.ContainsKey('C') && !IsChamferC(words, s), hasH = words.ContainsKey('H') && !lathe.SystemB;
        bool hasY = words.ContainsKey('Y') || (words.ContainsKey('V') && !lathe.SystemB);
        lathe.TargetC = lathe.C;
        if (!hasC && !hasH && !hasY)
            return false;
        lathe.Engaged = true;
        if (hasY && s.IsInsert)
            s.WarnOnce("insert-y", line, "Y with a turning tool is left out: the insert is drawn at the height of the spindle's axis.");
        if (lathe.Map != LatheMap.Machine)
            return true; // there C is a length
        if (hasC)
        {
            double c = Angle(words['C']) + (lathe.Incremental ? lathe.C : lathe.ZeroC);
            // A rapid goes the short way round; the control does so with a rotary axis that starts again at 360.
            lathe.TargetC = s.Motion == MotionRapid && !lathe.Incremental ? lathe.C + Math.IEEERemainder(c - lathe.C, 360) : c;
        }
        else if (hasH)
        {
            lathe.TargetC = lathe.C + Angle(words['H']);
        }
        return true;
    }

    /// <summary>The Y of the end of a move: the axis itself, the C of the face (G12.1), or the way round the cylinder.</summary>
    private double DrivenY(Dictionary<char, Word> words, State s)
    {
        var lathe = s.Lathe!;
        double y = s.Position.Y;
        if (words.TryGetValue('Y', out var yw))
            return Length(yw, s) + (lathe.Incremental ? y : 0);
        if (words.TryGetValue('V', out var vw) && !lathe.SystemB)
            return y + Length(vw, s);
        if (lathe.Map == LatheMap.Machine)
            return y;
        double Along(Word w) => lathe.Map == LatheMap.Polar ? Length(w, s) : Angle(w) * Math.PI / 180 * lathe.Cylinder;
        if (words.TryGetValue('C', out var c) && !IsChamferC(words, s))
            return Along(c) + (lathe.Incremental ? y : 0);
        return words.TryGetValue('H', out var h) && !lathe.SystemB ? y + Along(h) : y;
    }

    /// <summary>G12.1 and G112: from here on X and C (Y on a Haas) are the two axes of the face of the part.</summary>
    private void StartPolar(Block block, Dictionary<char, Word> words, int line, State s)
    {
        var lathe = s.Lathe!;
        if (lathe.Map != LatheMap.Machine)
            return;
        NoCompensation("G12.1", line, s);
        if (words.ContainsKey('X') || words.ContainsKey('C'))
            s.Warning(line, "G12.1 with X and C, a shift of the centre, is not simulated: the centre stays on the spindle's axis.");
        (lathe.Map, lathe.Engaged, lathe.PlaneBefore) = (LatheMap.Polar, true, s.Plane);
        s.Plane = Plane.XY;
        if (lathe.Haas)
        {
            lathe.PolarRadius = true;
            return;
        }
        if (_options.PolarRadius is bool chosen)
        {
            lathe.PolarRadius = chosen;
            return;
        }
        if (PolarFromArcs(block, s) is bool found)
        {
            lathe.PolarRadius = found;
            s.InfoOnce("polar-x", line, found
                ? "G12.1: X is read as a radius there, the only way its arcs come out right."
                : (LocalText)"G12.1: X is read as a diameter there, the only way its arcs come out right.");
            return;
        }
        lathe.PolarRadius = true;
        s.WarnOnce("polar-x", line, "G12.1: X is read as a radius there, as C is (Fanuc 0i-F, B-64604EN-1 p. 17). On many machines it stays a diameter: check it, and write (CUTSIGHT POLAR DIAMETER) in the program if so.");
    }

    /// <summary>
    /// Whether X is a radius between G12.1 and G13.1, from the arcs there: with I and J both ends have to be as far from the centre, and an arc
    /// with R has to reach. Null when they fit both ways, or there are none.
    /// </summary>
    private static bool? PolarFromArcs(Block start, State s)
    {
        int at = -1;
        for (int i = 0; i < s.Blocks.Count && at < 0; i++)
        {
            if (ReferenceEquals(s.Blocks[i], start))
                at = i;
        }
        if (at < 0)
            return null;
        double unit = s.Inch ? 25.4 : 1;
        double? x = null, c = 0; // X as written; not known until it is given there
        int motion = s.Motion, asRadius = 0, asDiameter = 0;
        for (int i = at + 1; i < s.Blocks.Count; i++)
        {
            var block = s.Blocks[i];
            if (block.HasExpressions || block.Statement is not null)
                return null;
            double? Of(char letter) => block.Words.Any(w => w.Letter == letter) ? block.Words.First(w => w.Letter == letter).Value * unit : null;
            var codes = block.Words.Where(w => w.Letter == 'G').Select(w => (int)Math.Round(w.Value * 10)).ToList();
            if (codes.Contains(131) || codes.Contains(1130) || block.Words.Any(w => w.Letter == 'M' && w.Value is 2 or 30 or 99))
                break;
            motion = codes.FindLast(g => g is 0 or 10 or 20 or 30) is var g && codes.Contains(g) ? g : motion;
            double? toX = Of('X') ?? (x + Of('U')) ?? x, toC = Of('C') ?? (c + Of('H')) ?? c;
            if (motion is 20 or 30 && x is double x0 && c is double c0 && toX is double x1 && toC is double c1)
            {
                bool Fits(double scale)
                {
                    double dx = (x1 - x0) * scale, dc = c1 - c0;
                    if (Of('R') is double r)
                        return Math.Sqrt(dx * dx + dc * dc) <= 2 * Math.Abs(r) + 0.005;
                    double ci = Of('I') ?? 0, cj = Of('J') ?? 0;
                    return Math.Abs(Math.Sqrt(ci * ci + cj * cj) - Math.Sqrt((dx - ci) * (dx - ci) + (dc - cj) * (dc - cj))) < 0.02;
                }
                // A quarter of a circle with R fits a longer R too, but its ends say it all.
                bool Quarter(double scale) => Of('R') is double r && Math.Abs(Math.Abs((x1 - x0) * scale) - Math.Abs(r)) < 0.005 && Math.Abs(Math.Abs(c1 - c0) - Math.Abs(r)) < 0.005;
                bool radius = Fits(1) && !Quarter(0.5), diameter = Fits(0.5) && !Quarter(1);
                if (radius && !diameter)
                    asRadius++;
                if (diameter && !radius)
                    asDiameter++;
            }
            (x, c) = (toX, toC);
        }
        return asRadius > 0 == asDiameter > 0 ? null : asRadius > 0;
    }

    /// <summary>G07.1 C r and G107 with R or Q: from here on Y, or C in degrees, runs round a cylinder.</summary>
    private void Cylindrical(Dictionary<char, Word> words, int line, State s)
    {
        var lathe = s.Lathe!;
        double radius = 0;
        if (lathe.Haas)
            radius = words.TryGetValue('R', out var r) ? Length(r, s) : words.TryGetValue('Q', out r) ? Length(r, s) / 2 : 0;
        else if (words.TryGetValue('C', out var c) || words.TryGetValue('H', out c))
            radius = Length(c, s);
        if (lathe.Map == LatheMap.Cylinder)
        {
            NoCompensation("G07.1", line, s);
            EndInterpolation(s);
        }
        if (radius <= 0)
        {
            if (lathe.Haas && words.Keys.Any(letter => letter != 'N'))
                s.Error(line, "G107 needs R, the radius of the cylinder, or Q, its diameter; it is left out.");
            return;
        }
        if (lathe.Map != LatheMap.Machine)
        {
            s.Error(line, "G07.1 while G12.1 is on: the control stops; it is left out.");
            return;
        }
        NoCompensation("G07.1", line, s);
        (lathe.Map, lathe.Engaged, lathe.PlaneBefore, lathe.Cylinder) = (LatheMap.Cylinder, true, s.Plane, radius);
        if (lathe.Haas)
            s.Plane = Plane.YZ;
        // The place on the cylinder is counted from C0.
        s.Position = s.Position with { Y = lathe.C * Math.PI / 180 * radius };
        lathe.C = lathe.TargetC = 0;
    }

    private static void NoCompensation(string code, int line, State s)
    {
        if (s.Compensation != CutterCompensation.Off)
            s.Error(line, $"{code} while G41 / G42 is on: the control stops (alarm PS0037 on Fanuc); G40 has to come first.");
    }

    /// <summary>G13.1, G113, or the end of the cylinder: X and C are again those of the machine, where the tool is.</summary>
    private static void EndInterpolation(State s)
    {
        var lathe = s.Lathe!;
        if (lathe.Map == LatheMap.Machine)
            return;
        var p = s.Position;
        if (lathe.Map == LatheMap.Polar)
        {
            // On this side of the axis, unless the tool stands on the line it began on.
            bool onLine = Math.Abs(p.Y) < 1e-9;
            lathe.C += onLine ? 0 : Math.Atan2(p.Y, p.X) * 180 / Math.PI;
            s.Position = Lathe.Point(p.Z, onLine ? p.X : Math.Sqrt(p.X * p.X + p.Y * p.Y));
        }
        else
        {
            lathe.C += p.Y / lathe.Cylinder * 180 / Math.PI;
            s.Position = p with { Y = 0 };
        }
        lathe.TargetC = lathe.C;
        (lathe.Map, s.Plane) = (LatheMap.Machine, lathe.PlaneBefore);
    }

    /// <summary>G02 and G03 in the X/Y plane, on the face, and on the cylinder.</summary>
    private void DrivenArc(Dictionary<char, Word> words, int line, State s)
    {
        var plane = s.Lathe!.Map == LatheMap.Cylinder ? Plane.YZ : s.Plane;
        var start = s.Position;
        var end = TurningTarget(words, s);
        var kind = s.Motion == MotionCw ? MoveKind.ArcClockwise : MoveKind.ArcCounterClockwise;
        // On the cylinder with G18 the arc turns the other way in Y and Z; AddTurning turns it too.
        bool other = plane != s.Plane;
        var seen = !other ? kind : kind == MoveKind.ArcClockwise ? MoveKind.ArcCounterClockwise : MoveKind.ArcClockwise;
        var (su, sv, sw) = PlaneMap.ToUvw(start, plane);
        var (eu, ev, _) = PlaneMap.ToUvw(end, plane);
        var (uLetter, vLetter) = plane == Plane.XY ? ('I', 'J') : ('J', 'K');
        double cu, cv;
        if (words.TryGetValue('R', out var rw))
        {
            double r = Length(rw, s), distance = Math.Sqrt((eu - su) * (eu - su) + (ev - sv) * (ev - sv));
            if (distance < ArcMath.FullCircleTolerance)
            {
                s.Error(line, "An R arc cannot be a full circle; use I/J/K.");
                s.Position = end;
                return;
            }
            if (RadiusCentre(su, sv, eu, ev, r, seen) is not var (u, v))
            {
                s.Error(line, $"Arc radius R{Math.Abs(r):0.###} is smaller than half the distance to the end point ({distance / 2:0.###}).");
                s.Position = end;
                return;
            }
            (cu, cv) = (u, v);
        }
        else if (words.ContainsKey(uLetter) || words.ContainsKey(vLetter))
        {
            cu = su + (words.TryGetValue(uLetter, out var uw) ? Length(uw, s) : 0);
            cv = sv + (words.TryGetValue(vLetter, out var vw) ? Length(vw, s) : 0);
        }
        else
        {
            s.Error(line, plane == Plane.XY ? "Arc needs a centre (I/J) or a radius (R)." : (LocalText)"Arc needs a centre (J/K) or a radius (R).");
            s.Position = end;
            return;
        }
        s.AddTurning(kind, start, end, PlaneMap.FromUvw(cu, cv, sw, plane), line);
        s.Position = end;
        s.Lathe.AtHomeX = s.Lathe.AtHomeZ = false;
        double r0 = Math.Sqrt((su - cu) * (su - cu) + (sv - cv) * (sv - cv)), r1 = Math.Sqrt((eu - cu) * (eu - cu) + (ev - cv) * (ev - cv));
        if (Math.Abs(r0 - r1) > _dialect.ArcRadiusTolerance)
        {
            double scale = s.Inch ? 1 / 25.4 : 1;
            string unit = s.Inch ? "in" : "mm";
            s.Error(line, $"Arc end point is not on the circle: start radius {r0 * scale:0.######} {unit}, end radius {r1 * scale:0.######} {unit}. Difference {Math.Abs(r0 - r1):0.#######} mm exceeds {_dialect.ArcRadiusTolerance:0.#######} mm.");
        }
    }

    /// <summary>
    /// The path of the tool with the moves of the driven tools on the part; their programmed moves are laid on it too. A driven tool that
    /// nothing describes gets a size here.
    /// </summary>
    /// <param name="stands">From <see cref="DrivenPath.Find"/>.</param>
    private static IReadOnlyList<Move> PlaceDriven(IReadOnlyList<Move> path, State s, bool?[] stands)
    {
        if (!stands.Any(d => d is not null) && !s.Moves.Exists(m => m.Angle is not null))
            return path;
        var placed = DrivenPath.Place(path, stands);
        for (int i = 0; i < s.Moves.Count; i++)
            s.Moves[i] = DrivenPath.PlaceWhole(s.Moves[i], stands[i]);
        return placed;
    }

    /// <summary>What a driven tool is when neither a comment nor the tool table says it.</summary>
    private void AssumeDriven(State s, bool?[] stands)
    {
        for (int i = 0; i < s.Moves.Count; i++)
        {
            int number = s.Moves[i].Tool;
            if (stands[i] is null || s.Tools.ContainsKey(number) || _options.Tools.ContainsKey(number))
                continue;
            var cuts = Enumerable.Range(i, s.Moves.Count - i).Where(k => s.Moves[k].Tool == number && !s.Moves[k].IsRapid).ToList();
            bool drill = cuts.Count > 0 && cuts.TrueForAll(k => s.Modes[k].Cycle != 0);
            double radius = cuts.Count == 0 ? 0 : cuts.Max(k => s.Moves[k].CompensationRadius);
            var tool = drill ? new ToolDefinition(number, ToolShape.Drill, 10, Description: "assumed") : ToolDefinition.Default(number, 2 * radius);
            s.Tools[number] = tool;
            s.Diagnostics.Add(new Diagnostic(s.Moves[i].Line, DiagnosticSeverity.Warning, drill
                ? (LocalText)$"T{number:00} is a driven tool and nothing says what it is: a drill Ø{tool.Diameter:0.###} is assumed. Write it in a comment, such as (CUTSIGHT T{number} D8.5 DRILL)."
                : $"T{number:00} is a driven tool and nothing says what it is: an end mill Ø{tool.Diameter:0.###} is assumed. Write it in a comment, such as (CUTSIGHT T{number} D8 FL20).", DiagnosticKind.Assumption));
        }
    }
}
