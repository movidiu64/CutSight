using System.Globalization;
using System.Text.RegularExpressions;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;

namespace CutSight.Core.Editing;

/// <summary>What a CUTSIGHT comment sets (STOCK, T3, G55 …) and its text after that word: <c>STOCK X0 Y0 Z-20 X100 Y80 Z0</c>.</summary>
public readonly record struct SettingText(string Key, string Text);

/// <summary>What the settings of a program are about, in the order in which they are shown.</summary>
public enum SettingsKind { Machine, Stock, Fixture, Zeros, Tools, Wire }

/// <summary>
/// Writes the settings of a program into its CUTSIGHT comments (<see cref="ProgramSettings"/> reads them): one that is
/// there gets the new values in its place, a new one goes to the others at the top of the program, under its number.
/// </summary>
public static class SettingsComments
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    public const string Stock = "STOCK", Fixture = "FIXTURE", Vise = "VISE", Clamp = "CLAMP", Chuck = "CHUCK", SecondChuck = "CHUCK2", Tailstock = "TAILSTOCK", Polar = "POLAR", Centres = "CENTRES", Rotary = "ROTARY", Axes = "AXES", Machine = "MACHINE", Control = "CONTROL", Wire = "WIRE", Guides = "GUIDES", Rate = "RATE", FromTemplate = "TEMPLATE";

    /// <summary>Not a setting but a place in the program, from which on it works at the other spindle: it stays where it is, and is in no template.</summary>
    public const string Spindle = "SPINDLE";

    /// <summary>All that says what holds the part: one of them given makes the others old.</summary>
    public static IReadOnlyList<string> OfFixture { get; } = [Fixture, Vise, Clamp, Chuck, SecondChuck, Tailstock];

    /// <summary>Nothing holds the part, whatever the CAM folder or the viewer have.</summary>
    public static SettingText NoFixture { get; } = new(Fixture, $"{Fixture} NONE");

    /// <summary>The order in which they stand in a program.</summary>
    private static readonly string[] Order = [FromTemplate, Machine, Control, Stock, Fixture, Vise, Clamp, Chuck, SecondChuck, Tailstock, Polar, Centres, Rotary, Axes, "G", "T", Wire, Guides, Rate];

    private static readonly Regex ProgramNumber = new(@"^\s*(?:O\s*\d+(?!\d)|:\s*\d+(?!\d)|O?<[^>]+>)(?!\s*(?:SUB|CALL|IF|WHILE|DO|REPEAT|ENDSUB)\b)", Options);
    private static readonly Regex PhilipsNumber = new(@"^\s*N9\d{3,}\b", Options);
    private static readonly Regex OnlyComment = new(@"^\s*(?:\([^()]*\)?\s*)+$|^\s*;", Options);
    private static readonly Regex BlockNumber = new(@"^\s*(?<number>\d+)(?=\s|$)", Options);

    /// <summary>The settings in the comments of a program, one for each comment.</summary>
    public static IReadOnlyList<SettingText> Of(string program) =>
        [.. ProgramEdit.Split(program).SelectMany(l => ProgramSettings.Comment.Matches(l)).Select(m => m.Groups["text"].Value.Trim())
            .Select(t => (Key: ProgramSettings.KeyOf(t), Text: t)).Where(t => t.Key is not null and not Spindle).Select(t => new SettingText(t.Key!, t.Text))];

    /// <summary>
    /// Gives each of the keys these texts, in the place of all it has now: none takes its comments away, several are for
    /// what a program can have more than once (CLAMP, RATE). Other comments stay as they are.
    /// </summary>
    public static ProgramEdit Set(string program, Dialect dialect, IReadOnlyDictionary<string, IReadOnlyList<string>> settings)
    {
        string[] before = ProgramEdit.Split(program);
        bool klartext = ProgramEdit.IsKlartext(before);
        bool numbered = klartext && IsNumbered(before);
        var lines = before.Select((text, i) => new Line(i, text)).ToList();
        int top = Top(before, klartext);
        foreach (var (key, texts) in settings.OrderBy(s => Rank(s.Key)))
        {
            int given = 0;
            Line? last = null;
            foreach (var line in lines)
            {
                bool found = false;
                string text = ProgramSettings.Comment.Replace(line.Text, m =>
                {
                    var old = m.Groups["text"];
                    if (ProgramSettings.KeyOf(old.Value.Trim()) != key)
                        return m.Value;
                    found = true;
                    if (given == texts.Count)
                        return "";
                    string value = texts[given++];
                    last = line;
                    if (old.Value.Trim() == value)
                        return m.Value;
                    int at = old.Index - m.Index;
                    return m.Value[..at] + value + m.Value[(at + old.Length)..];
                });
                if (!found || text == line.Text)
                    continue;
                line.Text = text.TrimEnd();
                line.Gone = string.IsNullOrWhiteSpace(klartext ? BlockNumber.Replace(text, "", 1) : text);
            }
            if (given == texts.Count)
                continue;
            var more = texts.Skip(given).Select(t => new Line(-1, Comment(t, dialect)));
            lines.InsertRange(last is not null ? lines.IndexOf(last) + 1 : Place(key), more);
        }
        if (numbered)
            Number(lines);
        return Edit(program, before, lines);

        // After the comments that come before it, at the top of the program.
        int Place(string key)
        {
            int start = lines.FindIndex(l => l.Source == top), first = -1, at = -1;
            if (start < 0)
                return lines.Count;
            while (start > 0 && lines[start - 1].Source < 0)
                start--; // put there for a key before this one
            for (int i = start; i < lines.Count && (lines[i].Gone || string.IsNullOrWhiteSpace(lines[i].Text) || IsComment(lines[i].Text)); i++)
            {
                if (lines[i].Gone || ProgramSettings.Comment.Match(lines[i].Text) is not { Success: true } m || ProgramSettings.KeyOf(m.Groups["text"].Value.Trim()) is not { } other || other == Spindle)
                    continue;
                if (first < 0)
                    first = i;
                if (Rank(other).CompareTo(Rank(key)) <= 0)
                    at = i + 1;
            }
            return at >= 0 ? at : first >= 0 ? first : start;
        }

        bool IsComment(string text) => OnlyComment.IsMatch(klartext ? BlockNumber.Replace(text, "", 1) : text);
    }

    /// <summary>The same for settings that are to be put in, whatever else the program has: those of one kind together.</summary>
    public static ProgramEdit Set(string program, Dialect dialect, IEnumerable<SettingText> settings)
    {
        // Only clamps and wire speeds add up; of the others the last one counts, as when they are read.
        var texts = settings.GroupBy(s => s.Key).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)(g.Key is Clamp or Rate ? [.. g.Select(s => s.Text)] : [g.Last().Text]));
        // "None" and a fixture cannot stand beside each other.
        if (texts.Keys.Any(k => k != Fixture && OfFixture.Contains(k)))
            texts[Fixture] = [];
        else if (texts.ContainsKey(Fixture))
            OfFixture.ToList().ForEach(k => texts.TryAdd(k, []));
        return Set(program, dialect, texts);
    }

    private static (int, int) Rank(string key) => (Array.IndexOf(Order, char.IsDigit(key[^1]) && key != SecondChuck ? key[..1] : key),
        !char.IsDigit(key[^1]) || key == SecondChuck ? 0 : key.Contains('P') ? int.TryParse(key[(key.IndexOf('P') + 1)..], out int more) && more < 100000 ? 1000 + more : int.MaxValue
            : int.TryParse(key[1..], out int number) ? number : int.MaxValue);

    private sealed class Line(int source, string text)
    {
        /// <summary>Its number in the program, or -1 for a new one.</summary>
        public int Source { get; } = source;
        public string Text { get; set; } = text;
        public bool Gone { get; set; }
    }

    /// <summary>The line under the number of the program and its title, where the settings begin.</summary>
    private static int Top(string[] lines, bool klartext)
    {
        if (klartext)
            return HeidenhainKlartext.StartLine(lines)!.Value + 1;
        int top = 0, i = NotEmpty(0);
        bool philips = false;
        if (i < lines.Length && lines[i].TrimStart().StartsWith('%'))
        {
            philips = lines[i].TrimStart().StartsWith("%PM", StringComparison.OrdinalIgnoreCase);
            top = i + 1;
            i = NotEmpty(top);
        }
        if (i < lines.Length && (ProgramNumber.IsMatch(lines[i]) || (philips && PhilipsNumber.IsMatch(lines[i]))))
        {
            top = i + 1;
            // A title on a line of its own, which some controls show in their list of programs.
            if (!lines[i].Contains('(') && top < lines.Length && OnlyComment.IsMatch(lines[top]) && !ProgramSettings.Comment.IsMatch(lines[top]))
                top++;
        }
        return top;

        int NotEmpty(int from)
        {
            while (from < lines.Length && string.IsNullOrWhiteSpace(lines[from]))
                from++;
            return from;
        }
    }

    // ---------------------------------------------------------------- block numbers of Klartext

    /// <summary>The blocks have their numbers one after the other, as the control writes them.</summary>
    private static bool IsNumbered(string[] lines)
    {
        int next = 0;
        foreach (string head in Blocks(lines.Select(l => new Line(0, l))).Select(l => l.Text))
        {
            if (!int.TryParse(BlockNumber.Match(head).Groups["number"].Value, out int number) || number != next++)
                return false;
        }
        return next > 0;
    }

    private static void Number(List<Line> lines)
    {
        int next = 0;
        foreach (var line in Blocks(lines.Where(l => !l.Gone)))
        {
            var head = BlockNumber.Match(line.Text);
            string number = next++.ToString(CultureInfo.InvariantCulture);
            line.Text = head.Success ? line.Text[..head.Groups["number"].Index] + number + line.Text[head.Length..] : $"{number} {line.Text}";
        }
    }

    /// <summary>The lines a block begins on: one that ends with ~ goes on in the next.</summary>
    private static IEnumerable<Line> Blocks(IEnumerable<Line> lines)
    {
        bool goesOn = false;
        foreach (var line in lines)
        {
            bool continued = goesOn, empty = string.IsNullOrWhiteSpace(line.Text);
            goesOn = line.Text.TrimEnd().EndsWith('~') || (continued && empty);
            if (!continued && !empty)
                yield return line;
        }
    }

    /// <summary>The new lines go with the one before them, or with the first that is left.</summary>
    private static ProgramEdit Edit(string program, string[] before, List<Line> lines)
    {
        var changed = new SortedDictionary<int, string>();
        var removed = lines.Where(l => l.Gone).Select(l => l.Source).ToHashSet();
        var kept = lines.Where(l => !l.Gone).ToList();
        int first = kept.FindIndex(l => l.Source >= 0);
        if (first < 0)
        {
            // Nothing else is left: they take the place of the first line.
            removed.Remove(0);
            changed[0] = string.Join('\n', kept.Select(l => l.Text));
            return ProgramEdit.Of(program, changed, removed);
        }
        for (int i = first; i < kept.Count;)
        {
            int source = kept[i].Source, next = i + 1;
            while (next < kept.Count && kept[next].Source < 0)
                next++;
            string text = string.Join('\n', kept.Skip(i == first ? 0 : i).Take(next - (i == first ? 0 : i)).Select(l => l.Text));
            if (text != before[source])
                changed[source] = text;
            i = next;
        }
        return ProgramEdit.Of(program, changed, removed);
    }

    // ---------------------------------------------------------------- texts

    private static string N(double mm, bool inch) => (inch ? mm / 25.4 : mm).ToString(inch ? "0.####" : "0.###", CultureInfo.InvariantCulture);

    /// <summary>A block or a round bar as STOCK or CLAMP; null for any other shape, which has no place in a comment.</summary>
    private static string? Piece(string key, StockBox piece, bool inch, bool onAxis = false) => piece.Shape switch
    {
        StockShape.Box => $"{key} X{N(piece.Min.X, inch)} Y{N(piece.Min.Y, inch)} Z{N(piece.Min.Z, inch)} X{N(piece.Max.X, inch)} Y{N(piece.Max.Y, inch)} Z{N(piece.Max.Z, inch)}",
        StockShape.Cylinder => $"{key} D{N(piece.Diameter, inch)}{(piece.Bore > 0 ? $" B{N(piece.Bore, inch)}" : piece.CentreX == 0 && piece.CentreY == 0 ? "" : $" X{N(piece.CentreX, inch)} Y{N(piece.CentreY, inch)}")} Z{N(piece.Min.Z, inch)} Z{N(piece.Max.Z, inch)}",
        StockShape.Bar => $"{key} D{N(piece.Diameter, inch)}{(piece.Bore > 0 ? $" B{N(piece.Bore, inch)}" : "")} X{N(piece.Min.X, inch)} X{N(piece.Max.X, inch)}{(onAxis ? "" : $" Y{N(piece.CentreY, inch)} Z{N(piece.CentreZ, inch)}")}",
        _ => null,
    };

    /// <param name="onAxis">A bar along X stays round the axis of the rotary table: its middle is not written.</param>
    public static SettingText? For(StockBox stock, bool inch, bool onAxis = false) => stock.Part?.Place is { } place ? For(place, inch)
        : Piece(Stock, stock, inch, onAxis) is { } text ? new(Stock, text) : null;

    /// <summary>The stock is what another program leaves; null when a comment cannot carry the name of its file.</summary>
    public static SettingText? For(PartPlace place, bool inch) => place.Write(inch) is { } text ? new(Stock, $"{Stock} {text}") : null;

    /// <summary>Whether a setting is the part of another program.</summary>
    public static bool NamesEarlier(SettingText setting) => setting.Key == Stock && PartPlace.Speaks(setting.Text[Stock.Length..].Trim());

    /// <summary>Whether a line has the comment that names the program before.</summary>
    internal static bool NamesPart(string line) => ProgramSettings.Comment.Match(line) is { Success: true } comment && PartOf(comment) is not null;

    private static string? PartOf(Match comment) =>
        ProgramSettings.Entry.Match(comment.Groups["text"].Value.Trim()) is { Success: true } entry && entry.Groups["key"].Value.Equals(Stock, StringComparison.OrdinalIgnoreCase)
            && PartPlace.Speaks(entry.Groups["rest"].Value) ? entry.Groups["rest"].Value.Trim() : null;

    /// <summary>The line with another place of the part in its comment; as it is when that cannot be read.</summary>
    /// <param name="to">The units it is written in afterwards.</param>
    internal static string WithPart(string line, bool inch, bool to, Func<PartPlace, PartPlace> change) => ProgramSettings.Comment.Replace(line, m =>
    {
        if (PartOf(m) is not { } rest || PartPlace.Read(rest, inch ? 25.4 : 1) is not { } place || For(change(place), to) is not { } now)
            return m.Value;
        var text = m.Groups["text"];
        string old = text.Value;
        return m.Value[..(text.Index - m.Index)] + now.Text + old[old.TrimEnd().Length..] + m.Value[(text.Index - m.Index + text.Length)..];
    });

    public static IReadOnlyList<SettingText> For(SimpleFixture fixture, bool inch)
    {
        var texts = new List<SettingText>();
        if (fixture.Vise is { } v)
        {
            texts.Add(new(Vise, $"{Vise} {(v.AlongX ? "X" : "Y")} Z{N(v.Top, inch)} W{N(v.Width, inch)} T{N(v.Thickness, inch)}"
                + (v.Centre is double c ? $" C{N(c, inch)}" : "")));
        }
        if (fixture.Chuck is { } h)
        {
            texts.Add(new(Chuck, $"{Chuck} D{N(h.Diameter, inch)} {(h.AlongX ? "X" : "Z")}{N(h.Face, inch)}" + (h.JawLength is double l ? $" L{N(l, inch)}" : "")
                + (h.JawDiameter is double j ? $" J{N(j, inch)}" : "") + (h.Body is double w ? $" W{N(w, inch)}" : "") + (h is { AlongX: true, AtRight: true } ? " RIGHT" : "")));
        }
        if (fixture.SecondChuck is { } s)
        {
            texts.Add(new(SecondChuck, $"{SecondChuck} D{N(s.Diameter, inch)} Z{N(s.Face, inch)}" + (s.JawLength is double l ? $" L{N(l, inch)}" : "")
                + (s.JawDiameter is double j ? $" J{N(j, inch)}" : "") + (s.Body is double w ? $" W{N(w, inch)}" : "")));
        }
        if (fixture.Tailstock is { } t)
            texts.Add(new(Tailstock, $"{Tailstock} D{N(t.Diameter, inch)} Z{N(t.Rest, inch)} L{N(t.Length, inch)}"));
        texts.AddRange(fixture.Clamps.Select(c => Piece(Clamp, c, inch)).OfType<string>().Select(t => new SettingText(Clamp, t)));
        return texts;
    }

    /// <summary>A tool: its lengths only where they are known; one of a lathe by its insert.</summary>
    public static SettingText For(ToolDefinition tool, bool inch)
    {
        if (tool.Turning is { } insert)
            return new($"T{tool.Number}", $"T{tool.Number} {insert.ToComment(v => N(v, inch))}");
        string text = tool.Form is { } form ? $"T{tool.Number} FORM {form.Write(inch)}" : $"T{tool.Number} D{N(tool.Diameter, inch)}" + tool.Shape switch
        {
            ToolShape.Ball => " BALL",
            ToolShape.Bull => $" R{N(tool.CornerRadius, inch)}",
            ToolShape.Drill when tool.PointAngle > 0 => " " + (tool.IsTwistDrill ? "DRILL" : "SPOT") + FormattableString.Invariant($" {tool.EffectivePointAngle:0.###}DEG"),
            ToolShape.Drill => " DRILL",
            _ => "",
        };
        if (tool.Radial is bool radial)
            text += radial ? " RADIAL" : " AXIAL";
        if (tool.FluteLength > 0)
            text += $" FL{N(tool.FluteLength, inch)}";
        if (tool.ShankDiameter > 0)
            text += $" SH{N(tool.ShankDiameter, inch)}";
        if (tool.StickOut > 0)
            text += $" SO{N(tool.StickOut, inch)}";
        if (tool.Holder is { } holder)
            text += " HOLDER " + holder.Write(inch);
        return new($"T{tool.Number}", text);
    }

    /// <param name="code">54–59, or 1000 + n for G54.1 Pn.</param>
    /// <param name="lathe">Of a lathe X is written as a diameter, and there is no Y.</param>
    public static SettingText For(int code, Vec3 offset, bool inch, bool lathe = false)
    {
        string key = OffsetKey(code);
        return new(key, lathe ? $"{key} X{N(2 * offset.X, inch)} Z{N(offset.Z, inch)}" : $"{key} X{N(offset.X, inch)} Y{N(offset.Y, inch)} Z{N(offset.Z, inch)}");
    }

    public static string OffsetKey(int code) => code >= 1000 ? FormattableString.Invariant($"G54.1 P{code - 1000}") : FormattableString.Invariant($"G{code}");

    /// <summary>What is known of the wire: its diameter, the gap on each side, the height of the part, the average speed with all the passes.</summary>
    public static SettingText? ForWire(double? diameter, double? gap, double? height, double? feed, bool inch)
    {
        var words = new[] { ("D", diameter), ("G", gap), ("H", height), ("F", feed) }.Where(w => w.Item2 is not null)
            .Select(w => w.Item1 + (inch ? w.Item2!.Value / 25.4 : w.Item2!.Value).ToString(inch ? "0.#####" : "0.####", CultureInfo.InvariantCulture)).ToList();
        return words.Count == 0 ? null : new(Wire, $"{Wire} {string.Join(' ', words)}");
    }

    public static SettingText? For(WireMachine guides, bool inch)
    {
        var words = new[] { ("U", guides.UpperGuide), ("L", guides.LowerGuide), ("T", guides.Travel) }.Where(w => w.Item2 is not null)
            .Select(w => w.Item1 + N(w.Item2!.Value, inch)).ToList();
        if (guides.MaxAngle is double angle)
            words.Add("A" + N(angle, false));
        return words.Count == 0 ? null : new(Guides, $"{Guides} {string.Join(' ', words)}");
    }

    public static SettingText? For(IReadOnlyDictionary<string, double> rates, bool inch) => rates.Count == 0 ? null
        : new(Rate, $"{Rate} {string.Join(' ', rates.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => $"{r.Key} F{(inch ? r.Value / 25.4 : r.Value).ToString(inch ? "0.#####" : "0.####", CultureInfo.InvariantCulture)}"))}");

    /// <summary>The machine by its name; null for a name that a comment cannot carry.</summary>
    public static SettingText? ForMachine(string name) =>
        name.Any(char.IsLetterOrDigit) && name.All(c => c is >= ' ' and <= '~' and not ('(' or ')' or ';')) ? new(Machine, $"{Machine} {name.Trim().ToUpperInvariant()}") : null;

    /// <summary>How X is written between G12.1 and G13.1.</summary>
    public static SettingText? ForPolar(bool? radius) => radius is bool r ? new(Polar, $"{Polar} {(r ? "RADIUS" : "DIAMETER")}") : null;

    /// <summary>What I, J and K of arcs are.</summary>
    public static SettingText? ForCentres(bool? absolute) => absolute is bool a ? new(Centres, $"{Centres} {(a ? "ABSOLUTE" : "INCREMENTAL")}") : null;

    /// <summary>The rotary axes of a mill with five axes; null when they are not said.</summary>
    public static SettingText? For(MachineAxes? axes, bool inch) => axes is null ? null : new(Axes, $"{Axes} {string.Join(" ", axes.All.Reverse().Select(a => Text(a, inch)))}");

    /// <summary>One axis as it stands in the comment: only the coordinates that place it.</summary>
    internal static string Text(RotaryAxis axis, bool inch)
    {
        string places = axis.Head ? "" : axis.Letter switch
        {
            'A' => $" Y{N(axis.Centre.Y, inch)} Z{N(axis.Centre.Z, inch)}",
            'B' => $" X{N(axis.Centre.X, inch)} Z{N(axis.Centre.Z, inch)}",
            _ => $" X{N(axis.Centre.X, inch)} Y{N(axis.Centre.Y, inch)}" + (axis.Centre.Z != 0 || axis.Diameter > 0 ? $" Z{N(axis.Centre.Z, inch)}" : "") + (axis.Diameter > 0 ? $" D{N(axis.Diameter, inch)}" : ""),
        };
        string limits = (axis.Min is double from ? $" FROM {N(from, false)}" : "") + (axis.Max is double to ? $" TO {N(to, false)}" : "");
        return $"{axis.Letter} {(axis.Head ? "HEAD" : "TABLE")}{places}{limits}{(axis.Reversed ? " REVERSED" : "")}";
    }

    /// <summary>Where the axis of a rotary table is, and which way it turns; null without one.</summary>
    public static SettingText? For(RotaryTable? table, bool inch) => table is null ? null
        : new(Rotary, $"{Rotary} Y{N(table.Y, inch)} Z{N(table.Z, inch)}{(table.Reversed ? " REVERSED" : "")}");

    public static SettingText ForControl(string id) => new(Control, $"{Control} {id.ToUpperInvariant()}");

    // ---------------------------------------------------------------- templates

    /// <summary>
    /// The settings of a program as a text of their own, to be put into others: its units, then a comment for each. It
    /// can be read and changed as a program. Null when the program has none.
    /// </summary>
    public static string? Template(string program, bool inch)
    {
        return AsTemplate(Of(program), inch);
    }

    /// <summary>These settings as the text of a template. The name of another template is left out: a template stands for itself.</summary>
    public static string? AsTemplate(IEnumerable<SettingText> all, bool inch)
    {
        var settings = all.Where(s => s.Key != FromTemplate).OrderBy(s => Rank(s.Key)).ToList();
        return settings.Count == 0 ? null
            : string.Concat(new[] { inch ? "G20" : "G21" }.Concat(settings.Select(s => $"(CUTSIGHT {s.Text})")).Select(l => l + "\r\n"));
    }

    /// <summary>Puts the settings of a template into a program, in the units of the program; those of the same kind that it has are replaced.</summary>
    public static ProgramEdit Insert(string program, Dialect dialect, bool inch, string template)
    {
        var settings = OfTemplate(template, dialect, inch);
        return settings.Count == 0 ? ProgramEdit.Refuse(program, "There are no CUTSIGHT comments in this template.") : Set(program, dialect, settings);
    }

    /// <summary>The same, but only these kinds of settings; of a fixture, everything that the program has for it makes room.</summary>
    /// <param name="insteadOfNamed">The template that the program names is taken out of it: this one comes in its place.</param>
    public static ProgramEdit Insert(string program, Dialect dialect, bool inch, string template, IReadOnlySet<SettingsKind> kinds, bool insteadOfNamed = false)
    {
        var settings = OfTemplate(template, dialect, inch).Where(s => kinds.Contains(KindOf(s.Key))).ToList();
        if (settings.Count == 0)
            return ProgramEdit.Refuse(program, "Nothing of the template is chosen.");
        var texts = settings.GroupBy(s => s.Key).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.Select(s => s.Text)]);
        if (kinds.Contains(SettingsKind.Fixture) && settings.Exists(s => KindOf(s.Key) == SettingsKind.Fixture))
        {
            foreach (string key in OfFixture)
                texts.TryAdd(key, []);
        }
        if (insteadOfNamed)
            texts[FromTemplate] = [];
        return Set(program, dialect, texts);
    }

    /// <summary>Why this cannot stand in a template, as it is typed after the word CUTSIGHT; null when it can.</summary>
    public static LocalText? Wrong(string text)
    {
        text = text.Trim();
        if (text.IndexOfAny(['(', ')', ';', '\n']) >= 0)
            return "Brackets and semicolons cannot stand in a comment.";
        if (KeyOf(text) == FromTemplate)
            return "A template cannot name another one.";
        if (KeyOf(text) == Spindle)
            return "SPINDLE stands in the program itself, on the line where it goes to the other spindle.";
        // It does not say whether it is for a mill or a lathe: it is right when one of them can read it.
        LocalText? why = null;
        foreach (bool lathe in new[] { false, true })
        {
            if (ProgramSettings.Take([$"(CUTSIGHT {text})"], _ => (false, lathe))?.Messages.Find(m => m.Severity != DiagnosticSeverity.Info) is not { } wrong)
                return null;
            why ??= wrong.Text;
        }
        return why;
    }

    /// <summary>What a setting sets (STOCK, T3, G55 …); null when it is none.</summary>
    public static string? KeyOf(string text) => ProgramSettings.KeyOf(text);

    /// <summary>A setting as the comment that a program of this control has it in.</summary>
    public static string Comment(string text, Dialect dialect) => dialect.HeidenhainCycles ? $"; CUTSIGHT {text}" : $"(CUTSIGHT {text})";

    /// <summary>A setting written in millimetres, in the units of the program.</summary>
    public static string InUnits(string text, Dialect dialect, bool inch) =>
        inch && OfTemplate($"G21\n(CUTSIGHT {text})", dialect, inch) is [var one] ? one.Text : text;

    /// <summary>The settings of a template in the units of the program.</summary>
    private static IReadOnlyList<SettingText> OfTemplate(string template, Dialect dialect, bool inch)
    {
        var settings = Of(template);
        bool from = IsInch(template);
        return settings.Count > 0 && from != inch && ProgramSettings.Take(ProgramEdit.Split(template), _ => (from, dialect.Turning)) is { } read ? All(read, inch) : settings;
    }

    /// <summary>A template is in inches when it says so; its lines are those of a program.</summary>
    public static bool IsInch(string template) => Regex.IsMatch(template, @"^\s*G20\b", Options | RegexOptions.Multiline);

    /// <summary>The comment that names a template; null for a name that nothing would be left of in a program.</summary>
    public static SettingText? ForTemplate(string name) =>
        TemplateName.InProgram(name) is { Length: > 0 } text ? new(FromTemplate, $"{FromTemplate} {text}") : null;

    /// <summary>What a setting is about.</summary>
    public static SettingsKind KindOf(string key) => key switch
    {
        FromTemplate or Machine or Control or Polar or Centres or Spindle or Rotary or Axes or Guides => SettingsKind.Machine,
        Stock => SettingsKind.Stock,
        Fixture or Vise or Clamp or Chuck or SecondChuck or Tailstock => SettingsKind.Fixture,
        Wire or Rate => SettingsKind.Wire,
        _ => key.StartsWith('G') ? SettingsKind.Zeros : SettingsKind.Tools,
    };

    /// <summary>
    /// What a program is shown with, wherever each value comes from: its stock, fixture, machine, tools, the work offsets it
    /// uses, its wire. A size of a tool that is only assumed is left out, and so is a tool of which nothing is known.
    /// </summary>
    /// <param name="options">How the program was read, without its own settings.</param>
    /// <param name="machine">The machine it is checked against.</param>
    /// <param name="control">The control chosen for it; null when it is found from the program.</param>
    public static IReadOnlyList<SettingText> InUse(Toolpath path, InterpreterOptions options, StockBox? stock, SimpleFixture fixture, string? machine, string? control)
    {
        bool inch = path.InchUnits;
        options = path.Settings?.Apply(options) ?? options;
        var settings = new List<SettingText?> { machine is null ? null : ForMachine(machine), control is null ? null : ForControl(control), stock is null ? null : For(stock, inch) };
        settings.AddRange(For(fixture, inch).Select(s => (SettingText?)s));
        if (path.Settings?.NoFixture == true)
            settings.Add(NoFixture);
        settings.Add(ForPolar(path.IsTurning ? options.PolarRadius : null));
        settings.Add(ForCentres(path.Settings?.ArcCentresAbsolute));
        settings.Add(For(path.TurnedTable, inch));
        settings.Add(For(path.Settings?.Axes ?? path.Moves.FirstOrDefault(m => m.Axes is not null)?.Axes!.Axes, inch));
        if (path.IsWireEdm)
        {
            bool estimated = path.ProgrammedMoves.Any(m => m.EstimatedFeed);
            settings.Add(ForWire(options.WireDiameter, options.WireDiameter is null ? null : options.WireGap, path.Settings?.PartHeight,
                options.WireFeedIsAverage && estimated ? options.WireFeedRate : null, inch));
            settings.Add(For(options.WireRates, inch));
        }
        else
        {
            var codes = path.ProgrammedMoves.Select(m => path.ModeOf(m)?.WorkCode).OfType<int>().ToHashSet();
            settings.AddRange(options.WorkOffsets.Where(o => codes.Contains(o.Key)).Select(o => (SettingText?)For(o.Key, o.Value, inch, path.IsTurning)));
            settings.AddRange(path.Operations.Select(o => o.Tool).Distinct().Select(t => path.Tools.GetValueOrDefault(t))
                .Where(t => t is { Description: not "assumed" }).Select(t => (SettingText?)For(t!, inch)));
        }
        return [.. settings.OfType<SettingText>()];
    }

    /// <summary>
    /// What a template saved from the screen can hold: what the program is shown with, and what else stands in its comments, such as a tool
    /// that it does not use.
    /// </summary>
    public static IReadOnlyList<SettingText> OnScreen(IReadOnlyList<SettingText> inUse, IReadOnlyList<SettingText> written) =>
        [.. inUse, .. written.Where(w => w.Key != FromTemplate && KindOf(w.Key) != SettingsKind.Fixture && !inUse.Any(s => s.Key == w.Key))];

    /// <summary>All that comments have set, written again in these units.</summary>
    public static IReadOnlyList<SettingText> All(ProgramSettings settings, bool inch) =>
    [
        .. new[]
        {
            settings.Machine is { } machine ? ForMachine(machine) : null,
            settings.Control is { } control ? ForControl(control) : null,
            settings.StockFrom is { } place ? For(place, inch) : settings.Stock is { } stock ? For(stock, inch, settings.StockOnAxis) : null,
            ForWire(settings.WireDiameter, settings.WireGap, settings.PartHeight, settings.WireFeed, inch),
            For(settings.WireMachine, inch),
            For(settings.WireRates, inch),
        }.OfType<SettingText>(),
        .. For(settings.Fixture, inch),
        .. settings.NoFixture ? new[] { NoFixture } : [],
        .. new[] { ForPolar(settings.PolarRadius), ForCentres(settings.ArcCentresAbsolute), For(settings.Rotary, inch), For(settings.Axes, inch) }.OfType<SettingText>(),
        .. settings.WorkOffsets.Select(o => For(o.Key, o.Value, inch, settings.IsLathe)),
        .. settings.Tools.Values.Select(t => For(t, inch)),
    ];
}
