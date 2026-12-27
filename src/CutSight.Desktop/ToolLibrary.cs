using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using CutSight.Core;
using CutSight.Core.Toolpaths;

namespace CutSight.Desktop;

/// <summary>The tools saved by name, in %APPDATA%\CutSight\tool-library.json: a name, what it is for and its line of text, so the file can be read and copied to another computer.</summary>
internal static class ToolLibrary
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Another place for the pictures of the interface.</summary>
    public static string FilePath { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), "CutSight", "tool-library.json");

    /// <summary>Read each time, as two viewers can be open.</summary>
    public static IReadOnlyList<SavedTool> Load()
    {
        try
        {
            return File.Exists(FilePath) ? [.. (JsonSerializer.Deserialize<List<SavedTool?>>(File.ReadAllText(FilePath), Json) ?? []).OfType<SavedTool>().Where(t => t is { Name: not null, Text: not null })] : [];
        }
        catch (JsonException)
        {
            SettingsFile.KeepUnreadable(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return [];
    }

    /// <summary>Saves a tool in the place of one of this kind with its name; the answer is why it did not work, or null.</summary>
    public static string? Save(SavedTool tool) => Write([.. Load().Where(t => !Same(t, tool)), tool]);

    public static string? Remove(SavedTool tool) => Write([.. Load().Where(t => !Same(t, tool))]);

    private static bool Same(SavedTool a, SavedTool b) => a.Use == b.Use && string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);

    private static string? Write(List<SavedTool> tools)
    {
        try
        {
            SettingsFile.WriteAtomically(FilePath, JsonSerializer.Serialize(tools, Json));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return T($"The tool could not be saved: {ex.Reason()}");
        }
    }
}
