using System.IO;
using System.Text;
using CutSight.Core.Editing;

namespace CutSight.Desktop;

/// <summary>
/// The templates of settings: text files with CUTSIGHT comments in %APPDATA%\CutSight\Templates, one for each name, so
/// they can be changed as any program and copied to another computer.
/// </summary>
internal static class SettingsTemplates
{
    private const string Extension = ".nc";

    /// <summary>Another place for the pictures of the interface.</summary>
    public static string Folder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), "CutSight", "Templates");

    public static IReadOnlyList<string> Names()
    {
        try
        {
            return Directory.Exists(Folder)
                ? [.. Directory.EnumerateFiles(Folder, "*" + Extension).Select(f => Path.GetFileNameWithoutExtension(f)).Order(StringComparer.CurrentCultureIgnoreCase)] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static string PathOf(string name) => Path.Combine(Folder, name + Extension);

    /// <summary>The text of a template, or null when it cannot be read.</summary>
    public static string? Read(string name)
    {
        try
        {
            return File.ReadAllText(PathOf(name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The template that a program names in its CUTSIGHT TEMPLATE comment.</summary>
    public static (string Text, string Name)? Named(string name) =>
        TemplateName.Find(Names(), name) is { } saved && Read(saved) is { } text ? (text, saved) : null;

    /// <summary>Saves a template in the place of one with this name; the answer is why it did not work, or null.</summary>
    public static string? Save(string name, string text)
    {
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.StartsWith('.') || name.EndsWith('.'))
            return T("The name is that of a file: it cannot have \\ / : * ? \" < > | in it.");
        try
        {
            Directory.CreateDirectory(Folder);
            ProgramFile.WriteWhole(PathOf(name), new UTF8Encoding(false).GetBytes(text));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return T($"The template could not be saved: {ex.Reason()}");
        }
    }

    /// <summary>Another text for a template, and another name when that is not the same; the answer is why it did not work, or null.</summary>
    public static string? Change(string old, string name, string text)
    {
        if (Save(name, text) is { } wrong)
            return wrong;
        if (!string.Equals(old, name, StringComparison.OrdinalIgnoreCase))
            Delete(old);
        else if (old != name)
            Try(() => File.Move(PathOf(old), PathOf(name))); // only its capitals: the same file for Windows
        return null;
    }

    private static void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static void Delete(string name)
    {
        Try(() => File.Delete(PathOf(name)));
    }
}
