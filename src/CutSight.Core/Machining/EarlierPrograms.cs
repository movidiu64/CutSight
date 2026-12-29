using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Languages;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>How one program is read by itself: its control, tools and offsets, and the stock that it starts from.</summary>
/// <param name="Stock">That stock, and whether it is only estimated.</param>
public sealed record ProgramReading(InterpreterOptions Options, Func<Toolpath, (StockBox? Stock, bool Estimated)> Stock)
{
    /// <summary>The stock of the program itself, as when nothing else gives one.</summary>
    public static (StockBox? Stock, bool Estimated) Own(Toolpath path) =>
        (StockBox.Automatic(path), path.Settings?.SetsStock != true && (StockBox.Fitted(path) is not null || StockBox.FromProgram(path) is null));
}

/// <summary>
/// Finds and reads the programs that have cut the part before, beside the program that names them. They are kept as long as nothing they
/// were read from has changed, for the next program is read again with every key that is pressed.
/// </summary>
/// <param name="reading">How a program is read. Asked for only when it has to be read.</param>
/// <param name="stamp">Of what else counts for it (settings, a folder of CAM): another one, and it is read again.</param>
public sealed class EarlierPrograms(Func<string, CancellationToken, ProgramReading> reading, Func<string, string>? stamp = null)
{
    /// <summary>Longer files are not programs that anyone has cut a part with.</summary>
    private const long Longest = 64L << 20;

    private sealed record Kept(EarlierProgram Program, IReadOnlyList<(Func<object?> Now, object? Then)> From);

    private readonly Dictionary<string, Kept> _kept = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>For <see cref="InterpreterOptions.PartSource"/> of the program in this file; null when it has no folder.</summary>
    public Func<string, EarlierProgram?>? For(string? program, CancellationToken cancel) =>
        ProgramFolder.Exists(program) ? name => Find(program!, name, [Path.GetFullPath(program!)], cancel) : null;

    /// <param name="after">The programs that need this one, from the last.</param>
    private EarlierProgram? Find(string program, string name, IReadOnlyList<string> after, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (ProgramFolder.Named(program, name) is not { } file)
            return null;
        file = Path.GetFullPath(file);
        string shown = Path.GetFileName(file);
        if (after.Contains(file, StringComparer.OrdinalIgnoreCase))
            return new(shown, $"the programs name each other in a circle: {string.Join(" → ", after.Append(file).Select(Path.GetFileName))}");
        Kept? kept;
        lock (_kept)
            kept = _kept.GetValueOrDefault(file);
        if (kept is not null && kept.From.All(f => Equals(f.Now(), f.Then)))
            return kept.Program;

        // What it is read from is written down before it is read: a change meanwhile is seen the next time.
        var from = new List<(Func<object?>, object?)> { Now(() => ProgramFolder.Stamp(file)), Now(() => stamp?.Invoke(file)) };
        EarlierProgram read;
        try
        {
            read = new FileInfo(file).Length > Longest ? new(shown, $"{shown} is too large") : Read(ProgramFile.Read(File.ReadAllBytes(file)).Text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(shown, $"{shown} could not be read: {ex.Message}");
        }
        // Another tool or a comment was changed, but nothing that counts: what was cut for the one before still holds.
        if (kept is not null && kept.Program.LeavesTheSame(read))
            read = kept.Program;
        lock (_kept)
        {
            if (_kept.Count > 30)
                _kept.Clear();
            _kept[file] = new(read, from);
        }
        return read;

        static (Func<object?>, object?) Now(Func<object?> look) => (look, look());

        EarlierProgram Read(string text)
        {
            var how = reading(file, cancel);
            var given = how.Options;
            var path = Interpreter.Run(text, given with
            {
                CancellationToken = cancel,
                SubprogramSource = given.SubprogramSource is { } numbered ? n => Seen(() => numbered(n)) : null,
                NamedSubprogramSource = given.NamedSubprogramSource is { } named ? n => Seen(() => named(n)) : null,
                TemplateSource = given.TemplateSource is { } templates ? n => Seen(() => templates(n)) : null,
                PartSource = n => Seen(() => Find(file, n, [.. after, file], cancel)),
            });
            var (stock, estimated) = how.Stock(path);
            return new(shown, path, stock, estimated);
        }

        T? Seen<T>(Func<T?> look)
        {
            var found = look();
            from.Add((() => look(), found));
            return found;
        }
    }
}
