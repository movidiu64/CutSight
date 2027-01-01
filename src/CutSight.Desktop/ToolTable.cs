using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using CutSight.Core.Toolpaths;

namespace CutSight.Desktop;

/// <summary>
/// Tools set by hand in the viewer, by T number, in %APPDATA%\CutSight\tools.json. They hold
/// for every program that does not say what its tools are, and complete those of the same size that it does.
/// </summary>
internal sealed class ToolTable
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals, // a NaN typed in a box must not stop the save
    };

    private readonly Dictionary<int, ToolDefinition> _tools = new();

    /// <summary>Tools set by hand for one program that says something else of them, by its full path in upper case.</summary>
    private readonly Dictionary<string, Dictionary<int, ToolDefinition>> _ofFiles = new();

    private static string FilePath => InFolder("tools.json");

    private static string OfFilesPath => InFolder("tools-by-program.json");

    private static string InFolder(string name) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), "CutSight", name);

    public IReadOnlyDictionary<int, ToolDefinition> Tools => _tools;

    public bool Contains(int number) => _tools.ContainsKey(number);

    public void Set(ToolDefinition tool)
    {
        ReadTools();
        _tools[tool.Number] = tool;
        Save();
    }

    public void Remove(int number)
    {
        ReadTools();
        if (_tools.Remove(number))
            Save();
    }

    /// <summary>The tools set for one program alone.</summary>
    public IReadOnlyDictionary<int, ToolDefinition> OfFile(string? path) =>
        path is not null && _ofFiles.TryGetValue(ControlChoice.Key(path), out var tools) ? tools : new Dictionary<int, ToolDefinition>();

    public void SetForFile(string path, ToolDefinition tool)
    {
        ReadOfFiles();
        string key = ControlChoice.Key(path);
        if (!_ofFiles.TryGetValue(key, out var tools))
        {
            if (_ofFiles.Count >= 300)
                _ofFiles.Remove(_ofFiles.Keys.First());
            _ofFiles[key] = tools = new();
        }
        tools[tool.Number] = tool;
        SaveOfFiles();
    }

    public void RemoveForFile(string? path, int number)
    {
        ReadOfFiles();
        if (path is null || !_ofFiles.TryGetValue(ControlChoice.Key(path), out var tools) || !tools.Remove(number))
            return;
        if (tools.Count == 0)
            _ofFiles.Remove(ControlChoice.Key(path));
        SaveOfFiles();
    }

    /// <summary>The tools of one program are now those of another one too, or go with its name. Null: nobody has them any more.</summary>
    public void Rename(string from, string? to, bool keep)
    {
        ReadOfFiles();
        if (ViewerSettings.Rename(_ofFiles, ControlChoice.Key(from), to is null ? null : ControlChoice.Key(to), keep, tools => new(tools)))
            SaveOfFiles();
    }

    public static ToolTable Load()
    {
        var table = new ToolTable();
        table.ReadTools();
        table.ReadOfFiles();
        return table;
    }

    // Read again before each change: another window may have changed other tools since.

    private void ReadTools()
    {
        if (Read<List<Entry?>>(FilePath) is not { } entries)
            return;
        _tools.Clear();
        foreach (var tool in Usable(entries))
            _tools[tool.Number] = tool;
    }

    private void ReadOfFiles()
    {
        if (Read<Dictionary<string, List<Entry?>?>>(OfFilesPath) is not { } files)
            return;
        _ofFiles.Clear();
        foreach (var (file, entries) in files)
        {
            var tools = new Dictionary<int, ToolDefinition>();
            foreach (var tool in Usable(entries ?? []))
                tools[tool.Number] = tool;
            if (tools.Count > 0)
                _ofFiles[file] = tools;
        }
    }

    /// <summary>A file that was changed by hand may have anything in it.</summary>
    private static IEnumerable<ToolDefinition> Usable(List<Entry?> entries) => entries.OfType<Entry>().Where(e => e.IsTool).Select(e => e.Tool);

    /// <summary>The tools in the text of such a file.</summary>
    internal static IReadOnlyList<ToolDefinition> In(string json) => [.. Usable(JsonSerializer.Deserialize<List<Entry?>>(json, Json) ?? [])];

    private static T? Read<T>(string path) where T : class
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json);
        }
        catch (JsonException)
        {
            SettingsFile.KeepUnreadable(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    private void Save() => Write(FilePath, Entries(_tools));

    private void SaveOfFiles() => Write(OfFilesPath, _ofFiles.ToDictionary(f => f.Key, f => Entries(f.Value)));

    private static void Write<T>(string path, T entries)
    {
        try
        {
            SettingsFile.WriteAtomically(path, JsonSerializer.Serialize(entries, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static List<Entry> Entries(Dictionary<int, ToolDefinition> tools) => [.. tools.Values.OrderBy(t => t.Number).Select(t => new Entry
    {
        Number = t.Number,
        Shape = t.Shape,
        Form = t.Form?.ToString(),
        Diameter = t.Diameter,
        CornerRadius = t.CornerRadius,
        PointAngle = t.PointAngle,
        FluteLength = t.FluteLength,
        StickOut = t.StickOut,
        ShankDiameter = t.ShankDiameter,
        Holder = t.Holder?.ToString(),
        Description = t.Description,
    })];

    private sealed class Entry
    {
        public int Number { get; set; }

        public ToolShape Shape { get; set; }

        /// <summary>D25 L8 D12 L20: the outline of a tool of a shape of its own.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Form { get; set; }

        public double Diameter { get; set; }

        public double CornerRadius { get; set; }

        public double PointAngle { get; set; }

        public double FluteLength { get; set; }

        public double StickOut { get; set; }

        public double ShankDiameter { get; set; }

        /// <summary>BT40-ER32-70, or D32 L50 D50 L30: a diameter and a length for each step.</summary>
        public string? Holder { get; set; }

        public string? Description { get; set; }

        [JsonIgnore]
        public bool IsTool => Number >= 0 && Diameter > 0 && (Shape != ToolShape.Form || (Form is not null && ToolForm.Parse(Form) is not null));

        [JsonIgnore]
        public ToolDefinition Tool
        {
            get
            {
                var tool = new ToolDefinition(Number, Shape, Diameter, CornerRadius, FluteLength, StickOut, Description, PointAngle)
                {
                    ShankDiameter = Math.Max(ShankDiameter, 0),
                    Holder = Holder is null ? null : ToolHolder.Parse(Holder),
                };
                return Shape == ToolShape.Form && Form is not null && ToolForm.Parse(Form) is { } form ? tool.WithForm(form, FluteLength, StickOut) : tool;
            }
        }
    }
}
