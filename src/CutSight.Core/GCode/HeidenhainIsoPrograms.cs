using System.Globalization;
using System.Text.RegularExpressions;

namespace CutSight.Core.GCode;

/// <summary>
/// The programs a Heidenhain ISO program calls (<c>%NAME.I</c>, <c>%:PGM:</c> with <c>%&lt;&gt;%</c>, G39 P01 NAME), put after its
/// lines and called as label subprograms, and label names in quotes, which get numbers
/// (TNC 640 ISO programming 9/2016, p. 309 and p. 317–318). Every program has labels of its own.
/// </summary>
internal static class HeidenhainIsoPrograms
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>A block with "%": the start and the end of a program (with G70 / G71 or the block number of the end), or a call.</summary>
    private static readonly Regex Percent = new(@"^\s*(?<skip>/?)\s*(?<n>N\s*\d+)?\s*%\s*(?<name>.*?)(?<unit>\s+G\s*7[01])?[\s*]*$", Options);
    private static readonly Regex LastNumber = new(@"^N\s*9{6,}$", Options);
    private static readonly Regex Selection = new(@"^:\s*PGM\s*:?\s*(.+)$", Options);
    private static readonly Regex CalledSelection = new(@"^<\s*>\s*%?$", Options);
    private static readonly Regex Cycle = new(@"(?<![A-Z])G\s*0*39(?!\d)\s*(?:P\s*0?1(?!\d))?\s*(?<name>[^*]*)", Options);
    private static readonly Regex Label = new(@"(?<before>(?<![A-Z])G\s*0*98\s*L\s*|(?<![A-Z])L\s*(?=[^,]*,))(?:""(?<name>[^""]*)""|(?<number>\d+))", Options);
    private static readonly Regex Jump = new(@"^(?<before>\s*/?\s*(?:N\s*\d+\s*)?D\s*0*(?:9|1[012])\s.*\sP\s*0?3\s+)(?:""(?<name>[^""]*)""|(?<number>\d+))", Options);
    private static readonly Regex Contour = new(@"(?<![A-Z])G\s*0*37(?!\d)", Options);
    private static readonly Regex ContourLabel = new(@"(?<before>\bP\s*\d+\s+)(?:""(?<name>[^""]*)""|(?<number>\d+))", Options);
    private static readonly Regex Blank = new(@"(?<![A-Z])G\s*0*3[01](?!\d)", Options);

    public static KlartextPrograms Read(ref string[] lines, Func<string, (string Text, string Name)?>? source)
    {
        var programs = new KlartextPrograms(lines.Length, source);
        var all = new List<string>(lines);
        var labels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int program = -1; // which of the programs a line belongs to; -1 the main one
        bool started = false;
        string? own = null, unit = null;

        for (int i = 0; i < all.Count; i++)
        {
            if (i >= programs.MainLines && (program < 0 || i > programs.Programs[program].Last))
                (program, started, own) = (program + 1, false, null);
            if (program >= 0 && i == programs.Programs[program].Last)
            {
                all[i] = "";
                continue;
            }
            var (code, comment) = HeidenhainIsoReader.Split(all[i]);
            if (string.IsNullOrWhiteSpace(code))
                continue;
            bool first = !started;
            started = true;

            if (code.Contains('%') && Percent.Match(code) is { Success: true } percent)
            {
                string name = percent.Groups["name"].Value.Trim(), number = percent.Groups["n"].Value;
                bool hasUnit = percent.Groups["unit"].Success;
                first &= number.Length == 0; // a start has no block number
                if (first || hasUnit || LastNumber.IsMatch(number) || name.Length == 0 || KlartextPrograms.Stem(name).Equals(own, StringComparison.OrdinalIgnoreCase))
                {
                    if (first)
                    {
                        own = KlartextPrograms.Stem(name);
                        string here = hasUnit ? percent.Groups["unit"].Value.Trim()[^1] == '0' ? "inches" : "mm" : "";
                        if (program < 0)
                            unit = here;
                        else if (unit is { Length: > 0 } && here.Length > 0 && here != unit)
                            programs.Notes[programs.Programs[program].UsedBy] = $"{programs.Programs[program].FileName} is in {(here == "inches" ? (LocalText)"inches" : "mm")}, the program that uses it is not: it is read in the units of that one.";
                    }
                    if (program >= 0)
                        all[i] = first ? $"G98 L{programs.ProgramLabel(program)}{comment}" : comment;
                    continue;
                }
                string before = $"{percent.Groups["skip"].Value}{number} ";
                if (CalledSelection.IsMatch(name))
                {
                    programs.CallsSelected.Add(i);
                    all[i] = before + comment;
                }
                else if (Selection.Match(name) is { Success: true } selection)
                {
                    programs.Selected[i] = Called(selection.Groups[1].Value, i);
                    all[i] = before + comment;
                }
                else
                {
                    all[i] = before + (Called(name, i) is int called ? $"L{called},0" : "") + comment;
                }
                continue;
            }

            if (program >= 0 && first)
            {
                // Without a "%" line at its start: the label stands on a line of its own, put there with the program.
                all[i] = $"G98 L{programs.ProgramLabel(program)}{comment}";
                continue;
            }
            if (program >= 0 && Blank.IsMatch(code))
            {
                all[i] = comment; // the blank is the main program's
                continue;
            }
            string changed = Cycle.Replace(code, m => "G39" + (Called(m.Groups["name"].Value, i) is int called ? $" L{called}" : ""), 1);
            if (Contour.IsMatch(changed))
                changed = ContourLabel.Replace(changed, Numbered);
            else if (Jump.IsMatch(changed))
                changed = Jump.Replace(changed, Numbered);
            else
                changed = Label.Replace(changed, Numbered);
            if (!ReferenceEquals(changed, code) && changed != code)
                all[i] = changed + comment;
        }
        lines = [.. all];
        return programs;

        // A label of the program the line is in: a number of the main program stays as it is.
        string Numbered(Match m)
        {
            string before = m.Groups["before"].Value;
            var number = m.Groups["number"];
            if (number.Success && (program < 0 || number.Value.Trim('0').Length == 0))
                return m.Value;
            string shown = number.Success ? number.Value.TrimStart('0') : m.Groups["name"].Value;
            string key = $"{program}:{(number.Success ? "" : "\"")}{shown}";
            if (!labels.TryGetValue(key, out int label))
            {
                labels[key] = label = KlartextPrograms.FirstOwnLabel + labels.Count;
                programs.LabelNames[label] = shown;
            }
            return before + label.ToString(CultureInfo.InvariantCulture);
        }

        // The label a program is called by; null when it is not there, and that is said on the line.
        int? Called(string name, int line)
        {
            name = name.Trim().TrimEnd('*').Trim();
            string key = KlartextPrograms.Stem(name);
            if (key.Length == 0)
            {
                programs.Notes[line] = "The program to call is not named: the call is left out.";
                return null;
            }
            programs.Add(key, line, all, texts =>
            {
                if (HeidenhainKlartext.StartLine(texts) is not null)
                    return null;
                // The label and the return stand in lines of their own when the program has no "%" lines.
                bool named = texts.FirstOrDefault(t => !string.IsNullOrWhiteSpace(HeidenhainIsoReader.Split(t).Code))?.Contains('%') == true;
                return named ? texts : ["G98", .. texts];
            }, file => $"{file} is a Klartext program: it is not read from an ISO program yet and is left out.");
            if (programs.Find(name, out var why) is int index)
                return programs.ProgramLabel(index);
            programs.Notes[line] = why ?? $"Program {key} is left out.";
            return null;
        }
    }
}
