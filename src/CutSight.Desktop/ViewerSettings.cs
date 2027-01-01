using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using CutSight.Desktop.Rendering;
using CutSight.Core.Machines;
using CutSight.Core.Machining;
using CutSight.Core.Setup;
using CutSight.Core.Updates;
using CutSight.Core.Wire;

namespace CutSight.Desktop;

/// <summary>The stock set for one program, in its coordinates, mm.</summary>
internal sealed record StockOfFile
{
    public StockSource Source { get; init; }

    /// <summary>
    /// A block: X, Y, Z of two corners. A round bar: centre X, centre Y, diameter, Z min, Z max; lying along X: centre Y, centre Z, diameter,
    /// X from and to. Of a lathe: diameter, hole, Z min and max.
    /// </summary>
    public double[]? Size { get; init; }

    public bool Lying { get; init; }

    /// <summary>The file, with <see cref="StockSource.Mesh"/>.</summary>
    public string? Model { get; init; }

    /// <summary>Set while the program was read for a lathe: read for a mill, it has another stock.</summary>
    [JsonIgnore]
    public bool OfLathe => Size is { Length: 4 };
}

/// <summary>What holds the part of one milling program.</summary>
internal sealed record FixtureOfFile
{
    /// <summary>A vise that holds the stock.</summary>
    public Vise? Vise { get; init; }

    /// <summary>Clamps, each from X, Y, Z to X, Y, Z in program coordinates, mm.</summary>
    public List<double[]>? Clamps { get; init; }

    /// <summary>The fixture as an STL in program coordinates; checked against the tool and holder.</summary>
    public string? Stl { get; init; }

    [JsonIgnore]
    /// <summary>The chuck of the rotary table; that of a lathe is kept for all its programs.</summary>
    public Chuck? Chuck { get; init; }

    public bool IsEmpty => Vise is null && Chuck is null && Clamps is not { Count: > 0 } && string.IsNullOrEmpty(Stl);
}

/// <summary>The model that a program was compared with last.</summary>
/// <param name="Model">Its file.</param>
/// <param name="Place">Where it lies, in the words of a STOCK FROM comment; null when it has the zero of the program.</param>
internal sealed record ModelOfFile(string Model, string? Place);

/// <summary>View options kept between runs, in %APPDATA%\CutSight\viewer.json.</summary>
internal sealed class ViewerSettings
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals, // a NaN typed in a box must not stop the save
    };

    /// <summary>The language of the viewer (<see cref="Language.Code"/>), or null for that of Windows.</summary>
    public string? Language { get; set; }

    /// <summary>Size of the texts and buttons, 0.9 to 1.5.</summary>
    public double InterfaceScale { get; set; } = 1;

    /// <summary>The wheel turned forward zooms out, not in.</summary>
    public bool ReverseWheel { get; set; }

    /// <summary>Which versions are offered as updates.</summary>
    public UpdateChannel UpdateChannel { get; set; }

    /// <summary>Look for a newer version when the viewer starts, at most once a day.</summary>
    public bool FindUpdates { get; set; } = true;

    /// <summary>When a newer version was last looked for.</summary>
    public DateTimeOffset? UpdatesAsked { get; set; }

    /// <summary>AI programs of this computer may use the viewer (see ViewerTools).</summary>
    public bool AllowTools { get; set; }

    /// <summary>They may also change lines of the open program, in Notepad++.</summary>
    public bool AllowToolEdits { get; set; }

    public PathMode PathMode { get; set; } = PathMode.Programmed;

    public ColourMode ColourMode { get; set; } = ColourMode.Motion;

    public bool ShowHolder { get; set; }

    public bool SeeThroughTool { get; set; } = true;

    public bool ShowGrid { get; set; } = true;

    public bool ShowAxes { get; set; } = true;

    /// <summary>Simulation speed of milling programs, as a multiple of real time.</summary>
    public double MillSpeed { get; set; } = 10;

    /// <summary>Simulation speed of wire programs; null for the one that fits each program (<see cref="WirePace"/>).</summary>
    public double? WireSpeed { get; set; }

    /// <summary>What the cut stock was exported as last.</summary>
    public CutSight.Core.Export.StockFormat StockFormat { get; set; }

    public bool FollowEditor { get; set; } = true;

    /// <summary>Without Notepad++: the text of the program is shown beside the 3D view.</summary>
    public bool ShowText { get; set; } = true;

    /// <summary>The width of that text.</summary>
    public double TextWidth { get; set; } = 460;

    /// <summary>How the text of the program is shown: the size of its letters, long lines folded, spaces and line ends drawn.</summary>
    public double TextSize { get; set; } = 13;
    public bool TextWrap { get; set; }
    public bool TextSigns { get; set; }

    /// <summary>The window is in light colours, the text of the program black on white; else dark.</summary>
    public bool LightTheme { get; set; }

    /// <summary>The information panel is folded to the small pill.</summary>
    public bool InfoFolded { get; set; }

    /// <summary>The operations panel is folded to the small pill.</summary>
    public bool OpsFolded { get; set; }

    public bool ShowStock { get; set; }

    /// <summary>Stock opacity, 0.1 to 1 (solid).</summary>
    public double StockOpacity { get; set; } = 1;

    /// <summary>Work offsets by code (54–59): machine X, Y, Z of each zero.</summary>
    public Dictionary<int, double[]>? WorkOffsets { get; set; }

    /// <summary>In its own window: kept in front of all other windows.</summary>
    public bool AlwaysOnTop { get; set; }

    /// <summary>The same for the window while it has its own text beside the view: then it is where the work is done, not something beside it.</summary>
    public bool TextOnTop { get; set; }

    /// <summary>The programs that were open at the end are opened again at the start (which ones: KeptPrograms).</summary>
    public bool OpenLastPrograms { get; set; } = true;

    /// <summary>The control chosen for a file (its full path, upper case) when it is not found from the program.</summary>
    public Dictionary<string, string>? ControlByFile { get; set; }

    /// <summary>Files (full path, upper case) whose blank is shown whole although it is far larger than the cuts.</summary>
    public List<string>? WholeBlankFiles { get; set; }

    /// <summary>Cutter compensation: straight moves round outside corners (Fanuc) instead of arcs.</summary>
    public bool StraightOutsideCorners { get; set; }

    /// <summary>Haas Setting 40 DIAMETER: R of G10 L12 / L13 in a Haas program is a diameter.</summary>
    public bool HaasDiameterOffsets { get; set; }

    public double? WireDiameter { get; set; }
    public double WireGap { get; set; }
    public double WireFeedRate { get; set; } = 3;

    /// <summary><see cref="WireFeedRate"/> is the speed of each pass, not the average of a contour with all its passes.</summary>
    public bool WireFeedPerPass { get; set; }

    /// <summary>Wire speeds by cutting condition (C001, S1) or, on average, by number of passes (P3), mm/min.</summary>
    public Dictionary<string, double>? WireRates { get; set; }

    /// <summary>Only read: now part of a machine in <see cref="Machines"/>.</summary>
    public WireMachine? WireMachine { get; set; }

    /// <summary>The machines saved by the user.</summary>
    public List<MachineProfile>? Machines { get; set; }

    /// <summary>Names of the machines in use, own ones or templates.</summary>
    public string? MillingMachine { get; set; }
    public string? WireEdmMachine { get; set; }
    public string? TurningMachine { get; set; }

    /// <summary>Where the window of the tools and machines was: left, top, width, height.</summary>
    public double[]? ShopPlace { get; set; }

    /// <summary>Apply in the cards writes into the program, in its CUTSIGHT comments, instead of the settings here.</summary>
    public bool WriteInProgram { get; set; } = true;

    /// <summary>Stock grid: cells along the longer side (see <see cref="CutSight.Core.Machining.StockGrid"/>), or 0 for what the program needs.</summary>
    public int StockCells { get; set; }

    /// <summary>The stock of a program (its full path, upper case) that is not written in it; none for the automatic one. It is one part, so no other program has it.</summary>
    public Dictionary<string, StockOfFile>? StockByFile { get; set; }

    /// <summary>
    /// What a program (its full path, upper case) says of the part it starts from: its STOCK FROM comment. The comment counts, not this; it is
    /// kept to put it back when the program is written anew by CAM.
    /// </summary>
    public Dictionary<string, string>? PartLineByFile { get; set; }

    /// <summary>The model each program (its full path, upper case) was compared with last, and where it lies in it.</summary>
    public Dictionary<string, ModelOfFile>? ModelByFile { get; set; }

    /// <summary>The fixture of a milling program (its full path, upper case) that is not written in it. It holds one part, so no other program has it.</summary>
    public Dictionary<string, FixtureOfFile>? FixtureByFile { get; set; }

    /// <summary>The chuck of a rotary table that was set last. It holds on no program by itself: a new one begins with its sizes.</summary>
    public Chuck? TableChuck { get; set; }

    /// <summary>The chuck and the tailstock of the lathe.</summary>
    public Chuck? Chuck { get; set; }
    public Tailstock? Tailstock { get; set; }

    /// <summary>The chuck of its second spindle, for the programs that use that.</summary>
    public Chuck? SecondChuck { get; set; }

    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), "CutSight", "viewer.json");

    /// <summary>Not read from the file nor written to it (the pictures of the interface).</summary>
    [JsonIgnore]
    public bool Temporary { get; init; }

    public static ViewerSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return Read(File.ReadAllText(FilePath));
        }
        catch (JsonException)
        {
            SettingsFile.KeepUnreadable(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return new ViewerSettings().Known();
    }

    /// <summary>
    /// The settings in the text of the file. A value that this version does not know, such as one of a newer version, is left out, and the
    /// others count. It stays in the file until another one is chosen here.
    /// </summary>
    /// <exception cref="JsonException">It is no such file at all.</exception>
    internal static ViewerSettings Read(string text)
    {
        try
        {
            return (JsonSerializer.Deserialize<ViewerSettings>(text, Json) ?? new ViewerSettings()).Known();
        }
        catch (JsonException) when (Parsed(text) is not null)
        {
        }
        var all = Parsed(text)!;
        foreach (var (name, value) in all.ToList())
        {
            if (IsReadable(name, value))
                continue;
            Log.Write($"The setting {name} has a value that this version does not know");
            if (ByKey(name) && value is JsonObject entries)
            {
                foreach (var (key, entry) in entries.ToList())
                {
                    if (!IsReadable(name, new JsonObject { [key] = entry?.DeepClone() }))
                        entries.Remove(key);
                }
            }
            else
            {
                all.Remove(name);
            }
        }
        return (all.Deserialize<ViewerSettings>(Json) ?? new ViewerSettings()).Known();
    }

    private static bool IsReadable(string name, JsonNode? value)
    {
        try
        {
            new JsonObject { [name] = value?.DeepClone() }.Deserialize<ViewerSettings>(Json);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// What is kept for a program is kept under another name now: it was saved for the first time, or as another file.
    /// </summary>
    /// <param name="from">As the program was known, and <paramref name="to"/> as it is known now: null when nobody has it any more.</param>
    /// <param name="keep">It is still there under the first name too.</param>
    /// <returns>Whether something was changed.</returns>
    public bool Rename(string from, string? to, bool keep)
    {
        (from, to) = (ControlChoice.Key(from), to is null ? null : ControlChoice.Key(to));
        bool whole = WholeBlankFiles?.Contains(from) == true, wasWhole = to is not null && WholeBlankFiles?.Contains(to) == true;
        if (whole && !keep)
            WholeBlankFiles!.Remove(from);
        if (to is not null && whole != wasWhole)
        {
            if (whole)
                WholeBlankFiles!.Add(to);
            else
                WholeBlankFiles!.Remove(to);
        }
        return (whole && !keep) | (to is not null && whole != wasWhole) | Rename(ControlByFile, from, to, keep) | Rename(StockByFile, from, to, keep)
            | Rename(PartLineByFile, from, to, keep) | Rename(ModelByFile, from, to, keep) | Rename(FixtureByFile, from, to, keep);
    }

    /// <summary>The same for one list, with the keys as they are in it. What was there under the new name belonged to a program that is replaced.</summary>
    public static bool Rename<T>(Dictionary<string, T>? files, string from, string? to, bool keep, Func<T, T>? copy = null) where T : class
    {
        if (files is null || from == to)
            return false;
        bool found = files.TryGetValue(from, out var value);
        bool changed = (to is not null && files.Remove(to)) | (found && !keep && files.Remove(from));
        if (!found || to is null)
            return changed;
        files[to] = copy is null ? value! : copy(value!);
        return true;
    }

    /// <summary>The settings as this window read or wrote them last.</summary>
    private JsonObject? _known;

    private ViewerSettings Known()
    {
        _known = AsJson();
        return this;
    }

    private JsonObject AsJson() => JsonSerializer.SerializeToNode(this, Json)!.AsObject();

    /// <summary>
    /// Writes what was changed here. A second window, such as the one in Notepad++ beside one that was opened by itself, has its own copy of the
    /// settings: written whole, it would take back the stock or the machine that was set in the other one.
    /// </summary>
    public void Save()
    {
        if (Temporary)
            return;
        try
        {
            var now = AsJson();
            var whole = now;
            if (_known is not null && InFile() is { } inFile)
            {
                SettingsFile.Merge(_known, now, inFile, ByKey);
                whole = inFile;
            }
            SettingsFile.WriteAtomically(FilePath, whole.ToJsonString(Json));
            _known = now;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static JsonObject? InFile() => File.Exists(FilePath) ? Parsed(File.ReadAllText(FilePath)) : null;

    private static JsonObject? Parsed(string text)
    {
        try
        {
            return JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool ByKey(string name) => typeof(ViewerSettings).GetProperty(name)?.PropertyType is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(Dictionary<,>);
}
