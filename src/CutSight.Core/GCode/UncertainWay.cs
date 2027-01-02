namespace CutSight.Core.GCode;

/// <summary>
/// An IF or a WHILE that the skip signal decides sends the program one way or another, and which way is not known. That lasts until the
/// two ways meet again: the block from there on that all ways go through. What is set between is then not known either, but
/// that the program comes there is.
/// </summary>
public sealed partial class Interpreter
{
    /// <summary>Where the two ways of a condition meet.</summary>
    /// <param name="At">The block; <see cref="AtReturn"/> when it is the end of the subprogram, null when they do not meet, or it cannot be told.</param>
    /// <param name="Sets">The variables that are set on one of the ways.</param>
    /// <param name="Moves">There are blocks with codes on one of the ways: the place and the offsets can be others.</param>
    private sealed record Meeting(int? At, IReadOnlySet<int> Sets, bool Moves);

    private const int AtReturn = -1;
    private static readonly Meeting NoMeeting = new(null, new HashSet<int>(), true);

    private static Meeting MeetingOf(List<Block> blocks, int pc, int mainEnd, IEnumerable<int> externalStarts, State s)
    {
        if (s.Meetings.TryGetValue(pc, out var known))
            return known;
        if (s.ModalMacro is not null)
            return NoMeeting; // each move calls a macro
        // A way that ends in an alarm goes nowhere, so only the others have to meet. When nothing comes after the alarms, they meet before them.
        var meeting = FindMeeting(blocks, pc, mainEnd, externalStarts, alarmEnds: true);
        return s.Meetings[pc] = meeting.At is null ? FindMeeting(blocks, pc, mainEnd, externalStarts, alarmEnds: false) : meeting;
    }

    /// <summary>
    /// The blocks of the program that a block is in and where each leads, counted from its first one. After them come the end of the
    /// whole run, the return, and the one end that both lead to.
    /// </summary>
    private sealed class WayMap(List<Block> blocks, int from, int to, bool alarmEnds)
    {
        private Dictionary<int, List<int>>? _sequence; // N number → its blocks, in order

        public int From => from;
        public int Count => to - from;
        public int Stop => Count;
        public int Back => Count + 1;
        public int End => Count + 2;

        private Dictionary<int, List<int>> Sequence()
        {
            var sequence = new Dictionary<int, List<int>>();
            for (int k = from; k < to; k++)
            {
                var n = blocks[k].Words.FirstOrDefault(w => w.Letter == 'N');
                if (n.Letter != 'N')
                    continue;
                int number = (int)Math.Round(n.Value);
                if (!sequence.TryGetValue(number, out var at))
                    sequence[number] = at = [];
                at.Add(k);
            }
            return sequence;
        }

        private int? Jumps(Expr target, int k) => target is NumberExpr { Value: var n } && (_sequence ??= Sequence()).TryGetValue((int)Math.Round(n), out var at)
            ? (at.Exists(x => x > k) ? at.Find(x => x > k) : at[0]) - from : null;

        private int Next(int k) => k + 1 < to ? k + 1 - from : Back;

        public bool IsAlarm(int node) => node < Count && blocks[node + from] is { Unsupported: false, Statement: AssignStatement { Target.Constant: 3000 } };

        /// <summary>The ways of an IF … GOTO: to its target, and on to the next block.</summary>
        public (int? Jump, int On) WaysOf(IfGotoStatement g, int k) => (Jumps(g.Target, k), Next(k));

        /// <summary>Where the program can go from a block.</summary>
        public int[] After(int node)
        {
            if (node == Stop || node == Back)
                return [End];
            if (node == End)
                return [];
            int k = node + from;
            var block = blocks[k];
            if (block.Unsupported)
                return [Next(k)];
            int[] ways = block.Statement switch
            {
                AssignStatement { Target.Constant: 3000 } when alarmEnds => [],
                GotoStatement g => [Jumps(g.Target, k) ?? End],
                IfGotoStatement g => [Jumps(g.Target, k) ?? End, Next(k)],
                WhileStatement w => blocks.FindIndex(k, to - k, b => b.Statement is EndStatement e && e.Id == w.Id) is var close and >= 0
                    ? w.Condition is null ? [Next(k)] : [Next(k), Next(close)] : [End],
                EndStatement e => blocks.FindLastIndex(k, k - from + 1, b => b.Statement is WhileStatement w && w.Id == e.Id) is var open and >= 0 ? [open - from] : [End],
                null when HasM(block, 2) || HasM(block, 30) => [Stop],
                null when HasM(block, 99) => [block.Words.Exists(w => w.Letter == 'P') ? End : Back],
                _ => [Next(k)],
            };
            return block.HasSkip ? [.. ways, Next(k)] : ways;
        }

        /// <summary>The block of the alarm (#3000) that a way comes to whatever happens; null when it can come to an end.</summary>
        public int? OnlyAlarm(int start)
        {
            int? alarm = null;
            var seen = new HashSet<int> { start };
            var open = new Stack<int>([start]);
            while (open.TryPop(out int node))
            {
                if (node >= Count)
                    return null;
                if (IsAlarm(node))
                    alarm = alarm is int first && first < node ? first : node;
                foreach (int next in After(node))
                {
                    if (seen.Add(next))
                        open.Push(next);
                }
            }
            return alarm + from;
        }
    }

    /// <summary>
    /// An IF … GOTO that the skip signal decides, with an alarm (#3000) at the end of the way without a signal, and only there: programs
    /// look so whether the probe has found the part. The part is taken as found then, or nothing of the program would be simulated.
    /// Gives the block of the alarm.
    /// </summary>
    private static int? AlarmWithoutSignal(List<Block> blocks, int pc, int mainEnd, IEnumerable<int> externalStarts, IfGotoStatement statement, bool holds)
    {
        var (from, to) = ProgramOf(blocks, pc, mainEnd, externalStarts);
        var map = new WayMap(blocks, from, to, alarmEnds: true);
        var (jump, on) = map.WaysOf(statement, pc);
        if (jump is not int there)
            return null;
        return map.OnlyAlarm(holds ? there : on) is int alarm && map.OnlyAlarm(holds ? on : there) is null ? alarm : null;
    }

    /// <summary>The nearest block that every way from <paramref name="pc"/> to an end goes through (its immediate post-dominator).</summary>
    private static Meeting FindMeeting(List<Block> blocks, int pc, int mainEnd, IEnumerable<int> externalStarts, bool alarmEnds)
    {
        var (from, to) = ProgramOf(blocks, pc, mainEnd, externalStarts);
        var map = new WayMap(blocks, from, to, alarmEnds);
        int count = map.Count, stop = map.Stop, back = map.Back, end = map.End;
        int[] After(int node) => map.After(node);

        // All that can be reached, and the ways there from behind.
        var before = new Dictionary<int, List<int>> { [pc - from] = [] };
        var open = new Stack<int>([pc - from]);
        while (open.TryPop(out int node))
        {
            foreach (int next in After(node))
            {
                if (!before.TryGetValue(next, out var those))
                {
                    before[next] = those = [];
                    open.Push(next);
                }
                those.Add(node);
            }
        }
        if (!before.ContainsKey(end))
            return NoMeeting;

        // Backwards from the end, each node after those it leads to; then, until nothing changes, the nearest one on all its ways (Cooper, Harvey, Kennedy).
        var order = new List<int>();
        var place = new Dictionary<int, int>();
        var walk = new Stack<(int Node, int Child)>([(end, 0)]);
        var seen = new HashSet<int> { end };
        while (walk.TryPop(out var step))
        {
            var children = before[step.Node];
            if (step.Child < children.Count)
            {
                walk.Push((step.Node, step.Child + 1));
                if (seen.Add(children[step.Child]))
                    walk.Push((children[step.Child], 0));
                continue;
            }
            place[step.Node] = order.Count;
            order.Add(step.Node);
        }
        var nearest = new Dictionary<int, int> { [end] = end };
        for (bool changed = true; changed;)
        {
            changed = false;
            for (int i = order.Count - 2; i >= 0; i--)
            {
                int? found = null;
                foreach (int next in After(order[i]))
                {
                    if (!nearest.ContainsKey(next))
                        continue;
                    int a = next, b = found ?? next;
                    while (a != b)
                    {
                        while (place[a] < place[b])
                            a = nearest[a];
                        while (place[b] < place[a])
                            b = nearest[b];
                    }
                    found = a;
                }
                if (found is int first && (!nearest.TryGetValue(order[i], out int old) || old != first))
                    (nearest[order[i]], changed) = (first, true);
            }
        }
        if (!nearest.TryGetValue(pc - from, out int meet) || meet == end || meet == stop)
            return NoMeeting;

        // What is on the ways until there.
        var sets = new HashSet<int>();
        bool moves = false;
        var between = new HashSet<int> { pc - from, meet };
        open.Push(pc - from);
        while (open.TryPop(out int node))
        {
            foreach (int next in After(node).Where(n => n < count && place.ContainsKey(n) && between.Add(n))) // a way into an alarm sets nothing for later
                open.Push(next);
            var block = blocks[node + from];
            var set = block.Statement switch { AssignStatement a => a.Target, IfThenStatement t => t.Then.Target, _ => null };
            if (set is { Constant: null } || Calls(block))
                return NoMeeting; // which variables are set there is not known
            if (set?.Constant is int variable)
                sets.Add(variable);
            moves |= block.Statement is null && block.Words.Exists(w => w.Letter != 'N');
        }
        return new Meeting(meet == back ? AtReturn : meet + from, sets, moves);
    }

    private static bool HasM(Block block, int code) => block.Words.Exists(w => w.Letter == 'M' && Math.Round(w.Value) == code);

    /// <summary>Something else runs here, which can set any variable.</summary>
    private static bool Calls(Block block) => HasM(block, 98) || HasM(block, 97) || block.Words.Exists(w => w.Letter == 'G' && w.Value is 65 or 66 or 66.1);

    private sealed partial class State
    {
        private readonly List<(int Line, int From, int? At, int Depth, Meeting Meeting)> _ways = [];
        private bool _placeUncertain;

        /// <summary>Where the ways of the conditions of this program meet, by the block of the condition.</summary>
        public Dictionary<int, Meeting> Meetings { get; } = [];

        /// <summary>The line of the condition that the skip signal decided, while the ways from it have not met yet.</summary>
        public int? UncertainFrom => _ways.Count > 0 ? _ways[0].Line : null;

        /// <summary>The condition in block <paramref name="pc"/> was decided without knowing it.</summary>
        public void StartWays(int pc, int line, Meeting meeting)
        {
            if (!_ways.Exists(w => w.From == pc && w.Depth == _loops.Count))
                _ways.Add((line, pc, meeting.At, _loops.Count, meeting));
        }

        /// <summary>The program comes to block <paramref name="pc"/>.</summary>
        public void MeetWays(int pc)
        {
            for (int i = _ways.Count - 1; i >= 0; i--)
            {
                if (_ways[i].At == pc && _ways[i].Depth == _loops.Count)
                    EndWays(i);
            }
        }

        /// <summary>The program that runs now goes back to the one that called it.</summary>
        private void LeaveWays()
        {
            for (int i = _ways.Count - 1; i >= 0; i--)
            {
                if (_ways[i].Depth == _loops.Count && _ways[i].At is not null)
                    EndWays(i);
            }
        }

        private void EndWays(int i)
        {
            var meeting = _ways[i].Meeting;
            _ways.RemoveAt(i);
            foreach (int variable in meeting.Sets)
                MarkUncertain(variable, true);
            _placeUncertain |= meeting.Moves;
        }
    }
}
