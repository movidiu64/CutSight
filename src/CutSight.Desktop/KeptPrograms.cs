using System.Text.Json;
using CutSight.Core.Editing;

namespace CutSight.Desktop;

/// <summary>
/// The file with what the editor remembers of its programs. It is not part of viewer.json: that one is written whole by every window, the one
/// in Notepad++ too, and would bring an old list back. Here each change is made to what the file has at that moment.
/// </summary>
internal sealed class KeptPrograms(string file) : IDisposable
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private FileStream? _mine;

    public static KeptPrograms OfUser() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), "CutSight", "programs.json"));

    public ProgramHistory Read()
    {
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize<ProgramHistory>(File.ReadAllText(file), Json) is { Recent: not null, Last: not null } history)
                return history with { Recent = [.. history.Recent.OfType<string>()], Last = [.. history.Last.Where(l => l?.Path is not null)] };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Nothing that was worked on is lost with it: the list starts again.
        }
        return new ProgramHistory();
    }

    public void Change(Func<ProgramHistory, ProgramHistory> change)
    {
        try
        {
            SettingsFile.WriteAtomically(file, JsonSerializer.Serialize(change(Read()), Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// The open programs of the last time belong to one window, the first one: a second one beside it would show them twice, and at its
    /// end write its own over them. True when they are of this window, from now to its end.
    /// </summary>
    public bool TakeLast()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            _mine ??= new FileStream(Path.ChangeExtension(file, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public bool HasLast => _mine is not null;

    public void Dispose()
    {
        _mine?.Dispose();
        _mine = null;
    }
}
