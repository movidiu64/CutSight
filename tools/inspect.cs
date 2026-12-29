#:project ../src/CutSight.Core/CutSight.Core.csproj
#:property PublishAot=false

// Reads an NC program the way the viewer does and prints what CutSight makes of it, without the viewer
// (so also on Linux): the control found, tools, operations, sizes, time, messages and moves, or a picture of the path.
// The folder NAME.sim that CAM wrote beside it gives its tools and is checked against it.
//
//   dotnet run tools/inspect.cs -- program.nc [options]
//
//   --control ID       read it for this control (ids as in a CUTSIGHT CONTROL comment)
//   --radius D=R       the cutter radius of offset D (or of tool D), mm, as set on the machine; again for each
//   --check            also run Messages -> Analyze
//   --stock            also cut the stock, as the viewer does, hold the tools against the fixture and say what is hit
//   --moves [A-B]      the moves of the tool centre, of all lines or of lines A to B (as shown in the editor)
//   --programmed       with --moves: the path as programmed, before compensation
//   --csv FILE         all moves as a table, arcs as arcs (centre and plane): as programmed, of the tool centre, of the other face
//   --json FILE        the same with the messages, those of --check and --stock too, and with what was checked
//                      - instead of one FILE prints only that; the messages then go to the error output beside a table
//   --png FILE         a picture of the path; --view top (default), front, right, iso or lathe (Z to the right, X up; the default for a lathe)
//
// The exit code is 1 when an error is found by what was asked for, whatever is written and where, 2 when it could not be read.
// Without --stock nothing is said about collisions: the line "checked" tells what was looked at.

using System.Globalization;
using System.IO.Compression;
using CutSight.Core.Analysis;
using CutSight.Core.Editing;
using CutSight.Core.Export;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

string? file = null, control = null, png = null, view = null, csv = null, json = null;
var radii = new Dictionary<int, double>();
bool check = false, stock = false, moves = false, programmed = false;
int from = 1, to = int.MaxValue;
for (int i = 0; i < args.Length; i++)
{
    string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value");
    try
    {
        switch (args[i])
        {
            case "--control": control = Next(); break;
            case "--png": png = Next(); break;
            case "--csv": csv = Next(); break;
            case "--json": json = Next(); break;
            case "--view": view = Next(); break;
            case "--radius": var set = Next().Split('='); radii[int.Parse(set[0])] = double.Parse(set[1]); break;
            case "--check": check = true; break;
            case "--stock": stock = true; break;
            case "--programmed": programmed = true; break;
            case "--moves":
                moves = true;
                if (i + 1 < args.Length && char.IsDigit(args[i + 1][0]) && !File.Exists(args[i + 1]))
                {
                    var range = args[++i].Split('-');
                    from = int.Parse(range[0]);
                    to = range.Length > 1 ? int.Parse(range[1]) : from;
                }
                break;
            default:
                if (args[i].StartsWith("--", StringComparison.Ordinal) || file is not null)
                    throw new ArgumentException($"unexpected {args[i]}");
                file = args[i];
                break;
        }
    }
    catch (Exception ex) when (ex is ArgumentException or FormatException)
    {
        return Fail(ex.Message);
    }
}
if (file is null)
    return Fail("usage: dotnet run tools/inspect.cs -- program.nc [--control ID] [--radius D=R] [--check] [--stock] [--moves [A-B]] [--programmed] [--csv FILE] [--json FILE] [--png FILE] [--view top|front|right|iso|lathe]");
if (!File.Exists(file))
    return Fail($"{file}: no such file");
if (view is not (null or "top" or "front" or "right" or "iso" or "lathe"))
    return Fail($"no view {view}: top, front, right, iso or lathe");
bool bare = csv == "-" || json == "-"; // nothing but the table or the JSON on the output
if (csv == "-" && json == "-" || bare && moves)
    return Fail("only one of --csv -, --json - and --moves can be on the output");
string id = ControlCatalog.Auto;
if (control is not null)
{
    if (ControlCatalog.Find(control) is not { } found)
        return Fail($"no control {control}: {string.Join(", ", ControlCatalog.All.Keys)}");
    id = found;
}

string text = ProgramFile.Read(File.ReadAllBytes(file)).Text;
var (dialect, machine) = ControlCatalog.All[id];
var cam = CamJob.Beside(Path.GetFullPath(file)) is { } folder ? CamJob.Load(folder) : null;
var options = new InterpreterOptions
{
    Dialect = dialect,
    Machine = machine,
    Machines = CutSight.Core.Machines.MachineTemplates.All,
    CutterRadii = radii,
    WireFeedIsAverage = true, // the viewer's setting unless it is changed there
    SubprogramSource = number => Beside([$"O{number:0000}", $"O{number}", $"{number:0000}", $"{number}"]),
    NamedSubprogramSource = name => Beside([name]),
};
var path = Interpreter.Run(text, cam?.Apply(options) ?? options);

var messages = check ? ProgramAnalyzer.Analyze(path, text.ReplaceLineEndings("\n").Split('\n')).All : path.Diagnostics;
var done = new List<string> { "the path" };
var left = new List<string>();
(check ? done : left).Add("the messages of Analyze (--check)");
if (!stock)
{
    left.Add("the stock and the fixture (--stock)");
}
else
{
    var piece = StockBox.Automatic(path);
    if (piece is null)
        left.Add("the stock (there is none)");
    else if (path.IsWireEdm)
        left.Add("the stock (a wire cannot run into it)");
    else
    {
        messages = [.. messages, .. Cut(piece)];
        done.Add("the stock");
    }
    var placed = cam?.At(path.WorkPlaces.GetValueOrDefault(cam.WorkCode)).Fixture;
    if (path.Settings?.Fixture is { IsEmpty: false } || path.TableDisc is not null || placed is not null)
    {
        messages = [.. messages, .. Fixture(path.Settings?.Fixture ?? SimpleFixture.None, piece, placed)];
        done.Add("the fixture");
        if (!path.IsTurning && !path.IsWireEdm && ((path.Settings?.Fixture ?? SimpleFixture.None) with { Chuck = null } is { IsEmpty: false } || placed is not null) && path.Moves.Any(FixtureClearance.LeavesOut))
            left.Add("how near a leaning tool passes the fixture (only contact)");
    }
    else
    {
        left.Add("the fixture (none in the CUTSIGHT comments)");
    }
}
if (cam is not null)
    messages = [.. cam.At(path.WorkPlaces.GetValueOrDefault(cam.WorkCode)).Check(path), .. messages];

view ??= path.IsTurning ? "lathe" : "top";
if (!bare)
{
    Console.WriteLine($"control      {path.Dialect.Name}{(path.IsWireEdm ? ", wire EDM" : path.IsTurning ? ", X as a radius" : "")}{(path.InchUnits ? ", inch (shown in mm)" : "")}");
    Console.WriteLine($"lines        {path.LineCount}, {path.ProgrammedMoves.Count} moves programmed, {path.Moves.Count} of the tool centre");
    Console.WriteLine($"size         {Box(path.Bounds)}");
    if (path.Blank is { } blank)
        Console.WriteLine($"blank        {Box(blank)}");
    Console.WriteLine($"feed, rapid  {path.Statistics.FeedLength:0.0} mm, {path.Statistics.RapidLength:0.0} mm; {path.Statistics.EstimatedTime:hh\\:mm\\:ss} without acceleration");
    foreach (var tool in path.Tools.Values.OrderBy(t => t.Number))
        Console.WriteLine($"tool         T{tool.Number} {(tool.Turning is { } insert ? insert.Describe(path.InchUnits) : $"{tool.Shape} D{tool.Diameter:0.###} R{tool.CornerRadius:0.###}")} {tool.Description}");
    foreach (var op in path.Operations)
        Console.WriteLine($"operation    {op.Number}: T{op.Tool} from line {op.StartLine + 1}, feed {op.FeedLength:0.0} mm, rapid {op.RapidLength:0.0} mm");
}
if (json != "-")
    Tell(bare ? Console.Error : Console.Out);

if (moves)
{
    foreach (var m in programmed ? path.ProgrammedMoves : path.Moves)
    {
        if (m.Line + 1 < from || m.Line + 1 > to)
            continue;
        Console.WriteLine(MoveList.Text(m));
    }
}
if (csv is not null)
{
    using var writer = csv == "-" ? Console.Out : new StreamWriter(csv);
    MoveList.WriteCsv(writer, path);
    if (!bare)
        Console.WriteLine($"table        {csv}");
}
if (json is not null)
{
    using var stream = json == "-" ? Console.OpenStandardOutput() : File.Create(json);
    MoveList.WriteJson(stream, path, messages, (done, left));
    if (!bare)
        Console.WriteLine($"json         {json}");
}
if (png is not null)
{
    if (path.Moves.Count == 0)
        return Fail("no moves to draw");
    Draw(png);
    if (!bare)
        Console.WriteLine($"picture      {png} ({view}; feed blue, arcs green, rapids light, programmed contour orange, other face of a wire violet)");
}
return messages.Any(d => d.Severity == DiagnosticSeverity.Error) ? 1 : 0;

// The messages, and what was checked.
void Tell(TextWriter to)
{
    foreach (var same in messages.GroupBy(d => (d.Severity, d.Kind, d.Message)))
        to.WriteLine($"{same.Key.Severity.ToString().ToLowerInvariant(),-12} line {same.First().Line + 1}{(same.Count() > 1 ? $" and {same.Count() - 1} more" : "")} [{same.Key.Kind}]: {same.Key.Message}");

    to.WriteLine($"checked      {string.Join(", ", done)}");
    if (left.Count > 0)
        to.WriteLine($"not checked  {string.Join(", ", left)}");
}

// What the viewer finds once the stock is cut: rapids, shanks and holders in the material, and what CutCheck / TurningCheck say.
IEnumerable<Diagnostic> Cut(StockBox piece)
{
    var (turned, milled) = path.IsTurning ? (TurnedSimulation.Run(path, piece), null as StockRun) : (null, MaterialSimulation.Run(path, piece, StockGrid.Automatic(path, piece)));
    if (StockDoubt.BarBesideAxis(path, piece) is { } beside)
        yield return beside;
    var hits = turned?.Collisions ?? [.. milled!.Collisions, .. milled.RapidCollisions];
    foreach (var hit in hits)
    {
        yield return new Diagnostic(hit.Line, hit.SeverityIn(path),
            StockDoubt.After(path, hit, $"T{hit.Tool}: {hit.Kind} {hit.Depth:0.##} mm in the stock{(hit.IfEachAxis ? ", if each axis rapids at its own speed" : "")}{(!hit.IfEachAxis && hit.SeverityIn(path) == DiagnosticSeverity.Warning ? ", with a size that is assumed" : "")}."), DiagnosticKind.Check);
    }
    foreach (var found in turned is not null ? TurningCheck.Find(turned) : CutCheck.Find(milled!, StockBox.FromProgram(path) is null))
        yield return found;
}

// What runs into the vise, the clamps, the chuck or the table, and what passes them closely.
IEnumerable<Diagnostic> Fixture(SimpleFixture fixture, StockBox? piece, StlMesh? placed)
{
    var hits = (path.IsTurning ? LatheFixtureCheck.Run(path, fixture, piece) : FixtureCheck.Run(path, fixture, piece, placed)).Hits;
    string Tool(int number) => path.IsWireEdm ? "The wire" : $"T{number}";
    foreach (var hit in hits)
    {
        string what = hit.Table ? "table" : hit.Tailstock ? "tailstock" : hit.SecondChuck ? "chuck of the second spindle" : hit.Chuck || path.IsTurning ? "chuck" : "fixture";
        yield return new Diagnostic(hit.Line, hit.IfEachAxis || hit.Assumed ? DiagnosticSeverity.Warning : DiagnosticSeverity.Error,
            path.IsWireEdm ? $"The wire runs through the {what}." : $"T{hit.Tool}: {hit.Part} {hit.Depth:0.##} mm in the {what}{(hit.IfEachAxis ? ", if each axis rapids at its own speed" : "")}{(hit.Assumed ? ", with a size that is assumed" : "")}.", DiagnosticKind.Check);
    }
    if (!path.IsTurning)
    {
        foreach (var pass in FixtureClearance.TightPasses(FixtureClearance.Find(path, fixture, piece, placed), hits))
            yield return new Diagnostic(pass.Line, DiagnosticSeverity.Warning, $"{Tool(pass.Tool)} passes only {pass.Distance:0.0#} mm from the fixture ({pass.Part}).", DiagnosticKind.Check);
    }
}

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 2;
}

static string N(double v) => (Math.Abs(v) < 5e-5 ? 0 : v).ToString("0.####");

static string Box(Bounds3 b) => b.IsEmpty ? "nothing" : $"X {N(b.Min.X)}..{N(b.Max.X)}  Y {N(b.Min.Y)}..{N(b.Max.Y)}  Z {N(b.Min.Z)}..{N(b.Max.Z)}";

// Subprograms in files next to the program, as in ViewerControl.ProgramBeside.
(string Text, string Name)? Beside(string[] names)
{
    string own = Path.GetExtension(file);
    foreach (string other in Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(file))!)
        .OrderBy(f => Path.GetExtension(f).Equals(own, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(f => f, StringComparer.Ordinal))
    {
        string name = Path.GetFileName(other), ext = Path.GetExtension(other).ToLowerInvariant();
        string asked = ext == ".pnt" ? name : Path.GetFileNameWithoutExtension(name);
        bool program = ext is "" or ".pnt" or ".nc" or ".ngc" or ".tap" or ".cnc" or ".gcode" or ".mpf" or ".spf" or ".eia" or ".iso"
            or ".i" or ".pm" or ".prg" or ".ptp" or ".h" or ".hc" or ".txt";
        if (program && names.Contains(asked, StringComparer.OrdinalIgnoreCase) && Path.GetFullPath(other) != Path.GetFullPath(file))
            return (File.ReadAllText(other), name);
    }
    return null;
}

void Draw(string target)
{
    const int Side = 1400, Margin = 60, Fine = 2; // drawn twice as large, then averaged
    const double S3 = 0.8660254037844386;
    (double U, double V) On(Vec3 p) => view switch
    {
        "front" => (p.X, p.Z),
        "right" => (p.Y, p.Z),
        "lathe" => (p.Z, p.X),
        "iso" => ((p.X - p.Y) * S3, (p.X + p.Y) / 2 + p.Z),
        _ => (p.X, p.Y),
    };
    var lines = new List<(List<(double U, double V)> Points, uint Color)>();
    void Add(IEnumerable<Move> of, Func<Move, uint> color)
    {
        foreach (var m in of)
            lines.Add((ArcMath.Tessellate(m, 0.01).Select(On).ToList(), color(m)));
    }
    Add(path.Moves.Where(m => m.IsRapid), _ => 0xB8C4CC);
    if (path.HasCompensation)
        Add(path.ProgrammedMoves.Where(m => !m.IsRapid && m.Compensation != CutterCompensation.Off), _ => 0xF08A24);
    if (path.TaperPath is { } taper)
        Add(taper.Where(m => !m.IsRapid), _ => 0x9A4FD0);
    Add(path.Moves.Where(m => !m.IsRapid), m => m.IsArc ? 0x1E9E5Au : 0x1F6FD6u);

    double u0 = lines.Min(l => l.Points.Min(p => p.U)), u1 = lines.Max(l => l.Points.Max(p => p.U));
    double v0 = lines.Min(l => l.Points.Min(p => p.V)), v1 = lines.Max(l => l.Points.Max(p => p.V));
    double scale = (Side - 2 * Margin) / Math.Max(Math.Max(u1 - u0, v1 - v0), 1e-6);
    int width = (int)((u1 - u0) * scale) + 2 * Margin, height = (int)((v1 - v0) * scale) + 2 * Margin;
    int w = width * Fine, h = height * Fine;
    var pixels = new uint[w * h];
    Array.Fill(pixels, 0xFFFFFFu);
    foreach (var (points, color) in lines)
    {
        for (int i = 1; i < points.Count; i++)
        {
            double x0 = ((points[i - 1].U - u0) * scale + Margin) * Fine, y0 = ((v1 - points[i - 1].V) * scale + Margin) * Fine;
            double x1 = ((points[i].U - u0) * scale + Margin) * Fine, y1 = ((v1 - points[i].V) * scale + Margin) * Fine;
            int steps = (int)Math.Ceiling(Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0))) + 1;
            for (int s = 0; s <= steps; s++)
            {
                int x = (int)(x0 + (x1 - x0) * s / steps), y = (int)(y0 + (y1 - y0) * s / steps);
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                        pixels[(y + dy) * w + x + dx] = color;
            }
        }
    }

    // PNG: 8-bit RGB, one zlib stream of the rows, each with filter 0.
    using var data = new MemoryStream();
    using (var zlib = new ZLibStream(data, CompressionLevel.Fastest, leaveOpen: true))
    {
        var row = new byte[1 + width * 3];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                for (int c = 0; c < 3; c++)
                {
                    uint sum = 0;
                    for (int k = 0; k < Fine * Fine; k++)
                        sum += pixels[(y * Fine + k / Fine) * w + x * Fine + k % Fine] >> (16 - 8 * c) & 255;
                    row[1 + x * 3 + c] = (byte)(sum / (Fine * Fine));
                }
            }
            zlib.Write(row);
        }
    }
    using var image = File.Create(target);
    image.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]);
    Chunk("IHDR", [.. Big(width), .. Big(height), 8, 2, 0, 0, 0]);
    Chunk("IDAT", data.ToArray());
    Chunk("IEND", []);

    void Chunk(string type, byte[] content)
    {
        byte[] body = [.. System.Text.Encoding.ASCII.GetBytes(type), .. content];
        image.Write(Big(content.Length));
        image.Write(body);
        uint crc = 0xFFFFFFFF;
        foreach (byte b in body)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++)
                crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
        }
        image.Write(Big((int)~crc));
    }

    static byte[] Big(int v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];
}
