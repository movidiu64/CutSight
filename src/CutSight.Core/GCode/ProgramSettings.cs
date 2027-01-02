using System.Globalization;
using System.Text.RegularExpressions;
using CutSight.Core.Geometry;
using CutSight.Core.Machines;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>
/// What the simulation needs and the program does not carry, written in the program in comments that start
/// with CUTSIGHT: <c>(CUTSIGHT STOCK X0 Y0 Z-20 X100 Y80 Z0)</c>, <c>; CUTSIGHT T1 D10 FL30</c>. They hold for that
/// program and win over the viewer's settings. Numbers are in the program's units. Any other comment is never read as one.
/// </summary>
public sealed class ProgramSettings
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    internal const string Keyword = "CUTSIGHT";

    /// <summary>In parentheses, after a semicolon, or in a Klartext structure line (<c>* - CUTSIGHT …</c>).</summary>
    internal static readonly Regex Comment = new(
        @"\(\s*CUTSIGHT\b[\s:]*(?<text>[^()]*)\)?|(?:;|\*\s*-)\s*CUTSIGHT\b[\s:]*(?<text>.*)$", Options);

    private static readonly Regex HasForm = new(@"\bFORM\b", Options);

    internal static readonly Regex Entry = new(@"^(?:(?<key>CENTERS)|(?<key>STOCK|FIXTURE|VISE|CLAMP|CHUCK2|CHUCK|TAILSTOCK|SPINDLE|POLAR|CENTRES|ROTARY|AXES|CONTROL|MACHINE|TEMPLATE|WIRE|GUIDES|RATE|G\s*(?:5[4-9]|154|54\.1)\s*(?:P\s*(?<p>\d+))?|T\s*(?<t>\d+)))(?![\w.])\s*[:=]?\s*(?<rest>.*)$", Options);
    private static readonly Regex Word = new(@"\G\s*(?<letter>[A-Z])\s*=?\s*(?<value>[+-]?(?:\d+(?:[.,]\d*)?|[.,]\d+))", Options);

    private readonly Dictionary<int, Vec3> _workOffsets = [];
    private readonly Dictionary<int, ToolDefinition> _tools = [];
    private readonly Dictionary<string, double> _wireRates = [];
    private readonly Dictionary<int, int> _spindles = [];
    private readonly HashSet<string> _given = [];

    /// <summary>What was taken over, and what could not be read, for the message list.</summary>
    internal List<Diagnostic> Messages { get; } = [];

    /// <summary>The raw material, in program coordinates (mm).</summary>
    public StockBox? Stock { get; private set; }

    /// <summary>The raw material is what another program leaves, and how it stands here; null when the program does not say that.</summary>
    public PartPlace? StockFrom { get; private set; }

    /// <summary>That other program, once it was found; null when there is none of that name.</summary>
    public EarlierProgram? Before { get; private set; }

    /// <summary>The raw material should come from another program and that one does not give it: nothing else may stand for it.</summary>
    public bool StockIsMissing => (StockFrom is not null || _fromUnread) && Stock is null;

    /// <summary>The program says itself what it is made of, whether that is found or not.</summary>
    public bool SetsStock => Stock is not null || StockFrom is not null || _fromUnread;

    /// <summary>It names a program before, but in a way that cannot be read.</summary>
    private bool _fromUnread;

    /// <summary>The vise and the clamps, for the check of the tool against them.</summary>
    public SimpleFixture Fixture { get; private set; } = SimpleFixture.None;

    /// <summary>The program says that nothing is there to run into: neither the fixtures of its CAM folder nor those of the viewer hold for it.</summary>
    public bool NoFixture { get; private set; }

    /// <summary>What holds the part is the word of the program, also when that is nothing.</summary>
    public bool SetsFixture => NoFixture || !Fixture.IsEmpty;

    /// <summary>The control's id in <see cref="ControlCatalog"/>.</summary>
    public string? Control { get; private set; }

    /// <summary>The name of the machine the program is for, among <see cref="InterpreterOptions.Machines"/>.</summary>
    public string? Machine { get; private set; }

    /// <summary>The name of the template whose settings fill in what the program does not give itself, once it was found.</summary>
    public string? Template { get; private set; }

    /// <summary>The stock, or what holds the part, is not the program's own but that of its <see cref="Template"/>.</summary>
    public bool StockFromTemplate { get; private set; }

    /// <summary>A bar along X without Y and Z: it lies round the axis of the rotary table, wherever that is.</summary>
    public bool StockOnAxis { get; private set; }

    public bool FixtureFromTemplate { get; private set; }

    /// <summary>The tools of the template. A tool that the program describes itself wins over them.</summary>
    internal IReadOnlyDictionary<int, ToolDefinition> TemplateTools { get; private set; } = new Dictionary<int, ToolDefinition>();

    /// <summary>A lathe: X is a radius between G12.1 and G13.1 (true) or a diameter (false); null when it is not said.</summary>
    public bool? PolarRadius { get; private set; }

    /// <summary>I, J and K of arcs are places (true) or distances from the start of the arc (false).</summary>
    public bool? ArcCentresAbsolute { get; private set; }

    /// <summary>The line that says it, or that names the template which does.</summary>
    internal int ArcCentresLine { get; private set; }

    /// <summary>A lathe: the lines from which on the program works at the main spindle (1) or at the second one (2).</summary>
    public IReadOnlyDictionary<int, int> Spindles => _spindles;

    /// <summary>A mill: the rotary table that A turns; null when it is not said.</summary>
    public RotaryTable? Rotary { get; private set; }

    /// <summary>A mill with five axes: how its rotary axes are built; null when it is not said.</summary>
    public MachineAxes? Axes { get; private set; }

    /// <summary>Wire diameter, radial gap and part height, mm.</summary>
    public double? WireDiameter { get; private set; }
    public double? WireGap { get; private set; }
    public double? PartHeight { get; private set; }

    /// <summary>The average cutting speed of a contour with all its passes, mm/min.</summary>
    public double? WireFeed { get; private set; }

    /// <summary>The guides of the wire, the travel of U / V and the largest angle.</summary>
    public Wire.WireMachine WireMachine { get; private set; } = new();

    /// <summary>Wire cutting speeds by condition, mm/min.</summary>
    public IReadOnlyDictionary<string, double> WireRates => _wireRates;

    /// <summary>They are of a lathe program: X in a work offset is a diameter, as on the control.</summary>
    public bool IsLathe => _lathe;

    /// <summary>Work offsets by code, as in <see cref="InterpreterOptions.WorkOffsets"/>.</summary>
    public IReadOnlyDictionary<int, Vec3> WorkOffsets => _workOffsets;

    public IReadOnlyDictionary<int, ToolDefinition> Tools => _tools;

    /// <summary>
    /// Takes the settings out of a program's lines (their comments are emptied, so nothing else reads them), or
    /// null when there are none. <paramref name="about"/> tells, once the control is known, the units and whether it is a lathe.
    /// </summary>
    /// <param name="templateSource">The text of a template by its name, with the name it is saved under; null when there is none.</param>
    internal static ProgramSettings? Take(string[] lines, Func<ProgramSettings, (bool Inch, bool Lathe)> about, Func<string, (string Text, string Name)?>? templateSource = null)
    {
        var found = new List<(int Line, string Text)>();
        for (int i = 0; i < lines.Length; i++)
        {
            if (!lines[i].Contains(Keyword, StringComparison.OrdinalIgnoreCase))
                continue;
            int line = i;
            lines[i] = Comment.Replace(lines[i], m =>
            {
                found.Add((line, m.Groups["text"].Value.Trim()));
                return "";
            });
        }
        if (found.Count == 0)
            return null;

        var settings = new ProgramSettings();
        var entries = new List<(int Line, string Text, Match Entry)>();
        (int Line, string Name)? named = null;
        foreach (var (line, text) in found)
        {
            var entry = Entry.Match(text);
            if (!entry.Success)
                settings.Refuse(line, text, "it starts with none of STOCK, FIXTURE, VISE, CLAMP, CHUCK, CHUCK2, TAILSTOCK, SPINDLE, POLAR, CENTRES, ROTARY, AXES, T1, G54 … G59, G54.1 P1, WIRE, GUIDES, RATE, MACHINE, CONTROL, TEMPLATE");
            else if (entry.Groups["key"].Value.Equals("CONTROL", StringComparison.OrdinalIgnoreCase))
                settings.ReadControl(line, text, entry.Groups["rest"].Value);
            else if (entry.Groups["key"].Value.Equals("MACHINE", StringComparison.OrdinalIgnoreCase))
                settings.ReadMachine(line, text, entry.Groups["rest"].Value.Trim());
            else if (entry.Groups["key"].Value.Equals("TEMPLATE", StringComparison.OrdinalIgnoreCase))
                named = settings.ReadTemplate(line, text, entry.Groups["rest"].Value.Trim()) ?? named;
            else
                entries.Add((line, text, entry));
        }
        ProgramSettings? template = null;
        (bool Inch, bool Lathe)? known = null;
        if (named is { } wanted)
        {
            if (templateSource?.Invoke(wanted.Name) is not { } saved)
            {
                settings.Messages.Add(new Diagnostic(wanted.Line, DiagnosticSeverity.Warning, $"{Keyword} comment: there is no template \"{wanted.Name}\". Save it by this name in the viewer (Setup → Template)."));
            }
            else
            {
                settings.Template = saved.Name;
                // Its machine and control tell how the program is read, so they count before the rest of it is read.
                template = Take(Editing.ProgramEdit.Split(saved.Text), t =>
                {
                    if (settings.Machine is null && settings.Control is null)
                        settings.Control = t.Control;
                    if (settings.Machine is null)
                        (settings.Machine, settings._machineLine) = (t.Machine, wanted.Line);
                    known = about(settings);
                    return (Editing.SettingsComments.IsInch(saved.Text), known.Value.Lathe);
                });
            }
        }
        (bool inch, settings._lathe) = known ?? about(settings);
        double scale = inch ? 25.4 : 1;
        foreach (var (line, text, entry) in entries)
            settings.Read(line, text, entry, scale);
        if (settings.NoFixture && !settings.Fixture.IsEmpty)
        {
            settings.NoFixture = false;
            int at = entries.Find(e => e.Entry.Groups["key"].Value.Equals("FIXTURE", StringComparison.OrdinalIgnoreCase)).Line;
            settings.Messages.Add(new Diagnostic(at, DiagnosticSeverity.Warning, $"{Keyword} comment: FIXTURE NONE does not count, for the program gives a fixture too."));
        }
        if (settings.Template is not null)
            settings.FillFrom(template, named!.Value.Line);
        if (settings is { StockOnAxis: true, Stock: { } bar })
            settings.Stock = StockBox.Lying(settings.Rotary?.Y ?? 0, settings.Rotary?.Z ?? 0, bar.Diameter, bar.Min.X, bar.Max.X) with { Bore = bar.Bore };
        return settings;
    }

    /// <summary>
    /// What the program does not give itself is that of the template: each value for itself, what holds the part as a whole. So a program
    /// from CAM can bring its own stock and tools, and take the machine and the fixture from the template.
    /// </summary>
    private void FillFrom(ProgramSettings? template, int line)
    {
        if (template is null)
        {
            Messages.Add(new Diagnostic(line, DiagnosticSeverity.Warning, $"{Keyword} comment: the template \"{Template}\" has no {Keyword} comments."));
            return;
        }
        foreach (var message in template.Messages.Where(m => m.Severity != DiagnosticSeverity.Info))
            Messages.Add(message with { Line = line, Text = $"Template \"{Template}\", line {message.Line + 1}: {message.Text}" });

        if (!SetsStock && template.SetsStock)
            (Stock, StockFrom, _fromUnread, _stockLine, StockFromTemplate, StockOnAxis) = (template.Stock, template.StockFrom, template._fromUnread, line, true, template.StockOnAxis);
        if (!SetsFixture && template.SetsFixture)
            (Fixture, NoFixture, FixtureFromTemplate) = (template.Fixture, template.NoFixture, true);
        PolarRadius ??= template.PolarRadius;
        if (ArcCentresAbsolute is null)
            (ArcCentresAbsolute, ArcCentresLine) = (template.ArcCentresAbsolute, line);
        Rotary ??= template.Rotary;
        Axes ??= template.Axes;
        (WireDiameter, WireGap, PartHeight, WireFeed) = (WireDiameter ?? template.WireDiameter, WireGap ?? template.WireGap, PartHeight ?? template.PartHeight, WireFeed ?? template.WireFeed);
        WireMachine = WireMachine.Or(template.WireMachine);
        foreach (var (condition, rate) in template._wireRates)
            _wireRates.TryAdd(condition, rate);
        foreach (var (code, offset) in template._workOffsets)
            _workOffsets.TryAdd(code, offset);
        if (!_lathe)
            TemplateTools = template._tools.Where(t => !_tools.ContainsKey(t.Key)).ToDictionary();
        else if (template._tools.Count > 0)
            Messages.Add(new Diagnostic(line, DiagnosticSeverity.Info, $"The tools of the template \"{Template}\" are not used on a lathe: another program may have other inserts in the same places.", DiagnosticKind.Assumption));
        Used(line, $"what the program does not say itself is from the template \"{Template}\"");
    }

    /// <summary>The options with these settings in the place of the viewer's.</summary>
    internal InterpreterOptions Apply(InterpreterOptions options)
    {
        var profile = MachineProfile.Find(options.Machines, Machine);
        if (profile is not null)
            options = profile.Use switch
            {
                ToolUse.Wire => options with { WireEdmMachine = profile },
                ToolUse.Turning => options with { TurningMachine = profile },
                _ => options with { MillingMachine = profile },
            };
        if ((Control ?? profile?.Control) is { } control && ControlCatalog.All.TryGetValue(control, out var read))
            options = options with { Dialect = read.Dialect, Machine = read.Machine };
        return options with
        {
            PolarRadius = PolarRadius ?? options.PolarRadius,
            ArcCentresAbsolute = ArcCentresAbsolute ?? options.ArcCentresAbsolute,
            WireDiameter = WireDiameter ?? options.WireDiameter,
            WireGap = WireGap ?? options.WireGap,
            WireFeedRate = WireFeed ?? options.WireFeedRate,
            WireFeedIsAverage = WireFeed is not null || options.WireFeedIsAverage,
            WireMachine = WireMachine.Or(options.WireMachine),
            WireRates = Merged(options.WireRates, _wireRates),
            WorkOffsets = Merged(options.WorkOffsets, _workOffsets),
            // As the tool table: under what the program says of a tool, and under what CAM or the viewer has for this very program.
            Tools = Merged(Merged(options.Tools, TemplateTools.Where(t => !options.CamTools.Contains(t.Key) && !options.SetTools.Contains(t.Key)).ToDictionary()), _tools),
        };
    }

    /// <summary>A wire program's heights, with the part height given here where the program sets none.</summary>
    internal WireSetup WithHeight(WireSetup setup)
    {
        if (PartHeight is not double height || setup.Thickness is not null)
            return setup;
        double bottom = setup.TableToProgram ?? 0;
        return setup with { TableToProgram = bottom, TableToNext = bottom + height };
    }

    /// <summary>
    /// What such a comment sets, whether its values can be read or not: STOCK, T3, G55, G54.1 P2…; null for none of them.
    /// </summary>
    internal static string? KeyOf(string text)
    {
        if (Entry.Match(text) is not { Success: true } entry)
            return null;
        string key = entry.Groups["key"].Value.ToUpperInvariant();
        if (entry.Groups["t"].Success)
            return "T" + entry.Groups["t"].Value.TrimStart('0').PadLeft(1, '0');
        if (key[0] != 'G' || key == "GUIDES")
            return Spelled(key);
        return entry.Groups["p"].Success ? "G54.1 P" + entry.Groups["p"].Value.TrimStart('0').PadLeft(1, '0') : "G" + string.Concat(key.Where(char.IsDigit));
    }

    private static string Spelled(string key) => key == "CENTERS" ? "CENTRES" : key;

    private static Dictionary<TKey, T> Merged<TKey, T>(IReadOnlyDictionary<TKey, T> own, Dictionary<TKey, T> over) where TKey : notnull
    {
        var all = new Dictionary<TKey, T>(own);
        foreach (var (key, value) in over)
            all[key] = value;
        return all;
    }

    private void ReadControl(int line, string text, string name)
    {
        if (ControlCatalog.Find(name) is not { } id)
        {
            Refuse(line, text, $"the controls are {string.Join(", ", ControlCatalog.All.Keys)}");
            return;
        }
        Given(line, "CONTROL");
        Control = id;
        Used(line, $"the program is read for {id}");
    }

    private void ReadMachine(int line, string text, string name)
    {
        if (name.Length == 0)
        {
            Refuse(line, text, "it takes the name of a machine, as it is saved in the viewer or as a template, e.g. MACHINE Haas VF-2");
            return;
        }
        Given(line, "MACHINE");
        (Machine, _machineLine) = (name, line);
    }

    private (int Line, string Name)? ReadTemplate(int line, string text, string name)
    {
        if (name.Length == 0)
        {
            Refuse(line, text, "it takes the name of a template, as it is saved in the viewer (Setup → Template), e.g. TEMPLATE Vise 150");
            return null;
        }
        Given(line, "TEMPLATE");
        return (line, name);
    }

    private int _machineLine, _stockLine;

    /// <summary>The line of the comment that gives the stock.</summary>
    internal int StockLine => _stockLine;

    /// <summary>
    /// Finds what the program before leaves, once it is known what this one is. Without it there is no stock and an error: a full block would
    /// look right and be wrong.
    /// </summary>
    /// <param name="onMill">This program is for a mill.</param>
    internal IEnumerable<Diagnostic> FindPartBefore(Func<string, EarlierProgram?>? source, bool onMill)
    {
        if (StockFrom is not { } place)
            yield break;
        if (!onMill)
        {
            yield return Wrong("only a milling program can start from the part of another program so far");
            yield break;
        }
        Before = source?.Invoke(place.File);
        if (Before is null)
        {
            yield return Wrong(source is null ? "no other program can be looked for here" : (LocalText)$"there is no program \"{place.File}\" beside this one");
            yield break;
        }
        if (Before.Placed(place) is not { } part)
        {
            yield return Wrong(Before.Problem ?? "it leaves nothing");
            yield break;
        }
        Stock = part;
        var size = part.Size;
        string box = FormattableString.Invariant($"{size.X:0.###} × {size.Y:0.###} × {size.Z:0.###} mm"), from = FormattableString.Invariant($"X{part.Min.X:0.###} Y{part.Min.Y:0.###} Z{part.Min.Z:0.###}");
        yield return new Diagnostic(_stockLine, DiagnosticSeverity.Info, $"From the {Keyword} comment: the stock is what {Before.Name} leaves, {box}, from {from}.", DiagnosticKind.Assumption);
        if (place is { IsSame: false, Zero: null })
            yield return Unsure($"where the zero is on the part of {Before.Name} is not said, so its left front corner on top is taken. Say it with ZERO, e.g. ZERO LEFT FRONT, or in Setup → Stock.");
        foreach (var doubt in Before.Doubts)
            yield return Unsure(doubt);

        Diagnostic Wrong(LocalText why) => new(_stockLine, DiagnosticSeverity.Error, $"The part of the clamping before is missing: {why}. Material removal and collisions with the stock are not checked.");
        Diagnostic Unsure(LocalText what) => new(_stockLine, DiagnosticSeverity.Warning, $"{Keyword} comment: {what}", DiagnosticKind.Assumption);
    }

    /// <summary>The tools are those of a lathe.</summary>
    private bool _lathe;

    /// <summary>What to say about the machine that the program names.</summary>
    internal Diagnostic? MachineMessage(InterpreterOptions options)
    {
        if (Machine is null)
            return null;
        return MachineProfile.Find(options.Machines, Machine) is { } machine
            ? new Diagnostic(_machineLine, DiagnosticSeverity.Info, $"From the {Keyword} comment: the machine is {machine.Name}.", DiagnosticKind.Assumption)
            : new Diagnostic(_machineLine, DiagnosticSeverity.Warning, $"{Keyword} comment: there is no machine \"{Machine}\". Save it by this name in the viewer (Machines in the bar), or use the name of a template.");
    }

    private void Read(int line, string text, Match entry, double scale)
    {
        string key = Spelled(entry.Groups["key"].Value.ToUpperInvariant()), rest = entry.Groups["rest"].Value.Trim();
        if (entry.Groups["t"].Success)
        {
            if (!int.TryParse(entry.Groups["t"].Value, out int number)
                || (_lathe ? ToolDefinition.FromTurningComment(number, rest.Replace(',', '.'), scale) : null)
                    is var turning && (turning ?? ToolDefinition.FromComment(number, rest.Replace(',', '.'), scale)) is not { } tool
                || (tool.Form is null && HasForm.IsMatch(rest)))
            {
                Refuse(line, text, HasForm.IsMatch(rest)
                    ? "a shape is written with a diameter and a length for each step, from the tip up, e.g. T5 FORM D25 L8 D12 L20 D16 L40 FL8 SO60 (D16/20 = a cone, R after L = a round side)"
                    : _lathe ? "a lathe tool needs its insert, e.g. T1 CNMG120408, T2 GROOVE W3 R0.2, T3 THREAD 60DEG or T4 R0.8 TIP3; a drill its diameter, e.g. T5 D8.5 DRILL"
                    : (LocalText)"a tool needs at least its diameter, e.g. T1 D10 FL30 SO45 (R = corner radius; BALL, DRILL …)");
                return;
            }
            if (tool.Holder is null && rest.Contains("HOLDER", StringComparison.OrdinalIgnoreCase))
            {
                Refuse(line, text, "a holder is written by its name, e.g. HOLDER BT40-ER32-70 (taper, ER / WELDON / HYDRO / SHRINK / ARBOR with the size, length from the spindle), or with a diameter and a length for each step, from the tool up, e.g. HOLDER D32 L50 D50 L30");
                return;
            }
            Given(line, $"T{number}");
            _tools[number] = tool;
            Used(line, tool.Turning is { } insert ? (LocalText)$"T{number} {insert.Describe(scale > 1)}"
                : _lathe && tool.Radial is true ? $"T{number} Ø{tool.Diameter:0.###} mm {tool.ShapeName}, driven, along X"
                : _lathe && tool.Radial is false ? $"T{number} Ø{tool.Diameter:0.###} mm {tool.ShapeName}, driven, along Z"
                : tool.Holder is null
                ? (LocalText)$"T{number} Ø{tool.Diameter:0.###} mm {tool.ShapeName}"
                : $"T{number} Ø{tool.Diameter:0.###} mm {tool.ShapeName}, holder {tool.Holder}");
            return;
        }

        if (key == "RATE")
        {
            if (Wire.WireRates.Parse(rest, scale) is not { Count: > 0 } rates)
            {
                Refuse(line, text, "it takes conditions, each with its cutting speed, e.g. RATE C001 F2.5 C002 F6 (S1 F2.5 on Fanuc), or RATE P3 F2: the average of a contour with 3 passes");
                return;
            }
            foreach (var (condition, rate) in rates)
            {
                Given(line, condition);
                _wireRates[condition] = rate;
            }
            string speeds = string.Join(", ", rates.Select(r => FormattableString.Invariant($"{r.Key} {r.Value:0.####} mm/min")));
            Used(line, $"wire speed {speeds}");
            return;
        }

        if (key == "POLAR")
        {
            string way = rest.ToUpperInvariant();
            if (!_lathe || way is not ("RADIUS" or "DIAMETER"))
            {
                Refuse(line, text, "it says how X is written between G12.1 and G13.1 on a lathe: POLAR RADIUS or POLAR DIAMETER");
                return;
            }
            Given(line, key);
            PolarRadius = way == "RADIUS";
            Used(line, PolarRadius.Value ? "X is a radius between G12.1 and G13.1" : (LocalText)"X is a diameter between G12.1 and G13.1");
            return;
        }

        if (key == "CENTRES")
        {
            string way = rest.Trim().ToUpperInvariant();
            if (_lathe || way is not ("ABSOLUTE" or "INCREMENTAL"))
            {
                Refuse(line, text, _lathe ? "on a lathe I and K are always distances from the start of the arc" : (LocalText)"it says what I, J and K of an arc are: CENTRES ABSOLUTE, places in the program, or CENTRES INCREMENTAL, distances from the start of the arc");
                return;
            }
            Given(line, key);
            (ArcCentresAbsolute, ArcCentresLine) = (way == "ABSOLUTE", line);
            Used(line, ArcCentresAbsolute.Value ? "I, J and K of arcs are places in the program" : (LocalText)"I, J and K of arcs are distances from the start of the arc");
            return;
        }

        if (key == "SPINDLE")
        {
            if (!_lathe || rest is not ("1" or "2"))
            {
                Refuse(line, text, _lathe ? "it says at which spindle the program works from this line on: SPINDLE 2, where the second one has the part, and SPINDLE 1 to go back" : (LocalText)"only a lathe has a second spindle");
                return;
            }
            _spindles[line] = rest[0] - '0';
            Used(line, rest == "2" ? "from here on the program works on the side of the second spindle" : (LocalText)"from here on the program works at the main spindle again");
            return;
        }

        if (key == "ROTARY")
        {
            var m = Regex.Match(rest, @"^(?:A\b(?!\s*[-+.\d]))?\s*(?<places>.*?)\s*(?<reversed>REVERSED?)?$", Options);
            var places = Words(m.Groups["places"].Value);
            if (_lathe || rest.Length == 0 || places is null || places.Any(w => w.Letter is not ('Y' or 'Z')) || places.DistinctBy(w => w.Letter).Count() != places.Count)
            {
                Refuse(line, text, _lathe ? "a lathe has no rotary table" : (LocalText)"it says where the axis of the rotary table A is, with Y and Z in the coordinates of G54, and REVERSED when it turns the other way, e.g. ROTARY Y0 Z-25 or ROTARY Y0 Z0 REVERSED");
                return;
            }
            Given(line, key);
            double Place(char letter) => places.FirstOrDefault(w => w.Letter == letter).Value * scale;
            Rotary = new RotaryTable(Place('Y'), Place('Z'), m.Groups["reversed"].Success);
            Used(line, Rotary.Reversed ? (LocalText)$"rotary table A about Y{Rotary.Y:0.###} Z{Rotary.Z:0.###}, turning the other way" : $"rotary table A about Y{Rotary.Y:0.###} Z{Rotary.Z:0.###}");
            return;
        }

        if (key == "AXES")
        {
            if (_lathe || ReadAxes(rest, scale) is not { IsPossible: true } axes)
            {
                Refuse(line, text, _lathe ? "a lathe has no such axes" : (LocalText)"it says how a mill with five axes is built: A or B, and C, each as TABLE or HEAD, with a point of its axis in the coordinates of G54, e.g. AXES A TABLE Y0 Z-50 FROM -30 TO 120 C TABLE X0 Y0 Z-80 D400; a table C lies on the one that tilts, a head C carries the one that tilts");
                return;
            }
            Given(line, key);
            Axes = axes;
            string told = string.Join(", ", axes.All.Reverse().Select(Told));
            Messages.Add(new Diagnostic(line, DiagnosticSeverity.Info, $"From the {Keyword} comment: {told}.", DiagnosticKind.Assumption));
            return;
        }

        if (key == "FIXTURE")
        {
            if (!rest.Trim().Equals("NONE", StringComparison.OrdinalIgnoreCase))
            {
                Refuse(line, text, _lathe ? "it only says that there is none: FIXTURE NONE. What there is has CHUCK and TAILSTOCK" : "it only says that there is none: FIXTURE NONE. What there is has VISE, CLAMP and CHUCK");
                return;
            }
            NoFixture = true;
            Used(line, "no fixture");
            return;
        }

        if (key == "STOCK" && PartPlace.Speaks(rest))
        {
            if (PartPlace.Read(rest, scale) is not { } place)
            {
                _fromUnread = true;
                Refuse(line, text, "after FROM stands the program before, then how its part stands here: UP and the side that is up now (TOP, BOTTOM, FRONT, BACK, LEFT or RIGHT), TURN 90, 180 or 270 when it is turned on the table, ZERO and the corner or middle the zero is at, and X Y Z for how far it is from there, e.g. STOCK FROM OP1 UP BACK ZERO LEFT FRONT");
                return;
            }
            Given(line, key);
            (Stock, StockOnAxis, StockFrom, _stockLine) = (null, false, place, line);
            return;
        }

        bool? alongX = null;
        if (key == "VISE" && Regex.Match(rest, @"^(?<axis>[XY])(?=\s+[A-Z]|\s*$)\s*", Options) is { Success: true } axis)
            (alongX, rest) = (axis.Groups["axis"].Value.Equals("X", StringComparison.OrdinalIgnoreCase), rest[axis.Length..]);

        bool atRight = false;
        if (key == "CHUCK" && !_lathe && Regex.Match(rest, @"\s*\bRIGHT$", Options) is { Success: true } right)
            (atRight, rest) = (true, rest[..right.Index]);

        if (Words(rest) is not { } words)
        {
            Refuse(line, text, "after the first word only letters with numbers are read, e.g. X10 Y-5");
            return;
        }
        double[] All(char letter) => words.Where(w => w.Letter == letter).Select(w => w.Value * scale).ToArray();
        double? One(char letter) => All(letter) is [var value] ? value : null;
        bool Only(string letters) => words.All(w => letters.Contains(w.Letter));

        if (_lathe ? key is "VISE" or "CLAMP" : key is "TAILSTOCK" or "CHUCK2")
        {
            Refuse(line, text, _lathe ? "a lathe holds the part in a chuck, e.g. CHUCK D160 Z-70, and at the other end with a centre, e.g. TAILSTOCK D60 Z0 L35"
                : "only a lathe has one: for a mill there are VISE, CLAMP and CHUCK");
            return;
        }

        if (key == "STOCK")
        {
            if (_lathe && One('D') is null)
            {
                Refuse(line, text, "a lathe turns a round bar: its diameter and length (D50 L80, face at Z0; or D50 Z-80 Z1), and B for a hole along the axis (D50 B20 Z-80 Z1)");
                return;
            }
            if (PieceFrom() is not { IsValid: true } stock)
            {
                Refuse(line, text, "a block needs two corners (X0 Y0 Z-20 X100 Y80 Z0), a round bar its diameter and length (D60 L40, top at Z0; or D60 Z-40 Z0; X Y = centre); one that lies along X its diameter and both ends (D60 X0 X120; Y Z = centre)");
                return;
            }
            Given(line, key);
            (Stock, StockFrom) = (stock, null);
            StockOnAxis = stock.Shape == StockShape.Bar && One('Y') is null && One('Z') is null;
            Used(line, stock.Shape == StockShape.Bar ? (LocalText)$"stock Ø{stock.Diameter:0.###} × {stock.Length:0.###} mm along X, X{stock.Min.X:0.###} to X{stock.Max.X:0.###}"
                : stock.Bore > 0
                ? (LocalText)$"stock Ø{stock.Diameter:0.###} × {stock.Size.Z:0.###} mm with a hole Ø{stock.Bore:0.###}, Z{stock.Min.Z:0.###} to Z{stock.Max.Z:0.###}"
                : stock.Shape == StockShape.Cylinder ? (LocalText)$"stock Ø{stock.Diameter:0.###} × {stock.Size.Z:0.###} mm, Z{stock.Min.Z:0.###} to Z{stock.Max.Z:0.###}"
                : $"stock {stock.Size.X:0.###} × {stock.Size.Y:0.###} × {stock.Size.Z:0.###} mm, from X{stock.Min.X:0.###} Y{stock.Min.Y:0.###} Z{stock.Min.Z:0.###}");
        }
        else if (key == "CLAMP")
        {
            if (PieceFrom() is not { IsValid: true } clamp)
            {
                Refuse(line, text, "a clamp needs two corners (X-20 Y10 Z-20 X15 Y40 Z12); a round one its diameter, centre, bottom and top (D20 X-10 Y25 Z0 Z30)");
                return;
            }
            Fixture = Fixture with { Clamps = [.. Fixture.Clamps, clamp] };
            Used(line, clamp.Shape == StockShape.Cylinder
                ? (LocalText)$"clamp Ø{clamp.Diameter:0.###} mm at X{clamp.CentreX:0.###} Y{clamp.CentreY:0.###}, top Z{clamp.Max.Z:0.###} mm"
                : $"clamp X{clamp.Min.X:0.###} to X{clamp.Max.X:0.###}, Y{clamp.Min.Y:0.###} to Y{clamp.Max.Y:0.###}, top Z{clamp.Max.Z:0.###} mm");
        }
        else if (key == "VISE")
        {
            if (alongX is not { } along || !Only("ZWTC") || words.DistinctBy(w => w.Letter).Count() != words.Count
                || One('Z') is not { } top || One('W') is not { } width || One('T') is not { } thickness
                || new Vise(along, top, width, thickness, One('C')) is not { IsValid: true } vise)
            {
                Refuse(line, text, "a vise needs the axis it presses along, X or Y, then Z (top of the jaws), W (width of a jaw) and T (its thickness); C is the middle of the jaws, e.g. VISE Y Z-12 W150 T40");
                return;
            }
            Given(line, key);
            Fixture = Fixture with { Vise = vise };
            Used(line, along ? (LocalText)$"vise along X, top of the jaws Z{top:0.###} mm, {width:0.###} mm wide" : $"vise along Y, top of the jaws Z{top:0.###} mm, {width:0.###} mm wide");
        }
        else if (key == "CHUCK")
        {
            if (!Only(_lathe ? "DZLJW" : "DXLJW") || words.DistinctBy(w => w.Letter).Count() != words.Count || One('D') is not { } outside || One(_lathe ? 'Z' : 'X') is not { } face
                || new Chuck(outside, face, One('L'), One('J')) { AlongX = !_lathe, AtRight = atRight, Body = One('W') } is not { IsValid: true } chuck)
            {
                Refuse(line, text, !_lathe ? "the chuck of a rotary table needs D (its diameter) and X (the end of its jaws); L is how far the jaws stand out of it, J their diameter, W the thickness of its body, and RIGHT when it holds the end towards +X, e.g. CHUCK D160 X-110 L30 J110"
                    : (LocalText)"a chuck needs D (its diameter) and Z (the end of its jaws); L is how far the jaws stand out of it, J their diameter and W the thickness of its body, e.g. CHUCK D160 Z-70 L30 J110");
                return;
            }
            Given(line, key);
            Fixture = Fixture with { Chuck = chuck };
            if (!_lathe)
            {
                Used(line, atRight ? (LocalText)$"chuck Ø{outside:0.###} mm on the rotary table, at the right, its jaws end at X{face:0.###} mm" : $"chuck Ø{outside:0.###} mm on the rotary table, at the left, its jaws end at X{face:0.###} mm");
                return;
            }
            Used(line, chuck.JawLength is { } jaws ? (LocalText)$"chuck Ø{outside:0.###} mm, its jaws Ø{chuck.JawDiameter ?? outside:0.###} mm from Z{face - jaws:0.###} to Z{face:0.###} mm"
                : $"chuck Ø{outside:0.###} mm up to Z{face:0.###} mm");
        }
        else if (key == "CHUCK2")
        {
            if (!Only("DZLJW") || words.DistinctBy(w => w.Letter).Count() != words.Count || One('D') is not { } wide || One('Z') is not { } ends
                || new Chuck(wide, ends, One('L'), One('J')) { AtRight = true, Body = One('W') } is not { IsValid: true } second)
            {
                Refuse(line, text, "the chuck of the second spindle needs D (its diameter) and Z (how far its jaws reach over the part, in the coordinates of the first side); L is how far the jaws stand out of it, J their diameter and W the thickness of its body, e.g. CHUCK2 D160 Z-25 L30 J90");
                return;
            }
            Given(line, key);
            Fixture = Fixture with { SecondChuck = second };
            Used(line, $"chuck of the second spindle Ø{wide:0.###} mm, its jaws reach to Z{ends:0.###} mm of the part");
        }
        else if (key == "TAILSTOCK")
        {
            if (!Only("DZL") || words.DistinctBy(w => w.Letter).Count() != words.Count || One('D') is not { } body || One('Z') is not { } at || One('L') is not { } length
                || new Tailstock(at, body, length) is not { IsValid: true } tailstock)
            {
                Refuse(line, text, "a tailstock needs Z (the face its centre stands in), D (the diameter of the body behind the point) and L (from the face to that body), e.g. TAILSTOCK D60 Z0 L35");
                return;
            }
            Given(line, key);
            Fixture = Fixture with { Tailstock = tailstock };
            Used(line, $"tailstock with its centre at Z{at:0.###} mm, Ø{body:0.###} mm from {length:0.###} mm behind it");
        }
        else if (key == "WIRE")
        {
            var (d, gap, height, feed) = (One('D'), One('G'), One('H'), One('F'));
            if (words.Count == 0 || !Only("DGHF") || words.DistinctBy(w => w.Letter).Count() != words.Count || d <= 0 || gap < 0 || height <= 0 || feed <= 0)
            {
                Refuse(line, text, "the wire takes D (diameter), G (gap on each side), H (part height) and F (average speed of a contour with all its passes), e.g. WIRE D0.25 G0.02 H40 F2");
                return;
            }
            Given(line, key);
            (WireDiameter, WireGap, PartHeight, WireFeed) = (d ?? WireDiameter, gap ?? WireGap, height ?? PartHeight, feed ?? WireFeed);
            var parts = new List<LocalText>();
            if (d is not null) parts.Add($"wire Ø{d:0.###} mm");
            if (gap is not null) parts.Add($"gap {gap:0.###} mm");
            if (height is not null) parts.Add($"part height {height:0.###} mm where the program sets none");
            if (feed is not null) parts.Add($"{feed:0.####} mm/min on average with all the passes");
            Used(line, parts.Aggregate((all, part) => $"{all}, {part}"));
        }
        else if (key == "GUIDES")
        {
            // A is in degrees, whatever the units.
            var (upper, lower, travel, angle) = (One('U'), One('L'), One('T'), One('A') / scale);
            if (words.Count == 0 || !Only("ULTA") || words.DistinctBy(w => w.Letter).Count() != words.Count
                || upper <= 0 || lower < 0 || travel <= 0 || angle is <= 0 or >= 90)
            {
                Refuse(line, text, "the guides take U (table to upper guide), L (table to lower guide), T (travel of U and V to each side) and A (largest angle), e.g. GUIDES U120 L27 T35 A30");
                return;
            }
            Given(line, key);
            WireMachine = new Wire.WireMachine(upper, lower, travel, angle).Or(WireMachine);
            var parts = new List<LocalText>();
            if (upper is not null) parts.Add($"upper guide {upper:0.###} mm above the table");
            if (lower is not null) parts.Add($"lower guide {lower:0.###} mm below it");
            if (travel is not null) parts.Add($"U / V travel {travel:0.###} mm to each side");
            if (angle is not null) parts.Add($"wire up to {angle:0.###}°");
            Used(line, parts.Aggregate((all, part) => $"{all}, {part}"));
        }
        else
        {
            bool numbered = !Regex.IsMatch(key, @"^G\s*5[4-9]\s*$");
            int p = 0;
            if ((numbered && (!int.TryParse(entry.Groups["p"].Value, out p) || p is < 1 or > 999))
                || words.Count == 0 || !Only("XYZ") || words.DistinctBy(w => w.Letter).Count() != words.Count)
            {
                Refuse(line, text, "a work offset takes X, Y and Z once, e.g. G55 X100 Y0 Z0 or G54.1 P2 X100");
                return;
            }
            int code = numbered ? 1000 + p : int.Parse(Regex.Match(key, @"\d+").Value, CultureInfo.InvariantCulture);
            string name = numbered ? $"G54.1 P{p}" : $"G{code}";
            Given(line, name);
            if (_lathe && One('Y') is not null)
            {
                Refuse(line, text, "a work offset of a lathe takes X (a diameter) and Z, e.g. G55 X0 Z-100");
                return;
            }
            var offset = _lathe ? Lathe.Point(One('Z') ?? 0, (One('X') ?? 0) / 2) : new Vec3(One('X') ?? 0, One('Y') ?? 0, One('Z') ?? 0);
            _workOffsets[code] = offset;
            Used(line, $"{name} at X{offset.X:0.###} Y{offset.Y:0.###} Z{offset.Z:0.###} mm");
        }

        StockBox? PieceFrom()
        {
            double[] x = All('X'), y = All('Y'), z = All('Z');
            if (!_lathe && key == "STOCK" && x.Length == 2 && One('D') is double across)
            {
                // From one X to another: it lies along X, about Y Z.
                return Only("DBXYZ") && y.Length < 2 && z.Length < 2 && across > 0
                    ? StockBox.Lying(One('Y') ?? 0, One('Z') ?? 0, across, x.Min(), x.Max()) with { Bore = One('B') ?? 0 } : null;
            }
            if (One('D') is double diameter)
            {
                if (!Only(_lathe && key == "STOCK" ? "DBLZ" : "DLXYZ") || x.Length > 1 || y.Length > 1 || diameter <= 0)
                    return null;
                var (bottom, top) = (z, One('L')) switch
                {
                    ([var a, var b], null) => (Math.Min(a, b), Math.Max(a, b)),
                    ([], double length) => (-length, 0.0),
                    ([var a], double length) => (a - length, a), // Z is the top
                    _ => (0.0, 0.0),
                };
                return StockBox.Cylinder(One('X') ?? 0, One('Y') ?? 0, diameter, bottom, top) with { Bore = One('B') ?? 0 };
            }
            if (!Only("XYZ") || x.Length != 2 || y.Length != 2 || z.Length != 2)
                return null;
            return new StockBox(new Vec3(x.Min(), y.Min(), z.Min()), new Vec3(x.Max(), y.Max(), z.Max()));
        }
    }

    /// <summary>The words of a comment, or null when something in it is not one.</summary>
    private static List<(char Letter, double Value)>? Words(string text)
    {
        var words = new List<(char, double)>();
        int at = 0;
        while (Word.Match(text, at) is { Success: true } m)
        {
            if (!double.TryParse(m.Groups["value"].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                || Math.Abs(value) > 1e6)
                return null;
            words.Add((char.ToUpperInvariant(m.Groups["letter"].Value[0]), value));
            at = m.Index + m.Length;
        }
        return text[at..].Trim().Length == 0 ? words : null;
    }

    internal static readonly Regex AxisOf = new(@"\G\s*(?<letter>[ABC])\s+(?<kind>TABLE|HEAD)\b(?<places>(?:\s*[XYZD]\s*=?\s*[+-]?[\d.,]+)*)(?<more>(?:\s*(?:FROM\s*[+-]?[\d.,]+|TO\s*[+-]?[\d.,]+|REVERSED?))*)\s*,?", Options);
    private static readonly Regex Limit = new(@"(?<which>FROM|TO)\s*(?<value>[+-]?[\d.,]+)", Options);

    /// <summary>The axes of a mill with five of them: A TABLE Y0 Z-50 FROM -30 TO 120 C TABLE X0 Y0 Z-80 D400. Null when it is not one tilting axis and C, or either.</summary>
    private static MachineAxes? ReadAxes(string text, double scale)
    {
        RotaryAxis? tilt = null, turn = null;
        int at = 0;
        while (AxisOf.Match(text, at) is { Success: true } m)
        {
            char letter = char.ToUpperInvariant(m.Groups["letter"].Value[0]);
            if (Words(m.Groups["places"].Value) is not { } places || places.DistinctBy(w => w.Letter).Count() != places.Count)
                return null;
            double Place(char axis) => places.FirstOrDefault(w => w.Letter == axis).Value * scale;
            double? min = null, max = null;
            foreach (Match limit in Limit.Matches(m.Groups["more"].Value))
            {
                if (!double.TryParse(limit.Groups["value"].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                    return null;
                if (limit.Groups["which"].Value.Equals("TO", StringComparison.OrdinalIgnoreCase))
                    max = value;
                else
                    min = value;
            }
            bool head = m.Groups["kind"].Value.Equals("HEAD", StringComparison.OrdinalIgnoreCase);
            var axis = new RotaryAxis(letter, head, new Vec3(Place('X'), Place('Y'), Place('Z')), m.Groups["more"].Value.Contains("REVERSE", StringComparison.OrdinalIgnoreCase), min, max) { Diameter = Place('D') };
            if (min > max || axis.Diameter < 0 || axis.Diameter > 0 && (head || letter != 'C') || (letter == 'C' ? turn : tilt) is not null)
                return null;
            if (letter == 'C')
                turn = axis;
            else
                tilt = axis;
            at = m.Index + m.Length;
        }
        return text[at..].Trim().Length == 0 ? new MachineAxes(tilt, turn) : null;
    }

    private static string Told(RotaryAxis axis) => Editing.SettingsComments.Text(axis, false);

    private void Given(int line, string what)
    {
        if (!_given.Add(what))
            Messages.Add(new Diagnostic(line, DiagnosticSeverity.Warning, $"{Keyword} comment: {what} is given more than once; the last one counts."));
    }

    private void Used(int line, LocalText what) =>
        Messages.Add(new Diagnostic(line, DiagnosticSeverity.Info, $"From the {Keyword} comment: {what}.", DiagnosticKind.Assumption));

    private void Refuse(int line, string text, LocalText why) =>
        Messages.Add(new Diagnostic(line, DiagnosticSeverity.Warning, $"{Keyword} comment \"{text}\" is not read: {why}."));
}
