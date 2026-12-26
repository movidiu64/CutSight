using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;

namespace CutSight.Core.GCode;

/// <summary>
/// What the G and M codes do on the program's control, for the tips in Notepad++. Taken from the control
/// tables in docs/controls (built into this assembly), so the tips say the same as the documentation:
/// what the code does on the control, what CutSight does with it, and whether that is checked against
/// the manual yet. A few codes that mean the same on every control are known without a table.
/// </summary>
public static class CodeReference
{
    private static readonly Dictionary<string, IReadOnlyDictionary<string, LocalText>> Tables = new();
    private static readonly Dictionary<string, IReadOnlyDictionary<string, LocalText>> NamesOf = new();
    private static readonly Lock TablesLock = new();

    /// <summary>The same on every control we read (Fanuc, Haas, Heidenhain ISO, Philips, Sodick).</summary>
    private static readonly Dictionary<string, LocalText> Common = new()
    {
        ["G0"] = "Rapid move", ["G1"] = "Straight line at feed", ["G2"] = "Arc clockwise", ["G3"] = "Arc counter-clockwise",
        ["G17"] = "XY plane", ["G18"] = "ZX plane", ["G19"] = "YZ plane",
        ["G40"] = "Radius compensation off", ["G41"] = "Radius compensation left", ["G42"] = "Radius compensation right",
        ["G90"] = "Absolute positions", ["G91"] = "Incremental positions",
        ["M0"] = "Program stop", ["M1"] = "Optional stop", ["M2"] = "Program end", ["M30"] = "Program end and rewind",
        ["M3"] = "Spindle clockwise", ["M4"] = "Spindle counter-clockwise", ["M5"] = "Spindle stop",
    };

    /// <summary>Milling codes as on Fanuc, not in the Haas table (which covers most of them).</summary>
    private static readonly Dictionary<string, LocalText> Milling = new()
    {
        ["G4"] = "Dwell", ["G20"] = "Inch", ["G21"] = "Millimetre", ["M6"] = "Tool change",
        ["M8"] = "Coolant on", ["M9"] = "Coolant off", ["M98"] = "Subprogram call", ["M99"] = "Subprogram end / return",
    };

    /// <summary>What the tables of Fanuc and Haas mills have in one row for several codes, each by its own name (same pages as there).</summary>
    private static readonly Dictionary<string, LocalText> MillingNames = new()
    {
        ["G28"] = "Return to the machine's reference point", ["G43"] = "Tool length, plus", ["G44"] = "Tool length, minus", ["G49"] = "Tool length off",
        ["G54"] = "Work offset 1", ["G55"] = "Work offset 2", ["G56"] = "Work offset 3", ["G57"] = "Work offset 4", ["G58"] = "Work offset 5", ["G59"] = "Work offset 6",
        ["G73"] = "Peck drilling, only breaks the chip", ["G74"] = "Tapping, left-hand", ["G76"] = "Fine boring, the tool is moved off the wall before it goes up",
        ["G80"] = "Cycle off", ["G81"] = "Drilling", ["G82"] = "Drilling, dwell at the bottom", ["G83"] = "Peck drilling, out of the hole each time",
        ["G84"] = "Tapping", ["G85"] = "Boring, out at feed", ["G86"] = "Boring, spindle stops, out at rapid", ["G89"] = "Boring, dwell, out at feed",
        ["G98"] = "Cycles go back up to the first height", ["G99"] = "Cycles go back up to R",
    };

    /// <summary>The file in docs/controls for a program: of its dialect, or of Sodick / Charmilles / Fanuc for a wire program.</summary>
    internal static string TableName(Dialect dialect, bool wire) =>
        wire ? (dialect.CharmillesWire ? "charmilles-wire" : dialect.FanucWire ? "fanuc-wire" : "sodick-wire")
            : dialect.HeidenhainCycles ? "heidenhain-iso" : dialect.PhilipsCycles ? "philips-432" : dialect.LinuxCnc ? "linuxcnc"
            : dialect.Turning ? (dialect.HaasRules == true ? "haas-lathe" : "fanuc-lathe")
            : dialect.HaasRules == false ? "fanuc-mill" : "haas-mill";

    /// <summary>The table for a program: its dialect, or Sodick / Charmilles for a wire program.</summary>
    public static IReadOnlyDictionary<string, LocalText> For(Dialect dialect, bool wire)
    {
        string name = TableName(dialect, wire);
        lock (TablesLock)
        {
            if (!Tables.TryGetValue(name, out var table))
            {
                var built = new Dictionary<string, LocalText>(Common);
                if (name is "haas-mill" or "fanuc-mill" or "haas-lathe" or "fanuc-lathe")
                {
                    foreach (var (code, text) in Milling)
                        built[code] = text;
                }
                if (name == "haas-lathe")
                    built.Remove("G91"); // only G code system A, where G90 and G91 are not the kind of positions
                foreach (var (code, text) in Read(name))
                    built[code] = text;
                Tables[name] = table = built;
            }
            return table;
        }
    }

    /// <summary>What each code of a program's control is, in a few words, for a list to choose from; and whether CutSight leaves it out.</summary>
    public static IReadOnlyDictionary<string, LocalText> Names(Dialect dialect, bool wire)
    {
        string name = TableName(dialect, wire);
        lock (TablesLock)
        {
            if (NamesOf.TryGetValue(name, out var names))
                return names;
        }
        var rows = ReadRows(name);
        var result = new Dictionary<string, LocalText>();
        foreach (var (code, tip) in For(dialect, wire))
        {
            // The name of its own first; then that of the table. On a lathe G90 is a cycle: there the table knows better.
            var own = name is "haas-mill" or "fanuc-mill" ? MillingNames.GetValueOrDefault(code) ?? Milling.GetValueOrDefault(code) : null;
            if (own is null && (name is "haas-mill" or "fanuc-mill" or "linuxcnc" or "heidenhain-iso" or "philips-432" || !rows.ContainsKey(code)))
                own = Common.GetValueOrDefault(code);
            var row = rows.GetValueOrDefault(code);
            own ??= row is null ? tip : row.OnControl.English is "" or "—" ? tip : row.OnControl;
            result[code] = row is { Simulated: false } ? $"{own} (not simulated)" : own;
        }
        lock (TablesLock)
            NamesOf[name] = result;
        return result;
    }

    /// <summary>The cells of the control tables that the tips are made of, for translating them.</summary>
    public static IEnumerable<LocalText> TableTexts() =>
        Assembly.GetExecutingAssembly().GetManifestResourceNames().Where(n => n.StartsWith("CutSight.Controls.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).SelectMany(n => Read(n["CutSight.Controls.".Length..^3]).Values).SelectMany(tip => tip.TextsInside).Where(part => part.Pattern.Length > 0);

    /// <summary>Only the codes a program uses (what goes to the editor with each check).</summary>
    public static IReadOnlyDictionary<string, LocalText> UsedIn(IReadOnlyList<string> lines, Dialect dialect, bool wire)
    {
        var table = For(dialect, wire);
        var used = new Dictionary<string, LocalText>();
        foreach (var line in lines)
        {
            foreach (Match m in CodeInText.Matches(StripComment(line)))
            {
                string code = Key(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value);
                if (table.TryGetValue(code, out var text))
                    used[code] = text;
            }
        }
        return used;
    }

    private static readonly Regex CodeInText = new(@"(?<![A-Za-z])([GgMm])\s*(\d+)(?:\.(\d+))?", RegexOptions.CultureInvariant);

    private static string StripComment(string line)
    {
        line = Regex.Replace(line, @"\([^)]*\)?", " ");
        int semicolon = line.IndexOf(';');
        return semicolon >= 0 ? line[..semicolon] : line;
    }

    /// <summary>"G" + "05" + "" → "G5"; "G" + "54" + "1" → "G54.1" (as the editor names the code under the cursor).</summary>
    private static string Key(string letter, string number, string fraction) =>
        char.ToUpperInvariant(letter[0]) + int.Parse(number.Length > 6 ? number[^6..] : number, CultureInfo.InvariantCulture)
            .ToString(CultureInfo.InvariantCulture) + (fraction.Length > 0 ? "." + fraction : "");

    // A code in the first column of a table: G00, G120–G139, M03–M05, G54.1, G41.2–G41.6. Not G4xx.
    private static readonly Regex CodeInTable = new(@"(?<![A-Za-z])([GM])(\d+)(?:\.(\d+))?(?![A-Za-z\d])(?:\s*[–-]\s*[GM]?(\d+)(?:\.(\d+))?(?![A-Za-z\d]))?",
        RegexOptions.CultureInvariant);

    /// <summary>A code of a control: the tip for it, what it does there, and whether CutSight simulates it (all marks but ❌).</summary>
    internal sealed record Row(LocalText Tip, LocalText OnControl, bool Simulated);

    /// <summary>The rows of a control table whose first column names codes (code → "on the control. CutSight: …").</summary>
    internal static Dictionary<string, LocalText> Read(string name) => ReadRows(name).ToDictionary(r => r.Key, r => r.Value.Tip);

    internal static Dictionary<string, Row> ReadRows(string name)
    {
        var result = new Dictionary<string, Row>();
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"CutSight.Controls.{name}.md");
        if (stream is null)
            return result;
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            if (!line.StartsWith("| ", StringComparison.Ordinal))
                continue;
            var cells = line.Trim('|').Split('|').Select(c => c.Trim()).ToArray();
            if (cells.Length < 4 || !Regex.IsMatch(cells[0], @"^[GM]\d"))
                continue;
            var codes = CodeInTable.Matches(cells[0]);
            // "G18 with the tool along Y" is a special case of G18, not what G18 is: only rows that are codes.
            string rest = CodeInTable.Replace(cells[0], " ");
            if (Regex.IsMatch(rest, @"[a-z]{4,}"))
                continue;
            string what = Clean(cells[1]);
            var text = new Row(Describe(cells[1], cells[2], cells[3]), what, !cells[3].Contains('❌'));
            foreach (Match m in codes)
            {
                string letter = m.Groups[1].Value;
                int Number(int group) => int.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture);
                int first = Number(2);
                if (m.Groups[4].Success && Number(4) is int last && last > first && last - first <= 200)
                {
                    for (int n = first; n <= last; n++)
                        result[letter + n.ToString(CultureInfo.InvariantCulture)] = text;
                }
                else if (m.Groups[5].Success && Number(4) == first)
                {
                    for (int n = Number(3); n <= Number(5); n++) // G41.2–G41.6
                        result[string.Create(CultureInfo.InvariantCulture, $"{letter}{first}.{n}")] = text;
                }
                else
                {
                    result[Key(letter, m.Groups[2].Value, m.Groups[3].Value)] = text;
                }
            }
        }
        return result;
    }

    private static string Clean(string s) =>
        Regex.Replace(Regex.Replace(s.Replace("`", ""), @"\s*\((?:common |2025 manual |9/2016, )?(?:p\.|§) ?[^)]*\)", ""), @"\s+", " ").Trim().TrimEnd('.');

    private static LocalText Describe(string control, string cutsight, string status)
    {
        string onControl = Clean(control);
        string inCutSight = Clean(cutsight);
        LocalText note = status.Contains('❔') ? " (not yet checked against the manual)"
            : status.Contains("🔸", StringComparison.Ordinal) ? " (as programs have it; not yet checked against the manual)"
            : status.Contains('⚠') ? " (in part)" : "";
        // "Simulated" → "simulated" after the colon, but "Z as a move home" stays.
        if (inCutSight.Length > 1 && char.IsUpper(inCutSight[0]) && char.IsLower(inCutSight[1]))
            inCutSight = char.ToLowerInvariant(inCutSight[0]) + inCutSight[1..];
        LocalText does = inCutSight;
        return onControl is "" or "—" ? (LocalText)$"CutSight: {does}{note}" : $"{(LocalText)onControl}. CutSight: {does}{note}";
    }
}
