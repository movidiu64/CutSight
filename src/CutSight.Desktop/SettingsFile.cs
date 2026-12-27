using System.IO;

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
