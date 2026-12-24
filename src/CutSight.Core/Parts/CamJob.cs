using System.Globalization;
using System.Text.Json;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Parts;

/// <summary>
/// What a CAM program wrote beside an NC program: the part, the stock, the fixtures, the tools and the program zero, in
/// the folder NAME.sim next to NAME.nc. It is the sim job of CamCraft (<c>camcraft.sim-bundle.v1</c>): <c>setup.json</c>,
/// <c>tools.json</c> and STL files, all in mm in the frame of the setup. A program coordinate is a coordinate of
/// the setup minus the origin of its work offset; here everything is in program coordinates.
/// </summary>
public sealed class CamJob
{
    public const string Extension = ".sim";

    private const string Manifest = "setup.json", Schema = "camcraft.sim-bundle.v1", MachineTable = "machine_table";

    /// <summary>How far the program may go beside the planned paths, mm: both are rounded.</summary>
    private const double PathTolerance = 0.05;

    /// <summary>The planned paths: a box round the ends of the cutting moves, and one round everything they can reach.</summary>
    private (Bounds3 Ends, Bounds3 Reach)? _plan;

    private readonly List<Diagnostic> _problems = [];

    private CamJob(string folder) => Folder = folder;

    public string Folder { get; }

    /// <summary>The name of the folder, for messages.</summary>
    public string Name => Path.GetFileName(Folder);

    /// <summary>The program zero in the frame of the setup, mm.</summary>
    public Vec3 Origin { get; private init; }

    /// <summary>54–59: the work offset whose zero that is.</summary>
    public int WorkCode { get; private init; } = 54;

    public StlMesh? Part { get; private set; }

    /// <summary>The file it was read from, where it still stands in the frame of the setup.</summary>
    public string? PartFile { get; private set; }

    public StockBox? Stock { get; private set; }

    /// <summary>The clamps and vises, without the table of the machine.</summary>
    public StlMesh? Fixture { get; private set; }

    public int Fixtures { get; private set; }

    /// <summary>The table of the machine is in the folder too; it is not taken over.</summary>
    public bool HasTable { get; private set; }

    public IReadOnlyDictionary<int, ToolDefinition> Tools { get; private set; } = new Dictionary<int, ToolDefinition>();

    /// <summary>What of the folder could not be read.</summary>
    public IReadOnlyList<Diagnostic> Problems => _problems;

    /// <summary>The folder that belongs to a program, NAME.nc.sim or NAME.sim; null when there is none.</summary>
    public static string? Beside(string? program)
    {
        if (string.IsNullOrEmpty(program) || !Path.IsPathRooted(program))
            return null;
        return new[] { program + Extension, Path.ChangeExtension(program, Extension) }.FirstOrDefault(folder => File.Exists(Path.Combine(folder, Manifest)));
    }

    /// <summary>Changes when a file of the folder is written again, so that it is read again only then.</summary>
    public static string Stamp(string folder)
    {
        try
        {
            var files = new DirectoryInfo(folder).GetFiles("*", SearchOption.AllDirectories);
            return string.Create(CultureInfo.InvariantCulture, $"{files.Length} {files.Sum(f => f.Length)} {files.Max(f => f.LastWriteTimeUtc.Ticks)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return "";
        }
    }

    /// <summary>
    /// Reads the folder. What it does not say clearly is left out and told in <see cref="Problems"/>; without a zero that can be
    /// trusted nothing is taken over, for everything would stand in the wrong place.
    /// </summary>
    public static CamJob Load(string folder)
    {
        try
        {
            using var setup = Json(folder, Manifest);
            var bundle = Property(setup.RootElement, "sim_bundle") ?? throw new SyntaxException("it has no sim_bundle");
            if (Text(bundle, "schema") is var schema && schema != Schema)
                throw new SyntaxException($"its form is {schema ?? "?"}, and CutSight knows {Schema}");
            if (Text(bundle, "units") != "mm")
                throw new SyntaxException("it is not in mm");
            if (Text(bundle, "frame") != "setup")
                throw new SyntaxException("it is not in the frame of the setup");
            var (code, origin) = Zero(setup.RootElement);

            var job = new CamJob(folder) { Origin = origin, WorkCode = code };
            job.Try("the part", () =>
            {
                if (Property(bundle, "part") is { } part && Text(part, "file") is { } file)
                    (job.Part, job.PartFile) = (job.Mesh(file), job.Inside(file));
            });
            job.Try("the stock", () => job.Stock = job.ReadStock(bundle));
            job.Try("the fixtures", () => job.ReadFixtures(bundle));
            job.Try("the tools", job.ReadTools);
            job.Try("the planned paths", () => job.ReadPlan(bundle));
            return job;
        }
        catch (Exception ex) when (IsUnreadable(ex))
        {
            var job = new CamJob(folder);
            job._problems.Add(new Diagnostic(0, DiagnosticSeverity.Warning, $"{job.Name}: nothing is taken over from this folder: {ex.Reason()}."));
            return job;
        }
    }

    /// <summary>The job with everything moved, for a work offset that is drawn away from G54.</summary>
    public CamJob At(Vec3 shift)
    {
        if (shift.Length < 1e-9)
            return this;
        var moved = new CamJob(Folder)
        {
            Origin = Origin,
            WorkCode = WorkCode,
            Part = Part is null ? null : Moved(Part, shift),
            PartFile = PartFile,
            Fixture = Fixture is null ? null : Moved(Fixture, shift),
            Fixtures = Fixtures,
            HasTable = HasTable,
            Tools = Tools,
            Stock = Stock is null ? null : Stock.Mesh is { } mesh ? StockBox.FromMesh(Moved(mesh, shift)) : Stock with { Min = Stock.Min + shift, Max = Stock.Max + shift },
            _plan = _plan is var (ends, reach) ? (new Bounds3(ends.Min + shift, ends.Max + shift), new Bounds3(reach.Min + shift, reach.Max + shift)) : null,
        };
        moved._problems.AddRange(_problems);
        return moved;
    }

    /// <summary>The options with the tools of the folder over those of the tool table. A CUTSIGHT comment of the program still wins over them.</summary>
    public InterpreterOptions Apply(InterpreterOptions options)
    {
        if (Tools.Count == 0)
            return options;
        var tools = new Dictionary<int, ToolDefinition>(options.Tools);
        foreach (var (number, tool) in Tools)
            tools[number] = tool;
        return options with { Tools = tools, CamTools = Tools.Keys.ToHashSet() };
    }

    /// <summary>
    /// What is taken over for this program, and whether the folder was written for it. To be asked of the job as it is placed for
    /// the program (<see cref="At"/>).
    /// </summary>
    public IReadOnlyList<Diagnostic> Check(Toolpath toolpath)
    {
        if (toolpath.IsTurning || toolpath.IsWireEdm)
            return [new Diagnostic(0, DiagnosticSeverity.Info, $"{Name} is left out: only what is written for a mill is taken over from such a folder.")];
        var messages = new List<Diagnostic>(_problems);
        var taken = new List<LocalText>();
        if (Part is not null)
            taken.Add("the part");
        if (Stock is not null)
            taken.Add("the stock");
        if (Fixtures > 0)
            taken.Add($"{Fixtures} {Fixtures:fixture|fixtures}");
        taken.AddRange(Tools.Keys.Order().Select(t => LocalText.Format("T{0}", t)));
        if (taken.Count > 0)
        {
            var list = taken.Skip(1).Aggregate(taken[0], (all, one) => LocalText.Format("{0}, {1}", all, one));
            messages.Add(new Diagnostic(0, DiagnosticSeverity.Info,
                $"From {Name}: {list}. The zero of G{WorkCode} is at X{Origin.X:0.###} Y{Origin.Y:0.###} Z{Origin.Z:0.###} mm of the model."));
        }
        if (HasTable)
            messages.Add(new Diagnostic(0, DiagnosticSeverity.Info, $"{Name}: the table of the machine is left out, so nothing is checked against it.", DiagnosticKind.NotSimulated));
        if (Mismatch(toolpath) is { } other)
            messages.Add(new Diagnostic(0, DiagnosticSeverity.Warning, other));
        return messages;
    }

    private LocalText? Mismatch(Toolpath toolpath)
    {
        if (toolpath.Moves.Count == 0)
            return null;
        Bounds3 ends = Bounds3.Empty, reach = Bounds3.Empty;
        foreach (var move in toolpath.Moves)
        {
            int code = move.ProgramIndex >= 0 && move.ProgramIndex < toolpath.ProgrammedMoves.Count
                && toolpath.ModeOf(toolpath.ProgrammedMoves[move.ProgramIndex]) is { } mode ? mode.WorkCode : 54;
            if (code != WorkCode)
                continue;
            reach = reach.Union(ArcMath.Bounds(move));
            if (!move.IsRapid)
                ends = ends.Include(move.End);
        }
        if (ends.IsEmpty)
            return $"{Name} is for G{WorkCode}, and this program cuts nothing there. Its part, stock and fixtures may stand in the wrong place.";
        if (_plan is not var (planEnds, planReach))
            return null;

        // Arcs can be cut up in other places here and there: the ends of one must be within the reach of the other.
        (double Off, char Axis, double Here, double There) worst = (PathTolerance, ' ', 0, 0);
        foreach (var (axis, of) in new (char, Func<Vec3, double>)[] { ('X', v => v.X), ('Y', v => v.Y), ('Z', v => v.Z) })
        {
            Look(of(planReach.Min) - of(ends.Min), of(ends.Min), of(planEnds.Min));
            Look(of(ends.Max) - of(planReach.Max), of(ends.Max), of(planEnds.Max));
            Look(of(reach.Min) - of(planEnds.Min), of(ends.Min), of(planEnds.Min));
            Look(of(planEnds.Max) - of(reach.Max), of(ends.Max), of(planEnds.Max));

            void Look(double off, double here, double there)
            {
                if (off > worst.Off)
                    worst = (off, axis, here, there);
            }
        }
        if (worst.Axis == ' ')
            return null;
        return $"{Name} does not belong to this program as it is now: it cuts to {worst.Axis}{worst.Here:0.###} here and to {worst.Axis}{worst.There:0.###} in the folder (mm). One of the two was changed, so the part, the stock and the fixtures may stand in the wrong place. Write both again from CAM.";
    }

    // ---------------------------------------------------------------- reading

    private static bool IsUnreadable(Exception ex) => ex is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidOperationException or ArgumentException or OverflowException;

    /// <summary>Reads one thing of the folder; when it cannot be read the others still are.</summary>
    private void Try(LocalText what, Action read)
    {
        try
        {
            read();
        }
        catch (Exception ex) when (IsUnreadable(ex))
        {
            _problems.Add(new Diagnostic(0, DiagnosticSeverity.Warning, $"{Name}: {what} could not be read: {ex.Reason()}."));
        }
    }

    /// <summary>The one work offset of the job; its axes must be those of the setup.</summary>
    private static (int Code, Vec3 Origin) Zero(JsonElement setup)
    {
        var frames = Property(setup, "wcs_frames")?.EnumerateObject().ToList() ?? [];
        if (frames.Count != 1)
            throw new SyntaxException($"it has {frames.Count} work offsets instead of one");
        var frame = frames[0];
        if (frame.Name.Length != 3 || frame.Name[0] != 'G' || !int.TryParse(frame.Name.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int code) || code is < 54 or > 59)
            throw new SyntaxException($"its work offset {frame.Name} is not one of G54 to G59");
        if (Text(frame.Value, "units") is { } units && units != "mm")
            throw new SyntaxException("its work offset is not in mm");
        foreach (var (axis, along) in new[] { ("x_axis", new Vec3(1, 0, 0)), ("y_axis", new Vec3(0, 1, 0)), ("z_axis", new Vec3(0, 0, 1)) })
        {
            if (Point(frame.Value, axis) is { } direction && (direction - along).Length > 1e-9)
                throw new SyntaxException("its work offset is turned, which is not taken over yet");
        }
        return (code, Point(frame.Value, "origin") ?? throw new SyntaxException("its work offset has no origin"));
    }

    private StockBox? ReadStock(JsonElement bundle)
    {
        StockBox? stock = null;
        if (Property(bundle, "stock") is { } mesh)
        {
            stock = Mesh(Text(mesh, "file")) is { } shape ? StockBox.FromMesh(shape) : null;
        }
        else if (Property(bundle, "analytic_stock") is { } simple)
        {
            var box = Property(simple, "extents_mm") ?? throw new SyntaxException("it has no size");
            if (Point(box, "min") is not { } min || Point(box, "max") is not { } max)
                throw new SyntaxException("it has no size");
            stock = new StockBox(min - Origin, max - Origin, Text(simple, "shape") switch
            {
                "rectangular" => StockShape.Box,
                "cylindrical" => StockShape.Cylinder,
                var other => throw new SyntaxException($"its shape {other ?? "?"} is not known"),
            });
        }
        return stock is null || stock.IsValid ? stock : throw new SyntaxException("its size cannot be right");
    }

    private void ReadFixtures(JsonElement bundle)
    {
        var triangles = new List<(Vec3, Vec3, Vec3)>();
        var pieces = new List<int>();
        foreach (var entry in Items(bundle, "workholding"))
        {
            if (Text(entry, "provenance") == MachineTable)
            {
                HasTable = true;
                continue;
            }
            if (Mesh(Text(entry, "file")) is not { } mesh)
                continue;
            int first = triangles.Count; // a piece is named by one of its triangles
            pieces.AddRange(mesh.Pieces.Select(p => p + first));
            triangles.AddRange(mesh.Triangles);
            Fixtures++;
        }
        Fixture = triangles.Count > 0 ? new StlMesh(triangles, [.. pieces]) : null;
    }

    private void ReadTools()
    {
        using var file = Json(Folder, "tools.json");
        if (Text(file.RootElement, "units") != "mm")
            throw new SyntaxException("they are not in mm");
        var tools = new Dictionary<int, ToolDefinition>();
        foreach (var entry in Items(file.RootElement, "tools"))
        {
            if (Property(entry, "number") is not { } n || !n.TryGetInt32(out int number))
                continue;
            double diameter = Number(entry, "dia_mm");
            if (diameter is not (> 0 and < 1e4))
            {
                _problems.Add(new Diagnostic(0, DiagnosticSeverity.Warning, $"{Name}: T{number} is left out, its diameter is not given."));
                continue;
            }
            double corner = Number(entry, "corner_radius_mm");
            tools[number] = new ToolDefinition(number,
                corner <= 1e-6 ? ToolShape.Flat : corner >= diameter / 2 - 1e-6 ? ToolShape.Ball : ToolShape.Bull,
                diameter, Math.Min(corner, diameter / 2), Number(entry, "flute_length_mm"), Number(entry, "stickout_mm"), Text(entry, "name") ?? $"T{number}")
            {
                ShankDiameter = Number(entry, "shank_dia_mm"),
                Holder = Property(entry, "holder") is { } holder ? ReadHolder(holder) : null,
            };
        }
        Tools = tools;
    }

    /// <summary>The holder from its steps; null for one that the CAM program only assumed.</summary>
    private static ToolHolder? ReadHolder(JsonElement holder) =>
        Text(holder, "name")?.StartsWith("assumed", StringComparison.OrdinalIgnoreCase) == true ? null
        : ToolHolder.Of(Items(holder, "segments").Select(s =>
        {
            double low = Number(s, "dia_lower_mm"), high = Number(s, "dia_upper_mm");
            return new HolderStep(low, Number(s, "height_mm"), high > 0 ? high : low);
        }));

    /// <summary>How far the planned paths go, from their text files: a word, X Y Z in units of the first line, and for an arc its centre.</summary>
    private void ReadPlan(JsonElement bundle)
    {
        if (Property(bundle, "plan") is not { } plan)
            return;
        Bounds3 ends = Bounds3.Empty, reach = Bounds3.Empty;
        foreach (var operation in Items(plan, "operations"))
        {
            if (Text(operation, "file") is not { } file)
                return;
            double scale = 0;
            foreach (string line in File.ReadLines(Inside(file)))
            {
                if (line.StartsWith(';'))
                {
                    if (line.Contains("scale=0.001mm", StringComparison.Ordinal))
                        scale = 0.001;
                    continue;
                }
                var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (words.Length == 0)
                    continue;
                // Another form than the one known: nothing is compared, rather than something wrong.
                if (scale == 0 || words.Length < 4 || words[0] is not ("START" or "Rapid" or "Feed" or "Plunge" or "Arc")
                    || !Whole(words[1], out long x) || !Whole(words[2], out long y) || !Whole(words[3], out long z))
                    return;
                var end = new Vec3(x, y, z) * scale - Origin;
                reach = reach.Include(end);
                if (words[0] is "START" or "Rapid")
                    continue;
                ends = ends.Include(end);
                if (words[0] != "Arc")
                    continue;
                long i = 0, j = 0;
                if (!Array.Exists(words, w => w[0] == 'I' && Whole(w[1..], out i)) || !Array.Exists(words, w => w[0] == 'J' && Whole(w[1..], out j)))
                    return;
                var centre = new Vec3(i * scale - Origin.X, j * scale - Origin.Y, end.Z);
                double radius = Math.Sqrt((end.X - centre.X) * (end.X - centre.X) + (end.Y - centre.Y) * (end.Y - centre.Y));
                reach = reach.Include(centre - new Vec3(radius, radius, 0)).Include(centre + new Vec3(radius, radius, 0));
            }
        }
        if (!ends.IsEmpty)
            _plan = (ends, reach);

        static bool Whole(string text, out long value) => long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    private StlMesh? Mesh(string? file) => file is null ? null : Moved(StlMesh.Load(Inside(file)), Vec3.Zero - Origin);

    private static StlMesh Moved(StlMesh mesh, Vec3 by) =>
        new([.. mesh.Triangles.Select(t => (t.A + by, t.B + by, t.C + by))], [.. mesh.Pieces]);

    /// <summary>A file that the folder names; never one outside it.</summary>
    private string Inside(string file)
    {
        string root = Path.GetFullPath(Folder) + Path.DirectorySeparatorChar, full = Path.GetFullPath(Path.Combine(root, file));
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : throw new SyntaxException($"{file} is not in the folder");
    }

    private static JsonDocument Json(string folder, string file) => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, file)));

    private static JsonElement? Property(JsonElement of, string name) =>
        of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    private static IEnumerable<JsonElement> Items(JsonElement of, string name) => Property(of, name) is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray() : [];

    private static string? Text(JsonElement of, string name) => Property(of, name) is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;

    /// <summary>A size; 0 when it is not given.</summary>
    private static double Number(JsonElement of, string name) =>
        Property(of, name) is { ValueKind: JsonValueKind.Number } number && number.GetDouble() is var value && double.IsFinite(value) && value > 0 ? value : 0;

    private static Vec3? Point(JsonElement of, string name)
    {
        if (Property(of, name) is not { ValueKind: JsonValueKind.Array } list || list.GetArrayLength() != 3)
            return null;
        var v = list.EnumerateArray().Select(e => e.GetDouble()).ToArray();
        return v.All(double.IsFinite) ? new Vec3(v[0], v[1], v[2]) : null;
    }
}
