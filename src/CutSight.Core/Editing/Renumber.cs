using System.Globalization;
using System.Text.RegularExpressions;
using CutSight.Core.GCode;

namespace CutSight.Core.Editing;

public enum NumberedLines
{
    /// <summary>Every block gets a number.</summary>
    All,

    /// <summary>Only the blocks that have a number now.</summary>
    Numbered,

    /// <summary>The numbers are taken out, except where a jump goes to.</summary>
    None,
}

/// <param name="Start">The first number.</param>
/// <param name="Step">From one number to the next.</param>
/// <param name="Space">A space after the number.</param>
public sealed record RenumberOptions(NumberedLines Lines = NumberedLines.All, int Start = 10, int Step = 10, bool Space = true);

/// <summary>
/// Block numbers (N) written anew, or taken out. Jumps to a number (GOTO, Haas M96, M97 and G150, Philips G14 / G29) and the figure of a turning cycle (G71 P Q) follow it.
/// The numbering starts again at each program of the file. A Klartext program gets its own numbers: 0, 1, 2…
/// </summary>
public static class Renumber
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>The largest block number of the older controls (five digits).</summary>
    public const int Largest = 99999;

    private static readonly Regex Head = new(@"^(?<skip>\s*(?:/\d?\s*)*)(?:N\s*(?<number>\d+)(?<space>\s*))?", Options);
    private static readonly Regex KlartextHead = new(@"^(?<skip>\s*)(?<number>\d+)(?=\s|$)", Options);

    /// <summary>What starts a program: O1000, a name of Fanuc in &lt; &gt;, or Philips N9001 after %PM.</summary>
    private static readonly Regex ProgramStart = new(@"^\s*(?::|O\s*\d|<)", Options);
    private static readonly Regex Memory = new(@"^\s*%\s*(?<kind>[A-Z])M\b", Options);
    private static readonly Regex Jump = new(@"(?<word>GOTO\s*)(?<to>\d+)", Options);
    private static readonly Regex JumpToValue = new(@"GOTO\s*[#\[]", Options);
    private static readonly Regex LocalCall = new(@"(?<![A-Z])M\s*0*97(?!\d)", Options);
    /// <summary>Haas: a jump when an input is off. On Fanuc P is a program there.</summary>
    private static readonly Regex InputJump = new(@"(?<![A-Z])M\s*0*96(?!\d)", Options);
    private static readonly Regex Pocket = new(@"(?<![A-Z])G\s*150(?![\d.])", Options);
    private static readonly Regex Return = new(@"(?<![A-Z])M\s*0*99(?!\d)", Options);
    private static readonly Regex PWord = new(@"(?<word>(?<![A-Z])P\s*)(?<to>\d+)", Options);
    private static readonly Regex PhilipsRepeat = new(@"(?<![A-Z\d])G\s*0*14(?!\d)", Options);
    private static readonly Regex PhilipsRepeatTo = new(@"(?<word>N\s*[12]\s*=\s*)(?<to>\d+)", Options);
    private static readonly Regex PhilipsJump = new(@"(?<![A-Z\d])G\s*0*29(?!\d)", Options);
    private static readonly Regex PhilipsJumpTo = new(@"(?<word>(?<![A-Z])N\s*=?\s*)(?<to>\d+)", Options);

    private static readonly Regex Figure = new(@"(?<![A-Z\d])G\s*7[0-3](?![\d.]).*(?<![A-Z])P\s*\d+.*(?<![A-Z])Q\s*\d", Options);
    private static readonly Regex FigureEnds = new(@"(?<word>(?<![A-Z])[PQ]\s*)(?<to>\d+)", Options);

    /// <summary>A line of a header, not a block: Sodick's H001 = +0.150 and C001 = …; LinuxCNC's O-codes.</summary>
    private static readonly Regex HeaderLine = new(@"^\s*(?:[A-Z]\w*\s*=|O|<)", Options);

    public static ProgramEdit Run(string program, RenumberOptions settings, InterpreterOptions? options = null)
    {
        string[] before = ProgramEdit.Split(program);
        if (ProgramEdit.IsKlartext(before))
            return Klartext(program, before, settings);
        if (settings.Lines != NumberedLines.None && (settings.Start < 0 || settings.Step < 1))
            return ProgramEdit.Refuse(program, "The first number cannot be negative, and the step must be at least 1.");

        var path = ProgramEdit.Read(before, options);
        if (path.IsWireEdm && !path.Dialect.CharmillesWire && !path.Dialect.FanucWire && before.Any(l => Regex.IsMatch(ProgramEdit.Code(l, false), @"M\s*0*98", Options)))
            return ProgramEdit.Refuse(program, "This Sodick program calls subprograms by their block number (M98 P): its numbers stay as they are.");
        bool philips = path.Dialect.PhilipsCycles;
        string[] code = [.. before.Select(l => ProgramEdit.Code(l, false))];
        int variable = Array.FindIndex(code, c => JumpToValue.IsMatch(c));
        if (variable >= 0)
            return ProgramEdit.Refuse(program, $"Line {variable + 1} jumps to a number worked out in the program (GOTO #…): its numbers stay as they are.");

        bool haas = path.Dialect.HaasRules != false && path.Dialect is { LinuxCnc: false, PhilipsCycles: false, HeidenhainCycles: false };
        bool[] parameters = ProgramEdit.ParameterLines(code); // N is the number of the parameter there
        var notes = new List<EditNote>();
        string[] after = [.. before];
        foreach (var (first, last) in Programs(code, philips))
        {
            // Where the jumps of this program go.
            var jumps = new List<(int Line, Group To)>();
            for (int i = first; i < last; i++)
                jumps.AddRange(Jumps(code[i], philips, path.IsTurning, haas).Select(to => (i, to)));
            var targets = jumps.Select(j => Number(j.To)).ToHashSet();

            var renamed = new Dictionary<int, int>();
            long next = settings.Start;
            for (int i = first; i < last; i++)
            {
                if (parameters[i])
                    continue;
                var head = Head.Match(before[i]);
                bool numbered = head.Groups["number"].Success;
                int old = numbered ? Number(head.Groups["number"]) : -1;
                if (!IsBlock(code[i], head.Length, numbered, philips))
                    continue;
                bool isTarget = numbered && targets.Contains(old) && !renamed.ContainsKey(old);
                string rest = before[i][head.Length..];
                string skip = head.Groups["skip"].Value;
                if (settings.Lines == NumberedLines.None && !isTarget)
                {
                    if (numbered)
                        after[i] = skip + rest;
                    continue;
                }
                if (settings.Lines == NumberedLines.None)
                {
                    renamed[old] = old;
                    notes.Add(new EditNote(i, $"N{old} stays: a jump goes to it."));
                    continue;
                }
                if (settings.Lines == NumberedLines.Numbered && !numbered)
                    continue;
                if (next > Largest)
                    return ProgramEdit.Refuse(program, $"The numbers would go past N{Largest}: take a smaller step, or number fewer lines.");
                if (numbered)
                    renamed.TryAdd(old, (int)next);
                after[i] = FormattableString.Invariant($"{skip}N{next}") + (settings.Space && rest.Length > 0 ? " " : "") + rest;
                next += settings.Step;
            }

            // The jumps go to the new numbers, from the end of a line on so that the places before stay right.
            var headGrew = jumps.Select(j => j.Line).Distinct().ToDictionary(i => i, i => after[i].Length - before[i].Length);
            foreach (var (i, to) in jumps.OrderByDescending(j => j.To.Index))
            {
                int old = Number(to);
                if (!renamed.TryGetValue(old, out int now))
                {
                    if (Pocket.IsMatch(code[i]))
                        continue; // its outline is a program O then
                    notes.Add(new EditNote(i, $"It jumps to N{old}, which is not in this program."));
                    continue;
                }
                int at = to.Index + headGrew[i];
                after[i] = after[i][..at] + now.ToString(CultureInfo.InvariantCulture) + after[i][(at + to.Length)..];
            }
        }

        // The proof: the program still runs the same path.
        LocalText? difference = PathCheck.Same(path, ProgramEdit.Read(after, options));
        return difference is null ? ProgramEdit.Between(program, before, after, notes)
            : ProgramEdit.Refuse(program, $"With new numbers the program would not run the same path ({difference}): its numbers stay as they are.");
    }

    private static int Number(Group digits) =>
        int.TryParse(digits.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : int.MaxValue;

    /// <summary>A line that carries a number: not empty, a comment, %, a program number or a line of a header.</summary>
    private static bool IsBlock(string code, int head, bool numbered, bool philips)
    {
        string rest = code[Math.Min(head, code.Length)..];
        if (rest.Contains('%') || code.TrimStart().StartsWith('%') || code.TrimStart().StartsWith(':'))
            return false; // also Heidenhain's last line, N99999999 %NAME
        if (philips && numbered && Regex.IsMatch(code, @"^\s*N\s*9\d{3,}\s*$", Options))
            return false; // the number of the program
        if (numbered)
            return !Regex.IsMatch(rest, @"^\s*(?:O\s*\d|<)", Options);
        return !string.IsNullOrWhiteSpace(rest.Replace("*", "")) && !HeaderLine.IsMatch(rest);
    }

    /// <summary>The programs of the file, as ranges of lines: numbers start again at each.</summary>
    private static List<(int First, int Last)> Programs(string[] code, bool philips)
    {
        var result = new List<(int, int)>();
        int first = 0;
        bool take = true;
        for (int i = 0; i < code.Length; i++)
        {
            var memory = philips ? Memory.Match(code[i]) : Match.Empty;
            bool starts = memory.Success || (philips
                ? Regex.IsMatch(code[i], @"^\s*N\s*9\d{3,}\s*$", Options)
                : ProgramStart.IsMatch(Head.Replace(code[i], "")) && !Regex.IsMatch(code[i], @"^\s*(?:N\s*\d+\s*)?O\s*\d+\s*[A-Z]", Options));
            if (!starts)
                continue;
            if (i > first && take)
                result.Add((first, i));
            first = i;
            if (memory.Success)
                take = memory.Groups["kind"].Value.ToUpperInvariant() is "P" or "M"; // not the tool memory: N is the tool there
        }
        if (take)
            result.Add((first, code.Length));
        return result;
    }

    private static IEnumerable<Group> Jumps(string code, bool philips, bool turning, bool haas)
    {
        if (turning && Figure.IsMatch(code))
        {
            // The first and the last block of the figure that a roughing cycle cuts.
            foreach (Match m in FigureEnds.Matches(code))
                yield return m.Groups["to"];
            yield break;
        }
        foreach (Match m in Jump.Matches(code))
            yield return m.Groups["to"];
        if (LocalCall.IsMatch(code) || Return.IsMatch(code) || Pocket.IsMatch(code) || (haas && InputJump.IsMatch(code)))
        {
            foreach (Match m in PWord.Matches(code))
                yield return m.Groups["to"];
        }
        if (!philips)
            yield break;
        if (PhilipsRepeat.IsMatch(code))
        {
            foreach (Match m in PhilipsRepeatTo.Matches(code))
                yield return m.Groups["to"];
        }
        else if (PhilipsJump.IsMatch(code))
        {
            var m = PhilipsJumpTo.Matches(code[Head.Match(code).Length..]).LastOrDefault();
            if (m is not null)
            {
                // In the whole line's places.
                var whole = PhilipsJumpTo.Match(code, Head.Match(code).Length + m.Index);
                if (whole.Success)
                    yield return whole.Groups["to"];
            }
        }
    }

    /// <summary>Klartext blocks are numbered from 0 on, one by one; the lines a block goes on in have no number.</summary>
    private static ProgramEdit Klartext(string program, string[] before, RenumberOptions settings)
    {
        if (settings.Lines == NumberedLines.None)
            return ProgramEdit.Refuse(program, "The blocks of a Klartext program always have numbers.");
        string[] after = [.. before];
        int next = 0;
        bool goesOn = false;
        for (int i = 0; i < before.Length; i++)
        {
            bool continued = goesOn;
            goesOn = before[i].TrimEnd().EndsWith('~') || (continued && string.IsNullOrWhiteSpace(before[i]));
            if (continued || string.IsNullOrWhiteSpace(before[i]))
                continue;
            var head = KlartextHead.Match(before[i]);
            after[i] = head.Success
                ? FormattableString.Invariant($"{head.Groups["skip"].Value}{next}") + before[i][head.Length..]
                : FormattableString.Invariant($"{next} ") + before[i].TrimStart();
            next++;
        }
        return ProgramEdit.Between(program, before, after, []);
    }
}
