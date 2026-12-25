using System.Globalization;

namespace CutSight.Core.GCode;

/// <summary>
/// The G and M codes a control has, and which of them are simulated: the rows of its table in docs/controls
/// (built into this assembly). So a code that is in no table is not run with the meaning it has on another control.
/// </summary>
internal sealed class ControlCodes
{
    private static readonly Dictionary<string, ControlCodes> Known = [];
    private static readonly Lock KnownLock = new();

    private readonly IReadOnlyDictionary<string, CodeReference.Row>[] _tables;

    private ControlCodes(params string[] tables) => _tables = [.. tables.Select(CodeReference.ReadRows)];

    /// <summary>
    /// All codes of the control are in its table. Not so for a program that shows no control (Fanuc or Haas), and for
    /// the wire machines, where there is no whole list to be read.
    /// </summary>
    public bool Complete { get; private init; }

    /// <summary>The table for a program, as <see cref="CodeReference.For"/> takes it for the tips.</summary>
    public static ControlCodes For(Dialect dialect, bool wire)
    {
        bool either = !wire && CodeReference.TableName(dialect, wire) == "haas-mill" && dialect.HaasRules is null;
        string name = either ? "" : CodeReference.TableName(dialect, wire);
        lock (KnownLock)
        {
            if (!Known.TryGetValue(name, out var codes))
                Known[name] = codes = either ? new ControlCodes("haas-mill", "fanuc-mill") : new ControlCodes(name) { Complete = !wire };
            return codes;
        }
    }

    /// <summary>"G54.1" for 'G' and 541: the codes are numbers in tenths, as the interpreter has them.</summary>
    public static string Name(char letter, int tenths) => tenths % 10 == 0
        ? string.Create(CultureInfo.InvariantCulture, $"{letter}{tenths / 10}")
        : string.Create(CultureInfo.InvariantCulture, $"{letter}{tenths / 10}.{tenths % 10}");

    public bool Has(char letter, int tenths) => _tables.Any(t => t.ContainsKey(Name(letter, tenths)));

    /// <summary>What a code does that the control has and CutSight does not simulate; null for the others.</summary>
    public LocalText? NotSimulated(char letter, int tenths)
    {
        string name = Name(letter, tenths);
        LocalText? what = null;
        foreach (var table in _tables)
        {
            if (!table.TryGetValue(name, out var row))
                continue;
            if (row.Simulated)
                return null;
            what ??= row.OnControl;
        }
        return what;
    }
}
