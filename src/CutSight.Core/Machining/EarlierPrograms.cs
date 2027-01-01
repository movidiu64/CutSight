using System.Security.Cryptography;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Languages;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>How one program is read by itself: its control, tools and offsets, and the stock that it starts from.</summary>
/// <param name="Stock">That stock, and whether it is only estimated.</param>
public sealed record ProgramReading(InterpreterOptions Options, Func<Toolpath, (StockBox? Stock, bool Estimated)> Stock)
{
    /// <summary>What holds the part on its stock; when it is not given, what the program says itself.</summary>
    public Func<Toolpath, StockBox?, PartHold>? Held { get; init; }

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

    /// <summary>
    /// For whom a program is looked for. What is kept asks anew with the one who asks now, never with the one it was read for: that one may be
    /// cancelled by then, or have come from another program.
    /// </summary>
    /// <param name="After">The programs that need this one, from the last.</param>
    /// <param name="Glance">The date and the length of a file tell whether it is another one; otherwise what is in it does.</param>
    private sealed record Asking(CancellationToken Cancel, IReadOnlyList<string> After, bool Glance)
    {
        public Asking Behind(string file) => this with { After = [.. After, file] };
    }

    private sealed record Kept(EarlierProgram Program, IReadOnlyList<(Func<Asking, object?> Now, object? Then)> From, string Stamp, string Content);

    private readonly Dictionary<string, Kept> _kept = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>For <see cref="InterpreterOptions.PartSource"/> of the program in this file; null when it has no folder.</summary>
    /// <param name="glance">
    /// Only to see now and then whether something was saved: the files are not read for it. A file that was put in the place of another one with
    /// the same date and length is found the next time without it.
    /// </param>
    public Func<string, EarlierProgram?>? For(string? program, CancellationToken cancel, bool glance = false) =>
        ProgramFolder.Exists(program) ? name => Find(program!, name, new(cancel, [Path.GetFullPath(program!)], glance)) : null;

    private EarlierProgram? Find(string program, string name, Asking asking)
    {
        asking.Cancel.ThrowIfCancellationRequested();
        if (ProgramFolder.Named(program, name) is not { } file)
            return null;
        file = Path.GetFullPath(file);
        string shown = Path.GetFileName(file);
        if (asking.After.Contains(file, StringComparer.OrdinalIgnoreCase))
            return new(shown, $"the programs name each other in a circle: {string.Join(" → ", asking.After.Append(file).Select(Path.GetFileName))}");
        Kept? kept;
        lock (_kept)
            kept = _kept.GetValueOrDefault(file);
        var behind = asking.Behind(file);
        // What it is read from is written down before it is read: a change meanwhile is seen the next time.
        string date = ProgramFolder.Stamp(file), content;
        var from = new List<(Func<Asking, object?>, object?)>();
        EarlierProgram read;
        try
        {
            byte[]? bytes = null;
            bool tooLarge = new FileInfo(file).Length > Longest;
            if (kept is not null && asking.Glance && kept.Stamp == date)
            {
                content = kept.Content;
            }
            else
            {
                bytes = tooLarge ? null : File.ReadAllBytes(file);
                content = bytes is null ? date : ContentOf(bytes);
            }
            if (kept is not null && kept.Content == content && kept.From.All(f => Equals(f.Now(behind), f.Then)))
            {
                if (kept.Stamp != date)
                {
                    lock (_kept)
                        _kept[file] = kept with { Stamp = date };
                }
                return kept.Program;
            }
            Seen(_ => stamp?.Invoke(file));
            if (bytes is null && !tooLarge)
            {
                bytes = File.ReadAllBytes(file);
                content = ContentOf(bytes);
            }
            read = bytes is null ? new(shown, $"{shown} is too large") : Read(ProgramFile.Read(bytes).Text);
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
            _kept[file] = new(read, from, date, content);
        }
        return read;

        static string ContentOf(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

        EarlierProgram Read(string text)
        {
            var how = reading(file, asking.Cancel);
            var given = how.Options;
            var path = Interpreter.Run(text, given with
            {
                CancellationToken = asking.Cancel,
                SubprogramSource = given.SubprogramSource is { } numbered ? n => Seen(_ => numbered(n)) : null,
                NamedSubprogramSource = given.NamedSubprogramSource is { } named ? n => Seen(_ => named(n)) : null,
                TemplateSource = given.TemplateSource is { } templates ? n => Seen(_ => templates(n)) : null,
                PartSource = n => Seen(now => Find(file, n, now)),
            });
            var (stock, estimated) = how.Stock(path);
            return new(shown, path, stock, estimated, how.Held?.Invoke(path, stock));
        }

        T? Seen<T>(Func<Asking, T?> look)
        {
            var found = look(behind);
            from.Add((now => look(now), found));
            return found;
        }
    }
}
