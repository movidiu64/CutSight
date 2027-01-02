using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

public sealed record InterpreterOptions
{
    public Dialect Dialect { get; init; } = Dialect.Generic;

    /// <summary>Allows live editing to cancel a superseded program.</summary>
    public CancellationToken CancellationToken { get; init; }

    /// <summary>Rapid traverse rate in mm/min, used only for the time estimate.</summary>
    public double RapidFeedRate { get; init; } = 10_000;

    /// <summary>
    /// Where the programmed point is before the first move. Null (the default): X0 Y0, and for a
    /// mill Z at machine home (above everything the program does), as after switching on or a
    /// tool change, so moves before the first Z do not go through the part.
    /// </summary>
    public Vec3? InitialPosition { get; init; }

    /// <summary>Where "machine home in Z" is drawn, mm; null takes it from the highest Z of the program. For comparing two forms of a program.</summary>
    internal double? HomeHeight { get; init; }

    /// <summary>
    /// Cutter radius (mm) per D offset number, as set on the machine. Used for G41/G42 when the
    /// program does not set the offset itself (G10 L12).
    /// </summary>
    public IReadOnlyDictionary<int, double> CutterRadii { get; init; } = new Dictionary<int, double>();

    /// <summary>
    /// Text of a subprogram that is not in the program itself, by O number (e.g. read from a
    /// file next to it), with a name for messages; null when there is none.
    /// </summary>
    public Func<int, (string Text, string Name)?>? SubprogramSource { get; init; }

    /// <summary>
    /// The same by name: LinuxCNC's subroutines (o&lt;name&gt; call reads name.ngc) and the programs a Heidenhain
    /// Klartext program uses (CALL PGM, SEL CONTOUR …), without extension; a point table (SEL PATTERN) as NAME.PNT.
    /// </summary>
    public Func<string, (string Text, string Name)?>? NamedSubprogramSource { get; init; }

    /// <summary>
    /// Work offsets as set on the machine, by code: 54–59 for G54–G59, 1000 + n for G54.1 Pn.
    /// Only their differences matter: moves are shown in G54's coordinates.
    /// </summary>
    public IReadOnlyDictionary<int, Vec3> WorkOffsets { get; init; } = new Dictionary<int, Vec3>();

    /// <summary>Milling or wire EDM; Auto decides from the program.</summary>
    public MachineKind Machine { get; init; } = MachineKind.Auto;

    /// <summary>Wire diameter and radial spark gap in mm. Without a diameter, estimate the kerf from H.</summary>
    public double? WireDiameter { get; init; }
    public double WireGap { get; init; }

    /// <summary>Estimated cutting speed in mm/min when no F word is present.</summary>
    public double WireFeedRate { get; init; } = 3;

    /// <summary>
    /// <see cref="WireFeedRate"/> is the average of a contour with all its passes (its length counted once), as in the
    /// technology data of the machines, instead of the speed of each pass.
    /// </summary>
    public bool WireFeedIsAverage { get; init; }

    /// <summary>
    /// Speeds known better than <see cref="WireFeedRate"/>: of a cutting condition (C001, S1), or the average over
    /// all the passes of a contour with that many (P3). See <see cref="Wire.WireRates"/>.
    /// </summary>
    public IReadOnlyDictionary<string, double> WireRates { get; init; } = new Dictionary<string, double>();

    /// <summary>Where the guides of the wire are, and how far U and V and the angle go.</summary>
    public Wire.WireMachine WireMachine { get; init; } = new();

    /// <summary>The machine that milling programs run on, and the one for wire EDM.</summary>
    public Machines.MachineProfile? MillingMachine { get; init; }
    public Machines.MachineProfile? WireEdmMachine { get; init; }
    public Machines.MachineProfile? TurningMachine { get; init; }

    /// <summary>The machines a program can name in a CUTSIGHT MACHINE comment.</summary>
    public IReadOnlyList<Machines.MachineProfile> Machines { get; init; } = [];

    /// <summary>
    /// The text of a template of settings, by the name in a CUTSIGHT TEMPLATE comment, and the name it is saved under; null when there is none.
    /// </summary>
    public Func<string, (string Text, string Name)?>? TemplateSource { get; init; }

    /// <summary>
    /// The program that a CUTSIGHT STOCK FROM comment names, read as this one is; null when there is none of that name.
    /// </summary>
    public Func<string, Machining.EarlierProgram?>? PartSource { get; init; }

    /// <summary>Tool table: overrides what is read from the program's comments.</summary>
    public IReadOnlyDictionary<int, ToolDefinition> Tools { get; init; } = new Dictionary<int, ToolDefinition>();

    /// <summary>Those of <see cref="Tools"/> that are from the folder of the CAM program (<see cref="Parts.CamJob"/>), for messages.</summary>
    public IReadOnlySet<int> CamTools { get; init; } = new HashSet<int>();

    /// <summary>Those of <see cref="Tools"/> that were set by hand for this program: they win over what its comments say.</summary>
    public IReadOnlySet<int> SetTools { get; init; } = new HashSet<int>();

    /// <summary>A lathe, G12.1: X is a radius there (true) or a diameter (false); null to go by the arcs and the manual.</summary>
    public bool? PolarRadius { get; init; }

    /// <summary>
    /// I, J and K of an arc are places (true) or distances from its start (false), on a control that has them as distances;
    /// null when it is not said. Only for mills of Fanuc, Haas and LinuxCNC: the other controls have a rule of their own.
    /// </summary>
    public bool? ArcCentresAbsolute { get; init; }

    /// <summary>How G41 / G42 goes round outside corners.</summary>
    public OutsideCorners OutsideCorners { get; init; } = OutsideCorners.Arc;

    /// <summary>
    /// Haas Setting 40 (Tool Offset Measure) set to DIAMETER: R of G10 L12 / L13 in a Haas
    /// program is a diameter, so half of it is the radius. Fanuc offsets are always radii.
    /// </summary>
    public bool HaasDiameterOffsets { get; init; }
}

/// <summary>Outside corners with cutter compensation: an arc around the corner, or straight moves (Fanuc's default).</summary>
public enum OutsideCorners
{
    Arc,
    Straight,
}

/// <summary>
/// Runs a G-code program for 3-axis milling and turns it into <see cref="Move"/>s. Interprets
/// the modal state (motion, plane, units, distance mode, feed, tool); reports what it does not
/// simulate yet instead of guessing. Coordinates are those of G54: other work offsets (G55…) are
/// drawn where the offset table puts them against G54.
/// <para>
/// Cutter radius compensation needs the radius of the D offset. It comes from, in order:
/// G10 L12 (geometry) + L13 (wear) in the program, <see cref="InterpreterOptions.CutterRadii"/>,
/// or the tool's diameter written in a comment, as CAM systems do: "(T1 D10 FLAT END MILL)",
/// "(T1 D=10. CR=0.)", "(DIA. - 10.)", "(Ø10)".
/// </para>
/// </summary>
public sealed partial class Interpreter
{
    private static readonly Regex ToolAtCommentStart = new(@"^\s*T\s*(\d+)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Feed modes, as G codes (tenths): G93 1/min for the whole move, G94 per minute, G95 per revolution.</summary>
    private const int InverseTimeFeed = 930, FeedPerMinute = 940, FeedPerRevolution = 950;

    private const int MotionRapid = 0, MotionLinear = 10, MotionCw = 20, MotionCcw = 30;

    private static readonly HashSet<int> CannedCycles = [730, 740, 760, 810, 820, 830, 840, 850, 860, 870, 880, 890];

    /// <summary>
    /// Haas G-codes a Fanuc mill does not have (× 10): circular pockets G12 / G13, engraving G47,
    /// bolt patterns G70–G72, back bore G77, mirror G100 / G101, G103, G110–G129, G150, G154, G187.
    /// </summary>
    private static bool IsHaasOnly(int g) =>
        g is 120 or 130 or 470 or 700 or 710 or 720 or 770 or 1000 or 1010 or 1030 or 1500 or 1540 or 1870 or 2340 or 2530 or 2540 or 2550 or 2680 or 2690
        || (g is >= 1100 and <= 1290 && g % 10 == 0);

    // G-codes that are understood and need nothing else here (code × 10).
    private static readonly HashSet<int> AcceptedCodes =
    [
        1070, 170, 180, 190, 200, 210, 400, 410, 420, 430, 440, 490, 540, 550, 560, 570, 580, 590, 541,
        610, 611, 640, 800, 900, 910, 901, 911, 940, 980, 990, 40, 100, 280, 300, 530, 920, 150, 160,
        500, 510, 520, 680, 690, 650, 660, 670, 950, 620, 630, 921,
        41, 50, 51, 54, 80, 90, 110, 220, 230, 250, 260, 270, 290, 310, 318, 1030, 1870, 930, 1540, 531, 544, 682, 2800, 2810,
        434, 435, 536, 683, 684, 2340, 2530, 2540, 2550, 2680, 2690,
    ];

    private readonly InterpreterOptions _given;

    /// <summary>The options given, with what the program's CUTSIGHT comments say in their place.</summary>
    private static readonly Dictionary<int, ToolDefinition> NoTools = [];
    private static readonly Dictionary<int, Vec3> NoOffsets = [];
    private InterpreterOptions _options;

    /// <summary>The options' dialect, or (when that is the generic one) the one the program shows it is written in.</summary>
    private Dialect _dialect = Dialect.Generic;

    private HeidenhainSetup? _heidenhain;

    private static readonly Regex KlartextInch = new(@"\bINCH\s*(?:;.*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex UnitsCodeG7 = new(@"G0*7([01])(?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public Interpreter(InterpreterOptions? options = null) => _options = _given = options ?? new InterpreterOptions();

    public static Toolpath Run(string program, InterpreterOptions? options = null) => new Interpreter(options).Interpret(program);

    /// <summary>
    /// Subprogram nesting allowed: 15 levels, macro calls included (Fanuc 0i-F, B-64604EN §13.3;
    /// deeper stops with PS0077). Older controls allow fewer.
    /// </summary>
    public const int MaxSubprogramDepth = 15;

    /// <summary>Heidenhain: 19 levels of subprograms, and 19 of main programs called by others (TNC 640 ISO manual 9/2016, p. 319).</summary>
    private const int HeidenhainDepth = 19;

    /// <summary>Turns of one Heidenhain polar helix (G12 / G13 with G91 H) that are drawn.</summary>
    private const int MaxHelixTurns = 1000;

    /// <summary>Blocks executed before the run is stopped as an endless loop.</summary>
    public const int MaxExecutedBlocks = 2_000_000;

    public Toolpath Interpret(string program)
    {
        var cancel = _given.CancellationToken;
        cancel.ThrowIfCancellationRequested();
        var lines = SplitLines(program);
        var settings = ProgramSettings.Take(lines, s =>
        {
            if (HeidenhainKlartext.StartLine(lines) is int start)
                return (KlartextInch.IsMatch(lines[start]), false);
            var options = s.Apply(_given);
            var dialect = ReferenceEquals(options.Dialect, Dialect.Generic) ? Dialect.Detect(lines) : options.Dialect;
            return (FirstUnitsAreInch(OnlyRun(lines), dialect.UnitsG70G71 ? UnitsCodeG7 : UnitsCode), dialect.Turning || options.Machine == MachineKind.Lathe);
        }, _given.TemplateSource);
        _options = settings?.Apply(_given) ?? _given;
        var state = new State(_options) { Settings = settings };
        if (settings is not null)
        {
            state.Diagnostics.AddRange(settings.Messages);
            if (settings.MachineMessage(_given) is { } about)
                state.Diagnostics.Add(about);
        }
        WireSetup WithHeight(WireSetup wire) => settings?.WithHeight(wire) ?? wire;
        // A Klartext program can only be a Heidenhain one, whatever control is chosen.
        var role = HeidenhainKlartext.StartLine(lines) is null ? KlartextRole.Program : KlartextPrograms.RoleOf(lines);
        string[] written = role == KlartextRole.Program ? lines : [.. lines]; // the lines are rewritten in place
        // The programs it uses are read too; their lines follow its own.
        var programsUsed = HeidenhainKlartext.StartLine(lines) is null ? null : KlartextPrograms.Read(ref lines, _options.NamedSubprogramSource);
        var klartext = programsUsed is null ? null : HeidenhainKlartext.Rewrite(lines, programsUsed);
        int ownLines = programsUsed?.MainLines ?? lines.Length;

        _dialect = klartext is not null ? Dialect.HeidenhainIso
            : ReferenceEquals(_options.Dialect, Dialect.Generic) ? Dialect.Detect(lines) : _options.Dialect;
        if (ReferenceEquals(_options.Dialect, Dialect.Generic)
            && ((_options.Machine == MachineKind.WireEdm && (_dialect.CharmillesWire || _dialect.FanucWire || _dialect.Turning)) || (_options.Machine == MachineKind.Mill && (_dialect.FanucWire || _dialect.Turning))))
            _dialect = Dialect.Generic; // Sodick wire, or a mill, chosen for this file: not read as another wire control
        if (ReferenceEquals(_options.Dialect, Dialect.Generic) && _options.Machine == MachineKind.Lathe && !_dialect.Turning)
            _dialect = Dialect.FanucLathe;
        // Nothing in the program says which control it is for: then it is the one of the machine.
        bool machineControl = klartext is null && ReferenceEquals(_options.Dialect, Dialect.Generic) && ReferenceEquals(_dialect, Dialect.Generic)
            && _options.Machine is not (MachineKind.WireEdm or MachineKind.Lathe) && _options.MillingMachine is { Wire: false, Control: string chosen }
            && ControlCatalog.All.TryGetValue(chosen, out var ofMachine) && ofMachine.Machine == MachineKind.Mill
            && (_options.Machine == MachineKind.Mill || !WireEdmDialect.Detect(lines));
        var controlOf = _options.MillingMachine;
        if (machineControl)
        {
            _dialect = ControlCatalog.All[controlOf!.Control!].Dialect;
        }
        else if (klartext is null && ReferenceEquals(_options.Dialect, Dialect.Generic) && ReferenceEquals(_dialect, Dialect.FanucLathe)
            && _options.TurningMachine is { Lathe: true, Control: string ofLathe } && ControlCatalog.All.TryGetValue(ofLathe, out var lathe) && lathe.Dialect.Turning)
        {
            // A lathe program without a sign of its control is read as Fanuc.
            (machineControl, controlOf, _dialect) = (true, _options.TurningMachine, lathe.Dialect);
        }
        state.PhilipsCorners = _dialect.PhilipsCycles;
        state.ReturnToInitial = !_dialect.LinuxCnc; // LinuxCNC starts with G99, the others with G98
        state.Order = _dialect.HeidenhainCycles ? FrameOrder.AsProgrammed
            : _dialect.PhilipsCycles ? FrameOrder.MirrorScaleTurn
            : FrameOrder.ScaleTurnMirror;
        _numbersWithoutPointAreIncrements = _dialect.CharmillesWire ? CharmillesImplicitPoint(OnlyRun(lines)) : _dialect.NumbersWithoutPointAreIncrements;
        if (klartext is not null || !ReferenceEquals(_dialect, _options.Dialect))
        {
            string control = klartext is not null ? "Heidenhain Klartext" : _dialect.Name;
            state.Info(0, machineControl ? (LocalText)$"Read as {control}, the control of {controlOf!.Name}." : $"Read as {control}.");
        }
        bool sodick = _dialect is { Turning: false, CharmillesWire: false, FanucWire: false }
            && (_options.Machine == MachineKind.WireEdm || (_options.Machine == MachineKind.Auto && WireEdmDialect.Detect(lines)));
        _centresCanBeChosen = !sodick && _dialect is { ArcCentersAbsolute: false, Turning: false, CharmillesWire: false, FanucWire: false };
        state.ArcCenterAbsolute = _dialect.ArcCentersAbsolute || (_centresCanBeChosen && _options.ArcCentresAbsolute == true);
        bool spaces = !sodick && _dialect is { HeidenhainCycles: false, PhilipsCycles: false, CharmillesWire: false, LinuxCnc: false };
        if (spaces)
        {
            for (int i = 0; i < lines.Length; i++)
                lines[i] = CloseNumbers(lines[i], i, state);
        }
        if (_dialect.HeidenhainCycles && klartext is null)
            programsUsed = HeidenhainIsoPrograms.Read(ref lines, _options.NamedSubprogramSource); // before the reader takes the names out
        _heidenhain = _dialect.HeidenhainCycles ? HeidenhainIsoReader.Read(lines) : null;
        if (_heidenhain is not null && programsUsed is { Notes.Count: > 0 })
            _heidenhain = _heidenhain.With(programsUsed.Notes);
        if (_heidenhain is not null && klartext is not null)
            _heidenhain = _heidenhain.With(klartext);
        bool verticalHead = _dialect.PhilipsCycles && PhilipsVerticalHead.Detect(lines);
        if (verticalHead)
        {
            PhilipsVerticalHead.Rewrite(lines);
            state.Info(0, "Vertical head (G18): the tool is along the machine's Y axis. CutSight draws it along Z: " +
                "the program's Y is shown as Z and its Z as −Y (positions in the viewer are in that frame).");
        }

        // Units: the program's first G20 / G21 holds from its first line, so a tool list in
        // comments above it is read in the right units too.
        string[] counted = OnlyRun(lines), asWritten = [.. lines];
        bool inch = FirstUnitsAreInch(counted, _dialect.UnitsG70G71 ? UnitsCodeG7 : UnitsCode);
        SayNotRun(lines, state);
        state.Inch = inch;
        if (_heidenhain is { BlankMin: { } blankMin, BlankMax: { } blankMax })
            state.SetBlank(0, "G30 / G31", blankMin * (inch ? 25.4 : 1), blankMax * (inch ? 25.4 : 1));
        state.SafeZ = _options.HomeHeight ?? SafeHeight(lines, inch);

        if (_dialect.Turning)
        {
            // The tools and offsets set in the viewer are those of the mill.
            _options = _options with { Tools = settings?.Tools ?? NoTools, WorkOffsets = settings?.WorkOffsets ?? NoOffsets };
            state.Use(_options);
            _feedModeSaid = lines.Any(l => FeedModeCode.IsMatch(CodeOf(l)));
            StartLathe(lines, inch, state);
        }
        else if (_dialect.CharmillesWire && _options.Machine != MachineKind.Mill)
        {
            state.Wire = WithHeight(CharmillesSetup(counted, inch));
            state.WireOffsetsOnMachine = true;
            state.CharmillesWireDiameter = CharmillesWireDiameter(lines);
            double gap = double.IsFinite(_options.WireGap) && _options.WireGap >= 0 ? _options.WireGap : 0;
            state.CharmillesOffset = state.CharmillesWireDiameter / 2 + gap;
            state.Motion = MotionLinear; // G01 is in force when the program starts (manual: G codes)
            if (state.Wire.TableToProgram is double tp)
                state.Position = state.Position with { Z = tp };
        }
        else if (_dialect.FanucWire)
        {
            state.Wire = WithHeight(FanucWireSetup(counted, inch));
            state.Fanuc = true;
            state.WireOffsetsOnMachine = true;
            state.CharmillesWireDiameter = CharmillesWireDiameter(lines);
            state.CharmillesOffset = state.CharmillesWireDiameter / 2 + (double.IsFinite(_options.WireGap) && _options.WireGap >= 0 ? _options.WireGap : 0);
            state.Position = state.Position with { Z = state.Wire.TableToProgram ?? 0 };
        }
        else if (_options.Machine == MachineKind.WireEdm || (_options.Machine == MachineKind.Auto && WireEdmDialect.Detect(lines)))
        {
            var setup = WireEdmDialect.Read(lines, (line, message) => state.WarnOnce($"wire-{line}-{message}", line, message),
                (line, message) => state.InfoOnce($"wire-{message}", line, message), UnitByLine(counted, inch), _notRun);
            state.Wire = WithHeight(setup);
            if (state.Wire.TableToProgram is double tp)
                state.Position = state.Position with { Z = tp };
            if (setup.Scale is double scale && Math.Abs(scale - 1) > 1e-12)
            {
                // FLAG3D: every movement scaled about the program zero; the offset is not.
                state.ScaleCentre = Vec3.Zero;
                state.ScaleFactors = new Vec3(scale, scale, 1);
                state.UpdateTransform();
                state.Info(0, $"FLAG3D: the program is scaled ×{scale:0.###} (the wire offset is not).");
            }
        }
        else if (ProgramsZ(lines))
        {
            // A mill starts with the head up: the start Z is not known, but it is not in the part.
            // A program without any Z (a drawing in the plane) stays at Z0.
            state.HeadHomeAtStart = true;
            if (_options.InitialPosition is null)
                state.Position = state.Position with { Z = state.SafeZ - state.Shift.Z };
        }
        StartAxes(lines, state);
        _codes = ControlCodes.For(_dialect, state.IsWire);
        state.BrakeCodes = _dialect.HaasRules == true;
        Block Lex(string text, int line, ICollection<Diagnostic> found) =>
            _dialect.PhilipsCycles ? PhilipsWords.Lex(text, line, found, verticalHead) : Lexer.Lex(text, line, found);

        bool runs = role == KlartextRole.Program || StartContourAlone(role, written, state);
        if (_dialect.LinuxCnc)
            RunLinuxCnc(lines, state);
        var blocks = new List<Block>(lines.Length);
        var programs = new Dictionary<int, int>(); // O number → index of its O block (this file)
        for (int line = 0; line < lines.Length && !_dialect.LinuxCnc; line++)
        {
            cancel.ThrowIfCancellationRequested();
            blocks.Add(Lex(lines[line], line, state.Diagnostics));
            NumberName(blocks[line], state, state.Diagnostics);
            if (_dialect.CharmillesWire)
            {
                // Charmilles has no O: ":n" is a block number there.
                var words = blocks[line].Words;
                for (int k = 0; k < words.Count; k++)
                {
                    if (words[k].Letter == 'O')
                        words[k] = words[k] with { Letter = 'N' };
                }
            }
            var first = blocks[line].Words.FirstOrDefault(w => w.Letter != 'N');
            if (first.Letter == 'O')
                programs.TryAdd((int)Math.Round(first.Value), line);
        }
        int mainEnd = Math.Min(blocks.Count, ownLines);

        // Sodick: M98 P1000 jumps to the block N1000 (a sequence number, not an O program).
        var sequence = new Dictionary<int, int>();
        if (state.IsWire)
        {
            // Use the same tokens as execution so N10T91 works and comments have no effect.
            // Charmilles threads with M6 (automatic threading), Fanuc with M60, Sodick with T91.
            bool Threads(Block block, int at) => !block.Unsupported && _notRun?.Contains(at) != true && block.Words.Any(w =>
                _dialect.CharmillesWire ? w is { Letter: 'M', Value: 6 } : _dialect.FanucWire ? w is { Letter: 'M', Value: 60 } : w is { Letter: 'T', Value: 91 });
            state.WireThreaded = !blocks.Where(Threads).Any();
            for (int k = 0; k < mainEnd; k++)
            {
                var nWord = blocks[k].Words.FirstOrDefault(w => w.Letter is 'N' or 'O'); // both sequence numbers on Sodick
                if (nWord.Letter is 'N' or 'O')
                    sequence.TryAdd((int)Math.Round(nWord.Value), k);
            }
        }

        // Subprograms read from other files are added after this file's blocks, once per calling
        // line of this file: their moves and messages show on that line.
        var external = new Dictionary<(int Number, int CallLine), int>();
        var externalEnds = new Dictionary<int, int>(); // the M99 after each one
        int? ExternalStart(int number, int callLine)
        {
            if (external.TryGetValue((number, callLine), out int known))
                return known;
            string? name = state.ProgramNames.GetValueOrDefault(number);
            if ((name is null ? _options.SubprogramSource?.Invoke(number) : _options.NamedSubprogramSource?.Invoke(name)) is not { } source)
                return null;
            int start = blocks.Count;
            var found = new List<Diagnostic>();
            blocks.Add(Lexer.Lex("", callLine, found)); // stands for the O line
            int? programStart = null;
            string[] texts = SplitLines(source.Text);
            if (verticalHead)
                PhilipsVerticalHead.Rewrite(texts);
            foreach (string text in texts)
            {
                var block = Lex(spaces ? CloseNumbers(text, null, state, d => found.Add(d with { Line = callLine })) : text, callLine, found);
                NumberName(block, state, found);
                var first = block.Words.FirstOrDefault(w => w.Letter != 'N');
                if (first.Letter == 'O' && programStart is null && (int)Math.Round(first.Value) == number)
                    programStart = blocks.Count;
                blocks.Add(block);
            }
            blocks.Add(Lexer.Lex("M99", callLine, found)); // a file that just ends returns
            foreach (var d in found)
                state.Diagnostics.Add(d with { Text = $"In {source.Name}: {d.Text}" });
            state.InfoOnce($"subfile-{number}", callLine, _dialect.PhilipsCycles
                ? (LocalText)$"Program N{number} read from {source.Name}."
                : name is not null ? (LocalText)$"Subprogram <{name}> read from {source.Name}."
                : $"Subprogram O{number} read from {source.Name}.");
            int entry = programStart ?? start;
            external[(number, callLine)] = entry;
            externalEnds[entry] = blocks.Count - 1;
            return entry;
        }
        int ExternalEnd(int entry) => externalEnds[entry];

        // Runs the main program; M98 / G65 jump into a subprogram, M99 comes back. A G65 call
        // carries its arguments as the new local variables.
        state.Blocks = blocks;
        var calls = new Stack<(int ReturnLine, int StartLine, int Remaining, MacroArguments? Args, bool IsProgram)>();
        bool callsSequence = state.IsWire && !_dialect.FanucWire; // Fanuc calls O programs, on a wire machine too
        int pc = callsSequence ? 0 : MainProgramStart(blocks.Take(mainEnd).ToArray(), programs);
        var philips = _dialect.PhilipsCycles ? new PhilipsFlow(blocks, mainEnd) : null;
        if (philips is not null)
            pc = philips.Main.Start;
        // The lines of other Klartext programs are shown on the line that called them, or on the first that names them.
        bool IsProgram(int at) => programsUsed?.IsStart(at) == true;
        bool IsTooDeep(int at) => _dialect.HeidenhainCycles ? calls.Count(c => c.IsProgram == IsProgram(at)) >= HeidenhainDepth : calls.Count >= MaxSubprogramDepth;
        int? selectedProgram = null; // %:PGM: / SEL PGM
        int foreignMoves = 0, foreignMessages = 0;
        void ShowOnOwnLines(int? callLine)
        {
            if (programsUsed is not { Programs.Count: > 0 })
                return;
            int Own(int line) => line < ownLines ? line : callLine ?? programsUsed.Programs[programsUsed.At(line)].UsedBy;
            for (foreignMoves = Math.Min(foreignMoves, state.Moves.Count); foreignMoves < state.Moves.Count; foreignMoves++)
                state.Moves[foreignMoves] = state.Moves[foreignMoves] with { Line = Own(state.Moves[foreignMoves].Line) };
            for (; foreignMessages < state.Diagnostics.Count; foreignMessages++)
            {
                var d = state.Diagnostics[foreignMessages];
                if (d.Line >= ownLines)
                    state.Diagnostics[foreignMessages] = d with { Line = Own(d.Line), Text = $"In {programsUsed.Programs[programsUsed.At(d.Line)].FileName}: {d.Text}" };
            }
            for (int i = state.ToolChanges.Count - 1; i >= 0 && state.ToolChanges[i].Line >= ownLines; i--)
                state.ToolChanges[i] = state.ToolChanges[i] with { Line = Own(state.ToolChanges[i].Line) };
        }

        // Heidenhain SL cycles: runs the next subprogram of the contour; when all are read the cycle's own moves follow.
        void RunContour(ContourCycle cycle)
        {
            while (NextSubcontour(state) is int label)
            {
                if (_heidenhain?.Labels.TryGetValue(label, out int at) != true || IsTooDeep(at))
                {
                    state.Error(cycle.Line, $"The contour's subprogram LBL {label} is not in this program; nothing is machined.");
                    cycle.Failed = true;
                    break;
                }
                calls.Push((cycle.ReturnTo, at + 1, 1, null, IsProgram(at)));
                state.EnterSubprogram(null);
                cycle.Depth = calls.Count;
                pc = at + 1;
                return;
            }
            MillContour(state);
            pc = cycle.ReturnTo;
            if (NextPatternPoint(state, cycle.Failed))
            {
                state.ContourCycle!.ReturnTo = cycle.ReturnTo;
                RunContour(state.ContourCycle);
            }
        }

        // What goes round in the main program (M99 P, DO without WHILE) ends only when something changes: how it stood when each block ran last.
        var stood = new Dictionary<int, (long Asked, long Changes, Vec3 Place)>();
        bool goesRound = blocks.Any(b => b.Statement is WhileStatement { Condition: null } || (b.Words.Exists(w => w.Letter == 'M' && Math.Round(w.Value) == 99) && b.Words.Exists(w => w.Letter == 'P')));
        (long Asked, long Changes, Vec3 Place) StandsNow() => (state.Asked, state.Changes, state.Transform.Apply(state.Position) + state.Shift);
        bool IsEndless(int backTo) => stood.TryGetValue(backTo, out var then) && StandsNow() is var now && (then.Asked == now.Asked || (then.Changes == now.Changes && then.Place == now.Place));

        long executed = 0;
        int mainStart = pc;
        var ran = new bool[mainEnd];
        var sectionRepeats = new Dictionary<int, int>(); // Heidenhain L n,r: repeats left per calling block
        while (runs && pc < blocks.Count && !state.Ended && (calls.Count > 0 || pc < mainEnd || philips is not null))
        {
            cancel.ThrowIfCancellationRequested();
            if (philips is not null)
            {
                if (philips.Settle(pc) is not int next)
                    break;
                pc = next;
            }
            int line = blocks[pc].Line;
            state.CurrentLine = line;
            if (pc < ran.Length)
                ran[pc] = true;
            state.MeetWays(pc);
            if (++executed > MaxExecutedBlocks)
            {
                state.Error(line, $"More than {MaxExecutedBlocks:N0} blocks executed: the simulation stops here (endless loop?).");
                break;
            }
            if (goesRound)
                stood[pc] = StandsNow();

            if (state.Pocket is { Depth: > 0 } && (blocks[pc].Statement is not null || blocks[pc].HasExpressions))
                state.WarnOnce("g150-macro", line, "G150: a macro variable in the outline of the pocket, which Haas does not allow. The pocket is drawn with its value; the control may stop.");
            if (blocks[pc].Statement is { } statement && !blocks[pc].Unsupported)
            {
                if (blocks[pc].HasSkip)
                {
                    if (state.BlockSkip)
                    {
                        pc++;
                        continue;
                    }
                    SayBlockSkip(line, state);
                }
                int? after = RunStatement(statement, blocks, pc, mainEnd, external.Values, state);
                if (after is null)
                    break;
                if (statement is EndStatement { Id: var loop } && blocks[after.Value].Statement is WhileStatement { Condition: null } && IsEndless(after.Value))
                {
                    state.WarnOnce($"endless-{after}", line, $"DO{loop} without WHILE, and nothing in the loop leaves it: the machine goes round without an end; the simulation stops here.");
                    break;
                }
                pc = after.Value;
                continue;
            }

            state.Call = null;
            state.CallArgs = null;
            state.Return = false;
            state.CallLocal = false;
            state.ReturnSequence = null;
            state.CallAlternative = null;
            state.LabelCall = null;
            state.LabelEnd = false;
            state.PhilipsJump = null;
            state.Declared = null;
            Execute(blocks[pc], state);
            if (state.LabelEnd && calls.Count > 0 && !calls.Peek().IsProgram)
                state.Return = true; // G98 L0 ends a label subprogram; in a program's own flow it is passed
            if (programsUsed?.Selected.TryGetValue(line, out int? selected) == true)
                selectedProgram = selected;
            if (programsUsed?.CallsSelected.Contains(line) == true)
            {
                if (selectedProgram is int chosenProgram)
                    state.LabelCall = (chosenProgram, 0);
                else
                    state.Error(line, "The selected program is called, but none is selected before it (or it is not there): the call is left out.");
            }
            if (programsUsed is not null && pc >= mainEnd)
            {
                if (state.Ended && calls.Any(c => c.IsProgram))
                {
                    state.Ended = false;
                    state.WarnOnce($"hh-m30-{line}", line, "M2 / M30 in a called program: the control does not allow it; the program that called it goes on here.");
                    while (!calls.Peek().IsProgram)
                    {
                        calls.Pop();
                        state.LeaveSubprogram(false);
                    }
                    state.Return = true;
                }
                state.Return |= programsUsed.IsEnd(line) && calls.Count > 0;
            }

            if (state.Lathe?.Figure is { } figure)
            {
                if (figure.EndPc < 0)
                {
                    figure.Depth = calls.Count;
                    pc = StartFigure(figure, blocks, pc, mainEnd, external.Values, state);
                    continue;
                }
                bool last = pc == figure.EndPc && calls.Count == figure.Depth;
                bool calling = state.Call is not null && MayCallInFigure(figure, last, blocks[pc], state);
                if (last)
                {
                    FinishFigure(figure, state);
                    pc = figure.ResumePc;
                    continue;
                }
                if (!calling && !(state.Return && calls.Count > figure.Depth))
                {
                    pc++;
                    continue;
                }
            }

            if (philips is not null)
            {
                bool back = state.Return;
                if (state.Ended && philips.InCalledProgram)
                {
                    state.Ended = false; // the M30 of a program called with G23
                    back = true;
                }
                if (back && philips.Leave() is int returnTo)
                    pc = returnTo;
                else if (state.PhilipsJump is { } jump)
                    pc = philips.Go(jump, pc, number => ExternalStart(number, line) is int from ? (from, ExternalEnd(from)) : null, message => state.Error(line, message));
                else
                    pc++;
                continue;
            }

            if (state.ContourCycle is { Depth: 0 } contour)
            {
                contour.ReturnTo = pc + 1;
                RunContour(contour);
                continue;
            }

            if (state.Declared is { } declared)
            {
                // DECLARE CONTOUR: its subprogram runs now, with the Q parameters as they are.
                if (_heidenhain?.Labels.TryGetValue(declared.Label, out int at) != true || IsTooDeep(at))
                {
                    state.Error(line, "DECLARE CONTOUR: the contour's subprogram is not in this program, or programs are nested too deep.");
                    pc++;
                    continue;
                }
                calls.Push((pc + 1, at + 1, 1, null, IsProgram(at)));
                state.EnterSubprogram(null);
                StartDeclaration(declared, calls.Count, state);
                pc = at + 1;
                continue;
            }

            if (state.LabelCall is { } labelCall)
            {
                // Heidenhain: a label above is a section to repeat; one further on, a subprogram.
                if (_heidenhain?.Labels.TryGetValue(labelCall.Label, out int at) != true)
                {
                    string label = programsUsed?.LabelNames.GetValueOrDefault(labelCall.Label) ?? labelCall.Label.ToString(CultureInfo.InvariantCulture);
                    state.Error(line, $"L{label}: there is no label G98 L{label} in this program; the call is skipped.");
                    pc++;
                }
                else if (at < pc && labelCall.Repeats > 0)
                {
                    int left = sectionRepeats.TryGetValue(pc, out int l) ? l : labelCall.Repeats;
                    if (left > 0)
                    {
                        sectionRepeats[pc] = left - 1;
                        pc = at + 1;
                    }
                    else
                    {
                        sectionRepeats.Remove(pc);
                        pc++;
                    }
                }
                else if (IsTooDeep(at))
                {
                    state.Error(line, IsProgram(at) ? (LocalText)$"Programs that call each other more than {HeidenhainDepth} deep: the control stops; the call is skipped."
                        : $"Subprograms nested more than {HeidenhainDepth} deep: the control stops; the call is skipped.");
                    pc++;
                }
                else
                {
                    if (IsProgram(at) && line < ownLines)
                        ShowOnOwnLines(null); // what came before keeps its lines
                    calls.Push((pc + 1, at + 1, 1, null, IsProgram(at)));
                    state.EnterSubprogram(null);
                    pc = at + 1;
                }
            }
            else if (state.Call is { } request)
            {
                var (number, repeats) = request;
                int? start;
                if (callsSequence)
                {
                    start = sequence.TryGetValue(number, out int seq) ? seq : null;
                }
                else if (state.CallLocal)
                {
                    start = FindSequence(blocks, pc, mainEnd, external.Values, number);
                    if (start is null && state.Pocket is { Depth: 0 })
                        start = programs.TryGetValue(number, out int outside) ? outside : ExternalStart(number, line);
                }
                else
                {
                    start = programs.TryGetValue(number, out int here) ? here : ExternalStart(number, line);
                    if (start is null && state.CallAlternative is { } alternative)
                    {
                        (number, repeats) = alternative;
                        start = programs.TryGetValue(number, out int other) ? other : ExternalStart(number, line);
                    }
                }
                if (start is null)
                {
                    state.Error(line, state.Pocket is { Depth: 0 }
                        ? (LocalText)$"G150 P{number}: there is neither N{number} in this program nor O{number} in this file or next to it: the control stops (alarm 314). The pocket is left out."
                        : state.ProgramNames.TryGetValue(number, out string? called)
                        ? (LocalText)$"Subprogram <{called}> is neither in this file nor in a file next to it ({called}.nc…); the call is skipped."
                        : state.CallLocal
                        ? (LocalText)$"M97 P{number}: there is no N{number} in this program; the call is skipped."
                        : $"Subprogram O{number} is neither in this file nor in a file next to it (O{number:0000}.nc, {number}.nc…); the call is skipped.");
                    pc++;
                }
                else if (calls.Count >= MaxSubprogramDepth)
                {
                    state.Error(line, $"Subprograms nested more than {MaxSubprogramDepth} deep (Fanuc alarm PS0077); the call is skipped.");
                    pc++;
                }
                else if (repeats <= 0)
                {
                    pc++;
                }
                else
                {
                    // From the line with its number on: there can be words beside it.
                    var args = state.CallArgs;
                    calls.Push((pc + 1, start.Value, repeats, args, false));
                    state.EnterSubprogram(args);
                    pc = start.Value;
                    if (state.Pocket is { Depth: 0 } pocket)
                        (pocket.Depth, pocket.FirstMove) = (calls.Count, state.Moves.Count);
                }
                if (state.Pocket is { Depth: 0 })
                    state.Pocket = null; // no outline: the call could not be made
            }
            else if (state.Return)
            {
                if (calls.Count == 0 && state.ReturnSequence is int goOn)
                {
                    // M99 P in the main program: on from its block N (Fanuc B-64604EN/01, 13.3).
                    if (FindSequence(blocks, pc, mainEnd, external.Values, goOn) is not int target)
                    {
                        state.Error(line, $"M99 P{goOn} in the main program: there is no N{goOn} in it. The simulation stops here.");
                        break;
                    }
                    if (target <= pc && IsEndless(target))
                    {
                        state.InfoOnce("m99-main", line, $"M99 P{goOn} in the main program: the machine would go on from N{goOn} again and again; the simulation stops here.");
                        break;
                    }
                    pc = target;
                    continue;
                }
                if (calls.Count == 0)
                {
                    state.InfoOnce("m99-main", line, "M99 in the main program: the machine would start the program again; the simulation stops here.");
                    break;
                }
                var call = calls.Pop();
                // Haas sets the arguments for the first repetition only: #1–#33 go on with what the one before left in them (mill NGC 2025, p. 273).
                bool keepsLocals = _dialect.HaasRules == true && call.Remaining > 1;
                state.LeaveSubprogram(call.Args is not null && !keepsLocals);
                if (call.Remaining > 1)
                {
                    calls.Push(call with { Remaining = call.Remaining - 1 });
                    state.EnterSubprogram(keepsLocals ? null : call.Args);
                    pc = call.StartLine;
                }
                else if (state.ContourCycle is { } declaring && declaring.DeclarationDepth == calls.Count + 1)
                {
                    ReadDeclaration(state);
                    pc = call.ReturnLine;
                }
                else if (state.ContourCycle is { } sub && sub.Depth == calls.Count + 1)
                {
                    ReadSubcontour(state);
                    if (sub.Failed)
                    {
                        MillContour(state);
                        NextPatternPoint(state, failed: true);
                        pc = sub.ReturnTo;
                    }
                    else
                    {
                        RunContour(sub);
                    }
                }
                else if (state.Pocket is { } outline && outline.Depth == calls.Count + 1)
                {
                    MillPocket(state);
                    pc = call.ReturnLine;
                }
                else if (state.ReturnSequence is int back)
                {
                    // M99 P…: to the block N… of the calling program instead of the next block.
                    int? to = FindSequence(blocks, call.ReturnLine - 1, mainEnd, external.Values, back);
                    if (to is null)
                        state.Error(line, $"M99 P{back}: there is no N{back} in the calling program; it returns to the next block.");
                    pc = to ?? call.ReturnLine;
                }
                else
                {
                    pc = call.ReturnLine;
                    if (call.IsProgram && pc is > 0 && pc <= ownLines)
                        ShowOnOwnLines(pc - 1);
                }
            }
            else
            {
                pc++;
            }
        }

        if (state.Pocket is { Depth: > 0 } open)
        {
            state.Error(open.Line, "G150: the outline's subprogram does not come back with M99; the pocket is left out.");
            RemoveMoves(open.FirstMove, state);
        }

        if (state.ContourCycle is { Depth: Unclosed, DeclarationDepth: 0 })
            DrawFormula(state);
        if (state.ContourCycle is { } unread)
        {
            state.Error(unread.Line, "SL cycle: a contour subprogram does not come back (LBL 0 / G98 L0 is missing); nothing is machined.");
            RemoveMoves(unread.FirstMove, state);
        }

        if (state.Lathe?.Figure is { } unfinished)
        {
            state.Error(unfinished.Line, $"{FormatG(unfinished.Code)}: the program ends before the block N{unfinished.To} of the figure; the cycle is left out.");
            RemoveMoves(unfinished.FirstMove, state);
        }

        FinishGeometry(state); // Philips: the program ends without G63
        SayCentres(state);
        foreignMoves = 0;
        ShowOnOwnLines(null);

        // A subprogram run several times reports the same problem once.
        var seen = new HashSet<Diagnostic>();
        state.Diagnostics.RemoveAll(d => !seen.Add(d));

        if (_notRun is null && klartext is null
            && (_dialect.LinuxCnc ? state.LinuxCnc!.NotRun : LinesOfOthers(asWritten, blocks, ran, mainStart)) is { Count: > 0 } others)
        {
            _notRun = others;
            try
            {
                if (state.IsWire || FirstUnitsAreInch(OnlyRun(asWritten), _dialect.UnitsG70G71 ? UnitsCodeG7 : UnitsCode) != inch)
                    return Interpret(program);
            }
            finally
            {
                _notRun = null;
            }
        }

        if (IsSecondMirrored(state))
        {
            _secondMirrored = true;
            try
            {
                return Interpret(program);
            }
            finally
            {
                _secondMirrored = false;
            }
        }

        if (_reached is null && ReachedOutsideHome(state) is { } reached)
        {
            _reached = reached;
            try
            {
                return Interpret(program);
            }
            finally
            {
                _reached = null;
            }
        }

        if (state.Corners.Count > 0 && _dialect.Turning)
            CutTurningCorners(state);
        else if (state.Corners.Count > 0)
            CutCorners(state);

        // Into G54's coordinates; the start of each move is where the previous one ended, so a
        // change of coordinate system does not open a gap.
        for (int i = 0; i < state.Moves.Count; i++)
        {
            var shift = state.MoveShifts[i];
            if (shift == Vec3.Zero && (i == 0 || state.MoveShifts[i - 1] == Vec3.Zero))
                continue;
            var m = state.Moves[i];
            state.Moves[i] = m with
            {
                Start = m.Start + shift,
                End = m.End + shift,
                Center = m.IsArc ? m.Center + shift : m.Center,
                Turn = m.Turn is { Wrap: { } wrap } ? m.Turn with { Wrap = wrap with { Y = wrap.Y + shift.Y } } : m.Turn,
                Other = m.Other is { } o ? o with { Start = o.Start + shift, End = o.End + shift, Center = o.Center + shift } : null,
            };
        }

        cancel.ThrowIfCancellationRequested();
        // Fanuc and Haas check every offset move's direction (Fanuc §6.7.6: PS0041 also without real overcutting).
        var compensating = state.IsWire ? CompensatingControl.Other : _dialect.HeidenhainCycles ? CompensatingControl.Heidenhain
            : _dialect.PhilipsCycles ? CompensatingControl.Philips : _dialect.LinuxCnc ? CompensatingControl.LinuxCnc : CompensatingControl.Fanuc;
        var tips = new Dictionary<int, int>();
        bool?[] stands = [];
        if (_dialect.Turning)
        {
            stands = DrivenPath.Find(state.Moves, t => _options.Tools.GetValueOrDefault(t) ?? state.Tools.GetValueOrDefault(t), state.Diagnostics);
            AssumeDriven(state, stands);
        }
        int TipFor(Move move)
        {
            if (stands[move.ProgramIndex] is not null)
                return 0; // a driven tool is programmed at its centre
            if ((move.Turning?.Tip ?? ToolTip(move.Tool, state)) is int said)
                return said;
            if (!tips.TryGetValue(move.Tool, out int guessed))
            {
                tips[move.Tool] = guessed = (TurningPath.SideOf(state.Moves.Where(m => m.Tool == move.Tool)) + (state.Lathe?.FigureSides.GetValueOrDefault(move.Tool) ?? default)).Tip;
                state.Info(move.Line, $"The tip direction of T{move.Tool:00} is not given: {guessed} is assumed, from the side of the path the part is on. Write another in a comment, such as (CUTSIGHT T{move.Tool} R0.8 TIP3).");
            }
            return guessed;
        }
        var toolCentre = _dialect.Turning
            ? TurningPath.Compensate(state.Moves, state.Diagnostics, _options.OutsideCorners == OutsideCorners.Straight, TipFor)
            : CutterCompensator.Apply(state.Moves, state.Diagnostics, _options.OutsideCorners == OutsideCorners.Straight && !_dialect.LinuxCnc, compensating, narrowPlaces: !state.IsWire);
        if (state.Moves.Exists(m => m.Tilt is not null))
        {
            static Move Placed(Move m) => m.Tilt is { } tilt ? tilt.Place(m) : m;
            toolCentre = toolCentre.Select(Placed).ToList();
            for (int i = 0; i < state.Moves.Count; i++)
                state.Moves[i] = Placed(state.Moves[i]);
        }
        cancel.ThrowIfCancellationRequested();
        bool compensated = !ReferenceEquals(toolCentre, state.Moves);
        if (_dialect.Turning)
            toolCentre = PlaceDriven(toolCentre, state, stands);
        var workPlaces = state.WorkPlaces;
        if (state.Lathe?.Second is { } twoSpindles)
        {
            var zeros = SecondZeros(state);
            toolCentre = PlaceSecond(toolCentre, state, zeros);
            var programmed = PlaceSecond(state.Moves, state, zeros);
            for (int i = 0; i < programmed.Count; i++)
                state.Moves[i] = programmed[i];
            workPlaces = workPlaces.Where(w => !zeros.ContainsKey(w.Key)).Concat(zeros.Where(z => z.Key != 54).Select(z => KeyValuePair.Create(z.Key, new Vec3(0, 0, z.Value)))).ToDictionary();
        }
        CheckMapping(state);
        toolCentre = PlaceRotary(toolCentre, state);
        toolCentre = PlaceAxes(toolCentre, state);
        var machine = state.IsWire ? _options.WireEdmMachine : _dialect.Turning ? _options.TurningMachine : _options.MillingMachine;
        double rapid = machine?.Rapid ?? _options.RapidFeedRate;
        var rapidSpeeds = new Vec3(rapid, rapid, machine?.RapidZ ?? rapid);
        var rapids = state.IsWire ? RapidShape.Straight : RapidPath.Of(_dialect, machine);
        if (rapids == RapidShape.EachAxis && rapid > 0)
            toolCentre = BendRapids(toolCentre, state, machine!, rapidSpeeds);
        var taperPath = state.Wire is { TableToProgram: double tpz, TableToNext: double tnz }
            ? WireFourAxis.OtherPath(state.Moves, toolCentre, tpz, tnz, state.Diagnostics) : null;
        var tools = new Dictionary<int, ToolDefinition>(state.Tools);
        if (state.Wire is null)
        {
            foreach (var (number, tool) in _options.Tools.Where(t => !_dialect.Turning || !_options.CamTools.Contains(t.Key)))
                tools[number] = settings?.Tools.ContainsKey(number) == true || !state.Tools.TryGetValue(number, out var said) ? tool
                    : _options.CamTools.Contains(number) ? FromCam(tool, said, state) : _options.SetTools.Contains(number) ? tool : FromTable(tool, said, state);
        }
        if (_dialect.Turning)
            TurningPath.Complete(tools, state.Moves, tips, state.Diagnostics);
        if (state.Wire is not null && state.WireOffsetsOnMachine)
        {
            // Charmilles, Fanuc: one wire for the whole program, its offset the same for every D the program does not set.
            double gap = double.IsFinite(_options.WireGap) && _options.WireGap >= 0 ? _options.WireGap : 0;
            foreach (int t in state.Moves.Select(m => m.Tool).Distinct())
            {
                tools[t] = new ToolDefinition(t, ToolShape.Wire, state.CharmillesWireDiameter, 0, 0, 0,
                    string.Format(CultureInfo.InvariantCulture, _dialect.FanucWire ? "D{1} wire Ø{0:0.###}" : "Wire Ø{0:0.###}", state.CharmillesWireDiameter, t))
                {
                    WireGap = gap,
                    WireOffset = state.RegisterOverrides.TryGetValue(t, out double set) ? set : state.CharmillesOffset,
                };
            }
        }
        else if (state.Wire is { } wire)
        {
            // H locates the centre path. Only use it to estimate kerf when no wire size was supplied.
            bool knownDiameter = _options.WireDiameter is double d && double.IsFinite(d) && d > 0;
            double gap = knownDiameter && double.IsFinite(_options.WireGap) && _options.WireGap >= 0 ? _options.WireGap : 0;
            if (!knownDiameter && state.Moves.Count > 0)
                state.Info(0, "Wire diameter not set. Kerf is estimated from H. Set wire diameter and radial gap in Tools.");
            foreach (int h in state.Moves.Select(m => m.Tool).Distinct())
            {
                var reg = wire.Offsets.GetValueOrDefault(h);
                double diameter = knownDiameter ? _options.WireDiameter!.Value : Math.Max(2 * Math.Abs(reg.Value), 1e-3);
                tools[h] = new ToolDefinition(h, ToolShape.Wire, diameter, 0, 0, 0,
                    reg.Comment is { Length: > 0 } note ? $"H{h:000} {note}" : $"H{h:000}")
                {
                    WireGap = gap,
                    WireOffset = wire.Offsets.ContainsKey(h) ? reg.Value : null,
                };
            }
        }
        if (state.Fanuc && state.Wire is not null && state.RegisterOverrides.Count > 0)
            state.Wire = state.Wire with { Offsets = state.RegisterOverrides.ToDictionary(r => r.Key, r => new WireOffset(r.Key, r.Value, null)) };
        IReadOnlyList<SpindleStage> stages = [];
        if (state.Lathe?.Second is { Stages.Count: > 0 } moved)
        {
            stages = StagesOf(moved, state, toolCentre, tools);
            (toolCentre, var own) = (Slid(toolCentre, stages), Slid(state.Moves, stages, toolCentre));
            for (int i = 0; i < own.Count; i++)
                state.Moves[i] = own[i];
        }
        if (settings is not null)
            state.Diagnostics.AddRange(settings.FindPartBefore(_given.PartSource, onMill: !state.IsWire && !_dialect.Turning).ToList());
        var toolpath = Finished();
        if (state.IsWire)
        {
            var feeds = state.EstimateWireTime(toolpath);
            if (feeds.Count > 0)
            {
                toolCentre = toolCentre.Select(m => feeds.TryGetValue(m.ProgramIndex, out double feed) ? m with { Feed = feed } : m).ToList();
                for (int i = 0; i < state.Moves.Count; i++)
                {
                    if (feeds.TryGetValue(i, out double feed))
                        state.Moves[i] = state.Moves[i] with { Feed = feed };
                }
                toolpath = Finished();
            }
            SayOtherPlanes(toolpath, state);
            // Passes on the wrong side and the like are shown at once; the rest of the notes come with Analyze.
            state.Diagnostics.AddRange(Wire.WirePasses.Find(toolpath).SelectMany(s => s.Notes).Where(n => n.Severity == DiagnosticSeverity.Warning));
            state.Diagnostics.AddRange(Wire.WireLean.Check(toolpath).ToList());
        }
        if (Machines.MachineCheck.Find(toolpath) is { } fit)
            state.Diagnostics.AddRange(fit.Messages);

        Toolpath Finished() => new(toolCentre, state.Diagnostics, ownLines, rapid, state.Moves, tools, state.ToolChanges, state.Wire, state.Dwells, taperPath)
        {
            InchUnits = inch,
            Blank = state.Blank,
            Settings = settings,
            SaidTools = state.Wire is null && !_dialect.Turning ? state.Tools : new Dictionary<int, ToolDefinition>(),
            WirePlanes = state.WirePlanes,
            WireMachine = _options.WireMachine.Or(state.IsWire ? _options.WireEdmMachine?.Guides ?? new() : new()),
            Machine = machine,
            RapidFeedRate = rapid,
            Rapids = rapids,
            RapidSpeeds = rapidSpeeds,
            HasCompensation = compensated,
            WorkOffsetsKnown = state.WorkOffsetsKnown,
            WorkZero = state.WorkZero,
            WorkPlaces = workPlaces,
            Stages = stages,
            SecondHome = SecondHomeOf(toolCentre, state),
            HomeHeight = state.SafeZ,
            Dialect = _dialect,
            ArcCentresAbsolute = _dialect.ArcCentersAbsolute || (_centresCanBeChosen && _options.ArcCentresAbsolute == true),
            SpacedNumberLine = state.SpacedNumberLine,
            Modes = state.Modes.Count == state.Moves.Count ? state.Modes : [],
        };
        state.DescribeBlank(settings?.Stock is not null ? "The stock of the CUTSIGHT comment is used instead."
            : Machining.StockBox.Fitted(toolpath) is not null
                ? "It is far larger than what the program cuts, so the automatic stock goes around the cuts; Setup can show the whole blank."
            : Machining.StockBox.FromProgram(toolpath) is not null ? "The automatic stock takes it over."
            : "The program does not cut into it: the automatic stock goes around the cuts instead.");
        return toolpath;
    }

    /// <summary>
    /// A tool from the folder of the CAM program, beside what the program itself says of it. The folder has no shape, only sizes: a drill
    /// stays a drill.
    /// </summary>
    private static ToolDefinition FromCam(ToolDefinition tool, ToolDefinition said, State state)
    {
        if (said.Description is not "assumed" && Math.Abs(said.Diameter - tool.Diameter) > 0.01)
            state.WarnOnce($"cam-tool-{tool.Number}", 0, $"T{tool.Number} is Ø{said.Diameter:0.###} mm in the program and Ø{tool.Diameter:0.###} mm in the folder that CAM wrote beside it; the one of the folder is used.");
        return said.Shape == ToolShape.Drill && tool.CornerRadius == 0 ? tool with { Shape = said.Shape, PointAngle = said.PointAngle } : tool;
    }

    /// <summary>A tool that both the program and the tool table have: the one of the program, completed from the table.</summary>
    private static ToolDefinition FromTable(ToolDefinition table, ToolDefinition said, State state)
    {
        if (!said.IsLike(table) && state.Moves.FirstOrDefault(m => m.Tool == said.Number) is { } first)
        {
            LocalText where = state.Settings?.TemplateTools.ContainsKey(said.Number) == true ? $"template \"{state.Settings.Template}\"" : (LocalText)"tool table";
            state.InfoOnce($"table-tool-{said.Number}", first.Line, said.Shape == table.Shape && Math.Abs(said.Diameter - table.Diameter) <= 0.01
                ? (LocalText)$"T{said.Number} has another shape in the program than in the {where}; the one of the program is used."
                : said.Shape == table.Shape
                ? (LocalText)$"T{said.Number} is Ø{said.Diameter:0.###} mm in the program and Ø{table.Diameter:0.###} mm in the {where}; the one of the program is used."
                : (LocalText)$"T{said.Number} is {said.ShapeName} Ø{said.Diameter:0.###} mm in the program and {table.ShapeName} Ø{table.Diameter:0.###} mm in the {where}; the one of the program is used.");
        }
        return said.With(table);
    }

    /// <summary>The rapids as the axes of the machine run them, each at its own speed, and what is assumed for that.</summary>
    private static IReadOnlyList<Move> BendRapids(IReadOnlyList<Move> moves, State state, Machines.MachineProfile machine, Vec3 speeds)
    {
        var bent = RapidPath.Bend(moves, speeds);
        if (machine.Rapid is null || machine.RapidZ is null)
        {
            // Without Z in it, only the speed of X and Y matters.
            var assumed = bent.FirstOrDefault(m => m.RapidSpeed > 0 && (machine.Rapid is null || Math.Abs(state.Moves[m.ProgramIndex].End.Z - state.Moves[m.ProgramIndex].Start.Z) > 1e-6));
            if (assumed is not null)
            {
                state.Info(assumed.Line, machine.Lathe
                    ? $"The rapids are drawn as {machine.Name} runs them, each axis at its own speed. The rapids of X and Z are not both set in Machines: {(machine.Rapid is null ? (LocalText)"the same speed is assumed for both" : "Z is assumed to be as fast as X")}."
                    : machine.Rapid is null
                    ? (LocalText)$"The rapids are drawn as {machine.Name} runs them, each axis at its own speed. How fast is not set in Machines: the same speed is assumed for X, Y and Z."
                    : (LocalText)$"The rapids are drawn as {machine.Name} runs them, each axis at its own speed. The rapid of Z is not set in Machines: it is assumed to be that of X and Y.");
            }
        }
        if (moves.FirstOrDefault(m => m.IsRapid && m.Frame is not null && m.Rotary is null && m.Axes is null) is { } tilted)
            state.Info(tilted.Line, $"In a tilted working plane straight rapids are assumed: how the axes of {machine.Name} run there is not known.");
        return bent;
    }

    /// <summary>
    /// Where to start: the top, unless the file begins with subprograms (O… ending in M99), in
    /// which case the first program that does not end in M99 is the main one.
    /// </summary>
    private static int MainProgramStart(Block[] blocks, Dictionary<int, int> programs)
    {
        var starts = programs.Values.Order().ToList();
        if (starts.Count == 0)
            return 0;
        if (blocks.Take(starts[0]).Any(b => b.Words.Any(w => w.Letter is not ('O' or 'N'))))
            return 0; // code before the first O number: that is the main program

        for (int i = 0; i < starts.Count; i++)
        {
            int end = i + 1 < starts.Count ? starts[i + 1] : blocks.Length;
            bool endsInM99 = false;
            for (int line = starts[i]; line < end; line++)
            {
                var m = blocks[line].Words.Where(w => w.Letter == 'M').Select(w => (int)Math.Round(w.Value)).ToList();
                if (m.Contains(2) || m.Contains(30))
                {
                    endsInM99 = false;
                    break;
                }
                if (m.Contains(99))
                {
                    endsInM99 = true;
                    if (!blocks[line].Words.Exists(w => w.Letter == 'P'))
                        break; // with P it can be a jump in the main program, whose end is further on
                }
            }
            if (!endsInM99)
                return starts[i];
        }
        return 0;
    }

    private static void SayBlockSkip(int line, State s) =>
        s.InfoOnce("block-skip", line, "Blocks with '/' are read as with the block skip switch off: they are run. With the switch on the machine leaves them out.");

    /// <summary>
    /// Programs with names (Fanuc B-64484EN/05, 12.2) get a number of their own, so that they are called as those with O are. A name O123 is the
    /// program O123.
    /// </summary>
    private void NumberName(Block block, State s, ICollection<Diagnostic> found)
    {
        if (block.ProgramName is not { } name || block.Unsupported)
            return;
        bool begins = block.Words.TrueForAll(w => w.Letter == 'N'), calls = block.Words.Exists(w => w.Expression is null && ((w.Letter == 'M' && w.Value is 98 or 198) || (w.Letter == 'G' && w.Value is 65 or 66)));
        if (_dialect.HaasRules == true || _dialect.HeidenhainCycles || _dialect.PhilipsCycles || _dialect.CharmillesWire || !(begins || calls))
        {
            found.Add(new Diagnostic(block.Line, DiagnosticSeverity.Error, $"The name <{name}>: programs have names, and M98 and G65 call them so, on Fanuc controls only. It is left out."));
            return;
        }
        if (name.Any(c => c is '-' or '+'))
            s.InfoOnce("program-name", block.Line, $"The name <{name}> has other characters than letters, digits, _ and .: check that the control takes them.");
        if (!(name.Length is > 1 and < 10 && name[0] is 'O' or 'o' && int.TryParse(name[1..], NumberStyles.None, CultureInfo.InvariantCulture, out int number)))
        {
            number = s.ProgramNames.FirstOrDefault(p => p.Value == name).Key;
            if (number == 0)
                s.ProgramNames[number = -1_000_000 - s.ProgramNames.Count] = name; // no O number is so
        }
        block.Words.Add(new Word(begins ? 'O' : 'P', number, false, 0));
    }

    private static readonly Regex FeedModeCode = new(@"(?<![A-Z])G\s*0*9[4589](?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex UnitsCode = new(@"G0*2([01])(?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool FirstUnitsAreInch(string[] lines, Regex unitsCode)
    {
        foreach (string line in lines)
        {
            // Code only: leave out (comments) and what follows ';'.
            int semicolon = line.IndexOf(';');
            string code = Regex.Replace(semicolon >= 0 ? line[..semicolon] : line, @"\([^)]*\)?", " ");
            var m = unitsCode.Match(code);
            if (m.Success)
                return m.Groups[1].Value == "0";
        }
        return false;
    }

    private static string[] SplitLines(string text) => text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);

    private void Execute(Block block, State s)
    {
        s.BeginStates(block);
        SpindleComment(block.Line, s);
        ExecuteCodes(block, s);
        s.NoteStates();
        WatchHeightAfterChange(block, s);
    }

    /// <summary>
    /// A feed move after a tool change, with no Z since: it is drawn up at the change height, where it cuts nothing.
    /// The machine may stand lower, so that is said.
    /// </summary>
    private static void WatchHeightAfterChange(Block block, State s)
    {
        if (s.Lathe is not null || s.NoZSinceChange is not int first || s.ContourCycle is not null || s.Pocket is not null)
            return; // a turret stays where it is; the lines of a contour that a cycle reads are not moves
        if (block.Words.Any(w => w.Letter == 'Z') || s.Tilt is not null)
        {
            s.NoZSinceChange = null;
            return;
        }
        for (; first < s.Moves.Count; first++)
        {
            var move = s.Moves[first];
            bool level = Math.Abs(move.End.Z - move.Start.Z) < 1e-9;
            if (level && move.IsRapid)
                continue;
            if (level)
                s.Warning(move.Line, "A feed move after the tool change with no Z before it: it is drawn up at the height of the change, where it cuts nothing. On the machine the tool may stand lower. Give Z after the tool change.");
            s.NoZSinceChange = null;
            return;
        }
        s.NoZSinceChange = first;
    }

    private void ExecuteCodes(Block block, State s)
    {
        if (_heidenhain is { } setup)
        {
            // G220 / G221 run when all their Q lines are read: at the next block that says something else.
            if (s.HhPattern is var (pattern, patternLine) && (block.IsProgramDelimiter || block.Words.Any(w => w.Letter != 'N')))
            {
                s.HhPattern = null;
                HeidenhainPattern(pattern, patternLine, s);
            }
            // Q parameters of the line (also on lines that are only parameters, like a cycle's Q lines).
            if (block.Words.Any(w => w.Letter == 'G' && w.Expression is null && w.Value is (>= 200 and < 300 and not (220 or 221)) or (>= 120 and < 130)))
                s.HhCycleGiven.Clear();
            if (setup.Undefined.TryGetValue(block.Line, out int none) && !(block.BlockDelete && s.BlockSkip))
                s.Undefine(none);
            if (setup.ParametersByLine.TryGetValue(block.Line, out var found))
            {
                foreach (var (q, value) in found)
                    s.Q[q] = value;
                s.HhCycleGiven.UnionWith(found.Keys);
            }
            if (setup.ParameterReferences.TryGetValue(block.Line, out var references))
            {
                foreach (var (q, (source, negative)) in references)
                    s.Q[q] = (negative ? -1 : 1) * s.QValueOf(source);
                s.HhCycleGiven.UnionWith(references.Keys);
            }
            if (setup.Contours.TryGetValue(block.Line, out var contour))
                s.Contour = contour;
            if (setup.NotSimulated.TryGetValue(block.Line, out LocalText? why))
                s.WarnOnce($"hh-not-{block.Line}", block.Line, why);
            if (setup.Planes.TryGetValue(block.Line, out var plane) && !(block.BlockDelete && s.BlockSkip))
                TiltPlane(plane, block.Line, s);
            if (setup.Klartext is { } klartext && !(block.BlockDelete && s.BlockSkip))
                KlartextLine(klartext, block.Line, s);
        }
        if (block.IsProgramDelimiter || block.Unsupported)
            return;
        if (block.BlockDelete && s.BlockSkip)
            return; // Sodick G11: the blocks with "/" are skipped
        bool hasSkip = block.HasSkip;
        if (block.SkipFrom is not null && s.BlockSkip)
            block = block.WithSkip();
        if (s.Wire is { } header)
            WireHeaderLine(header, block.Line, s); // FLAG7D, TP and TN: the reader has taken them out of the line
        if (block.Words.All(w => w.Letter == 'N') && block.Parameters is null)
        {
            // A comment line, perhaps numbered (N3 (T1 D:12.0 …)).
            if (block.Comment is not null && s.Lathe is not null)
                TurningComment(block.Comment, block.Line, s);
            else if (block.Comment is not null)
                ReadToolComment(block.Comment, block.Line, s);
            return;
        }

        int line = block.Line;
        if (_dialect.PhilipsCycles && PhilipsParametersAndPoints(block, line, s))
            return;
        var gCodes = new List<int>();
        var mCodes = new List<int>();
        var words = new Dictionary<char, Word>();

        IEnumerable<Word> blockWords = block.Words;
        if (block.HasExpressions)
        {
            // Macro values: worked out now; a vacant variable leaves its address out, as on the control.
            var resolved = new List<Word>(block.Words.Count);
            bool undefinedMove = false;
            s.UncertainWords.Clear();
            try
            {
                foreach (var w in block.Words)
                {
                    if (w.Expression is null)
                        resolved.Add(w);
                    else if (s.EvalMarked(w.Expression) is var found && s.UndefinedRead)
                    {
                        undefinedMove |= w.Letter is not ('F' or 'S' or 'T');
                    }
                    else if (found is double v)
                    {
                        var value = new Word(w.Letter, v, true, w.Column);
                        resolved.Add(value);
                        if (s.UncertainRead)
                            s.UncertainWords.Add(value);
                    }
                }
            }
            catch (MacroException ex)
            {
                s.Error(line, $"Macro: {ex.Reason()}");
                return;
            }
            if (undefinedMove)
            {
                // TNC 640 ISO programming 34059x-09, p. 258: a positioning block that depends on an undefined Q is not run.
                s.WarnOnce($"q-no-move-{line}", line, "This move takes a Q parameter that the program has made undefined (SET UNDEFINED): the control does not make it, so it is left out.");
                resolved.RemoveAll(w => w.Letter is not ('G' or 'M' or 'N' or 'F' or 'S' or 'T'));
            }
            blockWords = resolved;
        }

        // G65 / G66: I, J and K may be there again and again, as #4–#6, #7–#9 … (argument specification II).
        bool sets = !_dialect.HeidenhainCycles && !_dialect.PhilipsCycles && !_dialect.LinuxCnc
            && blockWords.Any(w => w.Letter == 'G' && Math.Round(w.Value * 10) is 650 or 660);
        if (block.HasExpressions && block.Words.Any(w => w.Letter == 'M'))
            s.Asked++; // where it goes can depend on a variable
        s.RepeatedArguments = null;

        foreach (var w in blockWords)
        {
            switch (w.Letter)
            {
                case 'G':
                    gCodes.Add((int)Math.Round(w.Value * 10));
                    break;
                case 'M':
                    mCodes.Add((int)Math.Round(w.Value));
                    break;
                default:
                    if (!words.TryAdd(w.Letter, w))
                    {
                        if (sets && w.Letter is 'I' or 'J' or 'K')
                        {
                            s.RepeatedArguments = [.. blockWords];
                            break;
                        }
                        s.Error(line, $"Address {PhilipsWords.Name(w.Letter)} appears more than once.");
                        words[w.Letter] = w;
                    }
                    break;
            }
        }

        if (hasSkip)
            SayBlockSkip(line, s);
        if (CheckCodes(gCodes, mCodes, words, line, s))
            return;
        SameCodes(gCodes, mCodes, s);
        if (s.Lathe is not null)
        {
            TurningCodes(block, gCodes, mCodes, words, line, s);
            return;
        }
        if (words.ContainsKey(Lexer.CommaA))
            s.WarnOnce("comma-angle", line, "',A' (the angle of a line) is simulated for a lathe only; it is left out.");
        if (!s.IsWire && !gCodes.Exists(g => g is 650 or 660)) // there M is a number for the macro
            s.StartSpindle(mCodes);
        bool otherFaceMoves = false;
        if (s.IsWire)
            WireModes(gCodes, line, s);
        if (s.IsWire && _dialect.CharmillesWire)
            otherFaceMoves = CharmillesCodes(gCodes, mCodes, words, line, s);
        else if (s.IsWire && _dialect.FanucWire)
        {
            if (words.TryGetValue('S', out var condition))
                s.Condition = Wire.WireRates.Name('S', condition.Value);
            otherFaceMoves = FanucWireCodes(gCodes, mCodes, words, line, s);
        }
        else if (s.IsWire)
            WireCodes(gCodes, mCodes, words, line, s);
        otherFaceMoves |= s.IsWire && OtherFaceWords(block.Second, words, line, s);
        if (block.Second is not null && !otherFaceMoves)
        {
            s.Warning(line, "The part after ':' is for the other face of the part, with G141 / G142 and TP and TN in the program; it is left out here.");
        }
        if (_dialect.UnitsG70G71)
        {
            if (gCodes.Remove(700)) s.Inch = true;
            if (gCodes.Remove(710)) s.Inch = false;
        }
        bool heidenhainSkip = _dialect.HeidenhainCycles && HeidenhainCodes(gCodes, mCodes, words, line, s);
        // The control's own moves, run after the block's settings.
        bool ownSkip = false;
        var ownMoves = _dialect.PhilipsCycles ? PhilipsCodes(gCodes, words, line, s, out ownSkip)
            : _dialect.LinuxCnc ? LinuxCncCodes(gCodes, mCodes, words, line, s, out ownSkip) : null;
        bool movesXY = words.ContainsKey('X') || words.ContainsKey('Y');
        if (!s.IsWire && !_dialect.HeidenhainCycles && !_dialect.PhilipsCycles && !_dialect.LinuxCnc && gCodes.Remove(770))
            gCodes.Add(870); // Haas G77: back boring, as Fanuc G87

        if (!_dialect.LinuxCnc)
            CheckModalConflicts(gCodes, line, s);

        bool skipMotion = heidenhainSkip || ownSkip; // a code whose X / Y / Z are not a plain move
        int boltPattern = 0;
        int longer = 0; // G45–G48
        int circularPocket = 0;
        bool engraving = _dialect.HaasRules != false && FanucOrHaas(s) && gCodes.Contains(470); // its D is the smoothness, not an offset
        bool generalPocket = false;

        if (s.Axes is { } fiveAxes)
            AxesCodes(gCodes, mCodes, line, s, fiveAxes);

        bool offsetBefore = s.Compensation != CutterCompensation.Off;
        // Order of execution follows Fanuc: settings first, then motion, then program end.
        foreach (int g in gCodes)
        {
            switch (g)
            {
                case 200 or 210:
                {
                    // Fanuc B-64604EN §8.2: G20 / G21 in a block of their own (G17–G19, G90, G91 may
                    // join them), before the coordinate system is set; never switched during a program.
                    bool inch = g == 200;
                    CheckUnitChange(inch, line, s);
                    if (!_dialect.FanucWire && (words.Keys.Any(k => k is 'X' or 'Y' or 'Z' or 'A' or 'B' or 'C' or 'I' or 'J' or 'K' or 'R')
                        || gCodes.Any(o => o is not (200 or 210 or 170 or 180 or 190 or 900 or 910))))
                        s.WarnOnce("units-block", line, "G20 / G21 belong in a block of their own (only G17–G19, G90, G91 may join them): with moves or other codes in it the machine may behave unexpectedly.");
                    s.Inch = inch;
                    break;
                }
                case 170 or 180 or 190:
                {
                    var plane = g == 170 ? Plane.XY : g == 180 ? Plane.ZX : Plane.YZ;
                    if (plane != s.Plane)
                        (s.PolarOrigin, s.PolarRadius, s.PolarAngle) = (Vec3.Zero, 0, 0); // G16: a new plane starts at 0
                    if (plane != s.Plane && Math.Abs(s.RotationDegrees % 360) > 1e-12 && !s.IsWire)
                        s.Warning(line, "The plane changes while coordinate rotation (G68) is on: the control does not allow it. Choose the plane before G68.");
                    if (plane != s.Plane && offsetBefore && s.Compensation == CutterCompensation.Off && FanucOrHaas(s))
                        s.Warning(line, "The plane changes in the block that ends the cutter compensation (G40): how the control takes the offset off then is not known. It is drawn with the next move. Give G40 with a move in the old plane first.");
                    if (plane != s.Plane && s.Compensation != CutterCompensation.Off)
                        s.Warning(line, _dialect.LinuxCnc ? "The plane changes while cutter compensation (G41 / G42) is on: LinuxCNC stops with an error. Cancel it with G40 first."
                            : "The plane changes while cutter compensation (G41 / G42) is on: the control stops with an alarm (Fanuc PS0037). Cancel it with G40 first.");
                    s.Plane = plane;
                    break;
                }
                case 900: s.Absolute = true; break;
                case 910: s.Absolute = false; break;
                case 901: s.ArcCenterAbsolute = true; break;
                case 911 when _dialect.HaasRules == false && _options.ArcCentresAbsolute == true: break; // on Fanuc it is a check, not the centres
                case 911: s.ArcCenterAbsolute = false; break;
                case 400:
                    s.Compensation = CutterCompensation.Off;
                    s.PhilipsCancelLine = _dialect.PhilipsCycles ? line : null;
                    break;
                case 410:
                case 420:
                    s.Compensation = g == 410 ? CutterCompensation.Left : CutterCompensation.Right;
                    if (_dialect.HaasRules == true && s.Plane != Plane.XY && !s.IsWire)
                        s.WarnOnce("haas-comp-plane", line, "Haas: cutter compensation (G41 / G42) works in the XY plane (G17) only; in G18 / G19 the control stops with an alarm. The path is still drawn with compensation in this plane.");
                    break;
                case 430 or 440 when !s.IsWire:
                    s.LengthOn = true;
                    s.InfoOnce("length-offset", line, "G43 / G44: the path shows the tool tip. The right length is assumed in the H register: the values in the control are not known here.");
                    break;
                case 490 when !s.IsWire:
                    s.LengthOn = false;
                    break;
                case 930 or 940 or 950:
                    // LinuxCNC forgets the F of before at each G94 and G95, also where the same one holds already (2.9.4, convert_feed_mode).
                    // An F in this block is read after it.
                    if (_dialect.LinuxCnc && g != 930)
                        (s.Feed, s.LinuxCnc!.FeedForgotten) = (0, s.Feed > 0 || s.LinuxCnc.FeedForgotten);
                    s.FeedMode = s.IsWire ? FeedPerMinute : g;
                    break;
                case 0 or 10 or 20 or 30:
                    s.Motion = g;
                    s.Threading = false;
                    s.EndCycle();
                    break;
                case 330 when FanucOrHaas(s):
                    s.Motion = MotionLinear;
                    s.Threading = true; // F is the lead
                    s.EndCycle();
                    break;
                case 470 when engraving:
                    break;
                case 450 or 460 or 470 or 480 when _dialect.HaasRules == false || (g != 470 && FanucOrHaas(s)):
                    longer = g;
                    break;
                case 960 or 970 when FanucOrHaas(s):
                    s.SurfaceSpeedOn = g == 960;
                    if (g == 960)
                        s.WarnOnce("g96-mill", line, "G96 (constant cutting speed) on a mill: S is in m/min, and the spindle speed is not worked out from it. The path is the same; the last S in rpm is kept for the time.");
                    break;
                case 700 or 710 when _dialect.HaasRules == false && FanucOrHaas(s):
                    if ("IJL".Any(words.ContainsKey))
                    {
                        s.Error(line, $"{FormatG(g)} with I, J or L is a bolt hole pattern on Haas; on Fanuc it chooses {(g == 700 ? (LocalText)"inches" : "millimetres")}. The block is left out.");
                        skipMotion = true;
                        break;
                    }
                    s.Inch = g == 700;
                    break;
                case 800: s.EndCycle(); break;
                case 980: (s.ReturnToInitial, s.ReturnLevelGiven) = (true, true); break;
                case 990: (s.ReturnToInitial, s.ReturnLevelGiven) = (false, true); break;
                case 540 when words.TryGetValue('P', out var p54) && !OtherCodeTakesP(gCodes, mCodes, s):
                    if (_dialect.HaasRules == true)
                        s.WarnOnce("g54-p", line, "P in a block with G54 has no meaning on Haas, where G154 P chooses the additional work offsets: it is left out.");
                    SelectWork(_dialect.HaasRules == true ? 54 : 1000 + (int)Math.Round(p54.Value), line, s); // Fanuc: G54 Pn = G54.1 Pn
                    break;
                case 540 or 550 or 560 or 570 or 580 or 590:
                    SelectWork(g / 10, line, s);
                    break;
                case 541 or 1540:
                    // G54.1 Pn (Haas G154 Pn): the additional work offsets.
                    SelectWork(words.TryGetValue('P', out var ep) ? 1000 + (int)Math.Round(ep.Value) : 1001, line, s);
                    break;
                case >= 1100 and <= 1290 when g % 10 == 0 && !s.IsWire:
                    SelectWork(1000 + g / 10 - 109, line, s); // Haas G110–G129 = G154 P1–P20
                    break;
                case 120 or 130 when !s.IsWire && !_dialect.PhilipsCycles:
                    circularPocket = g;
                    break;
                case 1500 when !s.IsWire && !_dialect.PhilipsCycles && !_dialect.HeidenhainCycles:
                    generalPocket = true;
                    break;
                case 120 or 130 or 1500 or 470 when !s.IsWire:
                    s.WarnOnce($"haas-{g}", line, $"{FormatG(g)} ({(g == 470 ? (LocalText)"engraving" : "pocket")}) is not simulated yet: its moves are left out.");
                    skipMotion = true;
                    break;
                case 700 or 710 or 720 when !s.IsWire && !_dialect.UnitsG70G71:
                    boltPattern = g;
                    break;
                case 150:
                    s.Polar = false;
                    break;
                case 160:
                    s.Polar = true;
                    (s.PolarOrigin, s.PolarRadius, s.PolarAngle) = (Vec3.Zero, 0, 0);
                    if (s.Plane != Plane.XY)
                        s.WarnOnce("g16-plane", line, "Polar coordinates (G16) are simulated in the G17 (XY) plane only.");
                    break;
                case 690 or 2690:
                    s.Untilt(line);
                    if (s.Axes is { } flat)
                        flat.HasPlane = false;
                    if (g == 2690)
                        break;
                    s.RotationDegrees = 0;
                    s.UpdateTransform();
                    break;
                case 500:
                    s.ScaleFactors = new Vec3(1, 1, 1);
                    s.UpdateTransform();
                    break;
                case 680 or 510 or 511 or 501 or 1010 or 1000:
                    break; // with their X / Y / Z words, below
                case 620 or 630:
                    s.WarnOnce($"g{g}", line, $"{FormatG(g)} is not simulated yet.");
                    break;
                case 600 when !s.IsWire && !_dialect.HeidenhainCycles && !_dialect.PhilipsCycles:
                    // Uni-directional positioning, this block only: the axes go past the point and
                    // come back to it from the positive side (Haas Setting 35); the end point is the same.
                    s.InfoOnce("g60", line, "G60 (uni-directional positioning): the move ends at the programmed point; going past it and back (Haas Setting 35) is not drawn.");
                    break;
                default:
                    if (CannedCycles.Contains(g))
                    {
                        if (s.Cycle == 0)
                            s.CycleInitialZ = s.Position.Z; // the initial level: where Z is when the cycle starts
                        s.Cycle = g;
                        if (g == 880)
                            s.WarnOnce($"cycle{g}", line, $"{FormatG(g)} is shown as a plain feed down and rapid return.");
                        if (g == 870)
                            s.WarnOnce("cycle870", line, "G87 (back boring): the oriented spindle shift (Q) is not shown.");
                        if (g == 760)
                            s.WarnOnce("cycle760", line, "G76: the oriented spindle shift (Q) is not shown.");
                    }
                    else if (!AcceptedCodes.Contains(g))
                    {
                        s.WarnOnce($"unknown-g{g}", line, $"Unknown G-code {FormatG(g)}.");
                    }
                    break;
            }
        }

        // G65 / G66: every address is an argument of the macro (also F, D, T, M), nothing else.
        if (gCodes.Contains(650) || gCodes.Contains(660))
        {
            if (mCodes.Count > 0 && !words.ContainsKey('M'))
                words['M'] = new Word('M', mCodes[0], false, 0);
            if (gCodes.Contains(650))
            {
                MacroCall(words, line, s, _numbersWithoutPointAreIncrements);
                return;
            }
            SetModalMacro(words, line, s);
            return;
        }

        if (words.TryGetValue('F', out var f))
            s.Feed = _dialect.HeidenhainCycles && s.FeedMode != FeedPerRevolution ? HeidenhainFeed(f.Value, s) : s.Inch && s.FeedMode != InverseTimeFeed ? f.Value * 25.4 : f.Value;
        if (words.TryGetValue('S', out var sw) && !s.SurfaceSpeedOn)
            s.Spindle = sw.Value;
        if (words.TryGetValue('T', out var t) && !s.IsWire) // on a wire machine T84, T91… are machine functions
            s.PendingTool = (int)Math.Round(t.Value);
        if (words.TryGetValue('D', out var d) && !gCodes.Contains(100) && !engraving)
            s.ActiveD = (int)Math.Round(d.Value);
        if (words.TryGetValue('H', out var lengthWord) && !gCodes.Contains(100))
            s.LengthRegister = (int)Math.Round(lengthWord.Value);
        if (s.IsWire && words.TryGetValue('H', out var hw))
        {
            // The wire offset register; each one is a pass (1st cut, 2nd cut…).
            s.ActiveD = (int)Math.Round(hw.Value);
            s.Tool = s.ActiveD.Value;
        }
        int movesBefore = s.Moves.Count;

        // A tool's diameter is usually written on its T / M6 line or in a comment right after it.
        int? commentTool = words.ContainsKey('T') ? s.PendingTool : mCodes.Contains(6) || (_dialect.PhilipsCycles && mCodes.Exists(m => m is 66 or 67)) ? s.PendingTool : null;
        if (commentTool is int ct)
        {
            if (block.Comment is null || !ReadDiameter(block.Comment, ct, s))
                s.ToolCommentWindow = (ct, line + 2);
        }

        bool turnsTable = false;
        foreach (char axis in "ABCUVW")
        {
            if (!words.TryGetValue(axis, out var aw))
                continue;
            // On a wire machine U / V shift the upper guide (G74 has taken them): at 0 the wire stands upright, as drawn.
            if (s.IsWire && axis is 'U' or 'V')
            {
                if (aw.Expression is null && Math.Abs(aw.Value) < 1e-12)
                    continue;
                s.WarnOnce($"axis{axis}", line, $"{axis} (upper guide shift) is simulated with G74 only (4-axis cutting, with TP and TN in the program): the wire is drawn upright.");
                continue;
            }
            if (axis is 'A' or 'B' or 'C' && s.Axes is { } rotaryAxes)
            {
                turnsTable |= AxisWord(axis, aw, gCodes, line, s, rotaryAxes);
                continue;
            }
            if (axis is 'A' or 'B' or 'C' && s.HasTilted)
                continue; // the rotary axes go where the tilted plane needs them
            if (axis == 'A' && HasRotary(s))
            {
                turnsTable = RotaryWord(aw, gCodes, line, s);
                continue;
            }
            s.WarnOnce($"axis{axis}", line, $"Axis {axis} is not simulated yet.");
        }
        if (s.Axes is { } mill)
            turnsTable = TurnAxes(words, gCodes, turnsTable, line, s, mill);

        if (_dialect.PhilipsCycles && (mCodes.Contains(66) || mCodes.Contains(67)))
        {
            // Manual 7.4.5: a tool changed by hand, or another edge of the same one (M67): both where the tool stands, without a way to the change position.
            if (mCodes.Contains(66))
            {
                s.Turn = SpindleTurn.Stopped;
                s.StartSpindle(mCodes);
            }
            s.Tool = s.PendingTool;
            s.ToolChanges.Add(new ToolChange(line, s.Tool, s.Moves.Count));
        }
        if (mCodes.Contains(6) && !s.IsWire) // on a wire machine M06 is no tool change
        {
            // The tool change macro takes the head up to its tool change height first (Fanuc,
            // Haas): a following X / Y move without Z does not go through the part.
            if (s.HeadHomeAtStart)
            {
                if (_dialect.HaasRules != true && FanucOrHaas(s) && s.Moves.Count > 0 && s.IsUnderHome)
                    s.InfoOnce("m6-down", line, "M06 without going home in Z first (G28 Z or G53 Z): the head is shown going up by itself, as the tool change program of most machines does it. That program is the builder's; without it the arm changes the tool where the head stands.");
                GoHomeZ(line, s);
            }
            if (s.Tool != s.PendingTool)
            {
                s.Turn = SpindleTurn.Stopped; // the same tool again, for a new speed, is no change
                s.StartSpindle(mCodes);
            }
            s.Tool = s.PendingTool;
            s.ToolChanges.Add(new ToolChange(line, s.Tool, s.Moves.Count));
            if (s.HeadHomeAtStart)
                s.NoZSinceChange = s.Moves.Count;
        }
        // LinuxCNC: G43 without H, or with H0, takes the length of the tool in the spindle, and keeps it when the tool changes.
        if (_dialect.LinuxCnc && gCodes.Contains(430) && !(words.TryGetValue('H', out var ownLength) && ownLength.Value != 0))
            s.LengthRegister = s.Tool;

        // Philips: G41 / G42 after a G43 / G44 approach compensates from the approach on (the
        // approach goes to the programmed point again: the compensation puts the tool beside it).
        if (_dialect.PhilipsCycles && (gCodes.Contains(410) || gCodes.Contains(420))
            && s.PhilipsApproach is int approach && approach == s.Moves.Count - 1)
        {
            if (s.PhilipsApproachTarget is { } target)
            {
                s.Moves[^1] = s.Moves[^1] with { End = target.Shown };
                s.Position = target.Programmed;
            }
            s.CompensateLastMove(line);
            s.PhilipsApproach = null;
            s.PhilipsApproachTarget = null;
        }
        else if (_dialect.PhilipsCycles && s.PhilipsApproach is not null
            && (words.ContainsKey('X') || words.ContainsKey('Y') || words.ContainsKey('Z') || gCodes.Contains(400)))
        {
            s.PhilipsApproach = null; // no compensation after it: the approach stays where it stopped
            s.PhilipsApproachTarget = null;
        }

        // A centre alone describes a full revolution, including in a modal series of arcs.
        // On Heidenhain ISO an I/J-only block can instead define the pole for later use.
        bool centreOnly = s.Motion is MotionCw or MotionCcw && s.Cycle == 0
            && (!_dialect.HeidenhainCycles || gCodes.Contains(MotionCw) || gCodes.Contains(MotionCcw))
            && (s.Plane switch
            {
                Plane.XY => words.ContainsKey('I') || words.ContainsKey('J'),
                Plane.ZX => words.ContainsKey('K') || words.ContainsKey('I'),
                _ => words.ContainsKey('J') || words.ContainsKey('K'),
            });
        bool hasAxes = !skipMotion && (centreOnly || otherFaceMoves || turnsTable || words.ContainsKey('X') || words.ContainsKey('Y') || words.ContainsKey('Z'));
        bool cycleBlock = s.Cycle != 0 && (hasAxes || words.ContainsKey('R'));

        // Non-modal codes that use X/Y/Z for something other than a move.
        if (gCodes.Contains(100))
            SetOffset(words, line, s);

        if (gCodes.Contains(40))
        {
            // Haas-style P with a point is seconds, integer P is milliseconds. X is seconds.
            // Fanuc: P is always milliseconds, and a point on it is an alarm.
            if (words.TryGetValue('P', out var dwell) && dwell.HasDecimalPoint && _dialect.HaasRules == false)
                s.Error(line, "G04 P with a decimal point: P is in milliseconds without a point on Fanuc; the control stops (PS0007 ILLEGAL USE OF DECIMAL POINT).");
            else if (words.TryGetValue('P', out dwell))
                s.Dwell(dwell.HasDecimalPoint ? dwell.Value : dwell.Value / 1000, line);
            else if (words.TryGetValue('X', out var seconds))
                s.Dwell(_numbersWithoutPointAreIncrements && !seconds.HasDecimalPoint && !s.IsWire
                    ? seconds.Value * 0.001 // standard notation: X1000 is 1 s
                    : seconds.Value, line);
            else
                s.Warning(line, "G04 without P or X: dwell time not known.");
        }

        if (TransformCodes(gCodes, words, line, s))
        {
            hasAxes = cycleBlock = false;
        }
        else if (gCodes.Contains(100) || gCodes.Contains(40) || gCodes.Contains(670))
        {
            if (gCodes.Contains(670))
                s.ModalMacro = null;
            hasAxes = cycleBlock = false;
        }
        else if (boltPattern != 0)
        {
            var offset = LeaveOffset(boltPattern, line, s);
            BoltPattern(boltPattern, words, line, s);
            s.Compensation = offset;
            hasAxes = cycleBlock = false;
        }
        else if (engraving)
        {
            Engrave(block.Comment, words, w => Length(w, s), line, s);
            hasAxes = cycleBlock = false;
        }
        else if (circularPocket != 0)
        {
            CircularPocket(circularPocket, words, line, s);
            hasAxes = cycleBlock = false;
        }
        else if (generalPocket)
        {
            GeneralPocket(words, line, s);
            hasAxes = cycleBlock = false;
        }
        else if (gCodes.Contains(920))
        {
            // G92: the current position gets the given coordinates.
            var p = s.Position;
            var given = new Vec3(
                words.TryGetValue('X', out var gx) ? Length(gx, s) : p.X,
                words.TryGetValue('Y', out var gy) ? Length(gy, s) : p.Y,
                words.TryGetValue('Z', out var gz) ? Length(gz, s) : p.Z);
            // The machine stays where it is. The wire's mirror and rotation go about this point from now on.
            var shown = s.Transform.Apply(p) + s.Shift;
            s.G92Point = given;
            s.UpdateTransform(rebase: false);
            s.G92Shift += shown - s.Transform.Apply(given) - s.Shift;
            if (FanucOrHaas(s) && s.LocalShift != Vec3.Zero)
            {
                // A G92 ends the G52 of the axes it names (Fanuc B-64604EN §7.3), on Haas of all of them (with Setting 33 FANUC or HAAS).
                // The position keeps the coordinates G92 gives it, so the shift moves into G92's.
                bool all = _dialect.HaasRules == true;
                var (x, y, z) = s.LocalShift;
                var ended = new Vec3(all || words.ContainsKey('X') ? x : 0, all || words.ContainsKey('Y') ? y : 0, all || words.ContainsKey('Z') ? z : 0);
                s.G92Shift += ended;
                s.LocalShift -= ended;
                if (all)
                    s.InfoOnce("haas-g92-g52", line, "G92 sets the G52 shift to zero (Haas).");
                else if (ended != Vec3.Zero)
                    s.InfoOnce("g92-g52", line, "G92 ends the G52 shift of the axes that it names.");
            }
            s.UpdateShift();
            s.Position = given;
            hasAxes = cycleBlock = false;
        }
        else if (gCodes.Contains(921))
        {
            s.G92Shift = Vec3.Zero;
            if (s.Rotary is { } table)
                table.G92Shift = 0;
            s.Axes?.Shifted.Clear();
            s.UpdateShift();
            hasAxes = cycleBlock = false;
        }
        else if (gCodes.Contains(520))
        {
            // G52: a local shift of the coordinate system, always absolute; G52 X0 Y0 Z0 cancels.
            var l = s.LocalShift;
            s.LocalShift = new Vec3(
                words.TryGetValue('X', out var lx) ? Length(lx, s) : l.X,
                words.TryGetValue('Y', out var ly) ? Length(ly, s) : l.Y,
                words.TryGetValue('Z', out var lz) ? Length(lz, s) : l.Z);
            s.UpdateShift();
            hasAxes = cycleBlock = false;
        }
        else if (gCodes.Contains(530))
        {
            // G53: machine coordinates. The machine's zero is not known here, but Z in machine
            // coordinates is the head going home, up and clear: shown as a rapid to above
            // everything the program does. X / Y are left out.
            if (words.ContainsKey('Z'))
                GoHomeZ(line, s);
            RotaryHome(words, toPlace: true, line, s);
            if (words.ContainsKey('X') || words.ContainsKey('Y'))
                s.InfoOnce("g53-xy", line, "G53 X / Y (machine coordinates): the machine's zero is not known, so the move is left out.");
            hasAxes = cycleBlock = false;
        }
        else if (OneBlockCodes(gCodes, words, hasAxes, line, s))
        {
            hasAxes = cycleBlock = false;
        }
        else if (gCodes.Contains(280) || gCodes.Contains(300))
        {
            // G28 / G30: through the intermediate point, then home. Home in Z is shown as going up
            // clear of the part; home in X / Y is not known.
            if (hasAxes)
            {
                AddLinear(MoveKind.Rapid, Target(words, s), line, s);
                var (via, p) = (s.ReferenceVia ?? s.Position, s.Position);
                s.ReferenceVia = new Vec3(words.ContainsKey('X') ? p.X : via.X, words.ContainsKey('Y') ? p.Y : via.Y, words.ContainsKey('Z') ? p.Z : via.Z);
            }
            else if (!words.ContainsKey('A') && !(s.Axes is not null && (words.ContainsKey('B') || words.ContainsKey('C'))) && FanucOrHaas(s))
            {
                if (_dialect.HaasRules == true)
                {
                    s.InfoOnce("g28-all", line, "G28 without an axis: Haas sends all axes to the machine zero at once. Z is shown going up; the place of X and Y is not known.");
                    GoHomeZ(line, s);
                    foreach (char letter in s.Axes is null ? "A" : "ABC")
                        words[letter] = new Word(letter, 0, true, 0);
                }
                else
                {
                    s.WarnOnce("g28-none", line, "G28 / G30 without an axis: no axis moves on Fanuc; a Haas sends all of them to the machine zero.");
                }
            }
            if (words.ContainsKey('Z'))
                GoHomeZ(line, s);
            RotaryHome(words, toPlace: false, line, s);
            if (words.ContainsKey('X') || words.ContainsKey('Y'))
                s.InfoOnce("g28", line, "Reference point return (G28/G30) in X / Y: the move to the intermediate point is shown; the machine's home position is not known.");
            hasAxes = cycleBlock = false;
        }

        if (_heidenhain is not null && _heidenhain.Retracts.TryGetValue(line, out var back))
        {
            if (hasAxes)
                s.InfoOnce("hh-m140", line, "M140 in a block that also moves: the tool is drawn going back first, then to the point of the block (M140 is effective at the start of the block).");
            if (back.Length is { } length)
                AddLinear(back.AtFeed ? MoveKind.Linear : MoveKind.Rapid, s.Position with { Z = s.Position.Z + length.In(s.QValueOf) * (s.Inch ? 25.4 : 1) }, line, s);
            else
                GoHomeZ(line, s);
        }

        if (hasAxes && s.IsWire)
            PlanOtherFace(words, line, s);
        if (cycleBlock)
        {
            var offset = LeaveOffset(s.Cycle, line, s);
            ExecuteCycle(words, line, s);
            s.Compensation = offset;
        }
        else if (hasAxes && s.Cycle == 0)
        {
            if (s.Motion is MotionRapid or MotionLinear)
                WordsOfAnArc(words, gCodes.Contains(400), line, s);
            switch (s.Motion)
            {
                case MotionRapid:
                {
                    var target = longer != 0 ? LongerOrShorter(longer, Target(words, s), words, line, s) : Target(words, s);
                    if (_dialect.PhilipsCycles && s.Plane == Plane.XY && !s.PhilipsApproachPending)
                    {
                        // Philips positioning logic (manual 5.1.2): towards the part the plane first,
                        // then the tool axis; away from it the tool axis first.
                        var p = s.Position;
                        bool inPlane = Math.Abs(target.X - p.X) > 1e-9 || Math.Abs(target.Y - p.Y) > 1e-9;
                        if (inPlane && Math.Abs(target.Z - p.Z) > 1e-9)
                            AddLinear(MoveKind.Rapid, target.Z < p.Z ? new Vec3(target.X, target.Y, p.Z) : new Vec3(p.X, p.Y, target.Z), line, s);
                    }
                    AddLinear(MoveKind.Rapid, target, line, s);
                    break;
                }
                case MotionLinear:
                    if (!s.IsWire)
                        RequireFeed(line, s);
                    RequireInverseTime(words, line, s);
                    var feedMode = s.FeedMode;
                    if (s.Threading)
                        s.FeedMode = FeedPerRevolution;
                    AddLinear(MoveKind.Linear, longer != 0 ? LongerOrShorter(longer, Target(words, s), words, line, s) : Target(words, s), line, s);
                    s.FeedMode = feedMode;
                    break;
                case MotionCw:
                case MotionCcw:
                    if (longer != 0)
                        s.Warning(line, $"{FormatG(longer)} on an arc is not simulated: the arc is drawn as programmed, without the offset.");
                    if (!s.IsWire)
                        RequireFeed(line, s);
                    RequireInverseTime(words, line, s);
                    AddArc(s.Motion == MotionCw ? MoveKind.ArcClockwise : MoveKind.ArcCounterClockwise, words, line, s);
                    break;
            }
        }

        SettleAxes(s);
        s.KeepPolar();

        // Sodick corner rounding: G01 X… R… rounds the corner at the end of this move.
        if (s.IsWire && s.Moves.Count > movesBefore)
        {
            double corner = s.Motion == MotionLinear && words.TryGetValue('R', out var rounding) ? Math.Max(0, Length(rounding, s)) : 0;
            double otherCorner = OtherFaceCorner(corner, s);
            if (corner > 0 || otherCorner > 0)
            {
                s.Corners[s.Moves.Count - 1] = new CornerCut(corner * CornerScale(s), CornerKind.Round) { OtherSize = otherCorner * CornerScale(s) };
                if (s.Compensation == CutterCompensation.Off && !_dialect.CharmillesWire && !_dialect.FanucWire)
                    s.WarnOnce("wire-round-g41", line, "R (corner round) without G41 or G42 in force: the control needs one of them for R to work, with H000 when there is no offset. The corner is drawn round, on the machine it may stay sharp.");
            }
        }
        s.PlannedFace = null;
        s.OtherWords = null;

        // Klartext APPR / DEP: onto the contour after this move, or off it.
        if (_heidenhain is not null && _heidenhain.LeadsByLine.TryGetValue(line, out var lead))
            AddLead(lead, movesBefore, line, s);

        // Fanuc / Haas ,C and ,R at the end of a cutting block: a chamfer or a round to the next move.
        if (words.ContainsKey(Lexer.CommaC) || words.ContainsKey(Lexer.CommaR))
        {
            bool chamfer = words.TryGetValue(Lexer.CommaC, out var size);
            if (!chamfer)
                size = words[Lexer.CommaR];
            if (s.IsWire || _dialect.HeidenhainCycles || _dialect.PhilipsCycles)
                s.WarnOnce("comma-corner", line, "',C' and ',R' (chamfer and round at the end of a block) are Fanuc and Haas words; they are left out here.");
            else if (s.Moves.Count == movesBefore || s.Cycle != 0 || s.Moves[^1].IsRapid)
                s.Warning(line, $"',{(chamfer ? 'C' : 'R')}' needs a cutting move (G01, G02, G03) in its block; it is left out.");
            else if (size.Value > 0)
                s.Corners[s.Moves.Count - 1] = new CornerCut(Length(size, s) * CornerScale(s), chamfer ? CornerKind.Chamfer : CornerKind.Round);
        }

        if (s.PhilipsApproachPending)
        {
            s.PhilipsApproach = s.Moves.Count > movesBefore ? s.Moves.Count - 1 : null;
            s.PhilipsApproachPending = false;
            if (s.PhilipsApproach is int index)
            {
                // The programmed point: the axes of this block, the others as programmed before
                // (the tool tip stays beside them).
                var before = s.PhilipsProgrammed ?? s.Position;
                var programmed = new Vec3(words.ContainsKey('X') ? s.Position.X : before.X,
                    words.ContainsKey('Y') ? s.Position.Y : before.Y, s.Position.Z);
                PhilipsApproachStop(index, line, s);
                s.PhilipsProgrammed = programmed;
            }
        }
        else if (s.PhilipsCancelPending && s.Moves.Count > movesBefore)
        {
            // After G40 the tool tip goes to the programmed point, also in an axis the block
            // does not program (manual 6.2.1).
            s.PhilipsCancelPending = false;
            if (s.PhilipsProgrammed is Vec3 pp)
            {
                var shift = new Vec3(words.ContainsKey('X') ? 0 : pp.X - s.Position.X,
                    words.ContainsKey('Y') ? 0 : pp.Y - s.Position.Y, 0);
                var last = s.Moves[^1];
                if (!last.IsArc)
                {
                    s.Moves[^1] = last with { End = last.End + shift };
                    s.Position += shift;
                }
            }
            s.PhilipsProgrammed = null;
        }
        ownMoves?.Invoke();
        if (_dialect.HeidenhainCycles && (s.CycleCallNow || (s.ModalCycleCall && movesXY && !skipMotion && s.Motion is MotionRapid or MotionLinear)))
        {
            if (_heidenhain?.Klartext?.PatternCalls.TryGetValue(line, out bool rapid) == true)
                HeidenhainAtPattern(rapid, line, s);
            else if (s.CycleCallAt is { } at)
                HeidenhainAtPosition(at, line, s);
            else
                HeidenhainDrill(line, s);
        }
        s.CycleCallNow = false;
        s.CycleCallAt = null;

        if (_dialect.HaasRules == true && !s.IsWire && s.Compensation != CutterCompensation.Off && mCodes.Any(m => m is 0 or 1 or 2 or 30))
            s.Warning(line, "Haas: a program may not stop or end (M00, M01, M02, M30) with cutter compensation on; the control stops with an alarm. Cancel it with G40 first.");

        foreach (int m in mCodes)
        {
            switch (m)
            {
                case 2 or 30:
                    s.Ended = true;
                    break;
                case 5 or 19:
                    s.Turn = SpindleTurn.Stopped; // after the moves of the block
                    break;
                case 98:
                    s.Call = SubprogramCall(words, line, s);
                    break;
                case 97 when _dialect.HaasRules == false:
                    s.WarnOnce("m97-fanuc", line, "M97 is not a subprogram call on Fanuc (a machine builder's M-code here); left out.");
                    break;
                case 97 when !s.IsWire && !_dialect.HeidenhainCycles && !_dialect.PhilipsCycles:
                    // Haas: a local subprogram, the block N… of this program.
                    if (words.TryGetValue('P', out var lp))
                    {
                        s.Call = ((int)Math.Round(lp.Value), words.TryGetValue('L', out var ll) ? (int)Math.Round(ll.Value) : 1);
                        s.CallLocal = true;
                    }
                    else
                    {
                        s.Error(line, "M97 without a block number (P).");
                    }
                    break;
                case 199 when s.IsWire: // end of a Q routine
                    s.Return = true;
                    break;
                case 99:
                    s.Return = true;
                    if ((!s.IsWire || _dialect.FanucWire) && words.TryGetValue('P', out var rp))
                        s.ReturnSequence = (int)Math.Round(rp.Value); // back to N… of the calling program
                    break;
            }
        }

        if (hasAxes)
            CallModalMacro(s);
    }

    /// <summary>G66 P… L… args: the macro is called after every following block that moves an axis, until G67.</summary>
    private void SetModalMacro(Dictionary<char, Word> words, int line, State s)
    {
        if (!words.TryGetValue('P', out var program))
        {
            s.Error(line, "G66 without a program number (P).");
            return;
        }
        var args = ArgumentsOf(words, line, s, _numbersWithoutPointAreIncrements);
        int repeats = words.TryGetValue('L', out var l) ? (int)Math.Round(l.Value) : 1;
        s.ModalMacro = new ModalMacroCall((int)Math.Round(program.Value), repeats, args, s.MacroDepth);
    }

    /// <summary>After a block that moves an axis, the macro of G66 (not from inside that macro itself).</summary>
    private static void CallModalMacro(State s)
    {
        if (s.ModalMacro is not { } modal || s.Call is not null || s.Return || s.MacroDepth != modal.Depth)
            return;
        s.Call = (modal.Program, modal.Repeats);
        s.CallArgs = modal.Args;
    }

    /// <summary>
    /// A move about a circle centre given with Z (CC X… Z… then CP IPA… or C X… Z…): worked out as the
    /// G02 / G03 of that plane. Angles count from +Z in ZX and from +Y in YZ, as on the control.
    /// </summary>
    private void HeidenhainPlaneArc(List<int> gCodes, Dictionary<char, Word> words, Plane plane, double cu, double cv, Func<char, bool> absolute, State s)
    {
        double unit = s.Inch ? 25.4 : 1;
        bool written = !gCodes.Contains(910) && (gCodes.Contains(900) || s.Absolute); // G90 / G91 of this block count already
        bool arc = gCodes.Contains(20) || gCodes.Contains(30);
        if (s.HhPolar is int polar && (words.ContainsKey('H') || words.ContainsKey('R')))
        {
            var (u, v, w) = PlaneMap.ToUvw(s.Position, plane);
            double radius = Math.Sqrt((u - cu) * (u - cu) + (v - cv) * (v - cv)), angle = Math.Atan2(v - cv, u - cu) * 180 / Math.PI;
            arc = polar is 120 or 130;
            if (!arc && words.TryGetValue('R', out var r))
                radius = absolute('R') ? Length(r, s) : radius + Length(r, s);
            if (words.TryGetValue('H', out var h))
            {
                angle = absolute('H') ? h.Value : angle + h.Value;
                if (arc && !absolute('H') && Math.Abs(h.Value) > 360 + 1e-9 && (h.Value > 0) == (polar == 130))
                    s.HhArcDegrees = Math.Min(Math.Abs(h.Value), 360.0 * MaxHelixTurns);
            }
            var end = PlaneMap.FromUvw(cu + radius * Math.Cos(angle * Math.PI / 180), cv + radius * Math.Sin(angle * Math.PI / 180), w, plane);
            words.Remove('H');
            words.Remove('R');
            Put('X', end.X, s.Position.X);
            Put('Y', end.Y, s.Position.Y);
            Put('Z', end.Z, s.Position.Z);
            gCodes.Add(polar switch { 100 => 0, 110 => 10, 120 => 20, _ => 30 });
        }
        if (!arc || words.ContainsKey('R') || words.ContainsKey('I') || words.ContainsKey('J') || words.ContainsKey('K'))
            return;
        var centre = PlaneMap.FromUvw(cu, cv, 0, plane);
        Put(plane == Plane.ZX ? 'I' : 'J', plane == Plane.ZX ? centre.X : centre.Y, plane == Plane.ZX ? s.Position.X : s.Position.Y);
        Put('K', centre.Z, s.Position.Z);
        s.HhPlaneBack = s.Plane;
        s.Plane = plane;

        // Only what differs is written: an axis that stays where it is may be a third one of the block.
        void Put(char letter, double at, double from)
        {
            if (letter is 'X' or 'Y' or 'Z' && Math.Abs(at - from) < 1e-9 && words.ContainsKey(letter))
                return;
            words[letter] = new Word(letter, (written ? at : at - from) / unit, true, 0);
        }
    }

    /// <summary>
    /// Heidenhain ISO codes, taken out before the Fanuc meaning of the same numbers applies
    /// (G54 datum shift, G28 mirror, G73 rotation, G72 scaling, G04 F dwell, G10–G13 polar
    /// moves about the pole, G79 cycle call, G200… cycle definitions, M99 / M89 to call them, T as
    /// the tool call, G98 / G99 as labels and tool definitions). True when the block's X / Y / Z are not a move.
    /// </summary>
    private bool HeidenhainCodes(List<int> gCodes, List<int> mCodes, Dictionary<char, Word> words, int line, State s)
    {
        bool skip = false;
        s.HhArcDegrees = null;
        s.HhTangentCentre = null;
        bool absolute = gCodes.Contains(910) ? false : gCodes.Contains(900) || s.Absolute;
        double u = s.Inch ? 25.4 : 1;
        // Klartext: single words may be incremental (IX+5 beside Y+10).
        string steps = _heidenhain?.IncrementalByLine.GetValueOrDefault(line) ?? "";
        bool Absolute(char letter) => absolute && !steps.Contains(letter);
        double At(char letter, double current) =>
            words.TryGetValue(letter, out var w) ? (Absolute(letter) ? Length(w, s) : current + Length(w, s)) : current;
        if (steps.Length > 0 && !gCodes.Contains(540))
        {
            foreach (var (axis, at) in new[] { ('X', s.Position.X), ('Y', s.Position.Y), ('Z', s.Position.Z) })
            {
                if (steps.Contains(axis) && words.TryGetValue(axis, out var step))
                    words[axis] = new Word(axis, (at + Length(step, s)) / u, true, 0);
            }
        }

        if (words.Remove('D'))
            s.WarnOnce("hh-d", line, "D… here is an FN function, not a radius offset; this one is not simulated.");

        // The pole / circle centre (CC): I / J on any block, G29 the last position. It stays until a new one.
        if (s.HhPlaneBack is Plane back)
        {
            s.Plane = back;
            s.HhPlaneBack = null;
        }
        if (gCodes.Remove(290))
        {
            s.HhPole = (s.Position.X, s.Position.Y);
            s.HhPlanePole = null;
        }
        else if (words.ContainsKey('K') && (words.ContainsKey('I') || words.ContainsKey('J')) && !gCodes.Contains(20) && !gCodes.Contains(30))
        {
            // CC with Z: the centre of arcs at right angles to XY. Their plane holds for those arcs only.
            var plane = words.ContainsKey('I') ? Plane.ZX : Plane.YZ;
            var centre = new Vec3(At('I', s.Position.X), At('J', s.Position.Y), At('K', s.Position.Z));
            var (pu, pv, _) = PlaneMap.ToUvw(centre, plane);
            s.HhPlanePole = (plane, pu, pv);
            words.Remove('I');
            words.Remove('J');
            words.Remove('K');
        }
        else if (words.ContainsKey('I') || words.ContainsKey('J'))
        {
            var (px, py) = s.HhPole ?? (s.Position.X, s.Position.Y);
            s.HhPole = (At('I', Absolute('I') ? px : s.Position.X), At('J', Absolute('J') ? py : s.Position.Y));
            s.HhPlanePole = null;
        }

        if (gCodes.Remove(540))
        {
            // Datum shift (cycle 7): the given axes, absolute from the preset or added with G91.
            var l = s.HhShift;
            s.HhShift = new Vec3(At('X', l.X), At('Y', l.Y), At('Z', l.Z));
            s.Build(FramePart.Shift, s.HhShift != Vec3.Zero, line);
            skip = true;
        }
        if (gCodes.Remove(530))
        {
            s.WarnOnce("hh-g53", line, "G53 (datum shift from the datum table): the table is not known; left out.");
            skip = true;
        }
        if (gCodes.Remove(800))
        {
            // G80 is cycle 19, the tilted working plane (A, B, C); G80 alone resets it (ISO manual
            // 9/2016, p. 753, 757). There is no Fanuc canned cycle to cancel here.
            double Spatially(char letter) => words.Remove(letter, out var angle) ? angle.Value : 0;
            var (a, b, c) = (Spatially('A'), Spatially('B'), Spatially('C'));
            if (Math.Abs(a) + Math.Abs(b) + Math.Abs(c) > 1e-9)
            {
                MirroredTilt(line, s);
                s.TiltBy(Spatial(a, b, c), line);
            }
            else
                s.Untilt(line);
            // The cycle only works out the angles; the axes are turned with Q120 to Q122 (cycle manual 10/2017, cycle 19).
            if (s.Axes is { } tilting && SquareToPlane(line, s, tilting) is { } square)
                s.SetTiltAngles(square);
            skip = true;
        }
        if (gCodes.Remove(280))
        {
            // Mirror image (cycle 8) about the datum: the given axes; G28 alone cancels.
            s.MirrorX = words.ContainsKey('X');
            s.MirrorY = words.ContainsKey('Y');
            s.MirrorZ = words.ContainsKey('Z');
            s.MirrorAt = Vec3.Zero;
            s.Build(FramePart.Mirror, s.MirrorX || s.MirrorY || s.MirrorZ, line);
            skip = true;
        }
        if (gCodes.Remove(730))
        {
            // Rotation (cycle 10) about the datum by H degrees, in the working plane.
            double h = words.TryGetValue('H', out var hw) ? hw.Value : 0;
            s.RotationCentre = Vec3.Zero;
            s.RotationPlane = s.Plane;
            s.RotationDegrees = Absolute('H') ? h : s.RotationDegrees + h;
            s.Build(FramePart.Turn, Math.Abs(s.RotationDegrees % 360) > 1e-12, line);
            words.Remove('H');
            skip = true;
        }
        if (gCodes.Remove(720))
        {
            // Scaling (cycle 11) about the datum by F.
            double f = words.TryGetValue('F', out var fw) && fw.Value > 0 ? fw.Value : 1;
            s.ScaleCentre = Vec3.Zero;
            s.ScaleFactors = new Vec3(f, f, f);
            s.Build(FramePart.Scale, Math.Abs(f - 1) > 1e-12, line);
            words.Remove('F');
            skip = true;
        }
        if (gCodes.Remove(40))
        {
            if (words.Remove('F', out var dwell))
                s.Dwell(dwell.Value, line);
            else
                s.Warning(line, "G04 without F: dwell time not known.");
            skip = true;
        }
        bool calls = gCodes.Remove(790);
        s.CycleCallNow |= calls;
        if (gCodes.Remove(200) | gCodes.Remove(210))
            s.WarnOnce("hh-g20", line, "G20 / G21 have no units meaning here (G70 / G71 set the units); left out.");
        if (gCodes.Remove(510))
            words.Remove('T'); // G51 T…: the next tool, prepared; no scaling here
        gCodes.Remove(360); // G36: spindle orientation
        gCodes.Remove(380); // G38: program stop
        if (gCodes.Remove(390))
        {
            // A program as a cycle: it runs at the cycle calls. Its label comes from HeidenhainIsoPrograms.
            s.HeidenhainCycle = ProgramCycle;
            s.ModalCycleCall = false;
            s.CycleProgram = words.Remove('L', out var asCycle) ? (int)Math.Round(asCycle.Value) : null;
            skip = true;
        }
        foreach (var (g, what) in new (int, LocalText)[] { (550, "touch probe cycle") })
        {
            if (gCodes.Remove(g))
            {
                s.WarnOnce($"hh-{g}", line, $"{FormatG(g)} ({what}) is not simulated.");
                skip = true;
            }
        }
        if (gCodes.Remove(430) | gCodes.Remove(440))
            s.WarnOnce("hh-g43", line, "G43 / G44 (paraxial radius compensation for G07) are not simulated: the path is shown as programmed.");
        if (mCodes.Remove(136))
            s.FeedMode = FeedPerRevolution;
        if (mCodes.Remove(137))
            s.FeedMode = FeedPerMinute;
        if (mCodes.Remove(103))
            s.InfoOnce("hh-m103", line, "M103 (slower feed down into the part): the path is the same; the feed down is drawn, and its time counted, as programmed.");
        // M97 / M98: how the tool goes round the corner at the end of this block (9/2016 manual, p. 396–397).
        if (mCodes.Remove(97))
            s.HhCorner = (line, CompensationCorner.Meet);
        if (mCodes.Remove(98))
        {
            s.HhCorner = (line, CompensationCorner.Open);
            s.WarnOnce("hh-m98", line, "M98 (open corner): the tool goes on to beside the end of this block and straight from there to the end of the next one, without the offset at its start. The manual shows this only in a picture.");
        }
        if (mCodes.Remove(120))
            s.HhLookAhead = _heidenhain!.LookAheads.GetValueOrDefault(line);

        // G05 / G15: an arc (polar for G15) turning the way the last one did.
        if (s.Motion is MotionCw or MotionCcw)
            s.HhLastArc = s.Motion;
        if (gCodes.Contains(20) || gCodes.Contains(30))
            s.HhLastArc = gCodes.Contains(20) ? MotionCw : MotionCcw;
        if (gCodes.Contains(50) || gCodes.Contains(150))
        {
            bool polarArc = gCodes.Remove(150);
            gCodes.Remove(50);
            if (s.HhLastArc is not int last)
            {
                s.Error(line, $"{(polarArc ? "G15" : "G05")}: an arc without a direction needs an arc before it to take the direction from.");
                return true;
            }
            gCodes.Add(polarArc ? (last == MotionCw ? 120 : 130) : last);
        }
        foreach (int g in new[] { 240, 250, 260, 270 })
        {
            if (gCodes.Remove(g))
            {
                HeidenhainCorner(g, words, line, s);
                skip = true;
            }
        }
        if (gCodes.Remove(70))
            gCodes.Add(10); // paraxial straight line: along one axis

        // G06 / G16: an arc that goes on in the direction of the move before it; modal, as the other path codes.
        if (gCodes.Any(g => g is 0 or 10 or 20 or 30 or 100 or 110 or 120 or 130))
            s.HhTangent = false;
        if (gCodes.Remove(60))
            (s.HhTangent, s.HhPolar) = (true, null);
        if (gCodes.Remove(160))
        {
            s.HhTangent = true;
            gCodes.Add(130); // the end point as for a polar arc; the way round follows below
        }
        // Older cycles with their parameters on the line (P01 …): G83 = cycle 1 pecking,
        // G85 = cycle 17 rigid tapping. They run at the next cycle call from where the tool is.
        foreach (var (g, cycle) in new[] { (830, 1), (850, 17) })
        {
            if (gCodes.Contains(g) && _heidenhain is { } setup && setup.ParametersByLine.TryGetValue(line, out var old)
                && old.ContainsKey(HeidenhainIsoReader.OldCycleParameter(1)))
            {
                gCodes.Remove(g);
                s.HeidenhainCycle = cycle;
                s.ModalCycleCall = false;
                if (cycle == 1)
                    s.InfoOnce($"hh-old-{g}", line, "G83 P01 … (pecking, an older cycle): from where the tool is at the cycle call, P01 set-up clearance above the surface, P02 depth, P03 peck, P05 feed. It feeds again from 0.6 mm above the last depth (over 30 mm deep: a 50th of the depth), as in the manual of the TNC 410; a later control may keep another distance.");
                else
                    s.InfoOnce($"hh-old-{g}", line, "G85 P01 … (rigid tapping, an older cycle): from where the tool is at the cycle call, P01 set-up clearance above the surface, P02 depth, P03 pitch. Read as programs have it; not yet checked against the manual.");
                skip = true;
            }
        }
        foreach (int g in new[] { 560, 570, 580, 590, 740, 750, 760, 770, 780, 830, 840, 850, 860 })
        {
            if (gCodes.Remove(g))
            {
                s.WarnOnce($"hh-old-{g}", line, $"{FormatG(g)} (an older Heidenhain cycle) is not simulated.");
                words.Remove('P');
                skip = true;
            }
        }
        if (mCodes.Remove(91) | mCodes.Remove(92))
            gCodes.Add(530); // machine coordinates: Z as a move home, X / Y left out (as G53)

        // Polar moves about the pole: G10 rapid, G11 feed, G12 / G13 arcs; R radius, H angle. Modal.
        if (gCodes.Contains(0) || gCodes.Contains(10) || gCodes.Contains(20) || gCodes.Contains(30))
            s.HhPolar = null;
        foreach (int g in new[] { 100, 110, 120, 130 })
        {
            if (gCodes.Remove(g))
                s.HhPolar = g;
        }
        if (s.HhPlanePole is (Plane pole, double poleU, double poleV) && !skip)
            HeidenhainPlaneArc(gCodes, words, pole, poleU, poleV, Absolute, s);
        if (s.HhPolar is int polar && !skip && (words.ContainsKey('H') || words.ContainsKey('R')))
        {
            if (s.HhPole is not (double cx, double cy))
            {
                s.Error(line, "Polar move without a pole (I / J or G29 before it).");
                words.Remove('H');
                words.Remove('R');
                return true;
            }
            double dx = s.Position.X - cx, dy = s.Position.Y - cy;
            double radius = Math.Sqrt(dx * dx + dy * dy);
            double angle = Math.Atan2(dy, dx) * 180 / Math.PI;
            if (polar is 100 or 110 && words.TryGetValue('R', out var rw))
                radius = Absolute('R') ? Length(rw, s) : radius + Length(rw, s);
            if (s.HhTangent && words.TryGetValue('R', out var tr))
                radius = Absolute('R') ? Length(tr, s) : radius + Length(tr, s); // G16: R is the end point's
            if (words.TryGetValue('H', out var hw))
            {
                angle = Absolute('H') ? hw.Value : angle + hw.Value;
                // G91 H+1080 with G13: a helix of three turns, which the end point alone does not tell.
                if (!Absolute('H') && polar is 120 or 130 && Math.Abs(hw.Value) > 360 + 1e-9 && (hw.Value > 0) == (polar == 130))
                    s.HhArcDegrees = Math.Min(Math.Abs(hw.Value), 360.0 * MaxHelixTurns);
            }
            double a = angle * Math.PI / 180;
            double x = cx + radius * Math.Cos(a), y = cy + radius * Math.Sin(a);
            words.Remove('H');
            words.Remove('R');
            words['X'] = new Word('X', (absolute ? x : x - s.Position.X) / u, true, 0);
            words['Y'] = new Word('Y', (absolute ? y : y - s.Position.Y) / u, true, 0);
            if (polar is 120 or 130)
            {
                words['I'] = new Word('I', (absolute ? cx : cx - s.Position.X) / u, true, 0);
                words['J'] = new Word('J', (absolute ? cy : cy - s.Position.Y) / u, true, 0);
            }
            gCodes.Add(polar switch { 100 => 0, 110 => 10, 120 => 20, _ => 30 });
        }
        if (s.HhTangent && !skip && (words.ContainsKey('X') || words.ContainsKey('Y')))
            HeidenhainTangentArc(gCodes, words, absolute, line, s);

        if (calls && !skip && s.Plane == Plane.XY && !gCodes.Any(g => g is 20 or 30 or 530))
            TakeCallPosition(gCodes, words, absolute, steps.Contains('Z'), line, s);

        if (gCodes.Remove(370) && s.Contour is null)
            s.WarnOnce("hh-370", line, "G37 without label numbers (P01 …): there is no contour for the SL cycles.");
        gCodes.Remove(1200); // the contour data, Q1 … Q9: in force as soon as they are read
        foreach (int g in gCodes.Where(g => IsContourCycle(g / 10) && g % 10 == 0 || g is >= 2000 and < 3000).ToList())
        {
            gCodes.Remove(g);
            if (g == 2470)
                s.InfoOnce("hh-g247", line, "G247 (datum preset): the preset table is on the machine; the program is drawn from its own datum.");
            else if (g == 2700)
                s.HhTrainData = true; // not a cycle of its own: data for G125
            else if (g is 2200 or 2210)
                s.HhPattern = (g / 10, line); // not a cycle of its own: it repeats the one before it
            else
            {
                s.HeidenhainCycle = g / 10;
                s.ModalCycleCall = false; // M89 holds until M99 or the next machining cycle
            }
        }
        if (gCodes.Remove(990) && words.ContainsKey('T'))
        {
            // G99 T… L… R…: a tool definition, not a call.
            if (words.TryGetValue('R', out var r))
            {
                int number = (int)Math.Round(words['T'].Value);
                s.Tools[number] = ToolDefinition.Default(number, 2 * Length(r, s));
            }
            words.Remove('T');
            words.Remove('L');
            words.Remove('R');
        }
        if (gCodes.Remove(980))
        {
            // G98 L n: a label; G98 L0 ends a subprogram.
            if (words.TryGetValue('L', out var label) && (int)Math.Round(label.Value) == 0)
                s.LabelEnd = true;
            words.Remove('L');
        }
        else if (words.TryGetValue('L', out var call))
        {
            // L n (from "L n,r"): call the label, r repeats of a section above.
            int repeats = words.TryGetValue('K', out var rk) ? (int)Math.Round(rk.Value) : 0;
            s.LabelCall = ((int)Math.Round(call.Value), repeats);
            words.Remove('L');
            words.Remove('K');
        }
        if (words.ContainsKey('T') && !mCodes.Contains(6))
            mCodes.Add(6); // T is the TOOL CALL
        if (mCodes.Remove(89))
        {
            s.ModalCycleCall = true;
            s.CycleCallNow = true;
        }
        if (mCodes.Remove(99))
        {
            s.ModalCycleCall = false;
            s.CycleCallNow = true;
        }
        return skip;
    }

    /// <summary>G39 / cycle 12: another program is run at each cycle call.</summary>
    private const int ProgramCycle = 12;

    /// <summary>Runs the last defined Heidenhain cycle at the current X / Y.</summary>
    private void HeidenhainDrill(int line, State s)
    {
        if (s.HeidenhainCycle is not int cycle)
        {
            s.WarnOnce("hh-no-cycle", line, "Cycle call without a cycle defined (G200…).");
            return;
        }
        double u = s.Inch ? 25.4 : 1;
        double Q(int n) => s.Q.TryGetValue(n, out double v) ? v * u : 0;

        if (IsContourCycle(cycle))
        {
            StartContourCycle(cycle, line, s);
            return;
        }
        if (cycle == ProgramCycle)
        {
            if (s.ModalCycleCall)
            {
                s.ModalCycleCall = false;
                s.Warning(line, "M89 with a program as a cycle (G39 / cycle 12): only this call is simulated, not one after each block that follows.");
            }
            if (s.CycleProgram is int program)
                s.LabelCall = (program, 0);
            else
                s.WarnOnce($"hh-no-program-{line}", line, "This cycle call runs a program that is not read here: it is left out.");
            return;
        }
        if (cycle is 1 or 17)
        {
            HeidenhainOldCycle(cycle, line, s);
            return;
        }
        if (HeidenhainMill(cycle, line, s))
            return;
        if (cycle is 232 or 233)
        {
            HeidenhainFace(cycle, line, s);
            return;
        }
        if (cycle == 204)
        {
            HeidenhainBackBore(line, s);
            return;
        }

        // Plunge-type cycles: 200 drilling (pecks Q202); 201 reaming, 202 boring, 240 centring (one plunge);
        // 206 / 207 tapping (out at feed); 203, 205 and 241 have moves of their own.
        int fanuc = cycle switch
        {
            200 => Q(202) > 0 && Q(202) < Math.Abs(Q(201)) - 1e-9 ? 830 : 810,
            201 or 202 or 203 or 205 or 240 or 241 => 810,
            206 or 207 or 209 => 840,
            _ => 0,
        };
        if (fanuc == 0)
        {
            s.WarnOnce($"hh-cycle-{cycle}", line, $"Cycle G{cycle} is not simulated yet.");
            return;
        }
        if (cycle is 201 or 202)
            fanuc = 850; // out at feed
        double surface = Q(203), depth = Q(201);
        if (cycle == 240 && s.Q.TryGetValue(343, out double byDiameter) && byDiameter == 1)
        {
            // Q343 = 1: the depth from the countersink diameter Q344 and the point of the tool, 90° when that is not known.
            double? point = CurrentTool(s) is { Shape: ToolShape.Drill } drill ? drill.EffectivePointAngle : null;
            depth = -Math.Abs(Q(344)) / 2 / Math.Tan((point ?? 90) * Math.PI / 360);
            s.InfoOnce("hh-240", line, point is double known
                ? (LocalText)$"G240 with Q343=1: the depth is worked out for the {known:0.#}° point of the tool."
                : "G240 with Q343=1: the depth is worked out for a 90° point angle (the tool's angle is not known).");
        }
        if (depth > 0)
        {
            s.Error(line, "Q201 (depth) is positive: the control stops (or works upwards from below the surface); the hole is not drilled.");
            return;
        }
        if (Math.Abs(depth) < 1e-12)
        {
            s.WarnOnce($"hh-zero-{line}", line, $"Cycle G{cycle}: depth 0, nothing to drill.");
            return;
        }
        depth -= PointBelowDepth(cycle, line, s);
        if (cycle is 203 or 205 or 241)
        {
            HeidenhainDeepHole(cycle, surface, depth, line, s);
            return;
        }

        double feed = CycleFeed(s, 206);
        if (cycle is 207 or 209)
            feed = Math.Abs(Q(239)) > 0 && s.Spindle > 0 ? s.Spindle * Math.Abs(Q(239)) : 0; // rigid tapping: the speed times the pitch
        HeidenhainHole(fanuc, surface, depth, Q(202), feed, line, s);
    }

    /// <summary>A hole of a Heidenhain cycle where the tool is, with a Fanuc cycle's moves; back to the second set-up clearance Q204.</summary>
    private void HeidenhainHole(int fanuc, double surface, double depth, double peck, double feed, int line, State s)
    {
        double clearance = Math.Abs(CycleLength(s, 200));
        var saved = (s.Cycle, s.CycleQ, s.CyclePecks, s.ReturnToInitial, s.CycleInitialZ, s.Feed);
        s.Cycle = fanuc;
        s.CycleQ = peck;
        s.CyclePecks = null;
        s.ReturnToInitial = true;
        s.CycleInitialZ = surface + Math.Max(clearance, Math.Abs(CycleLength(s, 204)));
        if (feed > 0)
            s.Feed = feed;
        // Pecks are counted from the surface (Q203), re-entering Q200 above the last depth.
        DrillHole(s.Position.X, s.Position.Y, surface + clearance, surface + depth, line, s, peckClearance: clearance, peckStart: surface);
        (s.Cycle, s.CycleQ, s.CyclePecks, s.ReturnToInitial, s.CycleInitialZ, s.Feed) = saved;
    }

    /// <summary>
    /// The older Heidenhain cycles 1 (G83, pecking) and 17 (G85, rigid tapping): the tool starts
    /// where it is, P01 above the surface; P02 the depth below the surface, P03 the peck (or the
    /// pitch), P05 the feed. Out at rapid (pecking) or at feed (tapping) back to the start.
    /// </summary>
    private void HeidenhainOldCycle(int cycle, int line, State s)
    {
        double u = s.Inch ? 25.4 : 1;
        double P(int n) => s.Q.TryGetValue(HeidenhainIsoReader.OldCycleParameter(n), out double v) ? v * u : 0;
        double start = s.Position.Z, clearance = Math.Abs(P(1)), depth = P(2), third = Math.Abs(P(3));
        if (depth > 0)
        {
            s.Error(line, "P02 (depth) is positive: the control works upwards; the hole is not drilled.");
            return;
        }
        if (Math.Abs(depth) < 1e-12)
        {
            s.WarnOnce($"hh-zero-{line}", line, "Cycle with depth 0, nothing to drill.");
            return;
        }
        double surface = start - clearance;
        var saved = (s.Cycle, s.CycleQ, s.CyclePecks, s.ReturnToInitial, s.CycleInitialZ, s.Feed);
        s.Cycle = cycle == 17 ? 840 : third > 0 && third < Math.Abs(depth) - 1e-9 ? 830 : 810;
        s.CycleQ = cycle == 1 ? third : null;
        s.CyclePecks = null;
        s.ReturnToInitial = true;
        s.CycleInitialZ = start;
        if (cycle == 17)
        {
            if (third > 0 && s.Spindle > 0)
                s.Feed = s.Spindle * third; // rigid tapping: the speed times the pitch
        }
        else if (s.Q.GetValueOrDefault(HeidenhainIsoReader.OldCycleParameter(5)) is > 0 and double given)
        {
            s.Feed = HeidenhainFeed(given, s);
        }
        // Advanced stop distance (TNC 410 user's manual p. 125): 0.6 mm, for more than 30 mm of depth a 50th of it, 7 mm at most.
        double? above = cycle == 1 ? Math.Abs(depth) <= 30 ? 0.6 : Math.Min(Math.Abs(depth) / 50, 7) : null;
        DrillHole(s.Position.X, s.Position.Y, start, surface + depth, line, s, peckClearance: above, peckStart: surface);
        (s.Cycle, s.CycleQ, s.CyclePecks, s.ReturnToInitial, s.CycleInitialZ, s.Feed) = saved;
    }

    private static void CheckUnitChange(bool inch, int line, State s)
    {
        if (inch != s.Inch && s.Moves.Count > 0)
            s.Warning(line, "G20 / G21 switch the units during the program: the control does not allow it (set them once, at the start).");
    }

    /// <summary>
    /// The units and G90 / G91 of a block hold for all its words, also for those that the codes of a wire control take before the
    /// motion (U / V, the value of an offset).
    /// </summary>
    private void WireModes(List<int> gCodes, int line, State s)
    {
        foreach (int g in gCodes)
        {
            switch (g)
            {
                case 200 or 210 when _dialect.FanucWire:
                    CheckUnitChange(g == 200, line, s);
                    s.Inch = g == 200;
                    break;
                case 700 or 710 when _dialect.UnitsG70G71:
                    s.Inch = g == 700;
                    break;
                case 900 or 910:
                    s.Absolute = g == 900;
                    break;
            }
        }
    }

    /// <summary>
    /// Codes of the Sodick wire dialect, taken out of the list before the milling meaning of
    /// the same numbers applies (G50–G52 are taper here, G80 a sensor touch, G97 a G92 for all
    /// coordinate systems).
    /// </summary>
    private static void WireCodes(List<int> gCodes, List<int> mCodes, Dictionary<char, Word> words, int line, State s)
    {
        bool Take(int code) => gCodes.Remove(code);
        // Taper: G51 left / G52 right with the angle A (also on a line of its own later), G50 off.
        if (Take(500))
        {
            s.TaperSide = 0;
            s.TaperAngle = 0;
        }
        foreach (int side in new[] { 510, 520 })
        {
            if (Take(side))
            {
                s.TaperSide = side == 510 ? 1 : -1;
                s.TaperAngle = 0;
            }
        }
        if (words.Remove('A', out var a) && s.TaperSide != 0)
            s.TaperAngle = Math.Abs(a.Value) * s.TaperSide;
        if (s.TaperAngle != 0)
        {
            if (s.Wire is { TableToProgram: not null, TableToNext: not null })
                s.InfoOnce("taper", line, "Taper (G51 / G52 with A): the contour on the other face (TN) is drawn beside the one in the program plane (TP), and the cut leans between them.");
            else
                s.WarnOnce("taper", line, "Taper (G51 / G52 with A) without TP and TN in the program: the other face is not known, so only the program plane is shown.");
        }
        if (Take(970))
            gCodes.Add(920); // G97: like G92, for all coordinate systems
        FourAxisCodes(gCodes, line, s);
        // Mirror (G05 X, G06 Y), axis exchange (G08) and figure rotation (G26 RA, added each time),
        // all about the G92 point; G09 and G27 cancel them.
        bool changed = false;
        if (Take(50)) { s.MirrorX = true; changed = true; }
        if (Take(60)) { s.MirrorY = true; changed = true; }
        if (Take(80)) { s.ExchangeXY = true; changed = true; }
        if (Take(90)) { s.MirrorX = s.MirrorY = s.ExchangeXY = false; changed = true; }
        if (Take(260))
        {
            if (s.Wire?.RotationAngles is { } angles && angles.TryGetValue(line, out double ra))
                s.RotationDegrees += ra;
            else
                s.WarnOnce($"g26-{line}", line, "G26 without RA: the rotation is left as it was.");
            changed = true;
        }
        if (Take(270)) { s.RotationDegrees = 0; changed = true; }
        if (changed)
        {
            s.RotationPlane = Plane.XY;
            s.UpdateTransform();
            if ((s.MirrorX != s.MirrorY) != s.ExchangeXY && Math.Abs(s.RotationDegrees % 360) > 1e-12)
                s.InfoOnce("wire-mirror-turn", line, "Mirror (G05, G06, G08) and rotation (G26) together: the manuals do not say which comes first. The figure is drawn mirrored first and then turned by RA as written.");
        }
        if (Take(300))
        {
            // G30: back to the last G92 location (Sodick training manual, p. 58).
            AddLinear(MoveKind.Rapid, new Vec3(s.G92Point.X, s.G92Point.Y, s.Position.Z), line, s);
        }
        // M06: no EDM power during the movement of this block (Mark 25 manual, M codes).
        s.NoDischarge = mCodes.Remove(6);
        // G29 / G129 … G929: set the main / 1st … 9th sub-reference point; G28 / G128 … G928 (and
        // G60 for the main one) return to it.
        for (int k = 0; k <= 9; k++)
        {
            int set = (k * 100 + 29) * 10, back = (k * 100 + 28) * 10;
            if (Take(set))
                s.ReferencePoints[k] = s.Position;
            if (Take(back) | (k == 0 && Take(600)))
            {
                if (s.ReferencePoints.TryGetValue(k, out var reference))
                    AddLinear(MoveKind.Rapid, reference with { Z = s.Position.Z }, line, s);
                else
                    s.Warning(line, $"Return to the {(k == 0 ? (LocalText)"main reference point (G29)" : $"sub-reference point {k} (G{k}29)")} without setting it before: the point is not known, the wire stays.");
            }
        }
        foreach (int code in new[] { 70, 480, 490, 840, 1310, 1320, 1330, 1360, 1370 })
            Take(code); // Z mirror, edge control, automatic vertical alignment, interference avoidance / error: no XY motion
        if (Take(9590))
            s.InfoOnce("wire-g959", line, "G959 (machine coordinate system): the machine's zero is not known, the program stays where it is drawn.");
        if (Take(110)) s.BlockSkip = true;
        if (Take(120)) s.BlockSkip = false;
        if (Take(810))
        {
            // G81: move to the axis limits (set-up), where the machine's limits are.
            s.InfoOnce("wire-g81", line, "G81 (move to the axis limits) is not simulated: the limits are the machine's.");
            foreach (char axis in "XYUVZ")
                words.Remove(axis);
        }
        if (Take(830))
        {
            // G83 X005: the current X position into the register H005 (Mark 25 p. 10-7).
            foreach (char axis in "XY")
            {
                if (words.TryGetValue(axis, out var register))
                    s.RegisterOverrides[(int)Math.Round(register.Value)] = axis == 'X' ? s.Position.X : s.Position.Y;
            }
            s.InfoOnce("wire-g83", line, "G83 puts the current position into an H register: offsets with that register use it from here on.");
            foreach (char axis in "XYUVZ")
                words.Remove(axis);
        }
        if (Take(1040))
        {
            words.Remove('X'); // G104 X5.0: dwell at every sharp corner, X seconds
            s.InfoOnce("wire-g104", line, "G104 (dwell at the sharp corners) is left out of the time estimate.");
        }
        Take(1050);
        foreach (int code in new[] { 130, 140, 150, 220, 230 })
            Take(code); // wire break recovery modes, soft limits: no motion
        // G154–G959: work coordinate screens 10–95, set on the machine.
        foreach (int code in gCodes.Where(g => g % 10 == 0 && g / 10 >= 154 && g / 10 <= 958 && (g / 10) % 100 is >= 54 and <= 59).ToList())
        {
            Take(code);
            s.InfoOnce($"wire-wcs-{code}", line, $"{FormatG(code)} (work coordinate screen {code / 1000 * 10 + code / 10 % 100 - 54}) is set on the machine: the program is drawn in its own coordinates.");
        }
        if (Take(820))
        {
            // G82 X: to half the distance between the position and the origin, on the axes named
            // (LN2W graphic function; Mark 25 p. 10-7: half of the display).
            var p = s.Position;
            var half = new Vec3(words.ContainsKey('X') ? p.X / 2 : p.X, words.ContainsKey('Y') ? p.Y / 2 : p.Y, p.Z);
            foreach (char axis in "XYUVZ")
                words.Remove(axis);
            AddLinear(MoveKind.Rapid, half, line, s);
        }
        foreach (int code in new[] { 800, 1920 })
        {
            // Sensor touch, half the display as G92: edge finding, whose positions are found on the machine.
            if (Take(code))
            {
                s.InfoOnce("wire-edge-find", line, "Edge finding (G80 sensor touch, G192 half as the new value) is not simulated: the positions are found on the machine.");
                foreach (char axis in "XYUVZ")
                    words.Remove(axis);
            }
        }
        // G148 / G149, G248 / G249 … G748 / G749: machine settings switched on / off around the
        // cut; they do not move the wire.
        foreach (int code in gCodes.Where(g => g % 10 == 0 && g / 10 >= 148 && g / 10 <= 949 && (g / 10) % 100 is 48 or 49).ToList())
        {
            Take(code);
            s.InfoOnce($"wire-g{code}", line, $"{FormatG(code)} (machine setting) does not change the path; left out.");
        }
        if (words.Remove('C', out var condition))
            s.Condition = Wire.WireRates.Name('C', condition.Value);
        if (words.TryGetValue('T', out var tw))
        {
            if ((int)Math.Round(tw.Value) == 91) s.WireThreaded = true;  // thread (AWT)
            if ((int)Math.Round(tw.Value) == 90) s.CutWire();
        }
        mCodes.RemoveAll(m => m is 0 or 1 or 3 or 5 or 33 or 36 or 43 or 46); // stops, AWT jump, sensor touch off, wire tip arm, tank door
    }

    /// <summary>The wire Charmilles programs are drawn with when nothing else says (mm).</summary>
    public const double CharmillesDefaultWireDiameter = 0.25;

    private static readonly Regex CharmillesDiameterComment = new(@"\(\s*D\s*[=:]?\s*(\d*\.\d+)\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Charmilles: the wire diameter. The program does not carry it (the machining technology
    /// does): a comment of its own such as (D0.30) gives it, otherwise Tools, otherwise 0.25.
    /// </summary>
    private double CharmillesWireDiameter(string[] lines)
    {
        foreach (string line in lines)
        {
            var m = CharmillesDiameterComment.Match(line);
            if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d > 0)
                return d;
        }
        return _options.WireDiameter is double set && double.IsFinite(set) && set > 0 ? set : CharmillesDefaultWireDiameter;
    }

    /// <summary>Whether a number without a point counts in increments (the dialect's rule, or Charmilles' G92 line).</summary>
    private bool _numbersWithoutPointAreIncrements;

    private static readonly Regex CharmillesOriginLine = new(@"(?<![A-Z])G\s*0*92(?![\d.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex CharmillesDimension = new(@"(?<![A-Z])[XYIJUV]\s*[+-]?(\d*\.?\d*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Charmilles: the first line sets the format (machine practice). An origin written with points
    /// (G92X0.000Y0.000) means numbers as written, X5 = 5 mm; without (G92X0Y0) the implicit point,
    /// X2000 = 2.000 mm. Without a G92, the first coordinate decides. A number with a point is
    /// always read as written.
    /// </summary>
    private static bool CharmillesImplicitPoint(string[] lines)
    {
        string? firstCoordinates = null;
        foreach (string line in lines)
        {
            int semicolon = line.IndexOf(';');
            string code = Regex.Replace(semicolon >= 0 ? line[..semicolon] : line, @"\([^)]*\)?", " ");
            var numbers = CharmillesDimension.Matches(code).Where(m => m.Groups[1].Value.Any(char.IsAsciiDigit)).ToList();
            if (numbers.Count == 0)
                continue;
            bool points = numbers.Any(m => m.Groups[1].Value.Contains('.'));
            if (CharmillesOriginLine.IsMatch(code))
                return !points;
            firstCoordinates ??= points ? "points" : "none";
        }
        return firstCoordinates != "points";
    }

    private static readonly Regex CharmillesHeightWord = new(@"(?<![A-Z])([HW])\s*([+-]?(?:\d+\.?\d*|\.\d+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Charmilles: the part's planes from the program. W (in the G92 block): the reference plane,
    /// where the wire pivots and the size is held, above the part's lower face; H: the part
    /// height. The lower face is taken as the table (Z0). The other face is the one away from W.
    /// </summary>
    private WireSetup CharmillesSetup(string[] lines, bool inch)
    {
        double? w = null, h = null;
        var units = UnitByLine(lines, inch);
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            int semicolon = line.IndexOf(';');
            string code = Regex.Replace(semicolon >= 0 ? line[..semicolon] : line, @"\([^)]*\)?", " ");
            foreach (Match m in CharmillesHeightWord.Matches(code))
            {
                string text = m.Groups[2].Value;
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                    continue;
                if (!text.Contains('.') && _numbersWithoutPointAreIncrements)
                    v *= units[i] != 1 ? _dialect.LeastIncrementInch : _dialect.LeastIncrementMetric;
                v *= units[i];
                if (char.ToUpperInvariant(m.Groups[1].Value[0]) == 'W')
                    w ??= v;
                else
                    h ??= Math.Abs(v);
            }
        }
        double program = w ?? 0;
        double? other = h is double height && height > 1e-9
            ? (program >= height - 1e-9 ? 0 : height)
            : null;
        return new WireSetup(new Dictionary<int, WireOffset>(), [], program, other);
    }

    /// <summary>
    /// Codes of the Charmilles Robofil ISO dialect (manual 4 939 420/F), taken out before the
    /// milling meaning of the same numbers applies: G27–G30 are taper modes here, G38 / G39 offset
    /// changes, G04 waits F seconds, Z is the upper guide height, H / W / R the part's planes.
    /// </summary>
    /// <returns>True when U / V move the wire's other end.</returns>
    private bool CharmillesCodes(List<int> gCodes, List<int> mCodes, Dictionary<char, Word> words, int line, State s)
    {
        bool Take(int code) => gCodes.Remove(code);
        bool otherEnd = CharmillesPlaneWords(gCodes, words, line, s);

        // Taper: G27 normal (upright, cancels G28–G32), G28 constant angles, G29 sharp corners,
        // G30 constant radii; A the angle, positive with the upper guide to the right seen in
        // the direction of travel.
        if (Take(270))
        {
            s.TaperMode = false;
            s.TaperAngle = 0;
        }
        foreach (int mode in new[] { 280, 290, 300 })
        {
            if (!Take(mode))
                continue;
            s.TaperMode = true;
            if (mode != 290)
                s.InfoOnce("ch-taper-corners", line, "G28 / G30 (taper with constant angles / constant radii in the corners): the corners are drawn as with G29 (sharp).");
        }
        if (words.Remove('A', out var a))
        {
            if (!s.TaperMode)
                s.Error(line, "A (taper angle) before G28 / G29 / G30: the control does not accept it. The wire stays upright.");
            else
                s.TaperAngle = -Angle(a); // CutSight: positive = upper guide to the left
        }
        if (s.TaperAngle != 0)
        {
            if (s.Wire is { TableToNext: not null })
                s.InfoOnce("taper", line, "Taper (A with G28 / G29 / G30): the wire pivots on the reference plane (W); the contour on the other face of the part (H) is drawn beside it.");
            else
                s.WarnOnce("taper", line, "Taper (A) without the part height H: the other face is not known, so only the reference plane is shown.");
        }
        // G38 / G39: the new offset (D) or angle (A) at the start / end of the segment.
        bool g38 = Take(380), g39 = Take(390);
        if (g38 || g39)
            s.InfoOnce("ch-g38", line, "G38 / G39 (offset or taper change at the start / end of a segment): applied from this block on.");
        if (Take(430))
            s.WarnOnce("ch-g43", line, "G43 (signed offset from the D register) is not simulated: the wire runs on the programmed path.");
        if (Take(460))
            s.InfoOnce("ch-g46", line, "G46 (rounding of the outside corners on the offset path): the corners are drawn as programmed.");
        if (Take(480) | Take(490))
            s.InfoOnce("ch-g48", line, "G48 / G49 (wire inclination for the slug catch) are not simulated.");
        if (Take(620) | Take(630))
            s.InfoOnce("ch-g62", line, "G62 / G63 (external interpolation: a curve as short segments) only change the corner strategy; the segments are drawn as programmed.");
        foreach (int code in new[] { 450, 600, 610 })
            Take(code); // normal intersection, corner strategy on / off: no change to the path

        // The part's planes: H the height (G92 or a move), W the reference plane; read for the whole program before it runs.
        if (words.Remove('H', out var hw) && s.Wire is not null)
        {
            double height = Math.Abs(Length(hw, s));
            if (s.PartHeight is null)
                s.PartHeight = height;
            else if (Math.Abs(height - s.PartHeight.Value) > 1e-6)
                s.InfoOnce("ch-h", line, "H changes the part height during the program: the stock keeps the first height.");
        }
        foreach (char letter in "WEQ")
            words.Remove(letter); // W plane, E machining regime, Q curvature radius (G62)
        if (words.Remove('Z'))
            s.InfoOnce("ch-z", line, "Z sets the height of the upper wire guide; the wire does not move and the block is left out.");

        // G04: the wait is F in seconds (0.001 s without a point). F means nothing else here.
        if (Take(40))
        {
            if (words.Remove('F', out var f))
                s.Dwell(Angle(f), line);
            else
                s.Warning(line, "G04 without F: the wait is not known.");
        }
        words.Remove('F');

        // M6 threads the wire, M12 cuts it; the other M codes switch machine functions.
        if (mCodes.Remove(6))
            s.WireThreaded = true;
        if (mCodes.Remove(12))
            s.CutWire();
        mCodes.RemoveAll(m => m is not (0 or 1 or 2));
        return otherEnd;
    }

    /// <summary>Scaling (G51, Sodick FLAG3D) makes the corner bigger or smaller with the contour.</summary>
    private static double CornerScale(State s) => Math.Sqrt(Math.Abs(s.Transform.PlaneDeterminant(s.Plane)));

    /// <summary>
    /// A macro argument's value. Without a point, in standard notation, an argument counts in the least
    /// input increment of its address: A–C, I–K, Q, R, U–Z in 0.001 mm (0.0001 in), D, E, H, M, S, T whole
    /// (Fanuc B-64604EN §16, "Position of the decimal point").
    /// </summary>
    private static double ArgumentValue(char letter, Word word, State s, bool increments) =>
        increments && !word.HasDecimalPoint && "ABCIJKQRUVWXYZ".Contains(letter)
            ? word.Value * (s.Inch ? 0.0001 : 0.001)
            : word.Value;

    /// <summary>
    /// The arguments of G65 / G66 as #1–#33. With I, J and K more than once they are sets, in the order written: #4–#6, #7–#9 up to
    /// #31–#33 (Haas: alternate addressing; Fanuc: argument specification II). Of two for the same variable the later one counts.
    /// </summary>
    private MacroArguments ArgumentsOf(Dictionary<char, Word> words, int line, State s, bool increments)
    {
        var args = new MacroArguments(new double?[34], []);
        int set = 0;
        char last = '\0';
        foreach (var word in s.RepeatedArguments ?? [.. words.Values])
        {
            int? number = MacroArgument(word.Letter);
            if (s.RepeatedArguments is not null && word.Letter is 'I' or 'J' or 'K')
            {
                if (set == 0 || word.Letter <= last)
                    set++;
                last = word.Letter;
                if (set > 10)
                {
                    s.Error(line, "G65 / G66 with more than ten sets of I, J and K: there are no variables for them (#4 to #33); they are left out.");
                    break;
                }
                number = 3 * set + 1 + (word.Letter - 'I');
            }
            if (number is not int n)
                continue;
            args.Values[n] = ArgumentValue(word.Letter, word, s, increments);
            if (s.UncertainWords.Contains(word))
                args.Uncertain.Add(n);
            else
                args.Uncertain.Remove(n);
        }
        if (s.RepeatedArguments is not null && _dialect.HaasRules != true)
            s.InfoOnce("g65-sets", line, "I, J and K more than once: read as argument specification II (#4–#6, #7–#9 …). A Fanuc control does so while bit 7 (IJK) of parameter 6008 is 0.");
        return args;
    }

    /// <summary>G65 P<i>program</i> L<i>times</i> with arguments A–Z (argument specification I) as #1–#26.</summary>
    private void MacroCall(Dictionary<char, Word> words, int line, State s, bool increments)
    {
        if (!words.TryGetValue('P', out var p))
        {
            s.Error(line, "G65 without a program number (P).");
            return;
        }
        var args = ArgumentsOf(words, line, s, increments);
        int repeats = words.TryGetValue('L', out var l) ? (int)Math.Round(l.Value) : 1;
        s.Call = ((int)Math.Round(p.Value), repeats);
        s.CallArgs = args;
    }

    /// <summary>Argument specification I: A #1, B #2, C #3, I #4, J #5, K #6, D #7, E #8, F #9, H #11, M #13, Q #17, R #18, S #19, T #20, U #21, V #22, W #23, X #24, Y #25, Z #26.</summary>
    private static int? MacroArgument(char letter) => letter switch
    {
        'A' => 1, 'B' => 2, 'C' => 3, 'I' => 4, 'J' => 5, 'K' => 6, 'D' => 7, 'E' => 8, 'F' => 9, 'H' => 11, 'M' => 13,
        'Q' => 17, 'R' => 18, 'S' => 19, 'T' => 20, 'U' => 21, 'V' => 22, 'W' => 23, 'X' => 24, 'Y' => 25, 'Z' => 26,
        _ => null,
    };

    /// <summary>
    /// Runs a macro statement; returns the next block to run, or null to stop the simulation.
    /// GOTO looks for the N number in the program it is in (its O block, or the main program).
    /// </summary>
    private static int? RunStatement(MacroStatement statement, List<Block> blocks, int pc, int mainEnd, IEnumerable<int> externalStarts, State s)
    {
        int line = blocks[pc].Line;
        try
        {
            bool? Decide(Expr condition)
            {
                bool? holds = Decided(condition, line, s, alarm: way => statement is IfGotoStatement jump
                    && AlarmWithoutSignal(blocks, pc, mainEnd, externalStarts, jump, way) is int at ? blocks[at].Line : null);
                if (s.UncertainRead)
                    s.StartWays(pc, line, MeetingOf(blocks, pc, mainEnd, externalStarts, s));
                return holds;
            }

            switch (statement)
            {
                case AssignStatement a:
                    return s.Assign(a, line) ? pc + 1 : null;
                case IfThenStatement it:
                    if (Decided(it.Condition, line, s, it.Then) is not bool then)
                        return pc + 1;
                    bool unsure = s.UncertainRead;
                    if (then && !s.Assign(it.Then, line))
                        return null;
                    if (unsure)
                        s.MarkTarget(it.Then);
                    return pc + 1;
                case GotoStatement g:
                    if (g.Target is not NumberExpr)
                        s.Asked++;
                    return Jump(g.Target, blocks, pc, mainEnd, externalStarts, s, line);
                case IfGotoStatement ig:
                    return Decide(ig.Condition) == true ? Jump(ig.Target, blocks, pc, mainEnd, externalStarts, s, line) : pc + 1;
                case WhileStatement w:
                    if (w.Condition is null || Decide(w.Condition) == true)
                    {
                        s.Loops.RemoveAll(loop => loop.Id == w.Id);
                        s.Loops.Add((w.Id, pc));
                        return pc + 1;
                    }
                    s.Loops.RemoveAll(loop => loop.Id == w.Id);
                    for (int k = pc + 1; k < blocks.Count; k++)
                    {
                        if (blocks[k].Statement is EndStatement e && e.Id == w.Id)
                            return k + 1;
                    }
                    s.Error(line, $"WHILE … DO{w.Id} has no END{w.Id}.");
                    return null;
                case EndStatement end:
                    int at = s.Loops.FindLastIndex(loop => loop.Id == end.Id);
                    if (at < 0)
                    {
                        s.Error(line, $"END{end.Id} without a WHILE … DO{end.Id}.");
                        return null;
                    }
                    return s.Loops[at].Pc; // the WHILE checks its condition again
            }
        }
        catch (MacroException ex)
        {
            s.Error(line, $"Macro: {ex.Reason()} The simulation stops here.");
            return null;
        }
        return pc + 1;
    }

    private static bool Truth(double? v) => v is double d && Math.Abs(d) > 1e-9;

    private static int? Jump(Expr target, List<Block> blocks, int pc, int mainEnd, IEnumerable<int> externalStarts, State s, int line)
    {
        double n = s.EvalMarked(target) ?? 0;
        int number = (int)Math.Round(n);
        if (s.UncertainRead)
        {
            s.WarnOnce($"skip-goto-{line}", line, $"Where this GOTO goes depends on where the skip signal came (G31), which is not known here: N{number} is taken. On the machine the program may go on at another line.");
            s.StartWays(pc, line, NoMeeting);
        }
        if (FindSequence(blocks, pc, mainEnd, externalStarts, number, onwards: true) is int found)
            return found;
        s.Error(line, $"GOTO {number}: there is no N{number} in this program. The simulation stops here.");
        return null;
    }

    /// <summary>The program that block pc is in: from the last O line (or the start of its file) to the next one.</summary>
    private static (int From, int To) ProgramOf(List<Block> blocks, int pc, int mainEnd, IEnumerable<int> externalStarts)
    {
        bool IsStart(int k) => k == 0 || k == mainEnd || externalStarts.Contains(k)
            || blocks[k].Words.FirstOrDefault(w => w.Letter != 'N').Letter == 'O';
        int from = pc;
        while (from > 0 && !IsStart(from))
            from--;
        int to = pc + 1;
        while (to < blocks.Count && !IsStart(to))
            to++;
        return (from, to);
    }

    /// <summary>
    /// The block N<paramref name="number"/> of the program that block pc is in, or null. With
    /// <paramref name="onwards"/> (GOTO) the blocks after pc are searched first, then the ones from the
    /// start of the program, as the control does: it matters when a number is there twice.
    /// </summary>
    private static int? FindSequence(List<Block> blocks, int pc, int mainEnd, IEnumerable<int> externalStarts, int number, bool onwards = false)
    {
        var (from, to) = ProgramOf(blocks, pc, mainEnd, externalStarts);
        int? Search(int first, int end)
        {
            for (int k = first; k < end; k++)
            {
                var nWord = blocks[k].Words.FirstOrDefault(w => w.Letter == 'N');
                if (nWord.Letter == 'N' && (int)Math.Round(nWord.Value) == number)
                    return k;
            }
            return null;
        }
        return onwards ? Search(pc + 1, to) ?? Search(from, pc + 1) : Search(from, to);
    }

    /// <summary>M98 P<i>program</i> L<i>times</i> (or K), or Fanuc's M98 P<i>ttttpppp</i>: repeats in the upper digits.</summary>
    private static (int Program, int Repeats)? SubprogramCall(Dictionary<char, Word> words, int line, State s)
    {
        if (!words.TryGetValue('P', out var p))
        {
            s.Error(line, "M98 without a program number (P).");
            return null;
        }
        int value = (int)Math.Round(p.Value);
        int repeats = words.TryGetValue('L', out var l) ? (int)Math.Round(l.Value)
            : words.TryGetValue('K', out var k) ? (int)Math.Round(k.Value)
            : 1;
        if (value > 9999 && !words.ContainsKey('L') && !words.ContainsKey('K'))
        {
            // Fanuc P ttttpppp (times, program) or a Haas 5-digit O number: whichever exists.
            s.CallAlternative = (value % 10000, value / 10000);
            return (value, 1);
        }
        return (value, repeats);
    }

    private static void CheckModalConflicts(List<int> gCodes, int line, State s)
    {
        static int Group(int g) => g switch
        {
            0 or 10 or 20 or 30 => 1,
            170 or 180 or 190 => 2,
            900 or 910 => 3,
            200 or 210 => 6,
            400 or 410 or 420 => 7,
            _ => 0,
        };

        var seen = new Dictionary<int, int>();
        foreach (int g in gCodes)
        {
            int group = Group(g);
            if (group == 0) continue;
            if (seen.TryGetValue(group, out int other) && other != g)
                s.Warning(line, $"{FormatG(other)} and {FormatG(g)} are in the same block: the last one is used.");
            seen[group] = g;
        }
    }

    /// <summary>
    /// A block in canned-cycle mode (G17, drilling along Z), Fanuc style: X/Y is the hole, Z the
    /// bottom, R the R level; in G91, R counts from the initial level and Z from the R level.
    /// Each hole: rapid to X/Y, rapid to R, the cycle's own moves, then rapid back to the
    /// initial level (G98) or the R level (G99). K (or L) repeats the hole, in G91 stepping by X/Y.
    /// </summary>
    private void ExecuteCycle(Dictionary<char, Word> words, int line, State s)
    {
        if (s.Plane != Plane.XY)
        {
            s.WarnOnce("cycle-plane", line, "Canned cycles are simulated in the G17 (XY) plane only.");
            return;
        }

        if (words.TryGetValue('R', out var r))
            s.CycleR = s.Absolute ? Length(r, s) : s.CycleInitialZ + Length(r, s);
        if (words.TryGetValue('Z', out var z))
        {
            double value = Length(z, s);
            s.CycleBottom = s.Absolute ? value : (s.CycleR ?? s.CycleInitialZ) + value;
        }
        if (words.TryGetValue('Q', out var q))
        {
            s.CycleQ = Math.Abs(Length(q, s));
            s.CyclePecks = null;
            s.CycleFullRetract = null;
        }
        if (FanucOrHaas(s) && words.TryGetValue('P', out var pause))
            s.CycleDwell = Math.Max(0, pause.HasDecimalPoint ? pause.Value : pause.Value / 1000); // as in G04
        // Haas G73 / G83: I first peck, J reduction per peck, K minimum peck (and L repeats).
        bool haasPecks = s.Cycle is 730 or 830 && (words.ContainsKey('I') || words.ContainsKey('J'));
        if (haasPecks)
        {
            double W(char letter) => words.TryGetValue(letter, out var w) ? Math.Abs(Length(w, s)) : 0;
            s.CyclePecks = new PeckPlan(W('I'), W('J'), W('K'));
        }
        else if (s.Cycle == 730 && words.ContainsKey('Q') && (_dialect.HaasRules ?? s.Absolute) && words.Remove('K', out var full))
        {
            // Haas G73 Q… K…: back to R each time the depth drilled reaches K (as programs
            // have it for chip breaking). Fanuc's K counts repeats, which only make sense with G91.
            s.CycleFullRetract = Math.Abs(Length(full, s));
            if (_dialect.HaasRules is null)
                s.InfoOnce("g73-k", line, "G73 with Q and K: read as Haas, back to R each time the depth drilled reaches K (on Fanuc K counts repeats; choose the control in the viewer if it is a Fanuc).");
        }

        if (s.CycleR is null)
        {
            s.WarnOnce("cycle-no-r", line, "Canned cycle without an R level: the initial level is used.");
            s.CycleR = s.CycleInitialZ;
        }
        if (s.CycleBottom is not double bottom)
        {
            s.Error(line, "Canned cycle without a hole depth (Z).");
            return;
        }
        double rLevel = s.CycleR.Value;
        if (s.Cycle == 870)
        {
            // G87 back boring: R is the low level under the part, Z above it.
            if (bottom <= rLevel)
            {
                s.Error(line, $"G87: Z{bottom:0.###} is not above the R level R{rLevel:0.###} (back boring works upwards).");
                return;
            }
        }
        else if (bottom >= rLevel)
        {
            s.Error(line, $"Hole bottom Z{bottom:0.###} is not below the R level R{rLevel:0.###}.");
            return;
        }

        int repeats = s.CyclePecks is not null
            ? (words.TryGetValue('L', out var hl) ? (int)Math.Round(hl.Value) : 1)
            : words.TryGetValue('K', out var k) ? (int)Math.Round(k.Value)
            : words.TryGetValue('L', out var l) ? (int)Math.Round(l.Value)
            : 1;
        if (_dialect.LinuxCnc && !s.ReturnLevelGiven)
            s.InfoOnce("lcnc-return", line, "No G98 or G99 before this cycle: G99 is assumed, back to R after each hole, as LinuxCNC starts. The machine may have G98 from its settings or from the program before; write the one you want.");
        for (int n = 0; n < repeats; n++)
        {
            if (n > 0 && s.LinuxCncPolarStep is { } step)
                PutPolar(words, step.Radius, step.Angle, s); // each repeat goes on by the angle, round the circle
            if (n > 0 && s.Rotary is { } rotary && words.ContainsKey('A'))
                rotary.Target += rotary.Step;
            if (n > 0 && s.Axes is { } axes && "ABC".Any(words.ContainsKey))
                axes.Target = new AxisAngles(axes.At.Tilt + axes.Step.Tilt, axes.At.Turn + axes.Step.Turn);
            var hole = Target(words, s); // X / Y only (Z is the depth); polar coordinates too
            DrillHole(hole.X, hole.Y, rLevel, bottom, line, s);
            s.KeepPolar();
        }
    }

    /// <summary>
    /// The tool offsets are ignored in the cycle mode for drilling (Fanuc B-64604EN-2/01, chapter 5), so a hole is where it is programmed.
    /// Gives the compensation that holds again after it.
    /// </summary>
    private CutterCompensation LeaveOffset(int code, int line, State s)
    {
        var offset = s.Compensation;
        if (offset == CutterCompensation.Off || !FanucOrHaas(s))
            return offset;
        s.InfoOnce("cycle-offset", line, _dialect.HaasRules == true
            ? (LocalText)$"{FormatG(code)}: the offset of G41 / G42 is assumed to be ignored in a drilling cycle, as on Fanuc (the Haas manual does not say it): the hole is where it is programmed."
            : $"{FormatG(code)}: the control ignores the offset of G41 / G42 in a drilling cycle: the hole is where it is programmed.");
        s.Compensation = CutterCompensation.Off;
        return offset;
    }

    /// <summary>Haas G70 bolt circle, G71 bolt arc, G72 holes along a line: the active cycle at each hole.</summary>
    private void BoltPattern(int g, Dictionary<char, Word> words, int line, State s)
    {
        if (s.Cycle == 0)
        {
            s.Error(line, $"{FormatG(g)} (bolt hole pattern) without an active drilling cycle; nothing is drilled.");
            return;
        }
        if (s.CycleR is not double rLevel || s.CycleBottom is not double bottom)
        {
            s.Error(line, $"{FormatG(g)}: the drilling cycle has no R or Z yet; nothing is drilled.");
            return;
        }
        double i = words.TryGetValue('I', out var iw) ? Length(iw, s) : 0;
        double j = words.TryGetValue('J', out var jw) ? jw.Value : 0;
        double k = words.TryGetValue('K', out var kw) ? kw.Value : 0;
        int count = words.TryGetValue('L', out var lw) ? (int)Math.Round(lw.Value) : 0;
        if (count <= 0 || Math.Abs(i) < 1e-12)
        {
            s.Error(line, $"{FormatG(g)} needs I and L (the number of holes).");
            return;
        }
        var centre = words.ContainsKey('X') || words.ContainsKey('Y') ? Target(words, s) : s.Position;
        s.InfoOnce($"bolt{g}", line, g == 720
            ? (LocalText)"G72: the first hole is at the current position, the others I apart along the line."
            : $"{FormatG(g)}: the holes are drawn around the current position (the centre).");
        for (int n = 0; n < count; n++)
        {
            double angle, distance;
            switch (g)
            {
                case 700: angle = j + n * 360.0 / count * Math.Sign(i); distance = Math.Abs(i); break;
                case 710: angle = j + n * k; distance = Math.Abs(i); break;
                default: angle = j; distance = n * i; break;
            }
            double a = angle * Math.PI / 180;
            DrillHole(centre.X + distance * Math.Cos(a), centre.Y + distance * Math.Sin(a), rLevel, bottom, line, s);
        }
    }

    /// <summary>
    /// Haas G12 (clockwise) / G13 (counter-clockwise) circular pocket milling: from the centre the tool
    /// feeds down to Z, then cuts circles of radius I, I + Q … K (only I without K) and comes back to
    /// the centre. L repeats it, one G91 Z step deeper each time. The control takes the tool radius (D)
    /// off by itself, without G41 / G42, and joins the circles with tangent half circles.
    /// </summary>
    private void CircularPocket(int g, Dictionary<char, Word> words, int line, State s)
    {
        const int maxCircles = 20000;
        string name = FormatG(g);
        if (s.Plane != Plane.XY)
        {
            s.Error(line, $"{name} (circular pocket) works in the G17 (XY) plane only; the pocket is left out.");
            return;
        }
        double first = words.TryGetValue('I', out var iw) ? Length(iw, s) : 0;
        if (first <= 0)
        {
            s.Error(line, $"{name} (circular pocket) needs I, the radius of the first circle; the pocket is left out.");
            return;
        }
        double last = words.TryGetValue('K', out var kw) ? Length(kw, s) : first;
        double step = words.TryGetValue('Q', out var qw) ? Length(qw, s) : 0;
        if (words.ContainsKey('K'))
        {
            if (last <= first)
            {
                s.Error(line, $"{name}: K (the finished radius) must be larger than I (the first circle); the pocket is left out.");
                return;
            }
            if (step <= 0)
                s.Warning(line, $"{name} with K needs Q, the step between circles: only the circles I and K are drawn.");
        }
        int loops = words.TryGetValue('L', out var lw) ? Math.Max(1, (int)Math.Round(lw.Value)) : 1;
        if (loops > 1 && s.Absolute)
            s.Warning(line, $"{name} L{loops} with G90 cuts {loops} times at the same depth: the Z step of each pass needs G91.");
        if ((step > 0 ? (last - first) / step + 2 : 2) * loops > maxCircles)
        {
            s.Error(line, $"{name}: Q or L gives more than {maxCircles} circles; the pocket is left out.");
            return;
        }
        if (s.Compensation != CutterCompensation.Off)
            s.Warning(line, $"{name} compensates for the tool radius by itself: cancel G41 / G42 with G40 before it.");

        // A scale (G51) makes the pocket bigger or smaller, not the tool.
        double scale = CornerScale(s);
        double toolRadius = scale > 1e-9 ? s.ApproachRadius(line) / scale : 0;
        if (first - toolRadius <= 1e-6)
        {
            s.Error(line, $"{name}: I (radius {first:0.###} mm) must be larger than the tool radius ({toolRadius:0.###} mm); the pocket is left out.");
            return;
        }

        var radii = new List<double> { first };
        for (int n = 1; step > 0 && first + n * step < last - 1e-6; n++)
            radii.Add(first + n * step);
        if (last > first)
            radii.Add(last);

        s.InfoOnce($"circular-pocket-{g}", line,
            $"{name}: the circles are joined with half circles that start at 3 o'clock; the control may start them on another side. The pocket has the programmed size.");

        // The tool centre's path is worked out here, so the moves carry no compensation.
        var compensation = s.Compensation;
        s.Compensation = CutterCompensation.Off;
        if (words.ContainsKey('X') || words.ContainsKey('Y'))
        {
            var centre = Target(words, s);
            AddLinear(MoveKind.Rapid, new Vec3(centre.X, centre.Y, s.Position.Z), line, s);
        }
        RequireFeed(line, s);
        var kind = g == 120 ? MoveKind.ArcClockwise : MoveKind.ArcCounterClockwise;
        double depth = words.TryGetValue('Z', out var zw) ? Length(zw, s) : 0;
        for (int pass = 0; pass < loops; pass++)
        {
            var c = s.Position;
            if (words.ContainsKey('Z'))
                c = new Vec3(c.X, c.Y, s.Absolute ? depth : c.Z + depth);
            AddLinear(MoveKind.Linear, c, line, s);

            // Offsets from the centre along X: each half circle ends on the other side.
            double x = 0;
            void Arc(double to)
            {
                var end = new Vec3(c.X + to, c.Y, c.Z);
                s.Add(kind, s.Position, end, new Vec3(c.X + (x + to) / 2, c.Y, c.Z), line);
                s.Position = end;
                x = to;
            }
            foreach (double radius in radii)
            {
                double r = radius - toolRadius;
                Arc(x > 0 ? -r : r);
                s.Add(kind, s.Position, s.Position, c, line);
            }
            Arc(0);
        }
        s.Compensation = compensation;
    }

    private void DrillHole(double x, double y, double rLevel, double bottom, int line, State s,
        double? peckClearance = null, double? peckStart = null)
    {
        Vec3 At(double zLevel) => new(x, y, zLevel);
        double returnLevel = !s.ReturnToInitial ? rLevel : _dialect.LinuxCnc ? Math.Max(s.CycleInitialZ, rLevel) : s.CycleInitialZ;

        // To the hole at the current level. LinuxCNC goes up on the way when the tool is at R and G98 now holds.
        AddLinear(MoveKind.Rapid, At(_dialect.LinuxCnc && s.Position.Z <= rLevel + 1e-9 ? returnLevel : s.Position.Z), line, s);
        AddLinear(MoveKind.Rapid, At(rLevel), line, s);
        RequireFeed(line, s);

        int cycle = s.Cycle;
        var plan = s.CyclePecks;
        if (cycle is 730 or 830 && plan is null && s.CycleQ is not > 0)
        {
            s.Error(line, _dialect.LinuxCnc ? (LocalText)$"{FormatG(cycle)} needs a peck depth Q above 0: LinuxCNC stops with an error; the hole is drilled in one go."
                : $"{FormatG(cycle)} needs a peck depth Q (Fanuc alarm PS0045); the hole is drilled in one go.");
            cycle = 810;
        }
        if (cycle is 730 or 830 && plan is { First: <= 0 } && s.CycleQ is not > 0)
        {
            s.Error(line, $"{FormatG(cycle)} without a first peck; the hole is drilled in one go.");
            cycle = 810;
        }
        int peckCount = 0;
        double NextPeck()
        {
            if (plan is not { First: > 0 } p)
                return s.CycleQ!.Value;
            double size = p.First - peckCount++ * p.Reduction;
            double least = p.Minimum > 0 ? p.Minimum : p.Reduction > 0 ? p.Reduction : p.First;
            return Math.Max(size, least);
        }

        double clearance = peckClearance ?? _dialect.PeckClearance;
        switch (cycle)
        {
            case 870:
                // Back boring: down at rapid to R under the part, up at feed to Z, out at the top.
                AddLinear(MoveKind.Linear, At(bottom), line, s);
                if (s.CycleDwell > 0)
                    s.Dwell(s.CycleDwell, line);
                AddLinear(MoveKind.Rapid, At(s.CycleInitialZ), line, s);
                return;
            case 830:
            {
                // Deep hole: after each peck back to R, rapid down to just above the last depth.
                double depth = Math.Min(peckStart ?? rLevel, rLevel);
                while (depth > bottom + 1e-9)
                {
                    double target = Math.Max(depth - NextPeck(), bottom);
                    if (depth < rLevel && s.Position.Z > depth + clearance + 1e-9)
                        AddLinear(MoveKind.Rapid, At(Math.Min(depth + clearance, rLevel)), line, s);
                    AddLinear(MoveKind.Linear, At(target), line, s);
                    depth = target;
                    AddLinear(MoveKind.Rapid, At(depth > bottom + 1e-9 ? rLevel : returnLevel), line, s);
                }
                return;
            }
            case 730:
            {
                // High-speed peck: a short retract after each peck to break the chip (Haas K: and
                // all the way back to R each time the depth drilled reaches K).
                double depth = Math.Min(peckStart ?? rLevel, rLevel);
                double every = s.CycleFullRetract is > 0 and double k ? k : double.PositiveInfinity;
                double nextFull = depth - every;
                while (depth > bottom + 1e-9)
                {
                    double target = Math.Max(depth - NextPeck(), bottom);
                    AddLinear(MoveKind.Linear, At(target), line, s);
                    depth = target;
                    if (depth <= bottom + 1e-9)
                        break;
                    if (depth <= nextFull + 1e-9)
                    {
                        while (depth <= nextFull + 1e-9)
                            nextFull -= every;
                        AddLinear(MoveKind.Rapid, At(rLevel), line, s);
                        AddLinear(MoveKind.Rapid, At(Math.Min(depth + clearance, rLevel)), line, s);
                    }
                    else
                    {
                        AddLinear(MoveKind.Rapid, At(Math.Min(depth + clearance, rLevel)), line, s);
                    }
                }
                break;
            }
            case 840 or 740 or 850 or 890:
                // Tapping and boring: out again at feed to the R level.
                AddLinear(MoveKind.Linear, At(bottom), line, s);
                if (s.CycleDwell > 0 && cycle != 850)
                    s.Dwell(s.CycleDwell, line);
                AddLinear(MoveKind.Linear, At(rLevel), line, s);
                break;
            default:
                // G81, G82, G86, G76, G88: feed down, rapid out.
                AddLinear(MoveKind.Linear, At(bottom), line, s);
                if (s.CycleDwell > 0 && (cycle is 820 or 760 or 880 || (cycle == 860 && _dialect.LinuxCnc)))
                    s.Dwell(s.CycleDwell, line);
                break;
        }
        AddLinear(MoveKind.Rapid, At(returnLevel), line, s);
    }

    /// <summary>P in a block with G54 is the value of another code there: the pause of a cycle, a subprogram, the number of an offset.</summary>
    private static bool OtherCodeTakesP(List<int> gCodes, List<int> mCodes, State s) =>
        mCodes.Exists(m => m is 97 or 98 or 99)
        || gCodes.Exists(g => CannedCycles.Contains(g) || g is 40 or 50 or 51 or 100 or 120 or 130 or 300 or 310 or 318 or 510 or 650 or 660 or 682 or 683 or 684 or 960 or 1500)
        || (s.Cycle != 0 && !gCodes.Exists(g => g is 0 or 10 or 20 or 30 or 330 or 800));

    /// <summary>G54–G59 / G54.1 Pn.</summary>
    private void SelectWork(int code, int line, State s)
    {
        if (SecondOffset(code, line, s))
            return;
        if (code != 54 && !s.WorkTable.ContainsKey(code))
            SayUnknownWork(code, line, s);
        s.WorkCode = code;
        s.UpdateShift();
    }

    private static void SayUnknownWork(int code, int line, State s) => s.WarnOnce($"work-{code}", line,
        $"{WorkName(code)}: its offset is not known, so this part is drawn on top of G54. Set the work offsets in the viewer (Setup) or with G10 L2 / L20 in the program.");

    /// <summary>
    /// G10 L2 / L20: work offsets. G10 L12 P<i>n</i> R<i>r</i>: radius (geometry) of D<i>n</i>; L13: its wear
    /// (Fanuc offset memory C).
    /// </summary>
    private void SetOffset(Dictionary<char, Word> words, int line, State s)
    {
        if (words.TryGetValue('L', out var lw) && words.TryGetValue('P', out var pw) && (int)Math.Round(lw.Value) is 2 or 20)
        {
            // G10 L2 Pn: work offset G54–G59 (P1–P6; P0 = the external offset, added to all);
            // G10 L20 Pn: G54.1 Pn. G91 adds to the value.
            int n = (int)Math.Round(pw.Value);
            int code = (int)Math.Round(lw.Value) == 20 ? 1000 + n : n == 0 ? 0 : 53 + n;
            if (code is < 0 or (> 59 and < 1000))
            {
                s.WarnOnce("g10-form", line, $"G10 L2 P{n}: P is 1 to 6 for G54 to G59, or 0 for the external offset. It is left out.");
                return;
            }
            if (words.TryGetValue('A', out var aw) && HasRotary(s) && (s.Rotary ?? s.StartRotary(_dialect.HaasRules == true)) is { } rotary)
            {
                if (rotary.Work.Set(code, Angle(aw), isAdded: !s.Absolute, s.Moves.Count > 0))
                    SayLateAngle(line, s);
                if (!"XYZ".Any(words.ContainsKey))
                    return;
            }
            if (s.Axes is { } mill)
            {
                foreach (char letter in "ABC")
                {
                    if (words.TryGetValue(letter, out var angle) && mill.Work[letter].Set(code, Angle(angle), isAdded: !s.Absolute, s.Moves.Count > 0))
                        SayLateAngle(line, s);
                }
                if (!"XYZ".Any(words.ContainsKey))
                    return;
            }
            var old = s.WorkTable.GetValueOrDefault(code);
            double Axis(char a, double current) => words.TryGetValue(a, out var w)
                ? (s.Absolute ? Length(w, s) : current + Length(w, s))
                : current;
            s.SetWork(code, new Vec3(Axis('X', old.X), Axis('Y', old.Y), Axis('Z', old.Z)), line, added: !s.Absolute);
            return;
        }
        int? form = words.TryGetValue('L', out var l) ? (int)Math.Round(l.Value) : null;
        if (!words.TryGetValue('P', out var p) || !words.TryGetValue('R', out var r) || form is not int kind)
        {
            // The lengths of the tools (L10, L11) are not needed here, and the other forms set other things.
            if (form is null or 2 or 20 or 12 or 13 && FanucOrHaas(s) && "XYZABCR".Any(words.ContainsKey))
                s.WarnOnce("g10-form", line, form is null
                    ? (LocalText)"G10 without L is not read here: which offset it sets depends on the offset memory of the control. It is left out."
                    : $"G10 L{form} needs P, the number of the offset{(form is 12 or 13 ? (LocalText)", and R, its value" : "")}: it is left out.");
            return;
        }
        if (kind is not (12 or 13))
            return;
        int number = (int)Math.Round(p.Value);
        double value = Length(r, s);
        if (_dialect.HaasRules != false && !_dialect.HeidenhainCycles && !_dialect.PhilipsCycles && !s.IsWire)
        {
            // Haas Setting 40 (Tool Offset Measure): the D offsets hold radii or diameters.
            if (_options.HaasDiameterOffsets)
            {
                value /= 2;
                s.InfoOnce("haas-setting40", line, "G10 L12 / L13: R is read as a diameter (Haas Setting 40 DIAMETER, chosen in the setup).");
            }
            else if (_dialect.HaasRules == true)
            {
                s.InfoOnce("haas-setting40", line, "G10 L12 / L13: R is read as a radius (Haas Setting 40 RADIUS). If the machine is set to DIAMETER, choose it in the setup.");
            }
        }
        bool absolute = s.Absolute;
        var table = kind == 12 ? s.DGeometry : s.DWear;
        table[number] = absolute ? value : table.GetValueOrDefault(number) + value;
    }

    /// <summary>A comment-only line: a tool list entry "(T2 D=6. …)" or the description of the tool just called.</summary>
    private static void ReadToolComment(string comment, int line, State s)
    {
        var match = ToolAtCommentStart.Match(comment);
        if (match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int tool))
        {
            ReadDiameter(comment[match.Length..], tool, s);
            return;
        }
        if (s.ToolCommentWindow is { } window && line <= window.UntilLine && ReadDiameter(comment, window.Tool, s))
            s.ToolCommentWindow = null;
    }

    private static bool ReadDiameter(string comment, int tool, State s)
    {
        var definition = ToolDefinition.FromComment(tool, comment, s.Inch ? 25.4 : 1);
        if (definition is null)
            return false;
        s.Tools[tool] = definition;
        return true;
    }

    private static void RequireFeed(int line, State s)
    {
        if (s.Feed > 0)
            return;
        s.Error(line, s.LinuxCnc is { FeedForgotten: true }
            ? (LocalText)"Feed move without a feed rate (F): LinuxCNC forgets the F of before at each G94 and G95, and stops with an error."
            : "Feed move without a feed rate (F).");
    }

    /// <summary>G93: F is the time of one block, so each cutting block needs its own (B-64604EN/01, p. 79; Haas Mill NGC 2025, 7.1.50).</summary>
    private void RequireInverseTime(Dictionary<char, Word> words, int line, State s)
    {
        if (s.FeedMode == InverseTimeFeed && !s.Threading && s.Feed > 0 && !words.ContainsKey('F') && FanucOrHaas(s))
            s.Error(line, "G93 without F in this block: with inverse time feed every cutting block needs its own, and the control stops (Fanuc alarm PS1202). The F of before is used for the time.");
    }

    private double Length(Word w, State s)
    {
        double v = w.Value;
        if (_numbersWithoutPointAreIncrements && !w.HasDecimalPoint)
            v *= s.Inch ? _dialect.LeastIncrementInch : _dialect.LeastIncrementMetric;
        return s.Inch ? v * 25.4 : v;
    }

    private Vec3 Target(Dictionary<char, Word> words, State s)
    {
        double Axis(char letter, double current) =>
            words.TryGetValue(letter, out var w)
                ? (s.Absolute ? Length(w, s) : current + Length(w, s))
                : current;

        var p = s.Position;
        if (s.Polar && s.Plane == Plane.XY && (words.ContainsKey('X') || words.ContainsKey('Y')))
        {
            // G16 (Fanuc 0i-F, B-64604EN-2 4.1, parameter PCC = 0): X is the radius, Y the angle
            // (degrees, counter-clockwise from +X). Both are modal and start at 0 with G16. A radius
            // with G90 is measured from the program zero, with G91 from the current position; an
            // angle with G91 is added to the last one; without a radius the centre stays.
            var origin = s.PolarOrigin;
            double r = s.PolarRadius;
            if (words.TryGetValue('X', out var rw))
            {
                origin = s.Absolute ? Vec3.Zero : new Vec3(p.X, p.Y, 0);
                r = Length(rw, s);
            }
            double a = words.TryGetValue('Y', out var aw) ? (s.Absolute ? Angle(aw) : s.PolarAngle + Angle(aw)) : s.PolarAngle;
            s.PolarPending = (origin, r, a);
            double rad = a * Math.PI / 180;
            return new Vec3(origin.X + r * Math.Cos(rad), origin.Y + r * Math.Sin(rad), Axis('Z', p.Z));
        }
        return new Vec3(Axis('X', p.X), Axis('Y', p.Y), Axis('Z', p.Z));
    }

    /// <summary>An angle in degrees (G68 R, polar Y); without a point it may be in 0.001° steps.</summary>
    private double Angle(Word w) =>
        _numbersWithoutPointAreIncrements && !w.HasDecimalPoint ? w.Value * 0.001 : w.Value;

    /// <summary>
    /// A scaling factor (G51 P / I / J / K). Fanuc writes it without a point, in 0.001 (No. 5400 SCR = 1)
    /// or 0.00001 steps (SCR = 0) (B-64604EN-2 §6.11): 10 to 99999 is read in 0.001 (P2000 = 2), 100000
    /// and more in 0.00001 (P150000 = 1.5); below 10, and with a point (Haas), as written.
    /// </summary>
    private double Factor(Word w) =>
        w.HasDecimalPoint ? w.Value
        : Math.Abs(w.Value) >= 100000 ? w.Value * 0.00001
        : _numbersWithoutPointAreIncrements || Math.Abs(w.Value) >= 10 ? w.Value * 0.001
        : w.Value;

    /// <summary>
    /// G68 rotation, G51 scaling, G51.1 / G50.1 (and Haas G101 / G100) mirror: codes whose
    /// X / Y / Z are a centre or a mirror line, not a move. True when the block was one of them.
    /// </summary>
    private bool TransformCodes(List<int> gCodes, Dictionary<char, Word> words, int line, State s)
    {
        // A centre: the given coordinates (added to the current position with G91), the rest where the tool is.
        Vec3 Centre()
        {
            var p = s.Position;
            double At(char letter, double current) =>
                words.TryGetValue(letter, out var w) ? (s.Absolute ? Length(w, s) : current + Length(w, s)) : current;
            return new Vec3(At('X', p.X), At('Y', p.Y), At('Z', p.Z));
        }

        if (PlaneCodes(gCodes, words, line, s))
            return true;
        if (gCodes.Contains(544) && words.TryGetValue('P', out var p544) && Math.Abs(p544.Value) > 1e-9)
        {
            s.WarnOnce("g54.4", line, "G54.4 (workpiece setting error compensation) is not simulated: the measured error is not known.");
            return true;
        }
        if (gCodes.Contains(680))
        {
            // Fanuc B-64604EN-2 §6.12: under G51 the centre is scaled too, the angle is not.
            s.RotationCentre = s.Scaled(Centre());
            s.RotationPlane = s.Plane;
            double r = words.TryGetValue('R', out var rw) ? Angle(rw) : 0;
            s.RotationDegrees = s.Absolute ? r : s.RotationDegrees + r;
            if (!words.ContainsKey('R'))
                s.WarnOnce("g68-r", line, "G68 without R: the machine takes the angle from a parameter; 0° is used.");
            s.UpdateTransform();
            MirroredTurn(line, s);
            return true;
        }
        if (gCodes.Contains(510) && !s.IsWire)
        {
            if (_dialect.HaasRules != true && Math.Abs(s.RotationDegrees % 360) > 1e-12)
                s.WarnOnce("g51-order", line, "G51 while rotation (G68) is on: give the scaling first, then the rotation, and cancel them the other way round.");
            s.ScaleCentre = Centre();
            double all = words.TryGetValue('P', out var pw) ? Factor(pw) : 1;
            double F(char letter) => words.TryGetValue(letter, out var w) ? Factor(w) : all;
            s.ScaleFactors = new Vec3(F('I'), F('J'), F('K'));
            if (!words.ContainsKey('P') && !words.ContainsKey('I') && !words.ContainsKey('J') && !words.ContainsKey('K'))
                s.WarnOnce("g51-p", line, "G51 without P (or I / J / K): the machine takes the factor from a parameter; 1 is used.");
            else if (_dialect.HaasRules == false && words.Values.Any(w => w.Letter is 'P' or 'I' or 'J' or 'K' && w.HasDecimalPoint))
                s.Warning(line, "G51: Fanuc takes the factor without a decimal point (alarm PS0007), in 0.001 or 0.00001 steps.");
            else if (words.Values.Any(w => w.Letter is 'P' or 'I' or 'J' or 'K' && !w.HasDecimalPoint && Math.Abs(w.Value) >= 10))
                s.InfoOnce("g51-step", line, $"G51: factor ×{s.ScaleFactors.X:0.#####} (0.001 steps up to 99999, 0.00001 from 100000; the machine's step is parameter No. 5400 SCR).");
            if (s.ScaleFactors.X == 0 || s.ScaleFactors.Y == 0 || s.ScaleFactors.Z == 0)
            {
                s.Error(line, "G51: a scaling factor of 0; scaling is left off.");
                s.ScaleFactors = new Vec3(1, 1, 1);
            }
            s.UpdateTransform();
            return true;
        }
        if (gCodes.Contains(511) || gCodes.Contains(1010))
        {
            // The given axes are mirrored about the given coordinates (Haas: X0. about the work zero).
            // Fanuc B-64604EN §15.1: mirror first, then scaling, then rotation, so not inside those.
            // With one axis mirrored the rotation goes the other way: the whole figure is mirrored, rotation and all.
            if (gCodes.Contains(511) && (s.ScaleFactors != new Vec3(1, 1, 1) || Math.Abs(s.RotationDegrees % 360) > 1e-12))
                s.WarnOnce("g51.1-order", line, "G51.1 / G50.1 while scaling (G51) or rotation (G68) is on: give the mirror first and cancel it last.");
            var at = Centre();
            if (words.ContainsKey('X')) { s.MirrorX = true; s.MirrorAt = s.MirrorAt with { X = at.X }; }
            if (words.ContainsKey('Y')) { s.MirrorY = true; s.MirrorAt = s.MirrorAt with { Y = at.Y }; }
            if (words.ContainsKey('Z')) { s.MirrorZ = true; s.MirrorAt = s.MirrorAt with { Z = at.Z }; }
            s.UpdateTransform();
            MirroredTurn(line, s);
            return true;
        }
        if (gCodes.Contains(501) || gCodes.Contains(1000))
        {
            bool any = words.ContainsKey('X') || words.ContainsKey('Y') || words.ContainsKey('Z');
            if (!any || words.ContainsKey('X')) s.MirrorX = false;
            if (!any || words.ContainsKey('Y')) s.MirrorY = false;
            if (!any || words.ContainsKey('Z')) s.MirrorZ = false;
            s.UpdateTransform();
            return true;
        }
        return false;
    }

    /// <summary>Haas: the manual does not speak of G101 together with G68, so what is taken is said.</summary>
    private void MirroredTurn(int line, State s)
    {
        if (_dialect.HaasRules == true && s.Transform.PlaneDeterminant(s.RotationPlane) < 0 && Math.Abs(s.RotationDegrees % 360) > 1e-12)
            s.InfoOnce("haas-mirror-turn", line, "G101 and G68 together: the whole figure is mirrored, so it turns the other way (as on Fanuc; the Haas manual does not say it).");
    }

    /// <summary>The head goes up to its home: a rapid in Z to above the highest Z of the program.</summary>
    private static void GoHomeZ(int line, State s)
    {
        if (s.Axes is not null)
        {
            s.GoHomeOnMachine(line);
            return;
        }
        // Program coordinates of the safe height: a mirror or a scale in Z does not turn the head round.
        double z = s.Transform.IsIdentity ? s.SafeZ - s.Shift.Z : s.ToProgram(s.Transform.Apply(s.Position) with { Z = s.SafeZ - s.Shift.Z }).Z;
        if (s.Moves.Count == 0)
        {
            // Before the first move the tool is not anywhere known yet (the start point is only a
            // placeholder): home in Z just says where it is, so no move is drawn up from (0,0,0)
            // through the part.
            s.Position = s.Position with { Z = z };
            return;
        }
        if (s.IsUnderHome)
            AddLinear(MoveKind.Rapid, s.Position with { Z = z }, line, s);
    }

    private static readonly Regex ZWord = new(@"Z\s*([+-]?(?:\d+\.?\d*|\.\d+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex AnyZWord = new(@"(?<![A-Z])Z\s*[-+#\[.\d=]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Whether the program writes Z anywhere (comments left out).</summary>
    private static bool ProgramsZ(string[] lines)
    {
        foreach (string line in lines)
        {
            int semicolon = line.IndexOf(';');
            string code = Regex.Replace(semicolon >= 0 ? line[..semicolon] : line, @"\([^)]*\)?", " ");
            if (AnyZWord.IsMatch(code))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Where "machine home in Z" is drawn: 25 mm above the highest Z written in the program
    /// (comments left out), and at least 25 mm above Z0.
    /// </summary>
    private double SafeHeight(string[] lines, bool inch)
    {
        double highest = 0;
        foreach (string line in lines)
        {
            int semicolon = line.IndexOf(';');
            string code = Regex.Replace(semicolon >= 0 ? line[..semicolon] : line, @"\([^)]*\)?", " ");
            foreach (Match m in ZWord.Matches(code))
            {
                string number = m.Groups[1].Value;
                if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double z))
                    continue;
                if (_numbersWithoutPointAreIncrements && !number.Contains('.'))
                    z *= inch ? _dialect.LeastIncrementInch : _dialect.LeastIncrementMetric; // Z50000 is 50 mm
                highest = Math.Max(highest, inch ? z * 25.4 : z);
            }
        }
        return highest + 25;
    }

    private static void AddLinear(MoveKind kind, Vec3 target, int line, State s)
    {
        if (target.ApproximatelyEquals(s.Position) && !s.OtherFaceGoes(target) && !s.TurnsTable)
        {
            s.Position = target;
            return;
        }

        if (!s.GoesBackFromProbe(kind, target, line))
            s.Add(kind, s.Position, target, Vec3.Zero, line);
        s.Position = target;
    }

    /// <summary>The centre of an arc given with its radius (negative: the long way round); null when it does not reach.</summary>
    private (double U, double V)? RadiusCentre(double su, double sv, double eu, double ev, double r, MoveKind kind)
    {
        double du = eu - su, dv = ev - sv, d = Math.Sqrt(du * du + dv * dv);
        double half = d / 2, radius = Math.Abs(r);
        double h2 = radius * radius - half * half;
        if (h2 < 0 && half - radius > _dialect.ArcRadiusTolerance)
            return null;
        // CCW and short (R > 0) arcs have the centre left of the chord; CW or long arcs flip it.
        double side = (kind == MoveKind.ArcCounterClockwise ? 1 : -1) * (r >= 0 ? 1 : -1);
        double h = Math.Sqrt(Math.Max(0, h2));
        return (su + du / 2 + side * h * (-dv / d), sv + dv / 2 + side * h * (du / d));
    }

    private void AddArc(MoveKind kind, Dictionary<char, Word> words, int line, State s)
    {
        var start = s.Position;
        var end = Target(words, s);
        var (su, sv, _) = PlaneMap.ToUvw(start, s.Plane);
        var (eu, ev, _) = PlaneMap.ToUvw(end, s.Plane);

        // Centre offsets for the plane's u and v axes: G17 I/J, G18 K/I, G19 J/K.
        var (uLetter, vLetter) = s.Plane switch
        {
            Plane.XY => ('I', 'J'),
            Plane.ZX => ('K', 'I'),
            _ => ('J', 'K'),
        };

        double cu, cv;
        bool fitsAsPlaces = false;
        if (words.TryGetValue('R', out var rWord))
        {
            if (words.ContainsKey(uLetter) || words.ContainsKey(vLetter))
                s.Warning(line, "Arc has both R and I/J/K; R is used.");

            double r = Length(rWord, s);
            double du = eu - su, dv = ev - sv;
            double d = Math.Sqrt(du * du + dv * dv);
            if (d < ArcMath.FullCircleTolerance)
            {
                s.Error(line, "An R arc cannot be a full circle; use I/J/K.");
                s.Position = end;
                return;
            }

            if (RadiusCentre(su, sv, eu, ev, r, kind) is not var (ru, rv))
            {
                s.Error(line, $"Arc radius R{Math.Abs(r):0.###} is smaller than half the distance to the end point ({d / 2:0.###}).");
                s.Position = end;
                return;
            }
            (cu, cv) = (ru, rv);
        }
        else
        {
            bool hasU = words.TryGetValue(uLetter, out var uWord);
            bool hasV = words.TryGetValue(vLetter, out var vWord);
            double ou = hasU ? Length(uWord, s) : 0;
            double ov = hasV ? Length(vWord, s) : 0;
            if (_dialect.CharmillesWire && s.Absolute)
            {
                // Charmilles: absolute centres; an I or J left out keeps its last value (0 at the start).
                cu = hasU ? ou : s.LastCentreU;
                cv = hasV ? ov : s.LastCentreV;
                s.LastCentreU = cu;
                s.LastCentreV = cv;
            }
            else if (s.HhTangentCentre is (double tx, double ty))
            {
                (cu, cv) = (tx, ty); // G06 / G16
                s.HhTangentCentre = null;
            }
            else if (!hasU && !hasV && _dialect.HeidenhainCycles && s.Plane == Plane.XY && s.HhPole is (double px0, double py0))
            {
                // Heidenhain: the circle centre stays from the last I / J (CC).
                cu = px0;
                cv = py0;
            }
            else if (!hasU && !hasV)
            {
                s.Error(line, $"Arc needs a centre ({uLetter}/{vLetter}) or a radius (R).");
                s.Position = end;
                return;
            }
            else if (_dialect.HeidenhainCycles && s.Plane == Plane.XY && s.HhPole is (double hx, double hy))
            {
                cu = hx; // worked out from the I / J of this block already
                cv = hy;
            }
            else if (s.ArcCenterAbsolute)
            {
                var (pu, pv, _) = PlaneMap.ToUvw(s.Position, s.Plane);
                s.Centres.PlacesUsed = true;
                // Absolute centres; with G91 (Heidenhain, Philips) they are from the start point.
                bool fromStart = !s.Absolute && _dialect.ArcCentersAbsolute;
                cu = hasU ? (fromStart ? pu + ou : ou) : pu;
                cv = hasV ? (fromStart ? pv + ov : ov) : pv;
            }
            else
            {
                cu = su + ou;
                cv = sv + ov;
                fitsAsPlaces = s.Absolute && FitsAsPlace(hasU ? ou : su, hasV ? ov : sv);
                if (!fitsAsPlaces)
                    s.Centres.OthersThanPlaces = true;
            }
        }

        bool FitsAsPlace(double u, double v)
        {
            double from = Math.Sqrt((u - su) * (u - su) + (v - sv) * (v - sv)), to = Math.Sqrt((u - eu) * (u - eu) + (v - ev) * (v - ev));
            return from > _dialect.ArcRadiusTolerance && Math.Abs(from - to) <= _dialect.ArcRadiusTolerance;
        }

        if (Math.Abs(cu - su) < 1e-12 && Math.Abs(cv - sv) < 1e-12)
        {
            s.Error(line, "Arc centre coincides with the start point (zero radius).");
            if (fitsAsPlaces)
                s.Centres.Wrong(line);
            s.Position = end;
            return;
        }
        // The centre at the start's height across the plane (it matters for G18 / G19 and measuring).
        var center = PlaneMap.FromUvw(cu, cv, PlaneMap.ToUvw(start, s.Plane).W, s.Plane);
        if (s.ArcTurns > 1)
        {
            // LinuxCNC P: whole turns before the arc to the end point.
            double part = Math.Abs(ArcMath.Sweep(new Move(0, line, kind, start, end, center, s.Plane, 0, 0, 0, CutterCompensation.Off))) * 180 / Math.PI;
            s.HhArcDegrees = part + 360.0 * (s.ArcTurns - 1);
            s.ArcTurns = 1;
        }
        if (s.HhArcDegrees is double degrees)
        {
            // The whole turns of a helix first; what is left of the angle is the arc below.
            int turns = (int)Math.Ceiling(degrees / 360 - 1e-9) - 1;
            var rise = PlaneMap.FromUvw(0, 0, (PlaneMap.ToUvw(end, s.Plane).W - PlaneMap.ToUvw(start, s.Plane).W) * 360 / degrees, s.Plane);
            for (int k = 0; k < turns; k++)
            {
                s.Add(kind, start, start + rise, center, line);
                start += rise;
                center += rise;
            }
        }
        var move = s.Add(kind, start, end, center, line);
        var (r0, r1) = ArcMath.Radii(move);
        double radiusError = Math.Abs(r0 - r1);
        // LinuxCNC: 0.005 mm or 0.1 % of the radius, whichever is more, but never over 0.5 mm.
        double allowed = _dialect.LinuxCnc ? Math.Clamp(r0 * 0.001, _dialect.ArcRadiusTolerance, 0.5) : _dialect.ArcRadiusTolerance;
        if (radiusError > allowed)
        {
            if (fitsAsPlaces)
                s.Centres.Wrong(line);
            // Show radii in the block's units and compare the unrounded error to the limit in mm.
            double scale = s.Inch ? 1 / 25.4 : 1;
            string unit = s.Inch ? "in" : "mm";
            s.Error(line, $"Arc end point is not on the circle: start radius {r0 * scale:0.######} {unit}, end radius {r1 * scale:0.######} {unit}. Difference {radiusError:0.#######} mm exceeds {allowed:0.#######} mm.");
        }
        s.Position = end;
    }

    private static string FormatG(int tenths) =>
        tenths % 10 == 0
            ? string.Create(CultureInfo.InvariantCulture, $"G{tenths / 10}")
            : string.Create(CultureInfo.InvariantCulture, $"G{tenths / 10}.{tenths % 10}");

    private sealed partial class State : IMacroVariables
    {
        /// <summary>LinuxCNC: its parameters and what only it has; null for the other controls.</summary>
        public LinuxCncState? LinuxCnc { get; set; }

        /// <summary>LinuxCNC G41.1 / G42.1 D: the cutter radius the program gives, mm.</summary>
        public double? CutterRadius { get; set; }

        /// <summary>The pause at the bottom of a cycle that has one (P), seconds.</summary>
        public double CycleDwell { get; set; }

        /// <summary>LinuxCNC G2 / G3 P: the turns of the arc of this block.</summary>
        public int ArcTurns { get; set; } = 1;

        /// <summary>A probing move (G31, LinuxCNC G38): it does not cut.</summary>
        public bool Probing { get; set; }

        /// <summary>Changes the coordinate system (LinuxCNC: offsets, G92, its rotation) and leaves the tool where it is.</summary>
        public void Reframe(Action change)
        {
            var shown = Transform.Apply(Position) + Shift;
            change();
            UpdateShift();
            // The rotation goes about the origin of the coordinate system, before G92.
            RotationCentre = new Vec3(-G92Shift.X, -G92Shift.Y, 0);
            RotationDegrees = LinuxCnc?.Rotations.GetValueOrDefault(WorkCode) ?? 0;
            UpdateTransform(rebase: false);
            Position = _inverse.Apply(shown - Shift);
        }

        /// <summary>The cutter radius of a tool from the program, the setup or the tool table, mm.</summary>
        public double? KnownToolRadius(int tool) =>
            DGeometry.TryGetValue(tool, out double radius) ? radius
                : _options.CutterRadii.TryGetValue(tool, out double set) ? set
                : ToolDiameter(tool) / 2;

        /// <summary>
        /// The diameter of a tool: of its CUTSIGHT comment, of the folder of the CAM program, as set by hand for this program, of what the program
        /// says, or else of the tool table, which is the same for every program.
        /// </summary>
        public double? ToolDiameter(int tool) =>
            _options.Tools.TryGetValue(tool, out var configured) && (!Tools.ContainsKey(tool) || !FromToolTable(tool)) ? configured.Diameter
                : Tools.TryGetValue(tool, out var own) ? own.Diameter : null;

        /// <summary>A tool of the options that is not for this program alone.</summary>
        private bool FromToolTable(int tool) => Settings?.Tools.ContainsKey(tool) != true && !_options.CamTools.Contains(tool) && !_options.SetTools.Contains(tool);

        private readonly HashSet<string> _warned = new();

        private InterpreterOptions _options;

        public State(InterpreterOptions options)
        {
            Use(options);
            Position = options.InitialPosition ?? Vec3.Zero;
        }

        /// <summary>Takes the options over, before the first block.</summary>
        [MemberNotNull(nameof(_options))]
        public void Use(InterpreterOptions options)
        {
            _options = options;
            WorkTable.Clear();
            foreach (var (code, offset) in options.WorkOffsets)
                WorkTable[code] = offset;
        }

        /// <summary>What the program's CUTSIGHT comments set (already part of the options), for messages.</summary>
        public ProgramSettings? Settings { get; init; }

        public Dictionary<int, double> DGeometry { get; } = new();
        public Dictionary<int, double> DWear { get; } = new();
        public Dictionary<int, ToolDefinition> Tools { get; } = new();
        public int? ActiveD { get; set; }

        /// <summary>G43 / G44 in force.</summary>
        public bool LengthOn { get; set; }

        /// <summary>The last H on a mill; H0 is no length.</summary>
        public int LengthRegister { get; set; }
        public (int Tool, int UntilLine)? ToolCommentWindow { get; set; }

        public List<Move> Moves { get; } = new();

        // Number of programmed moves completed when the pause starts (zero before the first move).
        public Dictionary<int, double> Dwells { get; } = new();

        public void Dwell(double seconds, int line)
        {
            if (!double.IsFinite(seconds) || seconds < 0 || seconds >= TimeSpan.MaxValue.TotalSeconds)
            {
                Error(line, "G04: invalid dwell duration.");
                return;
            }
            Dwells[Moves.Count] = Dwells.GetValueOrDefault(Moves.Count) + seconds;
        }
        public List<Diagnostic> Diagnostics { get; } = new();

        /// <summary>The blank the program gives, mm.</summary>
        public Bounds3? Blank { get; private set; }

        private (int Line, LocalText Text)? _blankNote;

        /// <summary>Keeps the blank between two opposite corners (mm); one without a volume is named and left out.</summary>
        public void SetBlank(int line, string codes, Vec3 a, Vec3 b)
        {
            var min = Vec3.Min(a, b);
            var size = Vec3.Max(a, b) - min;
            LocalText text = $"Blank ({codes}): {size.X:0.###} × {size.Y:0.###} × {size.Z:0.###} mm, from X{min.X:0.###} Y{min.Y:0.###} Z{min.Z:0.###}.";
            if (!(size.X > 1e-6 && size.Y > 1e-6 && size.Z > 1e-6))
            {
                InfoOnce("blank", line, $"{text} It has no volume and is left out.");
                return;
            }
            Blank = new Bounds3(min, min + size);
            _blankNote = (line, text);
        }

        /// <summary>Says what the blank is and, once the path is known, whether it is the stock.</summary>
        public void DescribeBlank(LocalText use)
        {
            if (_blankNote is var (line, text))
                Info(line, $"{text} {use}");
        }

        public Vec3 Position { get; set; }
        public int Motion { get; set; } = MotionRapid;
        public int Cycle { get; set; }
        public double CycleInitialZ { get; set; }
        public double? CycleR { get; set; }
        public double? CycleBottom { get; set; }
        public double? CycleQ { get; set; }
        public bool ReturnToInitial { get; set; } = true;

        /// <summary>The program has G98 or G99.</summary>
        public bool ReturnLevelGiven { get; set; }

        /// <summary>LinuxCNC, @ and ^ of this block with G91: how much farther (mm) and how many degrees on, again at each repeat of a cycle.</summary>
        public (double Radius, double Angle)? LinuxCncPolarStep { get; set; }

        /// <summary>G80 or a motion G-code ends the cycle and forgets its R, Z and Q.</summary>
        public void EndCycle()
        {
            Cycle = 0;
            CycleR = CycleBottom = CycleQ = null;
            CycleDwell = 0;
            CyclePecks = null;
            CycleFullRetract = null;
        }

        /// <summary>Haas pecks: first, reduction per peck, minimum (G73 / G83 I J K); Philips G83 K / I.</summary>
        public PeckPlan? CyclePecks { get; set; }

        /// <summary>Haas G73 with Q and K: back to R each time the depth drilled reaches K.</summary>
        public double? CycleFullRetract { get; set; }

        /// <summary>M97: the call is to a block N… of this program.</summary>
        public bool CallLocal { get; set; }

        /// <summary>M99 P…: back to the block N… of the calling program.</summary>
        public int? ReturnSequence { get; set; }

        /// <summary>M98 P with more than 4 digits: the other reading (program, times) if the first is not found.</summary>
        public (int Program, int Repeats)? CallAlternative { get; set; }

        /// <summary>The line being run, for messages from macro variables.</summary>
        public int CurrentLine { get; set; }
        public Plane Plane { get; set; } = Plane.XY;

        // Programmable transforms, applied to every move: mirror (and the wire's XY exchange),
        // then scaling, then rotation. Positions stay as programmed; the moves are transformed.
        public bool MirrorX { get; set; }
        public bool MirrorY { get; set; }
        public bool MirrorZ { get; set; }
        public Vec3 MirrorAt { get; set; }
        public bool ExchangeXY { get; set; }
        public Vec3 ScaleFactors { get; set; } = new(1, 1, 1);
        public Vec3 ScaleCentre { get; set; }
        public double RotationDegrees { get; set; }
        public Vec3 RotationCentre { get; set; }
        public Plane RotationPlane { get; set; } = Plane.XY;
        public bool Polar { get; set; }

        /// <summary>G16: the centre, radius and angle of the last polar command (modal; 0 after G16).</summary>
        public Vec3 PolarOrigin { get; set; }
        public double PolarRadius { get; set; }
        public double PolarAngle { get; set; }

        /// <summary>The polar values of the block being run, kept once it has run.</summary>
        public (Vec3 Origin, double Radius, double Angle)? PolarPending { get; set; }

        /// <summary>The polar values of a move that is made hold for the next one, in a repeat of a cycle too.</summary>
        public void KeepPolar()
        {
            if (PolarPending is { } polar)
                (PolarOrigin, PolarRadius, PolarAngle) = polar;
            PolarPending = null;
        }

        /// <summary>Where the last G92 put the program (the wire's mirror and rotation centre).</summary>
        public Vec3 G92Point { get; set; }

        public Affine3 Transform { get; private set; } = Affine3.Identity;

        public void UpdateTransform(bool rebase = true)
        {
            // Changing the frame must not move the tool. Express the physical position in
            // the new frame before resolving omitted axes, incremental targets and arc centres.
            var t = Affine3.Identity;
            var inverse = Affine3.Identity;
            foreach (var part in PartsInOrder())
            {
                if (StepOf(part) is not { } map)
                    continue;
                t = t.Then(map.Step);
                inverse = map.Undo.Then(inverse);
            }
            if (rebase && t != Transform)
            {
                Position = inverse.Apply(Transform.Apply(Position));
                Lean = inverse.ApplyLinear(Transform.ApplyLinear(Lean));
            }
            Transform = t;
            _inverse = inverse;
        }

        private Affine3 _inverse = Affine3.Identity;

        /// <summary>How the control puts mirror, scaling and rotation together.</summary>
        public FrameOrder Order { get; set; }

        /// <summary>Heidenhain: the transformations that are on, in the order they were programmed.</summary>
        public ImmutableArray<FramePart> Built { get; set; } = [];

        /// <summary>Heidenhain: the datum shift as it was written (cycle 7); <see cref="LocalShift"/> is where it leads.</summary>
        public Vec3 HhShift { get; set; }

        /// <summary>The parts in the order they work on a programmed point.</summary>
        private IEnumerable<FramePart> PartsInOrder() => (IsWire ? FrameOrder.MirrorScaleTurn : Order) switch
        {
            FrameOrder.ScaleTurnMirror => [FramePart.Scale, FramePart.Turn, FramePart.Mirror],
            FrameOrder.AsProgrammed => Built.Reverse().Where(p => p != FramePart.Shift),
            _ => [FramePart.Exchange, FramePart.Mirror, FramePart.Scale, FramePart.Turn],
        };

        /// <summary>What a part does to a point, and the way back; null when it is off.</summary>
        private (Affine3 Step, Affine3 Undo)? StepOf(FramePart part)
        {
            switch (part)
            {
                case FramePart.Exchange when ExchangeXY:
                    var exchange = Affine3.ExchangeXY(G92Point);
                    return (exchange, exchange);
                case FramePart.Mirror when MirrorX || MirrorY || MirrorZ:
                    var mirror = Affine3.Scaling(new Vec3(MirrorX ? -1 : 1, MirrorY ? -1 : 1, MirrorZ ? -1 : 1), IsWire ? G92Point : MirrorAt);
                    return (mirror, mirror);
                case FramePart.Scale when ScaleFactors != new Vec3(1, 1, 1):
                    var reciprocal = new Vec3(1 / ScaleFactors.X, 1 / ScaleFactors.Y, 1 / ScaleFactors.Z);
                    return (Affine3.Scaling(ScaleFactors, ScaleCentre), Affine3.Scaling(reciprocal, ScaleCentre));
                case FramePart.Turn when Math.Abs(RotationDegrees % 360) > 1e-12:
                    var centre = IsWire ? G92Point : RotationCentre;
                    return (Affine3.Rotation(RotationDegrees, centre, RotationPlane), Affine3.Rotation(-RotationDegrees, centre, RotationPlane));
                default:
                    return null;
            }
        }

        /// <summary>A point as the scaling in force moves it.</summary>
        public Vec3 Scaled(Vec3 point) => StepOf(FramePart.Scale)?.Step.Apply(point) ?? point;

        /// <summary>
        /// Heidenhain: a transformation was given or reset. Each one stands in the coordinates of those programmed before it
        /// (TNC 640 ISO manual 9/2016, p. 122–123), the datum shift too: after a rotation it goes along the turned axes.
        /// </summary>
        public void Build(FramePart part, bool isOn, int line)
        {
            int at = Built.IndexOf(part);
            if (isOn && at >= 0 && at < Built.Length - 1)
                InfoOnce("hh-frame-order", line, "A transformation (cycle 7, 8, 10, 11) is changed while one programmed after it is on: it is taken to keep its place in the order. Resetting them in reverse order first leaves no doubt.");
            if (isOn && at < 0)
                Built = Built.Add(part);
            else if (!isOn && at >= 0)
                Built = Built.RemoveAt(at);
            UpdateTransform();
            var shift = HhShift;
            for (int i = Built.IndexOf(FramePart.Shift) - 1; i >= 0; i--)
                shift = StepOf(Built[i])?.Step.Apply(shift) ?? shift; // all of them are about the datum
            ShiftDatum(shift);
        }

        /// <summary>A new local datum shift that leaves the tool where it is.</summary>
        public void ShiftDatum(Vec3 shift)
        {
            LocalShift = shift;
            UpdateShift();
        }
        public bool Absolute { get; set; } = true;
        public bool ArcCenterAbsolute { get; set; }

        /// <summary>Heidenhain Q parameters (as written, program units).</summary>
        public Dictionary<int, double> Q { get; } = new();

        /// <summary>
        /// Heidenhain Q n as a program reads it: what the program has given it, or for Q108 to Q114 what the control sets (TNC 640 ISO
        /// programming 9/2016, p. 378–380). One that nothing gives a value is 0 here, and that is said: the path may be another one.
        /// </summary>
        public double QValueOf(int n)
        {
            if (Q.TryGetValue(n, out double value))
                return value;
            if (IsUndefined(n))
            {
                WarnOnce($"q-undefined-{n}", CurrentLine, $"Q{n} is undefined here (SET UNDEFINED): 0 is used in this block.");
                return 0;
            }
            switch (n)
            {
                case 108 when KnownToolRadius(Tool) is double radius:
                    return radius / (Inch ? 25.4 : 1);
                case 109:
                    return Plane switch { Plane.XY => 2, Plane.ZX => 1, _ => 0 };
                case 110 when Turn != SpindleTurn.Stopped:
                    return Turn == SpindleTurn.Clockwise ? 0 : 1;
                case 113:
                    return Inch ? 1 : 0;
                case >= 120 and <= 122:
                    return 0; // the rotary axes of a tilted plane: where they are is not asked here
                case 108:
                    WarnOnce("q108", CurrentLine, $"Q108 is the radius of the tool, and that of T{Tool} is not known here: 0 is used, so the path is another one than on the machine. Set the tool, for example (CUTSIGHT T{Tool} D10).");
                    return 0;
                case >= 100 and <= 199:
                    WarnOnce($"q-{n}", CurrentLine, $"Q{n} gets its value from the control (tool length, machine, probe), which is not known here: 0 is used, so the path may be another one than on the machine.");
                    return 0;
                default:
                    WarnOnce($"q-{n}", CurrentLine, $"Q{n} has no value here: 0 is used. On the control it may have what another program left in it, and a move with a parameter that has no value is not made.");
                    return 0;
            }
        }

        private readonly HashSet<int> _undefined = [];

        /// <summary>FN 0: Q n SET UNDEFINED: it has no value until the program gives it one again.</summary>
        public void Undefine(int n)
        {
            Q.Remove(n);
            _undefined.Add(n);
        }

        public bool IsUndefined(int n) => _undefined.Contains(n) && !Q.ContainsKey(n);

        /// <summary>D09 P01 +Q5 IS DEFINED. One that the program has not touched is taken as undefined, and that is said.</summary>
        private bool IsDefined(int n)
        {
            if (Q.ContainsKey(n) || n is >= 100 and <= 199) // those the control sets
                return true;
            if (!_undefined.Contains(n))
                WarnOnce($"q-defined-{n}", CurrentLine, $"Q{n} gets no value before this question (IS DEFINED / IS UNDEFINED): it is assumed to be undefined. On the control it may have what another program left in it.");
            return false;
        }

        /// <summary>The Q parameters written since the last Heidenhain cycle definition: the others are left from cycles before.</summary>
        public HashSet<int> HhCycleGiven { get; } = [];
        public int? HeidenhainCycle { get; set; }

        /// <summary>The label of the program that G39 / cycle 12 runs at a cycle call; null when it is not there.</summary>
        public int? CycleProgram { get; set; }

        /// <summary>Heidenhain pole / circle centre (CC), program coordinates, mm.</summary>
        public (double X, double Y)? HhPole { get; set; }

        /// <summary>A circle centre with Z (CC X… Z…), in the coordinates of its plane; null when the centre is in XY.</summary>
        public (Plane Plane, double U, double V)? HhPlanePole { get; set; }

        /// <summary>The plane to go back to after an arc about <see cref="HhPlanePole"/>.</summary>
        public Plane? HhPlaneBack { get; set; }

        /// <summary>Heidenhain: the direction of the last arc (G02 / G03, in tenths), for G05 / G15.</summary>
        public int? HhLastArc { get; set; }

        /// <summary>Heidenhain G06 / G16 in force: arcs tangent to the move before.</summary>
        public bool HhTangent { get; set; }

        /// <summary>The centre worked out for a G06 / G16 arc; the pole stays as it is.</summary>
        public (double X, double Y)? HhTangentCentre { get; set; }

        /// <summary>Heidenhain polar motion in force: G10, G11, G12, G13 (tenths), or null.</summary>
        public int? HhPolar { get; set; }

        /// <summary>Heidenhain: the angle of this block's polar arc when it is more than a turn (a helix), degrees.</summary>
        public double? HhArcDegrees { get; set; }

        /// <summary>Heidenhain L n,r: label and repeats, for the main loop.</summary>
        public (int Label, int Repeats)? LabelCall { get; set; }

        /// <summary>Heidenhain G98 L0: the end of a label subprogram.</summary>
        public bool LabelEnd { get; set; }

        public bool ModalCycleCall { get; set; }
        public bool CycleCallNow { get; set; }

        /// <summary>CYCL CALL POS, or G79 with a position: where the cycle of this block runs.</summary>
        public CycleCallPosition? CycleCallAt { get; set; }

        /// <summary>A Heidenhain G220 / G221 read, but not run yet.</summary>
        public (int Pattern, int Line)? HhPattern { get; set; }

        public PhilipsCycle? PhilipsCycle { get; set; }

        /// <summary>Philips E parameters (as written, program units).</summary>
        public Dictionary<int, double> E { get; } = new();

        /// <summary>Philips G78 points: the coordinates that were given (mm, from the datum).</summary>
        public Dictionary<int, (double? X, double? Y, double? Z)> PhilipsPoints { get; } = new();

        /// <summary>Set by G14, G22, G23 and G29 in the block just executed.</summary>
        public PhilipsJump? PhilipsJump { get; set; }

        /// <summary>The datum shift in force when G73 switched mirror image or scaling on.</summary>
        public Vec3 PhilipsScaledFrom { get; set; }
        public bool PhilipsApproachPending { get; set; }

        /// <summary>Philips: the last block with G40; what moves in it leaves the contour where the offsets meet (p. 6-15).</summary>
        public int? PhilipsCancelLine { get; set; }
        public bool PhilipsCorners { get; set; }

        /// <summary>Heidenhain M97 / M98: the block they are in and what they ask for at its end.</summary>
        public (int Line, CompensationCorner Corner)? HhCorner { get; set; }

        /// <summary>Heidenhain G270: Q390 – Q394 tell how the contour train G125 begins and ends.</summary>
        public bool HhTrainData { get; set; }

        /// <summary>Heidenhain M120 LA: blocks looked ahead in the compensation, until G40; 0 without it.</summary>
        public int HhLookAhead { get; set; }
        public int? PhilipsApproach { get; set; }

        /// <summary>G43: −1 (stop before the point), G44: +1 (beyond it).</summary>
        public int PhilipsApproachSide { get; set; } = -1;

        /// <summary>Philips G43 / G44 in force (modal, group D with G40–G42): −1, +1, or 0 when off.</summary>
        public int PhilipsAxisMode { get; set; }

        /// <summary>The programmed point (program coordinates) while G43 / G44 is in force; the tool tip is beside it.</summary>
        public Vec3? PhilipsProgrammed { get; set; }

        /// <summary>A G40 after G43 / G44: the next move takes the tool tip back onto the programmed point in X and Y.</summary>
        public bool PhilipsCancelPending { get; set; }

        /// <summary>The Z of the last G79 (the surface), for a next move in the plane alone; null otherwise.</summary>
        public double? PhilipsAfterCycleZ { get; set; }

        /// <summary>Where the approach would end without its stop: as shown, and in program coordinates.</summary>
        public (Vec3 Shown, Vec3 Programmed)? PhilipsApproachTarget { get; set; }

        /// <summary>The tool radius for a G43 / G44 approach, with or without compensation in force.</summary>
        public double ApproachRadius(int line)
        {
            var saved = Compensation;
            Compensation = CutterCompensation.Left;
            double r = Math.Abs(CompensationRadius(line));
            Compensation = saved;
            return r;
        }

        /// <summary>The last move made again with the compensation now in force (a lead-in found afterwards).</summary>
        public void CompensateLastMove(int line)
        {
            _options.CancellationToken.ThrowIfCancellationRequested();
            var compensation = Compensation;
            double radius = CompensationRadius(line);
            if (radius < 0)
            {
                compensation = compensation == CutterCompensation.Left ? CutterCompensation.Right : CutterCompensation.Left;
                radius = -radius;
            }
            if (Transform.PlaneDeterminant(Moves[^1].Plane) < 0 && compensation != CutterCompensation.Off)
                compensation = compensation == CutterCompensation.Left ? CutterCompensation.Right : CutterCompensation.Left;
            Moves[^1] = Moves[^1] with { Compensation = compensation, CompensationRadius = radius, MeetsAtCorner = false };
        }
        public double? PhilipsSurface { get; set; }

        /// <summary>Philips G64: the blocks since the last known point; null while the calculations are off (G63).</summary>
        public List<GeometryBlock>? Geometry { get; set; }
        public bool Inch { get; set; }
        /// <summary>F as in force: mm/min, mm per revolution (G95) or 1/min (G93).</summary>
        public double Feed { get; set; }
        public int FeedMode { get; set; } = FeedPerMinute;

        /// <summary>F in mm/min: with G95 times the spindle speed.</summary>
        public double MinuteFeed(int line)
        {
            if (FeedMode != FeedPerRevolution)
                return Feed;
            if (Spindle > 0)
                return Feed * Spindle;
            if (Feed > 0)
                WarnOnce("g95-speed", line, "Feed per revolution (G95) without a spindle speed (S): the machine does not move; the feed is read as mm/min.");
            return Feed;
        }
        public double Spindle { get; set; }

        /// <summary>Philips: inside a drawing for the control's screen; the motion code that holds again after it.</summary>
        public int? PhilipsDrawing { get; set; }

        /// <summary>G33 on a mill: F is the lead of a thread.</summary>
        public bool Threading { get; set; }

        /// <summary>G96 on a mill: S is a cutting speed.</summary>
        public bool SurfaceSpeedOn { get; set; }

        /// <summary>The point that the last G28 or G30 went through, in the program's coordinates, for G29.</summary>
        public Vec3? ReferenceVia { get; set; }

        public SpindleTurn Turn { get; set; }

        /// <summary>A lathe: M22, until M21.</summary>
        public bool TailstockBack { get; set; }

        /// <summary>M03 / M04, also with the coolant (M13 / M14): they work before the moves of their block.</summary>
        /// <summary>M13 and M14 have nothing to do with the spindle (Haas).</summary>
        public bool BrakeCodes { get; set; }

        public void StartSpindle(List<int> mCodes)
        {
            // M13 / M14 are the spindle with coolant, except on a Haas, where they are the brake of an axis.
            foreach (int m in mCodes.Where(m => m is 3 or 4 || !BrakeCodes))
                Turn = m is 3 or 13 ? SpindleTurn.Clockwise : m is 4 or 14 ? SpindleTurn.CounterClockwise : Turn;
        }
        public int Tool { get; set; }
        public int PendingTool { get; set; }
        public CutterCompensation Compensation { get; set; }
        public bool Ended { get; set; }

        public List<ToolChange> ToolChanges { get; } = new();

        /// <summary>After a tool change until Z is given: the first move that was not looked at yet.</summary>
        public int? NoZSinceChange { get; set; }

        /// <summary>Height shown for "home in Z" (G53 Z…, G28 Z…), in G54 coordinates, mm.</summary>
        public double SafeZ { get; set; } = 25;

        /// <summary>The head stands lower than its home.</summary>
        public bool IsUnderHome => Transform.Apply(Position).Z < SafeZ - Shift.Z - 1e-9;

        /// <summary>A mill whose program writes Z: the head starts at home and goes home on M6.</summary>
        public bool HeadHomeAtStart { get; set; }

        // ---- wire EDM

        /// <summary>Set for a wire program: its header and taper heights.</summary>
        public WireSetup? Wire { get; set; }

        public bool IsWire => Wire is not null;

        /// <summary>Wire: the cutting condition in force, as written (C002, S2).</summary>
        public string? Condition { get; set; }

        /// <summary>Sodick M06: no EDM power during the moves of this block.</summary>
        public bool NoDischarge { get; set; }

        /// <summary>Sodick G11 / G12: skip the blocks marked "/" (on) or run them (off, as set on the machine).</summary>
        public bool BlockSkip { get; set; }

        /// <summary>Sodick G29 / G129 … G929: the main (0) and sub-reference points 1–9.</summary>
        public Dictionary<int, Vec3> ReferencePoints { get; } = new();

        /// <summary>Sodick G83: H registers given a value by the program.</summary>
        public Dictionary<int, double> RegisterOverrides { get; } = new();

        /// <summary>Charmilles: the D offsets are in the machine's table, not in the program.</summary>
        public bool WireOffsetsOnMachine { get; set; }

        /// <summary>Charmilles: taper mode (G28 / G29 / G30) on; A is allowed only then.</summary>
        public bool TaperMode { get; set; }

        /// <summary>Charmilles: in absolute mode I / J stay from the last arc (0 at the start).</summary>
        public double LastCentreU { get; set; }

        public double LastCentreV { get; set; }

        /// <summary>Charmilles: the wire diameter (default 0.25, a (D0.30) comment, or Tools).</summary>
        public double CharmillesWireDiameter { get; set; }

        /// <summary>Charmilles: the offset G41 / G42 apply, half the diameter plus the gap.</summary>
        public double CharmillesOffset { get; set; }

        /// <summary>Charmilles: the part height (H) the program started with.</summary>
        public double? PartHeight { get; set; }

        /// <summary>Taper angle from G51 (+) / G52 (−), degrees; 0 when off.</summary>
        public double TaperAngle { get; set; }

        /// <summary>Taper direction: 1 for G51, -1 for G52, 0 off (G50).</summary>
        public int TaperSide { get; set; }

        /// <summary>Whether the wire is through the part (after T91, before T90).</summary>
        public bool WireThreaded { get; set; } = true;

        /// <summary>The program has cut the wire: from there on it cuts only after threading.</summary>
        public bool WireWasCut { get; set; }

        /// <summary>Corners asked for at the end of a move (Sodick G01 … R; Fanuc and Haas ,R and ,C; Heidenhain G24–G27).</summary>
        public Dictionary<int, CornerCut> Corners { get; } = new();

        /// <summary>How often the program has asked for a value to decide where it goes on.</summary>
        public long Asked { get; set; }

        /// <summary>How often a variable or a work offset has got another value.</summary>
        public long Changes { get; private set; }

        /// <summary>Fanuc: the names of programs, by the number that stands for them here.</summary>
        public Dictionary<int, string> ProgramNames { get; } = [];

        /// <summary>A Haas G150 whose outline subprogram is running.</summary>
        public HaasPocket? Pocket { get; set; }

        /// <summary>Heidenhain cycle 14 (G37), SEL CONTOUR or CONTOUR DEF: the contour of the SL cycles.</summary>
        public ContourChoice? Contour { get; set; }

        /// <summary>DECLARE CONTOUR in the block just executed: its subprogram is to run.</summary>
        public ContourDeclaration? Declared { get; set; }

        /// <summary>The worked-out coordinates of FK blocks, by <see cref="KlartextFk.Variable"/>.</summary>
        public Dictionary<int, double> FkValues { get; } = new();

        /// <summary>A Heidenhain SL cycle whose contour subprograms are running.</summary>
        public ContourCycle? ContourCycle { get; set; }

        /// <summary>The points for CYCL CALL PAT, mm.</summary>
        public IReadOnlyList<Vec3>? Pattern { get; set; }

        public PatternRun? PatternRun { get; set; }

        // ---- custom macro B

        /// <summary>Arguments of a G65 call made by the block just executed (#1–#33).</summary>
        public MacroArguments? CallArgs { get; set; }

        /// <summary>The words of a G65 / G66 that has I, J or K more than once, in the order written.</summary>
        public IReadOnlyList<Word>? RepeatedArguments { get; set; }

        private readonly Stack<double?[]> _locals = new([new double?[34]]);
        private readonly Stack<List<(int Id, int Pc)>> _loops = new([new List<(int Id, int Pc)>()]);
        private readonly Dictionary<int, double?> _common = new();

        /// <summary>Open WHILE loops of the program level running now.</summary>
        public List<(int Id, int Pc)> Loops => _loops.Peek();

        /// <summary>How deep in G65 / G66 macro calls (1 = the main program's locals).</summary>
        public int MacroDepth => _locals.Count;

        public ModalMacroCall? ModalMacro { get; set; }

        public void EnterSubprogram(MacroArguments? macroArgs)
        {
            _loops.Push(new List<(int Id, int Pc)>()); // WHILE / END nesting is per program
            if (macroArgs is not null)
            {
                // M98 shares the caller's local variables
                _locals.Push((double?[])macroArgs.Values.Clone());
                _uncertainLocals.Push([.. macroArgs.Uncertain]);
            }
        }

        public void LeaveSubprogram(bool macro)
        {
            LeaveWays();
            if (_loops.Count > 1)
                _loops.Pop();
            if (macro && _locals.Count > 1)
            {
                _locals.Pop();
                _uncertainLocals.Pop();
            }
        }

        double? IMacroVariables.Get(int n) => GetVariable(n);

        public double? GetVariable(int n)
        {
            UncertainRead |= IsUncertain(n);
            if (Lathe is { RadiusX: true } && n is 5001 or 5041 or 5061)
                WarnOnce("g171-position", CurrentLine, $"#{n} with G171 on: whether the control gives X as a radius or as a diameter here is not in the manual; it is assumed to be a diameter. Check it on the machine.");
            if (SkipLine is int skipped && n is >= 5061 and <= 5063)
                return SkipPoint(n, skipped);
            double scale = Inch ? 1 / 25.4 : 1;
            switch (n)
            {
                case 0: return null;
                case >= 1 and <= 33: return _locals.Peek()[n];
                case (>= 100 and <= 199) or (>= 500 and <= 999): return _common.GetValueOrDefault(n);
                case 5001 or 5041 when Lathe is not null: return Position.X * 2 * scale; // a lathe: X as a diameter, then Z
                case 5002 or 5042 when Lathe is not null: return Position.Z * scale;
                case 5001: return Position.X * scale;
                case 5002: return Position.Y * scale;
                case 5003: return Position.Z * scale;
                case 4001: return Motion / 10;
                case 4003: return Absolute ? 90 : 91;
                case 4006: return Inch ? 20 : 21;
                case 5041: return Position.X * scale;
                case 5042: return Position.Y * scale;
                case 5043: return Position.Z * scale;
                case 4002: return Plane switch { Plane.XY => 17, Plane.ZX => 18, _ => 19 };
                case 4005: return Lathe is null ? FeedMode / 10 : 94;
                case 4007: return Compensation switch { CutterCompensation.Off => 40, CutterCompensation.Left => 41, _ => 42 };
                case 4009: return Cycle == 0 ? 80 : Cycle / 10;
                case 4010: return ReturnToInitial ? 98 : 99;
                case 4014: return WorkCode >= 1000 ? 54.1 : WorkCode;
                case 4107: return ActiveD ?? 0;
                case 4109: return FeedMode == InverseTimeFeed ? Feed : Feed * scale;
                case 4111: return LengthRegister;
                case 4119: return Spindle;
                case 4120: return Tool;
                case (>= 200 and <= 499) or 3901 or 3902: return _common.GetValueOrDefault(n);
                case >= KlartextFk.VariableBase: return FkValues.TryGetValue(n, out double coordinate) ? coordinate : null;
                case >= HeidenhainIsoReader.DefinedBase:
                    return IsDefined(n - HeidenhainIsoReader.DefinedBase) ? 1 : 0;
                case >= PhilipsWords.EBase:
                    return E.TryGetValue(n - PhilipsWords.EBase, out double parameter) ? parameter
                        : throw new MacroException($"E{n - PhilipsWords.EBase} has no value here (perhaps set on the control).");
                case >= HeidenhainIsoReader.QBase: // Heidenhain Q n; null when the program has made it undefined
                    if (!IsUndefined(n - HeidenhainIsoReader.QBase))
                        return QValueOf(n - HeidenhainIsoReader.QBase);
                    UndefinedRead = true;
                    return null;
                case 3001 or 3002: return 0; // timers
                default:
                    if (WorkVariable(n, out int code, out int axis))
                    {
                        _g54Read |= code == 54;
                        var v = WorkTable.GetValueOrDefault(code);
                        if (Lathe is not null)
                            v = new Vec3(v.X * 2, v.Z, 0); // its axes are X, on the diameter, and Z
                        return (axis == 0 ? v.X : axis == 1 ? v.Y : v.Z) * scale;
                    }
                    WarnOnce($"var-{n}", CurrentLine, $"#{n} is a system variable that is not simulated: it is read as vacant.");
                    return null;
            }
        }

        /// <summary>#5201… (external), #5221… G54–G59, #7001… G54.1 P1…: axis 0 X, 1 Y, 2 Z.</summary>
        private static bool WorkVariable(int n, out int code, out int axis)
        {
            code = axis = 0;
            if (n is >= 5201 and <= 5340)
            {
                int k = n - 5201;
                code = k < 20 ? 0 : 53 + k / 20; // #5201…: the external offset
                axis = k % 20;
                return axis < 3;
            }
            if (n is >= 7001 and <= 7960)
            {
                int k = n - 7001;
                code = 1001 + k / 20;
                axis = k % 20;
                return axis < 3;
            }
            return false;
        }

        /// <summary>#n = value. False when the program stops (#3000 alarm).</summary>
        /// <summary>One of the variables that stay in the control when the program ends (#500 – #999); null when the program has not set it.</summary>
        public double? KeptVariable(int number) => _common.GetValueOrDefault(number);

        public void SetKeptVariable(int number, double value) => _common[number] = value;

        public bool Assign(AssignStatement a, int line)
        {
            int n = (int)Math.Round(a.Target.Index.Eval(this) ?? 0);
            double? value = EvalMarked(a.Value);
            MarkUncertain(n, UncertainRead);
            switch (n)
            {
                case >= 1 and <= 33:
                    Changes += _locals.Peek()[n] == value ? 0 : 1;
                    _locals.Peek()[n] = value;
                    return true;
                case (>= 100 and <= 199) or (>= 200 and <= 499) or (>= 500 and <= 999) or 3901 or 3902:
                    Changes += _common.GetValueOrDefault(n) == value ? 0 : 1;
                    _common[n] = value;
                    return true;
                case >= HeidenhainIsoReader.QBase:
                    if (value is double known && !UndefinedRead)
                    {
                        Q[n - HeidenhainIsoReader.QBase] = known;
                        HhCycleGiven.Add(n - HeidenhainIsoReader.QBase); // a cycle's Q374=+Q5 on a line of its own
                    }
                    else
                        Undefine(n - HeidenhainIsoReader.QBase); // Q2 = Q1, and Q1 is undefined
                    return true;
                case var _ when WorkVariable(n, out int code, out int axis):
                {
                    double v = (value ?? 0) * (Inch ? 25.4 : 1);
                    if (Lathe is not null)
                        (v, axis) = axis == 0 ? (v / 2, 0) : (v, axis == 1 ? 2 : 1);
                    var old = WorkTable.GetValueOrDefault(code);
                    SetWork(code, axis == 0 ? old with { X = v } : axis == 1 ? old with { Y = v } : old with { Z = v }, line, added: _g54Read);
                    return true;
                }
                case 3000 when UncertainFrom is int from:
                    Warning(line, $"Alarm {value?.ToString("0", System.Globalization.CultureInfo.InvariantCulture) ?? ""} (#3000): whether the program comes here depends on the skip signal (line {from + 1}), which is not known here. The machine may stop; the simulation goes on.");
                    return true;
                case 3000:
                    Error(line, $"Alarm {value?.ToString("0", System.Globalization.CultureInfo.InvariantCulture) ?? ""} (#3000): the machine would stop here.");
                    Ended = true;
                    return false;
                case 3006:
                    InfoOnce($"stop-{line}", line, "#3006: the machine stops with a message here; the simulation goes on.");
                    return true;
                default:
                    WarnOnce($"set-{n}", line, $"#{n} cannot be set in the simulation; the assignment is skipped.");
                    return true;
            }
        }

        // Coordinate systems. Positions are kept in the active program coordinates; Shift turns
        // them into G54's (what is shown): the active work offset relative to G54, plus the
        // external offset, G52 and G92. Code 0 is the external offset (G10 L2 P0), added to all.
        public Dictionary<int, Vec3> WorkTable { get; } = new();

        // Where the drawing's zero is on the machine: G54 and the external offset as they were for the
        // first moves. Null while they follow the table (nothing drawn yet, or never changed since).
        private Vec3? _drawnG54;
        private Vec3? _drawnExternal;
        private bool _g54Read;

        /// <summary>
        /// Sets a work offset (G10 L2 / L20, #5221…). Once there are moves, a new G54 moves what follows
        /// against what is drawn already, as on the machine (the same part cut again beside the first).
        /// A G54 that was not known until now says where the first moves were, unless it is
        /// <paramref name="added"/> to (G91, #5221 = #5221 + …).
        /// </summary>
        public void SetWork(int code, Vec3 value, int? line, bool added)
        {
            bool known = WorkTable.TryGetValue(code, out var old);
            if (Moves.Count > 0 && code == 54)
            {
                if (_drawnG54 is null && !known && !added && value != Vec3.Zero)
                    InfoOnce("g54-late", line ?? Moves[^1].Line, "G54 gets its offset here, after the first moves. What the machine had before is not known: those moves are drawn as with this offset.");
                _drawnG54 ??= known || added ? old : value;
            }
            if (Moves.Count > 0 && code == 0)
                _drawnExternal ??= old;
            WorkTable[code] = value;
            _g54Given |= code == 54;
            Changes++;
            UpdateShift();
        }

        public int WorkCode { get; set; } = 54;

        public Vec3 LocalShift { get; set; }

        public Vec3 G92Shift { get; set; }

        public Vec3 Shift { get; private set; }

        public List<Vec3> MoveShifts { get; } = new();

        /// <summary>The modal state of each programmed move (in step with <see cref="Moves"/>).</summary>
        public List<ModalState> Modes { get; } = new();

        public bool WorkOffsetsKnown => WorkTable.Count > 0;

        /// <summary>The zero of G54 on the machine, whose coordinates everything is drawn in; all zeros say that nobody set it.</summary>
        public Vec3? WorkZero => (_drawnG54 ?? WorkTable.GetValueOrDefault(54)) is var zero && zero != Vec3.Zero ? zero : null;

        /// <summary>The place of G54 on the machine is known: the program gave it, also as zeros, or the setup has one.</summary>
        public bool IsWorkZeroSet => _g54Given || WorkZero is not null;

        private bool _g54Given;

        /// <summary>Where the zero of each work offset is drawn, from that of G54.</summary>
        public IReadOnlyDictionary<int, Vec3> WorkPlaces =>
            WorkTable.Where(w => w.Key != 0).ToDictionary(w => w.Key, w => w.Value - (_drawnG54 ?? WorkTable.GetValueOrDefault(54)));

        /// <summary>Works out the shift again; the machine stays where it is, so the position in program coordinates moves the other way.</summary>
        public void UpdateShift()
        {
            Vec3? carried = Axes is { CarriesZero: true } && Tilt is null ? OnPart() : null;
            var g54 = _drawnG54 ?? WorkTable.GetValueOrDefault(54);
            var external = WorkTable.GetValueOrDefault(0);
            var work = WorkTable.TryGetValue(WorkCode, out var w) ? w - g54 : Vec3.Zero;
            var shift = work + external - (_drawnExternal ?? external) + LocalShift + G92Shift;
            if (Lathe?.Second is { } two)
                shift = two.Active ? LocalShift + G92Shift : shift + new Vec3(0, 0, two.MainMoved); // a side of its own: its zero is found when all is read
            Position = Transform.IsIdentity ? Position - (shift - Shift) : _inverse.Apply(Transform.Apply(Position) - (shift - Shift));
            Shift = shift;
            if (carried is { } onPart)
                StandAt(onPart);
        }

        /// <summary>Set by M98 in the block just executed: the subprogram and how many times.</summary>
        public (int Program, int Repeats)? Call { get; set; }

        /// <summary>Set by M99 in the block just executed.</summary>
        public bool Return { get; set; }

        /// <summary>The last move added, in the program's own coordinates (before rotation, mirror and scaling).</summary>
        public Move? LastProgrammed { get; private set; }

        public Move Add(MoveKind kind, Vec3 start, Vec3 end, Vec3 center, int line)
        {
            _options.CancellationToken.ThrowIfCancellationRequested();
            var compensation = Compensation;
            double radius = CompensationRadius(line);
            if (radius < 0)
            {
                // A negative offset puts the tool on the other side (as on Fanuc).
                compensation = compensation == CutterCompensation.Left ? CutterCompensation.Right : CutterCompensation.Left;
                radius = -radius;
            }
            bool isArc = kind is MoveKind.ArcClockwise or MoveKind.ArcCounterClockwise;
            var (programmedKind, programmedStart, programmedEnd, programmedCentre) = (kind, start, end, center);
            var other = IsWire ? OtherFace(kind, start, end, center, line) : null;
            if (!Transform.IsIdentity)
            {
                if (isArc && !Transform.IsConformalIn(Plane))
                    WarnOnce("scale-arc", line, "Arcs under different scaling per axis are not ellipses on the machine; the end point and centre are scaled, the radius may not match.");
                start = Transform.Apply(start);
                end = Transform.Apply(end);
                if (isArc)
                {
                    center = Transform.Apply(center);
                    if (Transform.PlaneDeterminant(Plane) < 0)
                        kind = kind == MoveKind.ArcClockwise ? MoveKind.ArcCounterClockwise : MoveKind.ArcClockwise;
                }
            }
            // A mirrored path keeps its offset on the mirrored side: G41 becomes G42.
            bool mirrored = Transform.PlaneDeterminant(Plane) < 0;
            if (compensation != CutterCompensation.Off && mirrored)
                compensation = compensation == CutterCompensation.Left ? CutterCompensation.Right : CutterCompensation.Left;
            double taper = !IsWire ? 0 : mirrored ? -TaperAngle : TaperAngle; // the lean is mirrored too
            var turning = Lathe is { } lathe ? TurningOf(lathe) : null;
            double feed = kind == MoveKind.Rapid ? 0 : turning is not null ? TurningFeed(turning, kind, start, end, center, line) : MinuteFeed(line);
            bool estimated = false;
            if (IsWire && kind != MoveKind.Rapid && feed <= 0)
            {
                bool byCondition = Condition is not null && _options.WireRates.TryGetValue(Condition, out feed) && feed > 0;
                if (byCondition)
                {
                    InfoOnce("wire-rate-" + Condition, line, $"Wire time estimated at {feed:0.####} mm/min where F is missing ({Condition}).");
                }
                else
                {
                    feed = UsableWireFeed;
                    estimated = true; // see EstimateWireTime
                }
            }
            CarryPart();
            if (IsWire && kind != MoveKind.Rapid && !NoDischarge)
                CheckWireCut(compensation, other is null ? taper : 0, other is null ? 0 : taper, other is not null, mirrored, line);
            else
                (_cutLeans, _cutHasShape) = (false, false);
            var move = new Move(Moves.Count, line, kind, start, end, center, Plane,
                feed, Tool, Spindle, compensation, radius, NotCutting: Probing || IsTurning || (IsWire && (!WireThreaded || NoDischarge)),
                Taper: other is null ? taper : 0, Other: other)
            {
                EstimatedFeed = estimated,
                Turning = turning,
                WithoutPower = IsWire && WireThreaded && NoDischarge,
                UprightSide = IsWire && other is null && taper == 0 && (TaperSide != 0 || TaperMode),
            };
            if (FeedMode == InverseTimeFeed && kind != MoveKind.Rapid)
                move = move with { Feed = Feed * move.Length }; // F is one over the minutes the move takes
            LastProgrammed = move with { Kind = programmedKind, Start = programmedStart, End = programmedEnd, Center = programmedCentre };
            return Append(move);
        }

        /// <summary>The wire is cut: nothing cuts until it is threaded again.</summary>
        public void CutWire() => (WireThreaded, WireWasCut) = (false, true);

        // The cut that runs: does the wire lean by an angle in it, has the other face a shape of its own.
        private bool _cutLeans, _cutHasShape;

        /// <summary>A move that cuts with the wire: whether it is threaded, and whether its taper angle can be followed.</summary>
        /// <param name="taper">The angle that the wire leans by.</param>
        /// <param name="unused">The angle that is in force while the other face has a shape of its own.</param>
        /// <param name="hasShape">The other face has a shape of its own on this move.</param>
        private void CheckWireCut(CutterCompensation compensation, double taper, double unused, bool hasShape, bool mirrored, int line)
        {
            if (!WireThreaded && !WireWasCut && compensation != CutterCompensation.Off)
            {
                string thread = Fanuc ? "M60" : WireOffsetsOnMachine ? "M06" : "T91";
                Warning(line, $"A contour with G41 / G42 before the wire is threaded in the program ({thread}): it is assumed to be threaded by hand, so this cuts.");
                WireThreaded = true;
            }
            if (!WireThreaded)
                return;
            _cutLeans |= taper != 0 || unused != 0;
            _cutHasShape |= hasShape;
            if (_cutLeans && _cutHasShape && !OffsetMode && !ContourMode)
                WarnOnce("lean-taper", line, "A taper angle in the same cut as U / V or a shape of its own for the other face: the two together are not simulated. The angle is left out of this cut, the wire leans by U / V or by that shape only.");
            if (taper != 0 && mirrored && !WireOffsetsOnMachine)
                WarnOnce("wire-mirror-taper", line, "Taper with a mirror or an axis exchange (G05, G06, G08) on: the wire is drawn leaning to the mirrored side, as the contour. The manual says the machine may not turn the taper over by itself: check the direction of the angle on a dry run.");
        }

        private double UsableWireFeed => double.IsFinite(_options.WireFeedRate) && _options.WireFeedRate > 0 ? _options.WireFeedRate : 3;

        /// <summary>
        /// The program is read and its contours are known: the feeds, by programmed move, where the time comes from an
        /// average over all the passes of a contour. Says where the time comes from.
        /// </summary>
        public Dictionary<int, double> EstimateWireTime(Toolpath toolpath)
        {
            double? Average(int passes) => _options.WireRates.TryGetValue(CutSight.Core.Wire.WireRates.Average(passes), out double rate) && rate > 0 ? rate
                : _options.WireFeedIsAverage ? UsableWireFeed : null;
            var feeds = Moves.Exists(m => m.EstimatedFeed) && (_options.WireFeedIsAverage || _options.WireRates.Keys.Any(k => k.StartsWith('P')))
                ? CutSight.Core.Wire.WireRates.OverAllPasses(toolpath, Average) : [];
            if (feeds.Count > 0)
                Info(Moves[feeds.Keys.Min()].Line, "Wire time estimated where F is missing from the average speed of a contour with all its passes: its length counted once, the time split evenly between the passes.");
            if (Moves.Find(m => m.EstimatedFeed && !feeds.ContainsKey(m.Index)) is { } rest)
            {
                InfoOnce("wire-rate", rest.Line, $"Wire time estimated at {UsableWireFeed:0.####} mm/min where F is missing{(_options.WireRates.Count > 0 ? (LocalText)" and no speed is set for the condition" : "")}.");
            }
            return feeds;
        }

        /// <summary>A move of a cycle that works in the coordinates shown (rotation, mirror and scaling applied already), without compensation.</summary>
        public void AddShown(MoveKind kind, Vec3 start, Vec3 end, Vec3 centre, double feed, int line)
        {
            _options.CancellationToken.ThrowIfCancellationRequested();
            Append(new Move(Moves.Count, line, kind, start, end, centre, Plane, feed, Tool, Spindle, CutterCompensation.Off));
        }

        /// <summary>A point as shown, in the program's coordinates.</summary>
        public Vec3 ToProgram(Vec3 shown) => _inverse.Apply(shown);

        private Move Append(Move move)
        {
            move = Turned(move);
            if (PhilipsCorners && (move.Compensation != CutterCompensation.Off || move.Line == PhilipsCancelLine))
                move = move with { MeetsAtCorner = true };
            if (move.Compensation == CutterCompensation.Off)
                HhLookAhead = 0; // until G40
            else if (HhLookAhead > 0 || HhCorner?.Line == move.Line)
                move = move with { LookAhead = HhLookAhead, Corner = HhCorner is { } corner && corner.Line == move.Line ? corner.Corner : CompensationCorner.Round };
            if (Lathe is { Second: { } two } lathe)
                move = OnItsSide(lathe, two, move);
            Store(Tilt is null ? move : move with { Tilt = Tilt }, Shift);
            return move;
        }

        private double CompensationRadius(int line)
        {
            if (Compensation == CutterCompensation.Off)
                return 0;
            if (CutterRadius is double given)
                return given;
            if (Lathe is { } lathe)
                return NoseRadius(lathe, line);
            if (Wire is { } wire)
            {
                if (ActiveD is int hr && RegisterOverrides.TryGetValue(hr, out double set))
                    return set;
                if (ActiveD is int h && wire.Offsets.TryGetValue(h, out var reg))
                    return reg.Value;
                if (WireOffsetsOnMachine)
                {
                    // Charmilles, Fanuc: D picks a register of the machine's offset table, which the
                    // program does not carry: half the wire diameter plus the gap, for every D.
                    InfoOnce("charmilles-offset", line, $"Wire offset {CharmillesOffset:0.####} mm for every D register: half the wire Ø{CharmillesWireDiameter:0.###} plus the gap from Tools. " +
                        $"The D values are in the machine's table; Ø0.25 is the default, a comment such as (D0.30) in the program sets another.");
                    return CharmillesOffset;
                }
                WarnOnce($"wire-h-{ActiveD}", line, ActiveD is int hm
                    ? (LocalText)$"H{hm:000} is not in the program's header (H{hm:000} = …): the wire runs on the programmed path."
                    : "G41 / G42 without an H register: the wire runs on the programmed path.");
                return 0;
            }
            return RadiusOf(line);
        }

        /// <summary>The cutter radius in the offset D, or that of the tool; 0, with a warning, when it is not known.</summary>
        public double RadiusOf(int line)
        {
            if (ActiveD == 0)
                return 0; // D0 cancels the offset

            double wear = 0;
            if (ActiveD is int d)
            {
                wear = DWear.GetValueOrDefault(d);
                if (DGeometry.TryGetValue(d, out double geometry))
                    return geometry + wear;
                if (wear != 0)
                    InfoOnce($"wear-only-{d}", line, $"D{d}: its wear {wear:0.####} from the program (G10 L13) is added to the cutter radius, which the program does not give.");
                if (_options.CutterRadii.TryGetValue(d, out double configured))
                    return configured + wear;
            }
            double diameter = ToolDiameter(Tool) ?? 0;
            if (diameter > 0)
            {
                // Asked on every compensated move: the message is only written the first time.
                if (_radiusNoted.Add((Tool, ActiveD)))
                    InfoOnce($"radius-comment-{Tool}-{ActiveD}", line, $"Cutter radius {diameter / 2:0.###} for T{Tool} taken from the {(Settings?.Tools.ContainsKey(Tool) == true ? (LocalText)"CUTSIGHT comment" : _options.CamTools.Contains(Tool) ? "folder of the CAM program" : _options.SetTools.Contains(Tool) ? "tool set in the viewer" : !Tools.ContainsKey(Tool) ? "tool table" : "tool comment")}{(ActiveD is int dn ? (LocalText)$" (D{dn} has no value in the program)" : "")}.");
                return diameter / 2 + wear;
            }

            LocalText offset = ActiveD is int dm ? (LocalText)$"D{dm}" : "this tool";
            WarnOnce($"radius-missing-{Tool}-{ActiveD}", line,
                $"Cutter radius for {offset} is not known, so the programmed path is shown. Set it with G10 L12 P<n> R<radius> or a tool comment such as (T{Tool} D10).");
            return 0;
        }

        public void Info(int line, LocalText message) => Diagnostics.Add(Diagnostic.Create(line, DiagnosticSeverity.Info, message));

        private readonly HashSet<(int Tool, int? D)> _radiusNoted = new();

        public void InfoOnce(string key, int line, LocalText message)
        {
            if (_warned.Add(key))
                Info(line, message);
        }

        public void Error(int line, LocalText message) => Diagnostics.Add(Diagnostic.Create(line, DiagnosticSeverity.Error, message));

        public void Warning(int line, LocalText message) => Diagnostics.Add(Diagnostic.Create(line, DiagnosticSeverity.Warning, message));

        /// <summary>Reports a limitation once per program, on the first line where it appears.</summary>
        public void WarnOnce(string key, int line, LocalText message, DiagnosticSeverity severity = DiagnosticSeverity.Warning)
        {
            if (_warned.Add(key))
                Diagnostics.Add(Diagnostic.Create(line, severity, message));
        }
    }
}

/// <summary>Pecks that get smaller: the first, the reduction per peck and the smallest (mm).</summary>
internal sealed record PeckPlan(double First, double Reduction, double Minimum);

/// <summary>A MAHO / Philips 432 drilling cycle as defined (mm): G81… Y Z I K.</summary>
internal sealed record PhilipsCycle(int Code, double Clearance, double Depth, double? FirstPeck, double? Reduction)
{
    /// <summary>B: retract this much higher than the set-up clearance after each hole.</summary>
    public double ExtraRetract { get; init; }

    /// <summary>J of G84: the thread pitch.</summary>
    public double? Pitch { get; init; }

    /// <summary>G87, G88, G89: the pocket or groove.</summary>
    public PhilipsPocket? Pocket { get; init; }
}

/// <summary>Philips G87 (X × Y, corners R), G88 (X or Y the length with its side, the other the width) and G89 (radius R), in mm.</summary>
internal sealed record PhilipsPocket(double X, double Y, double? Radius, double? Step, bool Clockwise);

/// <summary>A G66 call in force: program, repeats, arguments, and the macro level it was set at.</summary>
internal sealed record ModalMacroCall(int Program, int Repeats, MacroArguments Args, int Depth);

/// <summary>The values of #1–#33 that a macro is called with, and which of them come from where a skip signal stopped a move.</summary>
internal sealed record MacroArguments(double?[] Values, HashSet<int> Uncertain);
