using System.IO;
using System.Text.Json.Nodes;

namespace CutSight.Desktop;

/// <summary>
/// Reading and writing the viewer's own files (%APPDATA%\CutSight) without losing them: a file that
/// cannot be read is kept as *.bad before defaults are used, and a file is written whole or not at all.
/// </summary>
internal static class SettingsFile
{
    /// <summary>Writes the text to a temporary file next to <paramref name="path"/>, then puts it in place.</summary>
    public static void WriteAtomically(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>
    /// Settings of one window put into a file that another window may have written meanwhile: only what this one changed goes in.
    /// </summary>
    /// <param name="before">As this window read or wrote them last.</param>
    /// <param name="now">As they are in this window.</param>
    /// <param name="inFile">As they are in the file; what changed is put in here.</param>
    /// <param name="byKey">Whether a setting is a list by name (the stock of each program): then each entry counts by itself.</param>
    public static void Merge(JsonObject before, JsonObject now, JsonObject inFile, Func<string, bool> byKey)
    {
        foreach (string name in before.Select(p => p.Key).Union(now.Select(p => p.Key)).ToList())
        {
            var (old, value) = (before[name], now[name]);
            if (JsonNode.DeepEquals(old, value))
                continue;
            if (byKey(name) && value is JsonObject entries && inFile[name] is JsonObject kept)
                Merge(old as JsonObject ?? [], entries, kept, _ => false);
            else if (now.ContainsKey(name))
                inFile[name] = value?.DeepClone();
            else
                inFile.Remove(name);
        }
    }

    /// <summary>Keeps a copy of a file that could not be read, so the next save does not lose what was in it.</summary>
    public static void KeepUnreadable(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Copy(path, path + ".bad", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
