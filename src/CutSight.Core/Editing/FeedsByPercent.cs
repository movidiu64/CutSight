using System.Globalization;
using System.Text.RegularExpressions;
using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Editing;

/// <summary>
/// The feeds and the spindle speeds written in a program, raised or lowered by percent, for one tool or for all. Where the feed
/// and the speed belong to a thread, nothing changes for that tool: the machine would cut another pitch.
/// </summary>
public static class FeedsByPercent
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Word = new(@"(?<![A-Z#\d.])(?<letter>[FS])(?<space>\s*)(?<value>\d+(?:\.\d*)?|\.\d+)(?![\d.]|\s*=)", Options);
    private static readonly Regex Unknown = new(@"(?<![A-Z#\d.])[FS]\s*[-+]?\s*(?:#|\[|Q)", Options);
    private static readonly Regex CycleFeed = new(@"(?<![A-Z])Q(?:206|207|208|253|385|351|496)\s*=", Options);

    // Threads: tapping, thread cycles and single thread cuts. The same number is boring on another control (G76, G85, G86).
    private static readonly Regex MillThread = new(@"(?<![A-Z\d])(?:G\s*0*(?:33|74|84|184)(?!\d)|M\s*0*29(?!\d))", Options);
    private static readonly Regex LinuxThread = new(@"(?<![A-Z\d])G\s*0*(?:33|74|76|84)(?!\d)", Options);
    private static readonly Regex LatheThread = new(@"(?<![A-Z\d])(?:G\s*0*(?:32|33|34|76|78|84|88|92|184|195|196)(?!\d)|M\s*0*29(?!\d))", Options);
    private static readonly Regex HeidenhainThread = new(@"(?<![A-Z\d])G\s*0*(?:84|85|86|206|207|209|262|263|264|265|267)(?!\d)", Options);
    private static readonly Regex PhilipsThread = new(@"(?<![A-Z\d])G\s*0*84(?!\d)", Options);
    private static readonly Regex SpeedLimit = new(@"(?<![A-Z\d])G\s*0*(?:50|92)(?!\d).*S", Options);
    private static readonly Regex KlartextThread = new(@"CYCL\s+DEF\s+(?:2|17|18|20[679]|26[2-57])(?:\.\d+)?(?!\d)", Options);

    private static readonly Regex GivesFeed = new(@"(?<![A-Z#\d.])F\s*[-+]?\s*(?:[\d.#\[]|Q|MAX)|(?<![A-Z])CYCL\s+(?:DEF|CALL)", Options);
    private static readonly Regex SectionStart = new(@"^\s*(?:N?\s*\d+\s*)?(?:[:O]\s*[\d<]|G\s*98\s*L|LBL(?![A-Z]))", Options);
    private static readonly Regex SectionEnd = new(@"(?<![A-Z\d])M\s*0*(?:2|30|99)(?!\d)|(?<![A-Z])(?:G\s*98\s*L|LBL)\s*0(?!\d)", Options);
    private static readonly Regex Call = new(@"(?<![A-Z])(?:M\s*98|G\s*6[56])(?![\d.]).*?(?<![A-Z])P\s*(?<number>\d+)", Options);
    private static readonly Regex ProgramNumber = new(@"^\s*(?:N\s*\d+\s*)?[:O]\s*(?<number>\d+)", Options);

    /// <param name="feed">New feed in percent of the old one; 100 leaves it.</param>
    /// <param name="speed">New spindle speed in percent of the old one.</param>
    /// <param name="tool">Only the operations of this tool, or null for all.</param>
    public static ProgramEdit Run(string program, double feed, double speed, int? tool = null, InterpreterOptions? options = null)
    {
        if (feed is <= 0 or > 1000 || speed is <= 0 or > 1000)
            return ProgramEdit.Refuse(program, "The percent must be above 0, and 1000 at most.");
        string[] before = ProgramEdit.Split(program), after = [.. before];
        var path = ProgramEdit.Read(before, options);
        if (path.IsWireEdm)
            return ProgramEdit.Refuse(program, "This is not done for wire programs: the speed is that of the cutting condition.");
        if (ProgramEdit.SpacedNumber(path) is { } spaced)
            return ProgramEdit.Refuse(program, spaced);
        bool klartext = ProgramEdit.IsKlartext(before);
        string[] code = [.. before.Select(l => ProgramEdit.Code(l, klartext))];
        var notes = new List<EditNote>();

        // The tool of each line; a line outside all operations has none, and changes only when all do.
        var toolOf = new int?[before.Length];
        var operationOf = new int[before.Length];
        Array.Fill(operationOf, -1);
        for (int k = 0; k < path.Operations.Count; k++)
        {
            var (first, last) = Operation.LinesOf(path.Operations, k, path.ProgrammedMoves);
            for (int i = Math.Max(0, first); i <= last && i < before.Length; i++)
                (toolOf[i], operationOf[i]) = (path.Operations[k].Tool, k);
        }
        var threads = new Dictionary<int, int>(); // operation → the line of its first thread
        for (int i = 0; i < code.Length; i++)
        {
            if (IsThread(code[i], path.Dialect, klartext))
                threads.TryAdd(operationOf[i], i);
        }

        // A tool also runs lines that are not among its own: those of a subprogram, and of programs in other files.
        var section = Sections(code, operationOf);
        var run = new HashSet<(int Operation, int Section)>();
        for (int k = 0; k < path.Operations.Count; k++)
        {
            for (int i = path.Operations[k].FirstProgramMove; i <= path.Operations[k].LastProgramMove; i++)
            {
                int line = path.ProgrammedMoves[i].Line;
                // The way to the change of the next tool is on the line of that one.
                if (line >= 0 && line < code.Length && operationOf[line] != k && (operationOf[line] < 0 || path.Operations[operationOf[line]].StartLine != line))
                    run.Add((k, section[line]));
            }
        }
        var others = new List<(int Operation, int Line)>(); // the first line of each of those sections that gives a feed or a speed
        foreach (var (k, part) in run.Order())
        {
            int thread = -1;
            for (int i = 0; i < code.Length; i++)
            {
                if (section[i] != part)
                    continue;
                if (thread < 0 && IsThread(code[i], path.Dialect, klartext))
                    threads.TryAdd(k, thread = i);
                if (Word.IsMatch(code[i]) && !Stays(code[i], path.Dialect) && !others.Exists(o => o.Operation == k && section[o.Line] == part))
                    others.Add((k, i));
            }
        }
        var outside = new List<int>(); // lines that call a program of another file
        for (int i = 0; i < code.Length; i++)
        {
            if (OtherProgram(code[i], code, options) is not { } called)
                continue;
            if (called.Any(l => Word.IsMatch(l)))
                outside.Add(i);
            if (called.Any(l => IsThread(l, path.Dialect, klartext)))
                threads.TryAdd(operationOf[i], i);
        }

        var told = new HashSet<int>();
        bool cycles = false;
        for (int i = 0; i < code.Length; i++)
        {
            if (tool is { } only && toolOf[i] != only)
                continue;
            if (Unknown.IsMatch(code[i]))
                notes.Add(new EditNote(i, "The value comes from a variable: it stays."));
            if (!cycles && (klartext || path.Dialect.HeidenhainCycles) && CycleFeed.IsMatch(code[i]))
            {
                cycles = true;
                notes.Add(new EditNote(i, "The feeds inside the cycles (Q206, Q207 …) stay."));
            }
            if (!Word.IsMatch(code[i]) || Stays(code[i], path.Dialect))
                continue;
            if (threads.TryGetValue(operationOf[i], out int thread))
            {
                if (told.Add(operationOf[i]))
                    notes.Add(new EditNote(i, $"It stays: this tool cuts a thread (line {thread + 1}), where the feed and the speed belong together."));
                continue;
            }
            // From the last one on, so that the places in front stay right.
            foreach (Match m in Word.Matches(code[i]).Reverse())
            {
                bool isFeed = m.Groups["letter"].Value is "F" or "f";
                double percent = isFeed ? feed : speed;
                var value = m.Groups["value"];
                if (percent != 100)
                    after[i] = after[i][..value.Index] + Scaled(value.Value, percent / 100, isFeed) + after[i][(value.Index + value.Length)..];
            }
        }

        bool Chosen(int k) => k >= 0 && (tool is null || path.Operations[k].Tool == tool) && !threads.ContainsKey(k);
        if (tool is not null)
        {
            foreach (int line in others.Where(o => Chosen(o.Operation)).Select(o => o.Line).Distinct())
                notes.Add(new EditNote(line, $"T{tool} also runs these lines, which are not its own (a subprogram): their feeds and speeds stay."));
        }
        foreach (int line in outside.Where(i => Chosen(operationOf[i])))
            notes.Add(new EditNote(line, "The feeds and speeds in the program that it calls, in another file, stay."));
        foreach (int line in ProgramEdit.MissingCalls(path).Where(i => i < code.Length && Chosen(operationOf[i])))
            notes.Add(new EditNote(line, "The program that it calls is not found: its feeds and speeds stay. Check that it cuts no thread, whose pitch would change."));
        for (int k = 0; tool is not null && k < path.Operations.Count; k++)
        {
            if (Chosen(k))
                FromBefore(k);
        }

        var now = ProgramEdit.Read(after, options);
        LocalText? difference = SamePlaces(path, now);
        if (difference is null && Inherited(path, now, Chosen, threads, notes) is { } pitch)
            return ProgramEdit.Refuse(program, pitch);
        return difference is null ? ProgramEdit.Between(program, before, after, notes)
            : ProgramEdit.Refuse(program, $"The program would not run the same path ({difference}): nothing is changed.");

        // The tool chosen starts to cut before it gives a feed: that one belongs to the tool before, and stays.
        void FromBefore(int k)
        {
            var operation = path.Operations[k];
            for (int i = operation.FirstProgramMove; feed != 100 && i <= operation.LastProgramMove; i++)
            {
                var move = path.ProgrammedMoves[i];
                if (move.IsRapid)
                    continue;
                if (operationOf[move.Line] == k && !Enumerable.Range(operation.StartLine, Math.Max(0, move.Line - operation.StartLine + 1)).Any(l => GivesFeed.IsMatch(code[l])))
                    notes.Add(new EditNote(move.Line, $"T{operation.Tool} has no feed of its own here: it goes on with that of the tool before, which stays."));
                return;
            }
        }
    }

    /// <summary>
    /// A tool without an F or S of its own goes on with the one before it, and so changes with it. That is said, and for a thread
    /// it is why nothing is done: its pitch would change.
    /// </summary>
    private static LocalText? Inherited(Toolpath before, Toolpath after, Func<int, bool> chosen, Dictionary<int, int> threads, List<EditNote> notes)
    {
        for (int k = 0; k < before.Operations.Count; k++)
        {
            if (chosen(k))
                continue;
            var operation = before.Operations[k];
            bool told = false;
            for (int i = operation.FirstProgramMove; i <= operation.LastProgramMove; i++)
            {
                var (a, b) = (before.ProgrammedMoves[i], after.ProgrammedMoves[i]);
                if (a.IsRapid || (Same(a.Feed, b.Feed) && Same(a.SpindleSpeed, b.SpindleSpeed)))
                    continue;
                // With a feed for each revolution the pitch stays, whatever the speed is.
                if (threads.TryGetValue(k, out int thread) && Math.Abs(a.Feed * b.SpindleSpeed - b.Feed * a.SpindleSpeed) > 1e-6 * a.Feed * Math.Max(1, a.SpindleSpeed))
                    return $"T{operation.Tool} cuts a thread (line {thread + 1}) with a feed or a speed that is given outside of its own lines, and the pitch would change: nothing is changed. Write its own F and S first.";
                if (!told)
                    notes.Add(new EditNote(a.Line, $"T{operation.Tool} changes too: it has no feed or speed of its own here and goes on with that of the tool before. Write its own F and S."));
                told = true;
            }
        }
        return null;

        static bool Same(double x, double y) => Math.Abs(x - y) < 1e-9;
    }

    /// <summary>The parts of a program that run as one: split where a program or a label starts or ends, and at each tool.</summary>
    private static int[] Sections(string[] code, int[] operationOf)
    {
        var section = new int[code.Length];
        for (int i = 1; i < code.Length; i++)
            section[i] = section[i - 1] + (SectionStart.IsMatch(code[i]) || SectionEnd.IsMatch(code[i - 1]) || operationOf[i] != operationOf[i - 1] ? 1 : 0);
        return section;
    }

    /// <summary>The lines of a program in another file that a block calls by its number, or null.</summary>
    private static string[]? OtherProgram(string line, string[] code, InterpreterOptions? options)
    {
        if (options?.SubprogramSource is not { } source || Call.Match(line) is not { Success: true } call || !int.TryParse(call.Groups["number"].Value, out int number)
            || code.Any(c => ProgramNumber.Match(c) is { Success: true } own && own.Groups["number"].Value.TrimStart('0') == call.Groups["number"].Value.TrimStart('0')))
            return null;
        return source(number) is { } found ? [.. ProgramEdit.Split(found.Text).Select(l => ProgramEdit.Code(l, false))] : null;
    }

    private static bool IsThread(string code, Dialect dialect, bool klartext) =>
        klartext ? KlartextThread.IsMatch(code)
            : dialect.Turning ? LatheThread.IsMatch(code) && !SpeedLimit.IsMatch(code)
            : (dialect.HeidenhainCycles ? HeidenhainThread : dialect.PhilipsCycles ? PhilipsThread : dialect.LinuxCnc ? LinuxThread : MillThread).IsMatch(code);

    /// <summary>F and S that are no feed and no speed: a dwell, a limit of the speed, what is handed to a macro.</summary>
    private static bool Stays(string code, Dialect dialect) =>
        CodeStyler.Words(code).Any(w => (w.Letter == 'G' && ((w.Value is 4 or 10 or 65 or 66) || ((w.Value is 50 or 92) && dialect.Turning)))
            || (w.Letter == 'M' && w.Value is 19));

    /// <summary>As the number was written: whole numbers stay whole while they are large enough, a point stays a point.</summary>
    internal static string Scaled(string old, double factor, bool feed)
    {
        double value = double.Parse(old, CultureInfo.InvariantCulture) * factor;
        int point = old.IndexOf('.');
        int decimals = point < 0 ? 0 : old.Length - point - 1;
        // A speed is a whole number; a small feed (mm/rev, inches) keeps three figures.
        int needed = !feed ? 0 : value >= 100 ? 0 : value >= 10 ? 1 : value >= 1 ? 2 : value >= 0.1 ? 3 : 4;
        value = Math.Round(value, Math.Max(decimals, point < 0 && value >= 10 ? 0 : needed), MidpointRounding.AwayFromZero);
        string text = value.ToString("0.####", CultureInfo.InvariantCulture);
        return point >= 0 && !text.Contains('.') ? text + "." + new string('0', decimals) : text;
    }

    private static LocalText? SamePlaces(Toolpath before, Toolpath after)
    {
        if (before.ProgrammedMoves.Count != after.ProgrammedMoves.Count)
            return $"{before.ProgrammedMoves.Count} moves before, {after.ProgrammedMoves.Count} after";
        for (int i = 0; i < before.ProgrammedMoves.Count; i++)
        {
            if (!PathCheck.Same(before.ProgrammedMoves[i], after.ProgrammedMoves[i] with { Feed = before.ProgrammedMoves[i].Feed }))
                return $"line {before.ProgrammedMoves[i].Line + 1} moves differently";
        }
        return null;
    }
}
