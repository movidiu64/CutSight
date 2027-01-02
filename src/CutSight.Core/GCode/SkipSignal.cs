using CutSight.Core.Geometry;

namespace CutSight.Core.GCode;

/// <summary>
/// G31, the move that a signal stops (Fanuc, Haas). Where it stops is only known on the machine, so #5061–#5063, and all that the
/// program works out from them, are marked: a condition on them is decided as if no signal came, and that is said. An alarm
/// behind such a condition is not told as if it were sure to come.
/// </summary>
public sealed partial class Interpreter
{
    /// <summary>
    /// The condition of IF or WHILE. Null for an alarm (THEN #3000 = …) that only the skip signal decides: it is said and passed over.
    /// </summary>
    /// <param name="then">What IF … THEN sets; null when the condition decides the way of the program.</param>
    /// <param name="alarm">For IF … GOTO: the line of the alarm that the way without a signal ends in, when only that one does.</param>
    private static bool? Decided(Expr condition, int line, State s, AssignStatement? then = null, Func<bool, int?>? alarm = null)
    {
        s.Asked++;
        bool holds = Truth(s.EvalMarked(condition));
        if (!s.UncertainRead)
            return holds;
        if (then is { Target.Constant: 3000 })
        {
            s.WarnOnce($"skip-alarm-{line}", line, "This alarm (#3000) depends on where the skip signal came (G31), which is not known here. The machine may stop here; the simulation goes on.");
            return null;
        }
        if (then is not null)
        {
            s.WarnOnce($"skip-set-{line}", line, "This condition depends on where the skip signal came (G31), which is not known here: it is decided as if no signal came. On the machine the variable may get another value.");
            return holds;
        }
        if (alarm?.Invoke(holds) is int stop)
        {
            s.WarnOnce($"skip-found-{line}", line, $"This condition depends on where the skip signal came (G31), which is not known here. Without a signal the program comes to the alarm (#3000) of line {stop + 1} and the machine stops; the simulation takes the other way, as if the signal had come.");
            return !holds;
        }
        s.WarnOnce($"skip-branch-{line}", line, "This condition depends on where the skip signal came (G31), which is not known here: it is decided as if no signal came. From here on the machine may run other lines.");
        return holds;
    }

    private sealed partial class State
    {
        private readonly HashSet<int> _uncertain = [];
        private readonly Stack<HashSet<int>> _uncertainLocals = new([new HashSet<int>()]);

        private int? _skipLine;
        private Vec3 _skipEnd;

        /// <summary>The line of the last G31; set when its move is done.</summary>
        public int? SkipLine
        {
            get => _skipLine;
            set => (_skipLine, _skipEnd) = (value, Position);
        }

        /// <summary>The expression worked out last has something from the skip signal in it.</summary>
        public bool UncertainRead { get; private set; }

        /// <summary>The expression worked out last has a Q parameter in it that the program made undefined.</summary>
        public bool UndefinedRead { get; private set; }

        /// <summary>The words of this block with something from the skip signal in them.</summary>
        public HashSet<Word> UncertainWords { get; } = [];

        /// <summary>Works an expression out; <see cref="UncertainRead"/> then tells about this one.</summary>
        public double? EvalMarked(Expr expression)
        {
            UncertainRead = UndefinedRead = false;
            return expression.Eval(this);
        }

        private bool IsUncertain(int n) =>
            n is >= 1 and <= 33 ? _uncertainLocals.Peek().Contains(n) : _uncertain.Contains(n) || (_placeUncertain && n is >= 5001 and <= 7999) || (SkipLine is not null && n is >= 5061 and <= 5063);

        private void MarkUncertain(int n, bool uncertain)
        {
            var marks = n is >= 1 and <= 33 ? _uncertainLocals.Peek() : _uncertain;
            if (uncertain)
                marks.Add(n);
            else
                marks.Remove(n);
        }

        /// <summary>IF … THEN that the skip signal decides: whether its variable was set is not known.</summary>
        public void MarkTarget(AssignStatement then)
        {
            if ((then.Target.Constant ?? (int)Math.Round(then.Target.Index.Eval(this) ?? 0)) is var n and not (3000 or 3006))
                MarkUncertain(n, true);
        }

        /// <summary>#5061… after a G31: the end of its move, which is where the control has it when no signal comes.</summary>
        private double? SkipPoint(int n, int line)
        {
            WarnOnce("skip-point", CurrentLine, $"#{n} is where the skip signal stopped the G31 of line {line + 1}, which is not known here: the programmed end of that move is used, as if no signal came. With a tool length on, the value of the control has the length in it too.");
            double scale = Inch ? 1 / 25.4 : 1;
            return n switch
            {
                5061 => _skipEnd.X * (Lathe is null ? 1 : 2) * scale,
                5062 => (Lathe is null ? _skipEnd.Y : _skipEnd.Z) * scale,
                _ => Lathe is null ? _skipEnd.Z * scale : null,
            };
        }
    }
}
