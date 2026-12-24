using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using CutSight.Core.Toolpaths;

namespace CutSight.App;

/// <summary>
/// Tools set by hand in the viewer, by T number, in %APPDATA%\CutSight\tools.json. They win
/// over what the program's comments say, for every program, like the machine's tool table.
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

    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CutSight", "tools.json");

    public IReadOnlyDictionary<int, ToolDefinition> Tools => _tools;

    public bool Contains(int number) => _tools.ContainsKey(number);

    public void Set(ToolDefinition tool)
    {
        _tools[tool.Number] = tool;
        Save();
    }

    public void Remove(int number)
    {
        if (_tools.Remove(number))
            Save();
    }

    public static ToolTable Load()
    {
        var table = new ToolTable();
        try
        {
            if (File.Exists(FilePath))
            {
                var entries = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(FilePath), Json) ?? [];
                foreach (var e in entries.Where(e => e.Number >= 0 && e.Diameter > 0))
                {
                    table._tools[e.Number] = new ToolDefinition(e.Number, e.Shape, e.Diameter, e.CornerRadius,
                        e.FluteLength, e.StickOut, e.Description, e.PointAngle)
                    {
                        ShankDiameter = Math.Max(e.ShankDiameter, 0),
                        Holder = e.Holder is null ? null : ToolHolder.Parse(e.Holder),
                    };
                }
            }
        }
        catch (JsonException)
        {
            SettingsFile.KeepUnreadable(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return table;
    }

    private void Save()
    {
        try
        {
            var entries = _tools.Values.OrderBy(t => t.Number).Select(t => new Entry
            {
                Number = t.Number,
                Shape = t.Shape,
                Diameter = t.Diameter,
                CornerRadius = t.CornerRadius,
                PointAngle = t.PointAngle,
                FluteLength = t.FluteLength,
                StickOut = t.StickOut,
                ShankDiameter = t.ShankDiameter,
                Holder = t.Holder?.ToString(),
                Description = t.Description,
            });
            SettingsFile.WriteAtomically(FilePath, JsonSerializer.Serialize(entries, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed class Entry
    {
        public int Number { get; set; }

        public ToolShape Shape { get; set; }

        public double Diameter { get; set; }

        public double CornerRadius { get; set; }

        public double PointAngle { get; set; }

        public double FluteLength { get; set; }

        public double StickOut { get; set; }

        public double ShankDiameter { get; set; }

        /// <summary>BT40-ER32-70, or D32 L50 D50 L30: a diameter and a length for each step.</summary>
        public string? Holder { get; set; }

        public string? Description { get; set; }
    }
}
