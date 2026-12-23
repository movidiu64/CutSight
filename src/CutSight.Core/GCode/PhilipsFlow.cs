namespace CutSight.Core.GCode;

/// <summary>One part program or macro of a Philips file: its blocks, and the number of its first one.</summary>
internal sealed class PhilipsProgram(int start, int end, int? number, bool macro)
{
    private Dictionary<int, int>? _numbers;

    public int Start { get; } = start;

    /// <summary>The first block after it.</summary>
    public int End { get; } = end;

    public int? Number { get; } = number;
    public bool Macro { get; } = macro;

    /// <summary>The block N<paramref name="number"/> of this program.</summary>
    public int? Find(List<Block> blocks, int number)
    {
        if (_numbers is null)
        {
            _numbers = new();
            for (int k = Start; k < End; k++)
            {
                if (BlockNumber(blocks[k]) is int n)
                    _numbers.TryAdd(n, k);
            }
        }
        return _numbers.TryGetValue(number, out int at) ? at : null;
    }

    public static int? BlockNumber(Block block)
    {
        foreach (var w in block.Words)
        {
            if (w.Letter == 'N')
                return (int)Math.Round(w.Value);
        }
        return null;
    }

    /// <summary>
    /// The programs among blocks <paramref name="from"/> to <paramref name="to"/> (manual 1.4.1): "%PM" and "%MM"
    /// lines start one; the older software writes one such line in front of all, each program from N9000 on.
    /// </summary>
    public static List<PhilipsProgram> Among(List<Block> blocks, int from, int to)
    {
        var programs = new List<PhilipsProgram>();
        int start = from;
        bool macro = false, ended = false;
        int? number = null;
        void Close(int end)
        {
            if (number is not null || blocks.Skip(start).Take(end - start).Any(b => b.Words.Count > 0))
                programs.Add(new PhilipsProgram(start, end, number, macro));
            start = end;
            number = null;
            ended = false;
        }
        for (int k = from; k < to; k++)
        {
            if (blocks[k].ProgramMemory is char memory)
            {
                Close(k);
                macro = memory == 'M';
                continue;
            }
            if (BlockNumber(blocks[k]) is int n)
            {
                if (number is not null && (ended || macro) && n >= 9000)
                    Close(k);
                number ??= n;
            }
            ended |= blocks[k].Words.Any(w => w.Letter == 'M' && w.Value is 2 or 30);
        }
        Close(to);
        return programs;
    }
}

/// <summary>What a G14, G22, G23 or G29 block asks for.</summary>
internal readonly record struct PhilipsJump(int Code, int First, int Last, int Times);

/// <summary>
/// The order in which the blocks of a Philips 432 program run: G14 repeats, G22 / G23 calls and G29 jumps
/// (manual 9.2, 9.4, 9.5).
/// </summary>
internal sealed class PhilipsFlow(List<Block> blocks, int mainEnd)
{
    /// <summary>Macros in macros, and repeats in repeats, that the control allows.</summary>
    private const int DeepestCall = 8, DeepestRepeat = 4;

    private sealed class Repeat
    {
        public required int From, To, Back, Depth;
        public int Left;
    }

    private readonly record struct Call(PhilipsProgram Program, int Back, bool PartProgram);

    private readonly List<PhilipsProgram> _programs = PhilipsProgram.Among(blocks, 0, mainEnd);
    private readonly Stack<Call> _calls = new();
    private readonly Stack<Repeat> _repeats = new();
    private PhilipsProgram? _main;

    /// <summary>The first part program of the file.</summary>
    public PhilipsProgram Main => _main ??= _programs.FirstOrDefault(p => !p.Macro) ?? _programs.FirstOrDefault() ?? new PhilipsProgram(0, mainEnd, null, false);

    /// <summary>In a part program called with G23: its M30 goes back to the calling one.</summary>
    public bool InCalledProgram => _calls.TryPeek(out var call) && call.PartProgram;

    /// <summary>The block to run after <paramref name="pc"/> − 1: repeats and calls that end there are gone through. Null at the end.</summary>
    public int? Settle(int pc)
    {
        while (true)
        {
            if (_repeats.TryPeek(out var repeat) && repeat.Depth == _calls.Count && pc == repeat.To + 1)
            {
                if (repeat.Left > 0)
                {
                    repeat.Left--;
                    return repeat.From;
                }
                _repeats.Pop();
                pc = repeat.Back;
                continue;
            }
            if (pc < Current.End)
                return pc;
            if (Leave() is not int back)
                return null;
            pc = back;
        }
    }

    private PhilipsProgram Current => _calls.TryPeek(out var call) ? call.Program : Main;

    /// <summary>Out of the macro or program that runs: the block after its call.</summary>
    public int? Leave()
    {
        if (!_calls.TryPop(out var call))
            return null;
        while (_repeats.TryPeek(out var repeat) && repeat.Depth > _calls.Count)
            _repeats.Pop();
        return call.Back;
    }

    /// <summary>Carries out a jump found in block <paramref name="pc"/>; the block to go on with.</summary>
    /// <param name="external">Reads a program that is not in this file and adds its blocks: from and to, or null.</param>
    public int Go(PhilipsJump jump, int pc, Func<int, (int From, int To)?> external, Action<LocalText> error)
    {
        switch (jump.Code)
        {
            case 14:
            {
                if (Current.Find(blocks, jump.First) is not int from || Current.Find(blocks, jump.Last) is not int to)
                {
                    int missing = Current.Find(blocks, jump.First) is null ? jump.First : jump.Last;
                    error($"G14: there is no block N{missing} in this program; nothing is repeated.");
                    return pc + 1;
                }
                if (to < from)
                {
                    error($"G14: N1={jump.First} must come before N2={jump.Last}; nothing is repeated.");
                    return pc + 1;
                }
                if (jump.Times <= 0)
                    return pc + 1;
                if (_repeats.Count(r => r.Depth == _calls.Count) >= DeepestRepeat)
                {
                    error($"G14: repeats in repeats more than {DeepestRepeat} deep; this one is left out.");
                    return pc + 1;
                }
                _repeats.Push(new Repeat { From = from, To = to, Back = pc + 1, Depth = _calls.Count, Left = jump.Times - 1 });
                return from;
            }
            case 29:
            {
                if (Current.Find(blocks, jump.First) is not int target)
                {
                    error($"G29: there is no block N{jump.First} in this program; the jump is left out.");
                    return pc + 1;
                }
                while (_repeats.TryPeek(out var repeat) && repeat.Depth == _calls.Count && (target < repeat.From || target > repeat.To))
                    _repeats.Pop(); // jumped out of what was being repeated
                return target;
            }
            default:
            {
                bool part = jump.Code == 23;
                LocalText what = part ? (LocalText)$"G23 N={jump.First}: the part program N{jump.First}" : $"G22 N={jump.First}: the macro N{jump.First}";
                if (_calls.Count >= DeepestCall)
                {
                    error($"G{jump.Code}: calls more than {DeepestCall} deep; the call is left out.");
                    return pc + 1;
                }
                var program = _programs.FirstOrDefault(p => p.Number == jump.First && p.Macro != part && !ReferenceEquals(p, Main))
                    ?? _programs.FirstOrDefault(p => p.Number == jump.First && !ReferenceEquals(p, Main));
                if (program is null && external(jump.First) is var (first, end))
                {
                    var read = PhilipsProgram.Among(blocks, first, end);
                    program = read.FirstOrDefault(p => p.Number == jump.First) ?? read.FirstOrDefault() ?? new PhilipsProgram(first, end, jump.First, !part);
                }
                if (program is null)
                {
                    error($"{what} is neither in this file nor in a file next to it ({jump.First}.nc, O{jump.First}.nc…); the call is left out.");
                    return pc + 1;
                }
                _calls.Push(new Call(program, pc + 1, part));
                return program.Start;
            }
        }
    }
}
