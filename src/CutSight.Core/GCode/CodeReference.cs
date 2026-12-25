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

    /// <summary>
    /// Fanuc milling: the codes the Fanuc page lists by area, as the simulator reads them (checked
    /// against the 0i-F manuals; what is only simplified says so).
    /// </summary>
    private static readonly Dictionary<string, LocalText> Fanuc = new()
    {
        ["G4"] = "Dwell: P in ms (no point), X in s", ["G5.1"] = "AI contour control (Q1 on, Q0 off)",
        ["G10"] = "Set offsets (L2 / L20 work, L12 / L13 radius)", ["G15"] = "Polar coordinates off", ["G16"] = "Polar coordinates on",
        ["G28"] = "Return to the reference point. CutSight: Z as a move home, A of a rotary table to its zero, X / Y left out",
        ["G30"] = "Return to the 2nd reference point. CutSight: Z as a move home, X / Y left out",
        ["G43"] = "Tool length compensation +. CutSight: the path shows the tool tip",
        ["G44"] = "Tool length compensation −. CutSight: the path shows the tool tip", ["G49"] = "Tool length compensation off",
        ["G50"] = "Scaling off", ["G51"] = "Scaling", ["G50.1"] = "Mirror off", ["G51.1"] = "Mirror",
        ["G52"] = "Local coordinate system", ["G53"] = "Machine coordinates, this block. CutSight: Z as a move home, X / Y left out",
        ["G54"] = "Work offset 1", ["G55"] = "Work offset 2", ["G56"] = "Work offset 3", ["G57"] = "Work offset 4",
        ["G58"] = "Work offset 5", ["G59"] = "Work offset 6", ["G54.1"] = "Additional work offsets P1…",
        ["G65"] = "Macro call", ["G66"] = "Modal macro call", ["G67"] = "Modal macro call off",
        ["G68"] = "Rotation", ["G69"] = "Rotation / tilted plane off", ["G68.2"] = "Tilted working plane (3+2). CutSight: the moves are shown on the part and cut the stock from that side",
        ["G73"] = "High-speed peck drilling (Q peck)", ["G74"] = "Left-hand tapping", ["G76"] = "Fine boring. CutSight: simulated, without the spindle shift (Q)",
        ["G60"] = "Single direction positioning. CutSight: ends at the point, going past it is not drawn",
        ["G80"] = "Canned cycle off", ["G81"] = "Drilling", ["G82"] = "Drilling with dwell", ["G83"] = "Peck drilling (Q peck)",
        ["G84"] = "Tapping", ["G85"] = "Boring, out at feed", ["G86"] = "Boring, spindle stop, out at rapid",
        ["G87"] = "Back boring. CutSight: simulated, without the spindle shift (Q)", ["G88"] = "Boring, manual out", ["G89"] = "Boring with dwell, out at feed",
        ["G92"] = "Set the work coordinates", ["G94"] = "Feed per minute", ["G95"] = "Feed per revolution (F times S)",
        ["G98"] = "Cycles: back to the initial level", ["G99"] = "Cycles: back to R", ["M29"] = "Rigid tapping",
    };

    /// <summary>The table for a program: its dialect, or Sodick / Charmilles for a wire program.</summary>
    public static IReadOnlyDictionary<string, LocalText> For(Dialect dialect, bool wire)
    {
        string name = wire ? (dialect.CharmillesWire ? "charmilles-wire" : dialect.FanucWire ? "fanuc-wire" : "sodick-wire") : dialect.HeidenhainCycles ? "heidenhain-iso" : dialect.PhilipsCycles ? "philips-432" : dialect.LinuxCnc ? "linuxcnc"
            : dialect.Turning ? (dialect.HaasRules == true ? "haas-lathe" : "fanuc-lathe")
            : dialect.HaasRules == false ? "fanuc-mill" : "haas-mill";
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
                {
                    // Haas follows Fanuc, but has only G code system A, where G90 and G91 are not the kind of positions.
                    foreach (var (code, text) in Read("fanuc-lathe").Where(c => c.Key is not ("G77" or "G78" or "G79")))
                        built[code] = text;
                    built.Remove("G91");
                }
                if (name == "fanuc-mill")
                {
                    foreach (var (code, text) in Fanuc)
                        built[code] = text.English.Contains("CutSight", StringComparison.Ordinal) ? text : $"{text}. CutSight: {(LocalText)"simulated"}";
                }
                else
                {
                    foreach (var (code, text) in Read(name))
                        built[code] = text;
                }
                Tables[name] = table = built;
            }
            return table;
        }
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

    // A code in the first column of a table: G00, G120–G139, M03–M05, G54.1. Not G4xx.
    private static readonly Regex CodeInTable = new(@"(?<![A-Za-z])([GM])(\d+)(?:\.(\d+))?(?![A-Za-z\d])(?:\s*[–-]\s*[GM]?(\d+)(?![A-Za-z\d]))?",
        RegexOptions.CultureInvariant);

    /// <summary>The rows of a control table whose first column names codes (code → "on the control. CutSight: …").</summary>
    internal static Dictionary<string, LocalText> Read(string name)
    {
        var result = new Dictionary<string, LocalText>();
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
            var text = Describe(cells[1], cells[2], cells[3]);
            foreach (Match m in codes)
            {
                string letter = m.Groups[1].Value;
                int first = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                if (m.Groups[4].Success && int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture) is int last
                    && last > first && last - first <= 200)
                {
                    for (int n = first; n <= last; n++)
                        result[letter + n.ToString(CultureInfo.InvariantCulture)] = text;
                }
                else
                {
                    result[Key(letter, m.Groups[2].Value, m.Groups[3].Value)] = text;
                }
            }
        }
        return result;
    }

    private static LocalText Describe(string control, string cutsight, string status)
    {
        static string Clean(string s) =>
            Regex.Replace(Regex.Replace(s.Replace("`", ""), @"\s*\(p\. [^)]*\)", ""), @"\s+", " ").Trim().TrimEnd('.');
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
